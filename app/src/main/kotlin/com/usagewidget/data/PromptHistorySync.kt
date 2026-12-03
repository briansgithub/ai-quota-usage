package com.usagewidget.data

import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import com.usagewidget.domain.ProviderId
import okhttp3.OkHttpClient
import okhttp3.Request
import java.util.concurrent.TimeUnit

data class PromptHistoryStatus(
    val stored: Int,
    val byMachine: Map<String, Int>,
    val lastSyncMs: Long,
    val lastError: String?,
    val node: String,
)

/** Pulls new and recently changed prompts from the dispatch hub into [PromptHistoryStore]. */
object PromptHistorySync {
    private const val PREFS = "prompt_history_sync"
    private const val KEY_LAST_SYNC_MS = "last_sync_ms"
    private const val KEY_LAST_FULL_SYNC_MS = "last_full_sync_ms"
    private const val KEY_LAST_ERROR = "last_error"
    private const val KEY_NODE = "node"
    /** Background runs (every refresh, screen-on) sync at most this often. */
    private const val MIN_INTERVAL_MS = 10 * 60_000L

    private val http = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .build()

    /**
     * Returns how many rows were written (0 when skipped by the throttle). [force] (the manual
     * button) skips the throttle and fetches the whole ledger.
     */
    suspend fun sync(context: Context, force: Boolean = false): Result<Int> = withContext(Dispatchers.IO) {
        val app = context.applicationContext
        val prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        if (!force && now - prefs.getLong(KEY_LAST_SYNC_MS, 0L) < MIN_INTERVAL_MS) {
            return@withContext Result.success(0)
        }
        val base = AppSettings.get(app).dispatchHubUrl.trim().trimEnd('/')
        if (base.isBlank()) return@withContext Result.failure(IllegalStateException("Dispatch Hub URL not set"))
        val store = PromptHistoryStore.get(app)
        runCatching {
            val full = PromptLedger.needsFullSync(prefs.getLong(KEY_LAST_FULL_SYNC_MS, 0L), now, force)
            var since = if (full) 0.0 else PromptLedger.sinceFor(store.maxCreatedAt())
            var written = 0
            var node = ""
            for (i in 0 until PromptLedger.MAX_PAGES) {
                val req = Request.Builder().url(PromptLedger.ledgerUrl(base, since)).get().build()
                val page = http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) error("HTTP ${resp.code}")
                    PromptLedger.parsePage(resp.body?.string() ?: error("Empty response"))
                }
                node = page.node
                written += store.upsert(page.rows)
                since = PromptLedger.nextSince(page, since) ?: break
            }
            val edit = prefs.edit()
            if (full) edit.putLong(KEY_LAST_FULL_SYNC_MS, System.currentTimeMillis())
            edit
                .putLong(KEY_LAST_SYNC_MS, System.currentTimeMillis())
                .putString(KEY_NODE, node)
                .remove(KEY_LAST_ERROR)
                .apply()
            written
        }.onFailure { err ->
            prefs.edit().putString(KEY_LAST_ERROR, err.message ?: err.javaClass.simpleName).apply()
        }
    }

    /**
     * When each agent last sent a prompt, from the hub's ledger over the last [windowMs] (one small
     * request to the dispatch hub on your own PC, not to any provider). Rows found are stored too. Empty when the
     * hub is unreachable.
     */
    suspend fun recentActivity(context: Context, windowMs: Long, nowMs: Long = System.currentTimeMillis()): Map<ProviderId, Long> =
        withContext(Dispatchers.IO) {
            val app = context.applicationContext
            val base = AppSettings.get(app).dispatchHubUrl.trim().trimEnd('/')
            if (base.isBlank()) return@withContext emptyMap()
            runCatching {
                val since = (nowMs - windowMs) / 1000.0
                val req = Request.Builder().url(PromptLedger.ledgerUrl(base, since, limit = 200)).get().build()
                val page = http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) error("HTTP ${resp.code}")
                    PromptLedger.parsePage(resp.body?.string() ?: error("Empty response"))
                }
                runCatching { PromptHistoryStore.get(app).upsert(page.rows) }
                PromptLedger.latestBySource(page.rows)
            }.getOrDefault(emptyMap())
        }

    fun status(context: Context): PromptHistoryStatus {
        val app = context.applicationContext
        val prefs = app.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val store = PromptHistoryStore.get(app)
        return PromptHistoryStatus(
            stored = store.count(),
            byMachine = store.countsByMachine(),
            lastSyncMs = prefs.getLong(KEY_LAST_SYNC_MS, 0L),
            lastError = prefs.getString(KEY_LAST_ERROR, null),
            node = prefs.getString(KEY_NODE, "") ?: "",
        )
    }
}
