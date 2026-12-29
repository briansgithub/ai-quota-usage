package com.usagewidget.providers.allmodels

import com.usagewidget.auth.SecureCookieStore
import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.MeterBarKind
import com.usagewidget.domain.Percent
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderResult
import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageDump
import com.usagewidget.domain.UsageMeter
import com.usagewidget.net.AuthenticatedHttp
import com.usagewidget.net.FetchErrorClassifier
import com.usagewidget.net.SessionExpiredException
import com.usagewidget.util.HttpBodies
import com.usagewidget.util.JsonNav
import com.usagewidget.util.num
import com.usagewidget.util.obj
import com.usagewidget.util.str
import java.net.URLEncoder
import java.util.Locale
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject

/**
 * Allmodels billing dashboard (`https://dash.allmodels.io/billing`).
 * Cookie-authenticated via Better Auth v1.7 same-origin session cookies.
 *
 * - `GET /api/me/balance` -> `{ credits, balanceUsd, ... }` (1 credit = $0.000001)
 * - `GET /api/me/billing/history?limit=100[&cursor=...]` -> `{ items: [{ amountCredits, ... }], nextCursor }`
 *
 * Spend-cap progress bar is derived from:
 *   recentTopup = most recent positive `topup` transaction amount (fallback: most recent positive entry)
 *   used        = max(0, recentTopup - balanceUsd)
 *   used%       = clamp(used / recentTopup * 100, 0, 100)
 */
object AllmodelsEndpoints {
    const val ORIGIN = "https://dash.allmodels.io"
    const val LOGIN_PAGE = "https://dash.allmodels.io/login"
    const val BILLING_PAGE = "https://dash.allmodels.io/billing"
    const val BALANCE = "https://dash.allmodels.io/api/me/balance"
    const val PRIMARY_SESSION_COOKIE = "__Secure-better-auth.session_token"
    const val SIGNED_OUT_SENTINEL = "__ALLMODELS_SIGNED_OUT__"
    const val MAX_HISTORY_PAGES = 20
    val cookieHosts = listOf("dash.allmodels.io")

    fun history(cursor: String? = null, limit: Int = 100): String {
        val base = "$ORIGIN/api/me/billing/history?limit=$limit"
        if (cursor.isNullOrBlank()) return base
        return "$base&cursor=${URLEncoder.encode(cursor, "UTF-8")}"
    }

    fun isSessionCookieName(name: String): Boolean {
        val lower = name.trim().lowercase(Locale.US)
        return lower == "__secure-better-auth.session_token" ||
            lower == "better-auth.session_token" ||
            lower == "__host-better-auth.session_token" ||
            lower == "session_token" ||
            lower.endsWith(".session_token")
    }

    fun isAuthRoute(url: String): Boolean {
        val lower = url.lowercase(Locale.US)
        return lower.contains("/login") ||
            lower.contains("/signup") ||
            lower.contains("/sign-up") ||
            lower.contains("/register") ||
            lower.contains("/auth") ||
            lower.contains("/verify") ||
            lower.contains("/forgot-password") ||
            lower.contains("/reset-password")
    }

    fun isAuthenticatedDashboardUrl(url: String): Boolean {
        val lower = url.lowercase(Locale.US)
        return lower.contains("dash.allmodels.io") && !isAuthRoute(lower)
    }
}

object AllmodelsMeterIds {
    const val CREDITS = "allmodels.credits"
    const val CREDITS_PER_USD = 1_000_000.0
}

data class AllmodelsBalance(
    val balanceUsd: Double,
    val credits: Double? = null
)

data class AllmodelsTxnAmount(
    val usd: Double,
    val createdAtMs: Long?
)

data class AllmodelsHistoryPage(
    val latestTopup: AllmodelsTxnAmount?,
    val latestPositive: AllmodelsTxnAmount?,
    val itemCount: Int,
    val nextCursor: String?
)

object AllmodelsUsageParser {
    private val balanceHeadingRegex = Regex(
        """Credit\s+balance\s+\$([0-9,]+(?:\.[0-9]+)?)""",
        RegexOption.IGNORE_CASE
    )
    private val topupLineAmountRegex = Regex(
        """\btopup\b[^\r\n]*?\+\$([0-9,]+(?:\.[0-9]+)?)""",
        RegexOption.IGNORE_CASE
    )
    private val positiveAmountRegex = Regex("""\+\$([0-9,]+(?:\.[0-9]+)?)""")

    fun parseBalance(raw: String): AllmodelsBalance {
        val root = JsonNav.parseObject(raw)
        val credits = root.num("credits")
        val balanceUsd = root.num("balanceUsd", "balance_usd")
            ?: credits?.let { it / AllmodelsMeterIds.CREDITS_PER_USD }
            ?: throw IllegalArgumentException("Allmodels balance response is missing balanceUsd and credits")
        if (!balanceUsd.isFinite()) {
            throw IllegalArgumentException("Allmodels balanceUsd is not finite")
        }
        return AllmodelsBalance(
            balanceUsd = balanceUsd.coerceAtLeast(0.0),
            credits = credits
        )
    }

    fun parseHistoryPage(raw: String): AllmodelsHistoryPage {
        val root = JsonNav.parseObject(raw)
        val items = root["items"] as? JsonArray
            ?: throw IllegalArgumentException("Allmodels billing history response is missing items")
        var latestTopup: AllmodelsTxnAmount? = null
        var latestPositive: AllmodelsTxnAmount? = null
        for (element in items) {
            val item = element as? JsonObject ?: continue
            val amountCredits = item.num("amountCredits", "amount_credits")
            val usd = when {
                amountCredits != null && amountCredits.isFinite() ->
                    amountCredits / AllmodelsMeterIds.CREDITS_PER_USD
                else -> item.obj("metadata")?.num("amountUsd", "amount_usd")
            }
            if (usd == null || !usd.isFinite() || usd <= 0.0) continue
            val createdAt = item.num("createdAt", "created_at")?.toLong()
            val candidate = AllmodelsTxnAmount(usd = usd, createdAtMs = createdAt)
            latestPositive = pickNewer(latestPositive, candidate)
            val type = item.str("type").orEmpty()
            if (type.equals("topup", ignoreCase = true) || type.equals("top_up", ignoreCase = true)) {
                latestTopup = pickNewer(latestTopup, candidate)
            }
        }
        val nextCursor = root.str("nextCursor", "next_cursor")?.takeIf { it.isNotBlank() }
        return AllmodelsHistoryPage(
            latestTopup = latestTopup,
            latestPositive = latestPositive,
            itemCount = items.size,
            nextCursor = nextCursor
        )
    }

    fun parseApi(
        balanceRaw: String,
        historyPagesRaw: List<String>,
        source: String = "json"
    ): ProviderSnapshot {
        val balance = parseBalance(balanceRaw)
        val recentTopupUsd = extractRecentTopupUsd(historyPagesRaw)
        val diagnostic = UsageDump.allmodelsPayload(balanceRaw, historyPagesRaw.firstOrNull())
        return buildSnapshot(
            balanceUsd = balance.balanceUsd,
            recentTopupUsd = recentTopupUsd,
            source = source,
            diagnosticJson = diagnostic
        )
    }

    fun extractRecentTopupUsd(historyPagesRaw: List<String>): Double {
        var latestTopup: AllmodelsTxnAmount? = null
        var latestPositive: AllmodelsTxnAmount? = null
        for (rawPage in historyPagesRaw) {
            val page = parseHistoryPage(rawPage)
            page.latestTopup?.let { latestTopup = pickNewer(latestTopup, it) }
            page.latestPositive?.let { latestPositive = pickNewer(latestPositive, it) }
        }
        return latestTopup?.usd ?: latestPositive?.usd ?: 0.0
    }

    /**
     * Parses the hidden WebView fallback payload: either a combined JSON object
     * `{"balance": {...}, "historyPages": [{...}, ...]}` produced by in-page `fetch()`,
     * or rendered `document.body.innerText` from `/billing`.
     */
    fun parseWebViewPayload(payload: String, source: String = "webview"): ProviderSnapshot {
        val trimmed = payload.trim()
        if (HttpBodies.looksLikeJson(trimmed)) {
            val root = runCatching { JsonNav.parseObject(trimmed) }.getOrNull()
            if (root != null && root["balance"] is JsonObject) {
                val balanceRaw = root["balance"].toString()
                val pages = (root["historyPages"] as? JsonArray)?.map { it.toString() }.orEmpty()
                return parseApi(balanceRaw, pages, source = source)
            }
        }
        return parseBillingPageText(trimmed, source = source)
    }

    fun parseBillingPageText(text: String, source: String = "html"): ProviderSnapshot {
        if (text.contains("Loading balance", ignoreCase = true) ||
            text.contains("Loading transactions", ignoreCase = true)
        ) {
            throw IllegalArgumentException("Allmodels billing page is still loading")
        }
        val balanceMatch = balanceHeadingRegex.find(text)
            ?: throw IllegalArgumentException("Allmodels billing page is missing Credit balance")
        val balanceStr = balanceMatch.groupValues[1]
        if (balanceStr == "00.00") {
            throw IllegalArgumentException("Allmodels billing page is still showing skeleton balance")
        }
        val balanceUsd = parseUsdNumber(balanceStr)
            ?: throw IllegalArgumentException("Could not parse Allmodels Credit balance")
        val historyIdx = text.indexOf("Transaction history", ignoreCase = true)
        val historySection = if (historyIdx >= 0) text.substring(historyIdx) else ""
        val recentTopupUsd = topupLineAmountRegex.find(historySection)
            ?.let { parseUsdNumber(it.groupValues[1]) }
            ?.takeIf { it > 0.0 }
            ?: positiveAmountRegex.findAll(historySection)
                .mapNotNull { parseUsdNumber(it.groupValues[1]) }
                .firstOrNull { it > 0.0 }
            ?: 0.0
        return buildSnapshot(
            balanceUsd = balanceUsd,
            recentTopupUsd = recentTopupUsd,
            source = source,
            diagnosticJson = null
        )
    }

    fun buildSnapshot(
        balanceUsd: Double,
        recentTopupUsd: Double,
        source: String = "json",
        diagnosticJson: String? = null
    ): ProviderSnapshot {
        val safeBalance = if (balanceUsd.isFinite()) balanceUsd.coerceAtLeast(0.0) else 0.0
        val effectiveTopup = when {
            recentTopupUsd.isFinite() && recentTopupUsd > 0.0 -> recentTopupUsd
            safeBalance > 0.0 -> safeBalance
            else -> 0.0
        }
        val usedUsd: Double
        val usedPercent: Double
        val remainingPercent: Double
        if (effectiveTopup <= 0.0) {
            usedUsd = 0.0
            usedPercent = 100.0
            remainingPercent = 0.0
        } else {
            usedUsd = (effectiveTopup - safeBalance).coerceAtLeast(0.0)
            usedPercent = (usedUsd / effectiveTopup * 100.0).coerceIn(0.0, 100.0)
            remainingPercent = Percent.remainingFromUsed(usedPercent) ?: (100.0 - usedPercent).coerceIn(0.0, 100.0)
        }
        val title = "${formatUsd(usedUsd)} / ${formatUsd(effectiveTopup)}"
        val meter = UsageMeter(
            id = AllmodelsMeterIds.CREDITS,
            title = title,
            subtitle = "Credit balance",
            usedPercent = usedPercent,
            remainingPercent = remainingPercent,
            barKind = MeterBarKind.CAP
        )
        return ProviderSnapshot(
            id = ProviderId.ALLMODELS.wireName,
            displayName = ProviderId.ALLMODELS.displayName,
            status = ProviderStatus.OK.name,
            source = source,
            meters = listOf(meter),
            diagnosticJson = diagnosticJson
        )
    }

    fun formatUsd(dollars: Double): String {
        val safe = if (dollars.isFinite()) dollars.coerceAtLeast(0.0) else 0.0
        return String.format(Locale.US, "$%,.2f", safe)
    }

    private fun pickNewer(current: AllmodelsTxnAmount?, candidate: AllmodelsTxnAmount): AllmodelsTxnAmount {
        if (current == null) return candidate
        val curAt = current.createdAtMs
        val candAt = candidate.createdAtMs
        return if (curAt != null && candAt != null && candAt > curAt) candidate else current
    }

    private fun parseUsdNumber(raw: String): Double? =
        raw.replace(",", "").trim().toDoubleOrNull()?.takeIf { it.isFinite() }
}

class AllmodelsUsageClient(
    private val http: AuthenticatedHttp,
    private val cookies: SecureCookieStore
) {
    private data class CachedTopup(
        val cookieKey: String,
        val recentTopupUsd: Double,
        val lastBalanceUsd: Double,
        val firstHistoryPage: String?,
        val cachedAtMs: Long
    )

    private val cacheLock = Any()
    private var topupCache: CachedTopup? = null

    fun fetch(nowMs: Long = System.currentTimeMillis()): ProviderResult {
        if (!cookies.hasSession(ProviderId.ALLMODELS)) {
            return ProviderResult.NeedsSignIn("Sign in to Allmodels to load credit balance.")
        }
        val host = AllmodelsEndpoints.cookieHosts.first()
        val cookieKey = cookies.cookieHeader(host).orEmpty()
        val headers = mapOf(
            "Origin" to AllmodelsEndpoints.ORIGIN,
            "Referer" to AllmodelsEndpoints.BILLING_PAGE
        )
        return try {
            val balanceRes = http.getJson(AllmodelsEndpoints.BALANCE, host, extraHeaders = headers)
            val balance = AllmodelsUsageParser.parseBalance(balanceRes.body)
            val cached = getCachedTopup(cookieKey, balance.balanceUsd, nowMs)
            val snapshot = if (cached != null) {
                updateCachedBalance(cookieKey, balance.balanceUsd)
                val diagnostic = UsageDump.allmodelsPayload(balanceRes.body, cached.firstHistoryPage)
                AllmodelsUsageParser.buildSnapshot(
                    balanceUsd = balance.balanceUsd,
                    recentTopupUsd = cached.recentTopupUsd,
                    source = "json",
                    diagnosticJson = diagnostic
                )
            } else {
                val pages = mutableListOf<String>()
                val seenCursors = mutableSetOf<String>()
                var cursor: String? = null
                for (page in 0 until AllmodelsEndpoints.MAX_HISTORY_PAGES) {
                    val url = AllmodelsEndpoints.history(cursor, limit = 25)
                    val historyRes = http.getJson(url, host, extraHeaders = headers)
                    pages += historyRes.body
                    val parsed = AllmodelsUsageParser.parseHistoryPage(historyRes.body)
                    val next = parsed.nextCursor
                    if (parsed.latestTopup != null || next.isNullOrBlank() || !seenCursors.add(next)) break
                    cursor = next
                }
                val recentTopupUsd = AllmodelsUsageParser.extractRecentTopupUsd(pages)
                if (recentTopupUsd > 0.0) {
                    synchronized(cacheLock) {
                        topupCache = CachedTopup(cookieKey, recentTopupUsd, balance.balanceUsd, pages.firstOrNull(), nowMs)
                    }
                }
                AllmodelsUsageParser.parseApi(balanceRes.body, pages, source = "json")
            }
            ProviderResult.Success(
                snapshot = snapshot,
                attempts = listOf(
                    FetchAttempt.of(
                        atEpochMs = nowMs,
                        sectionId = SoftwareSectionId.ALLMODELS,
                        outcome = FetchOutcome.SUCCESS,
                        httpStatus = balanceRes.code,
                        endpoint = AllmodelsEndpoints.BALANCE,
                        source = "json"
                    )
                )
            )
        } catch (expired: SessionExpiredException) {
            synchronized(cacheLock) { topupCache = null }
            ProviderResult.NeedsSignIn(
                message = "Allmodels session expired. Sign in again.",
                attempts = listOf(
                    FetchErrorClassifier.attempt(
                        expired,
                        SoftwareSectionId.ALLMODELS,
                        AllmodelsEndpoints.BALANCE,
                        nowMs,
                        source = "json"
                    )
                )
            )
        } catch (error: Throwable) {
            ProviderResult.Failure(
                message = error.message ?: "Could not load Allmodels credit balance",
                attempts = listOf(
                    FetchErrorClassifier.attempt(
                        error,
                        SoftwareSectionId.ALLMODELS,
                        AllmodelsEndpoints.BALANCE,
                        nowMs,
                        source = "json"
                    )
                )
            )
        }
    }

    private fun getCachedTopup(cookieKey: String, balanceUsd: Double, nowMs: Long): CachedTopup? =
        synchronized(cacheLock) {
            val c = topupCache ?: return null
            if (c.cookieKey == cookieKey &&
                c.recentTopupUsd > 0.0 &&
                nowMs >= c.cachedAtMs &&
                nowMs - c.cachedAtMs < TOPUP_CACHE_TTL_MS &&
                balanceUsd <= c.lastBalanceUsd + BALANCE_INCREASE_TOLERANCE_USD &&
                balanceUsd <= c.recentTopupUsd + BALANCE_INCREASE_TOLERANCE_USD
            ) c else null
        }

    private fun updateCachedBalance(cookieKey: String, balanceUsd: Double) {
        synchronized(cacheLock) {
            val c = topupCache ?: return
            if (c.cookieKey == cookieKey) topupCache = c.copy(lastBalanceUsd = balanceUsd)
        }
    }

    fun snapshotFromWebView(payload: String): ProviderSnapshot =
        AllmodelsUsageParser.parseWebViewPayload(payload, source = "webview")

    fun webAttempt(nowMs: Long): FetchAttempt = FetchAttempt.of(
        atEpochMs = nowMs,
        sectionId = SoftwareSectionId.ALLMODELS,
        outcome = FetchOutcome.SUCCESS,
        endpoint = AllmodelsEndpoints.BILLING_PAGE,
        source = "webview"
    )

    companion object {
        const val TOPUP_CACHE_TTL_MS = 30 * 60_000L
        private const val BALANCE_INCREASE_TOLERANCE_USD = 0.005
    }
}
