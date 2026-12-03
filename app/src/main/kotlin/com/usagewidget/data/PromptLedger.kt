package com.usagewidget.data

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/** One prompt from the hub's ledger. [json] is the hub's record verbatim, so new fields are kept. */
data class LedgerRow(
    val promptId: String,
    val createdAt: Double,
    val machine: String?,
    val source: String?,
    val json: String,
)

data class LedgerPage(
    val node: String,
    val total: Int,
    val truncated: Boolean,
    val rows: List<LedgerRow>,
)

/**
 * Pure logic for keeping a full copy of the dispatch hub's prompt ledger (`/api/analytics/ledger`).
 *
 * Each sync asks for prompts created since the newest stored one minus [OVERLAP_SEC]: recent rows
 * still change on the hub (a running prompt finishes, a measured quota reading replaces an
 * estimate), so they are fetched again and replaced by `prompt_id`. Once every [FULL_SYNC_MS] the
 * whole ledger is fetched again, because prompts can reach the hub long after they were typed
 * (another PC's logs arrive late, or old history is backfilled).
 */
object PromptLedger {
    const val OVERLAP_SEC = 3 * 86_400.0
    const val FULL_SYNC_MS = 24 * 3_600_000L
    const val PAGE_LIMIT = 5_000
    const val MAX_PAGES = 20

    private val json = Json { ignoreUnknownKeys = true }

    fun sinceFor(maxStoredCreatedAt: Double?): Double =
        if (maxStoredCreatedAt == null) 0.0 else (maxStoredCreatedAt - OVERLAP_SEC).coerceAtLeast(0.0)

    /** True when this sync should fetch everything rather than the recent window. */
    fun needsFullSync(lastFullSyncMs: Long, nowMs: Long, forced: Boolean): Boolean =
        forced || lastFullSyncMs <= 0L || nowMs - lastFullSyncMs >= FULL_SYNC_MS

    fun ledgerUrl(baseUrl: String, since: Double, limit: Int = PAGE_LIMIT): String =
        "${baseUrl.trim().trimEnd('/')}/api/analytics/ledger?since=${"%.3f".format(java.util.Locale.US, since)}&limit=$limit"

    /**
     * Newest prompt time (epoch ms) per provider whose quota it spends: claude → Claude,
     * codex → Codex (OpenAI), antigravity → Gemini. Other sources (e.g. dispatch tasks) are skipped.
     */
    fun latestBySource(rows: List<LedgerRow>): Map<com.usagewidget.domain.ProviderId, Long> {
        val result = mutableMapOf<com.usagewidget.domain.ProviderId, Long>()
        for (row in rows) {
            val provider = when (row.source?.lowercase()) {
                "claude" -> com.usagewidget.domain.ProviderId.CLAUDE
                "codex" -> com.usagewidget.domain.ProviderId.OPENAI
                "antigravity", "gemini" -> com.usagewidget.domain.ProviderId.GEMINI
                else -> null
            } ?: continue
            val at = (row.createdAt * 1000).toLong()
            if (at > (result[provider] ?: 0L)) result[provider] = at
        }
        return result
    }

    fun parsePage(body: String): LedgerPage {
        val root = json.parseToJsonElement(body).jsonObject
        val entries = root["entries"] as? JsonArray ?: JsonArray(emptyList())
        val rows = entries.mapNotNull { el ->
            val obj = el as? JsonObject ?: return@mapNotNull null
            val id = obj.str("prompt_id")?.takeIf { it.isNotBlank() } ?: return@mapNotNull null
            LedgerRow(
                promptId = id,
                createdAt = (obj["created_at"] as? JsonPrimitive)?.doubleOrNull ?: 0.0,
                machine = obj.str("machine"),
                source = obj.str("source"),
                json = obj.toString(),
            )
        }
        return LedgerPage(
            node = root.str("node") ?: "",
            total = (root["total"] as? JsonPrimitive)?.intOrNull ?: rows.size,
            truncated = (root["truncated"] as? JsonPrimitive)?.booleanOrNull ?: false,
            rows = rows,
        )
    }

    /** The `since` for the next page, or null when this page was the last one. */
    fun nextSince(page: LedgerPage, currentSince: Double): Double? {
        if (!page.truncated || page.rows.isEmpty()) return null
        val last = page.rows.maxOf { it.createdAt }
        // A page full of rows that share one timestamp would repeat forever; stop instead.
        return if (last > currentSince) last else null
    }

    private fun JsonObject.str(key: String): String? =
        (this[key] as? JsonPrimitive)?.takeIf { it !is kotlinx.serialization.json.JsonNull }?.contentOrNull
}
