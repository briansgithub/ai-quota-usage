package com.usagewidget.providers.openai

import com.usagewidget.auth.SecureCookieStore
import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.UsageDump
import com.usagewidget.domain.ProviderResult
import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.net.AuthenticatedHttp
import com.usagewidget.net.FetchErrorClassifier
import com.usagewidget.net.SessionExpiredException

class OpenAiUsageClient(
    private val http: AuthenticatedHttp,
    private val cookies: SecureCookieStore
) {
    private data class CachedSession(
        val cookieKey: String,
        val session: OpenAiSession,
        val fetchedAtMs: Long,
        val jwtExpiryMs: Long?
    )

    private data class CachedResetDetails(
        val cookieKey: String,
        val usageAvailableCount: Int,
        val detailsBody: String?,
        val fetchedAtMs: Long
    )

    private val cacheLock = Any()
    private var sessionCache: CachedSession? = null
    private var detailsCache: CachedResetDetails? = null

    fun fetch(fetchedAtMs: Long = System.currentTimeMillis()): ProviderResult {
        if (!cookies.hasSession(ProviderId.OPENAI)) {
            return ProviderResult.NeedsSignIn("Sign in to ChatGPT to load Codex usage.")
        }
        var endpoint = OpenAiEndpoints.SESSION
        val cookieKey = sessionCookieKey()
        return try {
            val cached = getCachedSession(cookieKey, fetchedAtMs)
            val usedCachedSession = cached != null
            var session = if (cached != null) {
                cached
            } else {
                fetchAndCacheSession(fetchedAtMs)
            }
            var headers = buildUsageHeaders(session)
            endpoint = OpenAiEndpoints.WHAM_USAGE
            val usageResponse = try {
                http.getJson(
                    url = OpenAiEndpoints.WHAM_USAGE,
                    cookieHost = "chatgpt.com",
                    extraHeaders = headers
                )
            } catch (expired: SessionExpiredException) {
                if (usedCachedSession) {
                    clearSessionCache()
                    endpoint = OpenAiEndpoints.SESSION
                    session = fetchAndCacheSession(fetchedAtMs)
                    headers = buildUsageHeaders(session)
                    endpoint = OpenAiEndpoints.WHAM_USAGE
                    http.getJson(
                        url = OpenAiEndpoints.WHAM_USAGE,
                        cookieHost = "chatgpt.com",
                        extraHeaders = headers
                    )
                } else {
                    throw expired
                }
            }
            val usage = OpenAiUsageParser.parseWhamUsage(usageResponse.body, fetchedAtMs)
            val detailsBody = resolveResetDetails(sessionCookieKey(), usage, headers, fetchedAtMs)
            val merged = OpenAiUsageParser.mergeResetDetails(usage, detailsBody, fetchedAtMs)
            val snapshot = OpenAiUsageParser.toSnapshot(merged, source = "json").copy(
                diagnosticJson = UsageDump.openaiPayload(usageResponse.body, detailsBody)
            )
            ProviderResult.Success(
                snapshot,
                attempts = listOf(
                    FetchAttempt.of(
                        atEpochMs = fetchedAtMs,
                        sectionId = SoftwareSectionId.CODEX,
                        outcome = FetchOutcome.SUCCESS,
                        endpoint = OpenAiEndpoints.WHAM_USAGE,
                        source = "json"
                    )
                )
            )
        } catch (expired: SessionExpiredException) {
            clearCaches()
            ProviderResult.NeedsSignIn(
                message = "ChatGPT session expired. Sign in again.",
                attempts = listOf(
                    FetchErrorClassifier.attempt(expired, SoftwareSectionId.CODEX, endpoint, fetchedAtMs)
                )
            )
        } catch (ex: Exception) {
            val attempt = FetchErrorClassifier.attempt(ex, SoftwareSectionId.CODEX, endpoint, fetchedAtMs)
            if (attempt.outcomeEnum == FetchOutcome.AUTH_EXPIRED) {
                clearCaches()
                ProviderResult.NeedsSignIn(
                    message = "ChatGPT session expired. Sign in again.",
                    attempts = listOf(attempt)
                )
            } else {
                ProviderResult.Failure(
                    message = attempt.shortReason.ifBlank { ex.message ?: ex.javaClass.simpleName },
                    cause = "json",
                    attempts = listOf(attempt)
                )
            }
        }
    }

    private fun getCachedSession(cookieKey: String, nowMs: Long): OpenAiSession? =
        synchronized(cacheLock) {
            val c = sessionCache ?: return null
            if (c.cookieKey == cookieKey &&
                nowMs >= c.fetchedAtMs &&
                nowMs - c.fetchedAtMs < SESSION_CACHE_TTL_MS &&
                (c.jwtExpiryMs == null || nowMs < c.jwtExpiryMs - SESSION_EXPIRY_MARGIN_MS)
            ) c.session else null
        }

    private fun fetchAndCacheSession(nowMs: Long): OpenAiSession {
        val sessionResponse = http.getJson(
            url = OpenAiEndpoints.SESSION,
            cookieHost = "chatgpt.com",
            extraHeaders = mapOf("Referer" to OpenAiEndpoints.USAGE_PAGE)
        )
        val session = OpenAiUsageParser.parseSession(sessionResponse.body)
        val expMs = OpenAiUsageParser.jwtExpiryMs(session.accessToken)
        synchronized(cacheLock) {
            sessionCache = CachedSession(sessionCookieKey(), session, nowMs, expMs)
        }
        return session
    }

    private fun resolveResetDetails(
        cookieKey: String,
        usage: OpenAiUsage,
        headers: Map<String, String>,
        nowMs: Long
    ): String? {
        val usageCount = usage.manualResets?.availableCount ?: 0
        synchronized(cacheLock) {
            val c = detailsCache
            if (c != null &&
                c.cookieKey == cookieKey &&
                c.usageAvailableCount == usageCount &&
                nowMs >= c.fetchedAtMs &&
                nowMs - c.fetchedAtMs < RESET_DETAILS_CACHE_TTL_MS
            ) {
                return c.detailsBody
            }
        }
        return runCatching {
            http.getJson(
                url = OpenAiEndpoints.WHAM_RESET_CREDITS,
                cookieHost = "chatgpt.com",
                extraHeaders = headers
            ).body
        }.onSuccess { body ->
            synchronized(cacheLock) {
                detailsCache = CachedResetDetails(cookieKey, usageCount, body, nowMs)
            }
        }.getOrElse {
            synchronized(cacheLock) {
                val prev = detailsCache
                if (prev != null && prev.cookieKey == cookieKey && prev.usageAvailableCount == usageCount) prev.detailsBody else null
            }
        }
    }

    private fun buildUsageHeaders(session: OpenAiSession): MutableMap<String, String> {
        val headers = mutableMapOf(
            "Authorization" to "Bearer ${session.accessToken}",
            "Referer" to OpenAiEndpoints.USAGE_PAGE,
            "Origin" to OpenAiEndpoints.ORIGIN
        )
        val accountId = session.accountId ?: accountIdFromCookie()
        if (!accountId.isNullOrBlank()) {
            headers["ChatGPT-Account-Id"] = accountId
        }
        return headers
    }

    private fun sessionCookieKey(): String = cookies.cookieHeader("chatgpt.com").orEmpty()

    private fun clearSessionCache() {
        synchronized(cacheLock) { sessionCache = null }
    }

    private fun clearCaches() {
        synchronized(cacheLock) {
            sessionCache = null
            detailsCache = null
        }
    }

    companion object {
        const val SESSION_CACHE_TTL_MS = 15 * 60_000L
        const val SESSION_EXPIRY_MARGIN_MS = 5 * 60_000L
        const val RESET_DETAILS_CACHE_TTL_MS = 60_000L
    }

    fun snapshotFromHtml(pageText: String, fetchedAtMs: Long): ProviderSnapshot {
        val usage = OpenAiHtmlExtractor.extract(pageText, fetchedAtMs)
        return OpenAiUsageParser.toSnapshot(usage, source = "html")
    }

    fun htmlAttempt(fetchedAtMs: Long): FetchAttempt = FetchAttempt.of(
        atEpochMs = fetchedAtMs,
        sectionId = SoftwareSectionId.CODEX,
        outcome = FetchOutcome.SUCCESS,
        endpoint = OpenAiEndpoints.USAGE_PAGE,
        source = "html"
    )

    fun unsigned(): ProviderSnapshot = ProviderSnapshot(
        id = ProviderId.OPENAI.wireName,
        displayName = ProviderId.OPENAI.displayName,
        status = ProviderStatus.UNSIGNED.name
    )

    private fun accountIdFromCookie(): String? {
        val header = cookies.cookieHeader("chatgpt.com") ?: return null
        return SecureCookieStore.cookieMap(header)["_account"]
            ?.trim()
            ?.trim('"')
            ?.takeIf { it.isNotBlank() && it != "0" }
    }
}
