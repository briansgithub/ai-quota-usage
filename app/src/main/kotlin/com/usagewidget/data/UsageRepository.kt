package com.usagewidget.data

import android.content.Context
import android.util.Log
import com.usagewidget.auth.SecureCookieStore
import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderResult
import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.SnapshotMerger
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageHistory
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.extract.HiddenWebViewExtractor
import com.usagewidget.net.AuthenticatedHttp
import com.usagewidget.net.FetchErrorClassifier
import com.usagewidget.providers.allmodels.AllmodelsEndpoints
import com.usagewidget.providers.allmodels.AllmodelsUsageClient
import com.usagewidget.providers.cursor.CursorEndpoints
import com.usagewidget.providers.cursor.CursorUsageClient
import com.usagewidget.providers.claude.ClaudeEndpoints
import com.usagewidget.providers.claude.ClaudeUsageClient
import com.usagewidget.providers.claude.ClaudeUsageParser
import com.usagewidget.providers.geminiweb.GeminiWebEndpoints
import com.usagewidget.providers.geminiweb.GeminiWebUsageClient
import com.usagewidget.providers.geminiweb.GeminiWebUsageParser
import com.usagewidget.providers.openai.OpenAiEndpoints
import com.usagewidget.providers.openai.OpenAiUsageClient
import com.usagewidget.refresh.StaleNotifier
import com.usagewidget.refresh.UsageAlertNotifier
import com.usagewidget.widget.WidgetPublisher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

class UsageRepository private constructor(private val context: Context) {
    private val cookies = SecureCookieStore.get(context)
    private val http = AuthenticatedHttp(cookies)
    private val cursor = CursorUsageClient(http, cookies)
    private val openai = OpenAiUsageClient(http, cookies)
    private val claude = ClaudeUsageClient(http, cookies)
    private val geminiWeb = GeminiWebUsageClient(http, cookies)
    private val allmodels = AllmodelsUsageClient(http, cookies)
    private val extractor = HiddenWebViewExtractor(context.applicationContext)
    private val mutex = Mutex()
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val settings = AppSettings.get(context)
    private val history = UsageHistoryStore.get(context)
    private val notifier = StaleNotifier(context.applicationContext, settings)
    private val alerts = UsageAlertNotifier(context.applicationContext, settings)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    private val _snapshot = MutableStateFlow(sanitizeSignedOut(loadCached() ?: UsageSnapshot.empty()))
    val snapshot: StateFlow<UsageSnapshot> = _snapshot

    val refreshing = MutableStateFlow(false)

    init {
        runCatching {
            if (history.isEmpty()) {
                val seed = UsageHistory.extractSamples(null, _snapshot.value)
                if (seed.isNotEmpty()) history.record(seed)
            }
        }
    }

    fun hasSession(provider: ProviderId): Boolean = cookies.hasSession(provider)

    fun settings(): AppSettings = settings

    fun history(): UsageHistoryStore = history

    fun syncNotifications() {
        notifier.sync(_snapshot.value)
    }

    /**
     * Fetches every provider, or only [only] (the others keep their last data). [quiet] skips the
     * widget spinner, for the frequent scheduled checks while an agent is working.
     */
    suspend fun refresh(
        allowHtmlFallback: Boolean = true,
        only: Collection<ProviderId>? = null,
        quiet: Boolean = false
    ): UsageSnapshot = mutex.withLock {
        refreshing.value = !quiet
        if (!quiet) {
            runCatching { WidgetPublisher.showRefreshing(context) }
                .onFailure { Log.w(WidgetPublisher.TAG, "widget spinner on failed", it) }
        }
        var latest = _snapshot.value
        try {
            val now = System.currentTimeMillis()
            val previous = sanitizeSignedOut(_snapshot.value)
            val wanted = listOf(ProviderId.CURSOR, ProviderId.OPENAI, ProviderId.GEMINI, ProviderId.CLAUDE, ProviderId.GEMINI_WEB, ProviderId.ALLMODELS)
                .filter { p -> (only == null || p in only) && cookies.hasSession(p) }
            // Fetch all wanted providers concurrently; merge deterministically in display order.
            val fetchedPairs = if (wanted.size <= 1) {
                wanted.map { p -> p to fetchProvider(p, allowHtmlFallback && p != ProviderId.GEMINI, now) }
            } else {
                coroutineScope {
                    wanted.map { p ->
                        async { p to fetchProvider(p, allowHtmlFallback && p != ProviderId.GEMINI, now) }
                    }.awaitAll()
                }
            }
            val results = mutableMapOf<ProviderId, ProviderResult>()
            val expiredProviders = mutableListOf<ProviderId>()
            for ((p, fetched) in fetchedPairs) {
                if (fetched is ProviderResult.NeedsSignIn) {
                    cookies.clear(p)
                    expiredProviders += p
                } else {
                    results[p] = fetched
                }
            }
            var combined = if (results.isNotEmpty()) {
                SnapshotMerger.merge(
                    previous = previous,
                    rounds = listOf(ProviderId.CURSOR, ProviderId.OPENAI, ProviderId.CLAUDE, ProviderId.GEMINI, ProviderId.GEMINI_WEB, ProviderId.ALLMODELS)
                        .mapNotNull { p -> results[p]?.let { SnapshotMerger.ProviderRound(p, it, cookies.hasSession(p)) } },
                    nowMs = now
                )
            } else {
                previous
            }
            for (p in expiredProviders) {
                combined = SnapshotMerger.clearForSignOut(combined, p)
            }
            persist(combined)
            _snapshot.value = combined
            runCatching {
                val samples = UsageHistory.extractSamples(previous, combined, now)
                if (samples.isNotEmpty()) history.record(samples, now)
            }
            runCatching { settings.recordPaceSamples(previous, combined, now) }
            runCatching { alerts.evaluate(previous, combined, now) }
            notifier.sync(combined, now)
            latest = combined
            combined
        } finally {
            refreshing.value = false
            // NonCancellable: a cancelled refresh (worker stopped) must still stop the spinner.
            withContext(NonCancellable) {
                try {
                    WidgetPublisher.push(context, latest, refreshing = false)
                } catch (error: Throwable) {
                    Log.e(WidgetPublisher.TAG, "widget push after refresh failed", error)
                }
            }
        }
    }

    fun signOut(provider: ProviderId) {
        cookies.clear(provider)
        val updated = SnapshotMerger.clearForSignOut(_snapshot.value, provider)
        persist(updated)
        _snapshot.value = updated
        runCatching { com.usagewidget.refresh.AdaptiveRefreshScheduler.arm(context) }
        scope.launch {
            notifier.sync(updated)
            runCatching { WidgetPublisher.push(context, updated) }
        }
    }

    private fun sanitizeSignedOut(snapshot: UsageSnapshot): UsageSnapshot {
        var current = snapshot
        for (p in ProviderId.entries) {
            if (!cookies.hasSession(p)) {
                val sections = SnapshotMerger.sectionsOf(p)
                val needsClear = current.provider(p)?.providerStatus != com.usagewidget.domain.ProviderStatus.UNSIGNED ||
                    sections.any { current.health(it).signedIn || current.health(it).hasLastGood || current.health(it).outcomeEnum.isFailure }
                if (needsClear) {
                    current = SnapshotMerger.clearForSignOut(current, p)
                }
            }
        }
        return current
    }

    private suspend fun fetchProvider(
        provider: ProviderId,
        allowHtmlFallback: Boolean,
        now: Long
    ): ProviderResult {
        var fetched = withContext(Dispatchers.IO) {
            when (provider) {
                ProviderId.CURSOR -> cursor.fetch(now)
                ProviderId.OPENAI -> openai.fetch(now)
                ProviderId.CLAUDE -> claude.fetch(now)
                ProviderId.GEMINI -> com.usagewidget.providers.gemini.GeminiOAuth.fetch(cookies, now)
                ProviderId.GEMINI_WEB -> geminiWeb.fetch(now)
                ProviderId.ALLMODELS -> allmodels.fetch(now)
            }
        }
        if (provider == ProviderId.GEMINI) return fetched
        if (provider == ProviderId.CURSOR && fetched is ProviderResult.NeedsSignIn && cookies.hasSession(ProviderId.CURSOR)) {
            // Cursor's xAI/SpaceXSI SSO stops at /oauth2/consent with a "Sign in" button when
            // WorkosCursorSessionToken expires even though the SSO cookie is still live.
            // Renew silently in a hidden WebView before clearing the session.
            val renewed = runCatching { extractor.renewCursorSession(cookies) }.getOrDefault(false)
            if (renewed && cookies.hasSession(ProviderId.CURSOR)) {
                fetched = withContext(Dispatchers.IO) { cursor.fetch(now) }
            }
        }
        val result = fetched
        if (result is ProviderResult.Success || result is ProviderResult.NeedsSignIn) {
            return result
        }
        if (result is ProviderResult.Failure && allowHtmlFallback && cookies.hasSession(provider)) {
            return runCatching {
                if (provider == ProviderId.CLAUDE) {
                    val text = extractor.readClaudeUsageJson()
                    return@runCatching if (ClaudeUsageParser.isAuthErrorBody(text)) {
                        ProviderResult.NeedsSignIn(
                            message = "Claude session expired. Sign in again.",
                            attempts = result.attempts + FetchAttempt.of(
                                atEpochMs = now,
                                sectionId = SoftwareSectionId.CLAUDE,
                                outcome = FetchOutcome.AUTH_EXPIRED,
                                message = "claude.ai rejected the session",
                                endpoint = ClaudeEndpoints.USAGE_PAGE,
                                source = "webview"
                            )
                        )
                    } else {
                        ProviderResult.Success(
                            claude.snapshotFromWebJson(text, now),
                            attempts = result.attempts + claude.webAttempt(now)
                        )
                    }
                }
                if (provider == ProviderId.GEMINI_WEB) {
                    val payload = extractor.readGeminiWebUsage()
                    cookies.captureFromCookieManager(ProviderId.GEMINI_WEB)
                    return@runCatching if (payload == HiddenWebViewExtractor.GEMINI_WEB_SIGNED_OUT) {
                        ProviderResult.NeedsSignIn(
                            message = "Gemini Web session expired. Sign in again.",
                            attempts = result.attempts + FetchAttempt.of(
                                atEpochMs = now,
                                sectionId = SoftwareSectionId.GEMINI_WEB,
                                outcome = FetchOutcome.AUTH_EXPIRED,
                                message = "gemini.google.com requires sign-in",
                                endpoint = GeminiWebEndpoints.USAGE_PAGE,
                                source = "webview"
                            )
                        )
                    } else {
                        ProviderResult.Success(
                            geminiWeb.snapshotFromWebPreload(payload, now),
                            attempts = result.attempts + geminiWeb.webAttempt(now)
                        )
                    }
                }
                if (provider == ProviderId.ALLMODELS) {
                    val payload = extractor.readAllmodelsBilling()
                    cookies.captureFromCookieManager(ProviderId.ALLMODELS)
                    return@runCatching if (payload == AllmodelsEndpoints.SIGNED_OUT_SENTINEL) {
                        ProviderResult.NeedsSignIn(
                            message = "Allmodels session expired. Sign in again.",
                            attempts = result.attempts + FetchAttempt.of(
                                atEpochMs = now,
                                sectionId = SoftwareSectionId.ALLMODELS,
                                outcome = FetchOutcome.AUTH_EXPIRED,
                                message = "dash.allmodels.io requires sign-in",
                                endpoint = AllmodelsEndpoints.BILLING_PAGE,
                                source = "webview"
                            )
                        )
                    } else {
                        ProviderResult.Success(
                            allmodels.snapshotFromWebView(payload),
                            attempts = result.attempts + allmodels.webAttempt(now)
                        )
                    }
                }
                val text = extractor.extractPageText(provider)
                when (provider) {
                    ProviderId.CURSOR -> {
                        val snapshot = cursor.snapshotFromHtml(text, now)
                        ProviderResult.Success(
                            snapshot,
                            attempts = result.attempts + cursor.htmlAttempts(now, snapshot)
                        )
                    }
                    ProviderId.OPENAI -> {
                        val snapshot = openai.snapshotFromHtml(text, now)
                        ProviderResult.Success(
                            snapshot,
                            attempts = result.attempts + openai.htmlAttempt(now)
                        )
                    }
                    ProviderId.CLAUDE, ProviderId.GEMINI, ProviderId.GEMINI_WEB, ProviderId.ALLMODELS -> error("unreachable")
                }
            }.getOrElse { htmlError ->
                val htmlAttempts = htmlFallbackAttempts(provider, htmlError, now)
                ProviderResult.Failure(
                    message = result.message,
                    cause = "html",
                    attempts = result.attempts + htmlAttempts,
                    snapshot = result.snapshot
                )
            }
        }
        return result
    }

    private fun htmlFallbackAttempts(
        provider: ProviderId,
        error: Throwable,
        now: Long
    ): List<FetchAttempt> {
        return when (provider) {
            ProviderId.GEMINI -> emptyList()
            ProviderId.CURSOR -> listOf(
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.CURSOR, CursorEndpoints.SPENDING_PAGE, now, source = "html"
                ),
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.GROK_BOT, CursorEndpoints.SPENDING_PAGE, now, source = "html"
                )
            )
            ProviderId.OPENAI -> listOf(
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.CODEX, OpenAiEndpoints.USAGE_PAGE, now, source = "html"
                )
            )
            ProviderId.CLAUDE -> listOf(
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.CLAUDE, ClaudeEndpoints.USAGE_PAGE, now, source = "webview"
                )
            )
            ProviderId.GEMINI_WEB -> listOf(
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.GEMINI_WEB, GeminiWebEndpoints.USAGE_PAGE, now, source = "webview"
                )
            )
            ProviderId.ALLMODELS -> listOf(
                FetchErrorClassifier.attempt(
                    error, SoftwareSectionId.ALLMODELS, AllmodelsEndpoints.BILLING_PAGE, now, source = "webview"
                )
            )
        }
    }

    private fun persist(snapshot: UsageSnapshot) {
        cookies.saveSnapshotJson(json.encodeToString(snapshot))
    }

    private fun loadCached(): UsageSnapshot? {
        val raw = cookies.snapshotJson() ?: return null
        return runCatching { json.decodeFromString<UsageSnapshot>(raw) }.getOrNull()
    }

    companion object {
        @Volatile private var instance: UsageRepository? = null
        fun get(context: Context): UsageRepository {
            instance?.let { return it }
            return synchronized(this) {
                instance ?: UsageRepository(context.applicationContext).also { instance = it }
            }
        }
    }
}
