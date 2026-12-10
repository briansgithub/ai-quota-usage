package com.usagewidget.providers.geminiweb

import com.usagewidget.auth.SecureCookieStore
import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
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
import com.usagewidget.net.ProviderHttpException
import com.usagewidget.net.SessionExpiredException
import com.usagewidget.util.HttpBodies
import com.usagewidget.util.JsonNav
import com.usagewidget.util.NyTime
import com.usagewidget.util.num
import com.usagewidget.util.obj
import com.usagewidget.util.str
import java.net.URLEncoder
import java.time.LocalDate
import java.time.LocalTime
import java.time.Month
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.ZonedDateTime
import java.util.concurrent.atomic.AtomicReference
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.contentOrNull

/**
 * Google Gemini web usage limits (`https://gemini.google.com/usage`).
 *
 * Undocumented Relay GraphQL endpoint:
 * - Primary: `GET /_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery` (~3.8 KB JSON)
 * - Fallback + signature self-heal: `GET /usage` SSR `<script type="application/json" data-bg3-relay-preload="">`
 *
 * Auth is standard Google session cookies on `gemini.google.com` (`__Secure-1PSID`, `__Secure-3PSID`, `SID`, etc.).
 * No XSRF token, `SNlM0e`, or `SAPISIDHASH` is required for GET.
 */
object GeminiWebEndpoints {
    const val ORIGIN = "https://gemini.google.com"
    const val USAGE_PAGE = "https://gemini.google.com/usage"
    const val LOGIN_PAGE = "https://gemini.google.com/usage"
    const val EXECUTE_QUERY =
        "https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery"
    const val DEFAULT_QUERY_SIGNATURE = "2/5lDNmBrHIZkSoin7wYb4bP/STTnKMgWgTsrorauoKeg="
    const val MINIMAL_VARIABLES = """{"includeUsageLimits":true,"g1Request":{},"workspaceRequest":{}}"""
    const val PRIMARY_SESSION_COOKIE = "__Secure-1PSID"
    val sessionCookieNames = setOf("__Secure-1PSID", "__Secure-3PSID", "SID")
    val cookieHosts = listOf("gemini.google.com")

    fun executeQueryUrl(querySignature: String = DEFAULT_QUERY_SIGNATURE): String {
        val sig = URLEncoder.encode(querySignature, "UTF-8")
        val vars = URLEncoder.encode(MINIMAL_VARIABLES, "UTF-8")
        return "$EXECUTE_QUERY?query_signature=$sig&variables=$vars"
    }
}

object GeminiWebMeterIds {
    const val FIVE_HOUR = "gemini_web.five_hour"
    const val WEEKLY = "gemini_web.weekly"
    const val FIVE_HOUR_MS = 5L * 60 * 60 * 1000
    const val WEEK_MS = 7L * 24 * 60 * 60 * 1000
}

object GeminiWebUsageParser {
    private val preloadScriptRegex = Regex(
        """<script\b[^>]*\bdata-bg3-relay-preload\b[^>]*>(.*?)</script>""",
        setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL)
    )
    private val fiveHourTextRegex = Regex(
        """Current\s+usage.*?(\d{1,3})\s*%\s*used(?:\s*Resets?\s*(?:at\s+)?([^\n]+))?""",
        setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL)
    )
    private val weeklyTextRegex = Regex(
        """Weekly\s+limit(?:\s*Resets?\s*([^\n]+))?.*?(\d{1,3})\s*%\s*used""",
        setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL)
    )
    private val timeOnlyRegex = Regex("""(?i)\b(\d{1,2})(?::(\d{2}))?\s*(AM|PM)\b""")
    private val monthDayTimeRegex = Regex(
        """(?i)\b(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+(\d{1,2})(?:\s+at)?\s+(\d{1,2})(?::(\d{2}))?\s*(AM|PM)\b"""
    )

    fun stripXssi(raw: String): String {
        val trimmed = raw.trimStart()
        return if (trimmed.startsWith(")]}'")) {
            trimmed.substringAfter('\n', "").trimStart()
        } else {
            trimmed
        }
    }

    /**
     * Parses the GraphQL response array (or single chunk object) from `executeQuery`
     * or the reassembled `usage:0` Relay preload payload.
     */
    fun parseGraphQl(raw: String, fetchedAtMs: Long, source: String = "json"): ProviderSnapshot {
        val cleaned = stripXssi(raw)
        if (cleaned.isEmpty()) throw IllegalArgumentException("Gemini Web response was empty")
        val root = JsonNav.json.parseToJsonElement(cleaned)
        val viewer = findViewer(root)
            ?: throw IllegalArgumentException("Gemini Web response is missing viewer data")

        val status = viewer.obj("status")
        val gates = status?.obj("featureGates")
        val canSee = (gates?.get("canSeeUsageLimits") as? JsonPrimitive)?.booleanOrNull
        if (canSee == false) {
            throw IllegalArgumentException("Usage limits are not available for this Google account")
        }

        val info = viewer.obj("if_can_see_usage_limits")?.obj("rpcs")?.obj("getUsageInfo")
            ?: throw IllegalArgumentException("Gemini Web response is missing getUsageInfo")

        val pools = (info["pools"] as? JsonArray)?.mapNotNull { it as? JsonObject }.orEmpty()
        var fiveHour: UsageMeter? = null
        var weekly: UsageMeter? = null

        for (pool in pools) {
            val type = pool.str("poolType") ?: continue
            val fraction = pool.num("percentageUsed") ?: continue
            val usedPct = (fraction * 100.0).coerceIn(0.0, 100.0)
            val resetRaw = pool.obj("gxu")?.str("windowRefreshesAt")
            val resetMs = parseReset(resetRaw, fetchedAtMs)
            when (type) {
                "GXU_FIVE_HOURLY" -> {
                    fiveHour = UsageMeter(
                        id = GeminiWebMeterIds.FIVE_HOUR,
                        title = "5-hour",
                        usedPercent = usedPct,
                        remainingPercent = Percent.remainingFromUsed(usedPct),
                        resetsAtEpochMs = resetMs,
                        windowStartEpochMs = resetMs?.let { it - GeminiWebMeterIds.FIVE_HOUR_MS },
                        windowLengthMs = GeminiWebMeterIds.FIVE_HOUR_MS
                    )
                }
                "GXU_WEEKLY" -> {
                    weekly = UsageMeter(
                        id = GeminiWebMeterIds.WEEKLY,
                        title = "Weekly",
                        usedPercent = usedPct,
                        remainingPercent = Percent.remainingFromUsed(usedPct),
                        resetsAtEpochMs = resetMs,
                        windowStartEpochMs = resetMs?.let { it - GeminiWebMeterIds.WEEK_MS },
                        windowLengthMs = GeminiWebMeterIds.WEEK_MS
                    )
                }
            }
        }

        val meters = listOfNotNull(fiveHour, weekly)
        if (meters.isEmpty()) {
            throw IllegalArgumentException("Gemini Web response is missing 5-hour and weekly pools")
        }

        val tier = info.str("subscriptionTier")
        val isDasher = (status?.obj("accountAttributes")?.get("isDasherAccount") as? JsonPrimitive)?.booleanOrNull == true
        val planLabel = planLabelFor(tier, isDasher)

        return ProviderSnapshot(
            id = ProviderId.GEMINI_WEB.wireName,
            displayName = ProviderId.GEMINI_WEB.displayName,
            status = ProviderStatus.OK.name,
            source = source,
            planLabel = planLabel,
            meters = meters,
            diagnosticJson = UsageDump.geminiWebPayload(cleaned)
        )
    }

    data class PreloadExtract(
        val querySignature: String?,
        val payloadJson: String?
    )

    /**
     * Extracts the `usage:0` Relay preload payload and live `querySignature` from the
     * SSR HTML returned by `GET https://gemini.google.com/usage`.
     */
    fun extractPreloadFromHtml(html: String): PreloadExtract {
        var signature: String? = null
        val chunks = StringBuilder()
        var foundChunk = false

        for (match in preloadScriptRegex.findAll(html)) {
            val content = match.groupValues[1].trim()
            if (content.isEmpty()) continue
            val obj = runCatching { JsonNav.parseObject(content) }.getOrNull() ?: continue

            val expected = obj["expected"] as? JsonArray
            if (expected != null && signature == null) {
                for (item in expected.mapNotNull { it as? JsonObject }) {
                    if (item.str("id") == "usage:0") {
                        signature = item.str("querySignature")
                        break
                    }
                }
            }

            val events = obj["events"] as? JsonArray ?: continue
            for (ev in events.mapNotNull { it as? JsonObject }) {
                if (ev.str("id") != "usage:0") continue
                if (ev.str("kind") == "chunk") {
                    val piece = ev.str("chunk") ?: continue
                    chunks.append(piece)
                    foundChunk = true
                }
            }
        }

        val payload = if (foundChunk) {
            val assembled = chunks.toString().trim()
            if (assembled.startsWith("[") && !assembled.endsWith("]")) "$assembled]" else assembled
        } else null

        return PreloadExtract(signature, payload)
    }

    fun isSignedOutHtml(html: String, finalUrl: String = ""): Boolean {
        if (HttpBodies.looksLikeLoginUrl(finalUrl)) return true
        if (html.contains("\"Lz8rbb\":false", ignoreCase = true)) return true
        return false
    }

    /** Fallback parser for rendered `document.body.innerText` from `gemini.google.com/usage`. */
    fun parsePageText(text: String, fetchedAtMs: Long, source: String = "html"): ProviderSnapshot {
        val meters = mutableListOf<UsageMeter>()
        fiveHourTextRegex.find(text)?.let { m ->
            val pct = m.groupValues[1].toDoubleOrNull()?.coerceIn(0.0, 100.0)
            if (pct != null) {
                val resetMs = parseHumanReset(m.groupValues.getOrNull(2), fetchedAtMs)
                meters += UsageMeter(
                    id = GeminiWebMeterIds.FIVE_HOUR,
                    title = "5-hour",
                    usedPercent = pct,
                    remainingPercent = Percent.remainingFromUsed(pct),
                    resetsAtEpochMs = resetMs,
                    windowStartEpochMs = resetMs?.let { it - GeminiWebMeterIds.FIVE_HOUR_MS },
                    windowLengthMs = GeminiWebMeterIds.FIVE_HOUR_MS
                )
            }
        }
        weeklyTextRegex.find(text)?.let { m ->
            val pct = m.groupValues[2].toDoubleOrNull()?.coerceIn(0.0, 100.0)
            if (pct != null) {
                val resetMs = parseHumanReset(m.groupValues.getOrNull(1), fetchedAtMs)
                meters += UsageMeter(
                    id = GeminiWebMeterIds.WEEKLY,
                    title = "Weekly",
                    usedPercent = pct,
                    remainingPercent = Percent.remainingFromUsed(pct),
                    resetsAtEpochMs = resetMs,
                    windowStartEpochMs = resetMs?.let { it - GeminiWebMeterIds.WEEK_MS },
                    windowLengthMs = GeminiWebMeterIds.WEEK_MS
                )
            }
        }
        if (meters.isEmpty()) {
            throw IllegalArgumentException("Could not find Gemini Web usage limits in page text")
        }
        return ProviderSnapshot(
            id = ProviderId.GEMINI_WEB.wireName,
            displayName = ProviderId.GEMINI_WEB.displayName,
            status = ProviderStatus.OK.name,
            source = source,
            meters = meters
        )
    }

    fun parseReset(raw: String?, fetchedAtMs: Long): Long? {
        val text = raw?.trim()?.takeIf { it.isNotEmpty() && it != "null" } ?: return null
        val ms = runCatching { OffsetDateTime.parse(text).toInstant().toEpochMilli() }.getOrNull()
            ?: NyTime.parseTimestampString(text, fetchedAtMs)
            ?: return null
        return roundToMinute(ms)
    }

    fun roundToMinute(ms: Long): Long = (ms + 30_000L) / 60_000L * 60_000L

    private fun planLabelFor(tier: String?, isDasher: Boolean): String? = when (tier?.uppercase()) {
        "TIER1" -> "Pro"
        "TIER2", "TIER_NEON" -> "Ultra"
        "TIER_HELIUM" -> "Plus"
        else -> if (isDasher) "Workspace" else null
    }

    private fun findViewer(root: JsonElement): JsonObject? = when (root) {
        is JsonObject -> root.obj("data")?.obj("viewer") ?: root.obj("viewer")
        is JsonArray -> root.firstNotNullOfOrNull { el ->
            (el as? JsonObject)?.let { it.obj("data")?.obj("viewer") ?: it.obj("viewer") }
        }
        else -> null
    }

    private fun parseHumanReset(raw: String?, nowMs: Long): Long? {
        val text = raw?.trim()?.takeIf { it.isNotEmpty() } ?: return null
        val zone = ZoneId.systemDefault()
        val now = ZonedDateTime.ofInstant(java.time.Instant.ofEpochMilli(nowMs), zone)
        monthDayTimeRegex.find(text)?.let { m ->
            val month = parseMonth(m.groupValues[1]) ?: return@let
            val day = m.groupValues[2].toIntOrNull() ?: return@let
            val time = parseAmPm(m.groupValues[3], m.groupValues[4], m.groupValues[5]) ?: return@let
            var candidate = ZonedDateTime.of(LocalDate.of(now.year, month, day), time, zone)
            if (candidate.isBefore(now.minusHours(12))) {
                candidate = candidate.plusYears(1)
            }
            return roundToMinute(candidate.toInstant().toEpochMilli())
        }
        timeOnlyRegex.find(text)?.let { m ->
            val time = parseAmPm(m.groupValues[1], m.groupValues[2], m.groupValues[3]) ?: return@let
            var candidate = ZonedDateTime.of(now.toLocalDate(), time, zone)
            if (candidate.isBefore(now.minusMinutes(5))) {
                candidate = candidate.plusDays(1)
            }
            return roundToMinute(candidate.toInstant().toEpochMilli())
        }
        return null
    }

    private fun parseAmPm(hourRaw: String, minRaw: String, amPm: String): LocalTime? {
        val h = hourRaw.toIntOrNull() ?: return null
        val m = minRaw.toIntOrNull() ?: 0
        if (h !in 1..12 || m !in 0..59) return null
        val h24 = when {
            amPm.equals("AM", true) && h == 12 -> 0
            amPm.equals("PM", true) && h != 12 -> h + 12
            else -> h
        }
        return LocalTime.of(h24, m)
    }

    private fun parseMonth(abbr: String): Month? = when (abbr.lowercase().take(3)) {
        "jan" -> Month.JANUARY
        "feb" -> Month.FEBRUARY
        "mar" -> Month.MARCH
        "apr" -> Month.APRIL
        "may" -> Month.MAY
        "jun" -> Month.JUNE
        "jul" -> Month.JULY
        "aug" -> Month.AUGUST
        "sep" -> Month.SEPTEMBER
        "oct" -> Month.OCTOBER
        "nov" -> Month.NOVEMBER
        "dec" -> Month.DECEMBER
        else -> null
    }
}

class GeminiWebUsageClient(
    private val http: AuthenticatedHttp,
    private val cookies: SecureCookieStore
) {
    private val cachedSignature = AtomicReference(GeminiWebEndpoints.DEFAULT_QUERY_SIGNATURE)

    fun fetch(fetchedAtMs: Long = System.currentTimeMillis()): ProviderResult {
        if (!cookies.hasSession(ProviderId.GEMINI_WEB)) {
            return ProviderResult.NeedsSignIn("Sign in to gemini.google.com to load Gemini Web usage.")
        }

        val gqlUrl = GeminiWebEndpoints.executeQueryUrl(cachedSignature.get())
        val headers = mapOf(
            "Referer" to GeminiWebEndpoints.USAGE_PAGE,
            "Origin" to GeminiWebEndpoints.ORIGIN
        )

        val gqlError: Exception? = try {
            val res = http.getText(gqlUrl, "gemini.google.com", headers, accept = "application/json")
            val snap = GeminiWebUsageParser.parseGraphQl(res.body, fetchedAtMs, source = "json")
            return ProviderResult.Success(
                snap,
                attempts = listOf(
                    FetchAttempt.of(
                        atEpochMs = fetchedAtMs,
                        sectionId = SoftwareSectionId.GEMINI_WEB,
                        outcome = FetchOutcome.SUCCESS,
                        endpoint = GeminiWebEndpoints.EXECUTE_QUERY,
                        source = "json"
                    )
                )
            )
        } catch (expired: SessionExpiredException) {
            if (expired.code == 401) {
                val attempt = FetchErrorClassifier.attempt(
                    expired, SoftwareSectionId.GEMINI_WEB, GeminiWebEndpoints.EXECUTE_QUERY, fetchedAtMs
                )
                return ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.", attempts = listOf(attempt))
            }
            expired
        } catch (ex: Exception) {
            ex
        }

        // Fast GraphQL failed (e.g. rotated query_signature or non-401 error): try SSR HTML preload on /usage.
        return try {
            val page = http.getText(
                GeminiWebEndpoints.USAGE_PAGE,
                "gemini.google.com",
                mapOf("Referer" to GeminiWebEndpoints.ORIGIN),
                accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"
            )
            if (GeminiWebUsageParser.isSignedOutHtml(page.body, page.finalUrl)) {
                val attempt = FetchAttempt.of(
                    atEpochMs = fetchedAtMs,
                    sectionId = SoftwareSectionId.GEMINI_WEB,
                    outcome = FetchOutcome.AUTH_EXPIRED,
                    httpStatus = page.code,
                    message = "gemini.google.com requires sign-in",
                    endpoint = GeminiWebEndpoints.USAGE_PAGE,
                    source = "ssr"
                )
                return ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.", attempts = listOf(attempt))
            }
            val preload = GeminiWebUsageParser.extractPreloadFromHtml(page.body)
            preload.querySignature?.takeIf { it.isNotBlank() }?.let { cachedSignature.set(it) }
            val payload = preload.payloadJson
                ?: throw ProviderHttpException(page.code, "Gemini Web usage preload missing", page.finalUrl)
            val snap = GeminiWebUsageParser.parseGraphQl(payload, fetchedAtMs, source = "ssr")
            ProviderResult.Success(
                snap,
                attempts = listOf(
                    FetchAttempt.of(
                        atEpochMs = fetchedAtMs,
                        sectionId = SoftwareSectionId.GEMINI_WEB,
                        outcome = FetchOutcome.SUCCESS,
                        endpoint = GeminiWebEndpoints.USAGE_PAGE,
                        source = "ssr"
                    )
                )
            )
        } catch (expired: SessionExpiredException) {
            val attempt = FetchErrorClassifier.attempt(
                expired, SoftwareSectionId.GEMINI_WEB, GeminiWebEndpoints.USAGE_PAGE, fetchedAtMs, source = "ssr"
            )
            if (expired.code == 401 || HttpBodies.looksLikeLoginUrl(expired.url)) {
                ProviderResult.NeedsSignIn("Gemini Web session expired. Sign in again.", attempts = listOf(attempt))
            } else {
                ProviderResult.Failure(
                    message = attempt.shortReason.ifBlank { "HTTP ${expired.code}" },
                    cause = "ssr",
                    attempts = listOf(attempt)
                )
            }
        } catch (ex: Exception) {
            val primary = gqlError ?: ex
            val attempt = FetchErrorClassifier.attempt(
                primary, SoftwareSectionId.GEMINI_WEB, GeminiWebEndpoints.USAGE_PAGE, fetchedAtMs
            )
            ProviderResult.Failure(
                message = attempt.shortReason.ifBlank { primary.message ?: primary.javaClass.simpleName },
                cause = "json",
                attempts = listOf(attempt)
            )
        }
    }

    fun snapshotFromWebPreload(raw: String, fetchedAtMs: Long): ProviderSnapshot =
        if (HttpBodies.looksLikeJson(GeminiWebUsageParser.stripXssi(raw))) {
            GeminiWebUsageParser.parseGraphQl(raw, fetchedAtMs, source = "webview")
        } else {
            GeminiWebUsageParser.parsePageText(raw, fetchedAtMs, source = "webview")
        }

    fun webAttempt(fetchedAtMs: Long): FetchAttempt = FetchAttempt.of(
        atEpochMs = fetchedAtMs,
        sectionId = SoftwareSectionId.GEMINI_WEB,
        outcome = FetchOutcome.SUCCESS,
        endpoint = GeminiWebEndpoints.USAGE_PAGE,
        source = "webview"
    )
}
