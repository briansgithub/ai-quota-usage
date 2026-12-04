package com.usagewidget.data

import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.concurrent.TimeUnit

@Serializable
data class DispatchModelUsage(
    val pool: String = "",
    val tier: String = "standard",
    @SerialName("model_name") val modelName: String? = null,
    @SerialName("thinking_level") val thinkingLevel: String? = null,
    @SerialName("pct_used") val pctUsed: Double = 0.0,
    @SerialName("long_pct_used") val longPctUsed: Double? = null,
    val method: String = "none",
    @SerialName("input_tokens") val inputTokens: Int = 0,
    @SerialName("cached_tokens") val cachedTokens: Int = 0,
    @SerialName("output_tokens") val outputTokens: Int = 0,
    @SerialName("thinking_tokens") val thinkingTokens: Int = 0,
    val tasks: Int = 1
) {
    fun displayPct(useLongLimits: Boolean, fallbackRatio: Double = defaultLongRatio(pool)): Double =
        if (useLongLimits) longPctUsed ?: (pctUsed * fallbackRatio) else pctUsed
}

@Serializable
data class DispatchSubRequest(
    @SerialName("goal_id") val goalId: String = "",
    @SerialName("task_id") val taskId: String = "",
    val pool: String = "",
    val tier: String = "standard",
    @SerialName("model_used") val modelUsed: String? = null,
    @SerialName("thinking_level") val thinkingLevel: String? = null,
    val mode: String = "",
    val status: String = "",
    @SerialName("duration_s") val durationS: Double? = null,
    @SerialName("pct_used") val pctUsed: Double = 0.0,
    @SerialName("long_pct_used") val longPctUsed: Double? = null,
    val method: String = "none",
    @SerialName("input_tokens") val inputTokens: Int = 0,
    @SerialName("cached_tokens") val cachedTokens: Int = 0,
    @SerialName("output_tokens") val outputTokens: Int = 0,
    @SerialName("thinking_tokens") val thinkingTokens: Int = 0,
    val brief: String = "",
    val summary: String = ""
) {
    fun displayPct(useLongLimits: Boolean, fallbackRatio: Double = defaultLongRatio(pool)): Double =
        if (useLongLimits) longPctUsed ?: (pctUsed * fallbackRatio) else pctUsed
}

private fun defaultLongRatio(pool: String): Double = when (pool.lowercase()) {
    "gemini" -> 0.25
    "codex" -> 0.15
    "claude" -> 0.12
    "cursor-grok", "grok", "cursor-models", "cursor" -> 1.0
    "shell" -> 0.0
    else -> 0.20
}

@Serializable
data class DispatchPromptRow(
    @SerialName("prompt_id") val promptId: String = "",
    @SerialName("goal_id") val goalId: String = "",
    @SerialName("goal_ids") val goalIds: List<String> = emptyList(),
    val source: String = "dispatch",
    @SerialName("session_id") val sessionId: String = "",
    @SerialName("used_dispatch") val usedDispatch: Boolean = false,
    @SerialName("model_name") val modelName: String? = null,
    @SerialName("thinking_level") val thinkingLevel: String? = null,
    val title: String = "",
    val workspace: String = "",
    val status: String = "",
    @SerialName("created_at") val createdAt: Double = 0.0,
    @SerialName("started_at") val startedAt: Double = 0.0,
    @SerialName("finished_at") val finishedAt: Double = 0.0,
    @SerialName("updated_at") val updatedAt: Double = 0.0,
    @SerialName("duration_s") val durationS: Double? = null,
    @SerialName("worker_duration_s") val workerDurationS: Double? = null,
    @SerialName("parallel_speedup") val parallelSpeedup: Double? = null,
    @SerialName("total_tokens") val totalTokens: Int = 0,
    @SerialName("sub_count") val subCount: Int = 1,
    val models: List<DispatchModelUsage> = emptyList(),
    @SerialName("sub_requests") val subRequests: List<DispatchSubRequest> = emptyList()
) {
    val stableId: String get() = promptId.ifBlank { goalId }

    val shortOrigin: String
        get() = when (source.lowercase()) {
            "codex" -> "CX"
            "antigravity" -> "AG"
            else -> "DP"
        }

    val originDisplayName: String
        get() = when (source.lowercase()) {
            "codex" -> "Codex"
            "antigravity" -> "Antigravity"
            else -> "Dispatch CLI"
        }

    fun usageForColumn(colKey: String): DispatchModelUsage? {
        val matches = models.filter { m ->
            val p = m.pool.lowercase()
            when (colKey) {
                "gemini" -> p == "gemini"
                "codex" -> p == "codex"
                "claude" -> p == "claude"
                "grok" -> p == "cursor-grok" || p == "grok"
                "cursor" -> p == "cursor-models" || p == "cursor"
                else -> p == colKey
            }
        }
        if (matches.isEmpty()) return null
        if (matches.size == 1) return matches.first()
        return DispatchModelUsage(
            pool = colKey,
            pctUsed = matches.sumOf { it.pctUsed },
            longPctUsed = if (matches.any { it.longPctUsed != null }) {
                matches.sumOf { it.longPctUsed ?: (it.pctUsed * defaultLongRatio(it.pool)) }
            } else null,
            method = if (matches.any { it.method == "measured" }) "measured"
            else if (matches.any { it.method == "estimated" }) "estimated"
            else matches.first().method,
            inputTokens = matches.sumOf { it.inputTokens },
            cachedTokens = matches.sumOf { it.cachedTokens },
            outputTokens = matches.sumOf { it.outputTokens },
            thinkingTokens = matches.sumOf { it.thinkingTokens },
            tasks = matches.sumOf { it.tasks }
        )
    }
}

@Serializable
data class DispatchPromptUsageResponse(
    val node: String = "bigboy",
    @SerialName("long_limit_ratios") val longLimitRatios: Map<String, Double> = emptyMap(),
    val prompts: List<DispatchPromptRow> = emptyList()
)

/**
 * Display metrics for the home-screen widget table, strictly ordered from most fair/useful
 * apples-to-apples efficiency metric (#1 default) to raw burn percentages.
 */
enum class PromptTableMetric(
    val key: String,
    val chipLabel: String,
    val title: String,
    val hint: String
) {
    MPG("mpg", "k/1% ▾", "Output / 1% Long (k/1%)", "Most fair · k out per 1% weekly (higher ↑)"),
    TAX("tax", "Tax ▾", "Input / Output Tax (x)", "Pure token eff. · weighted in/out (lower ↓)"),
    PER_SUB("per_sub", "%/sub ▾", "Long % / Deliverable", "Multi-worker fair · weekly % per task (lower ↓)"),
    LONG("long", "Long ▾", "Long Limit %", "Total weekly/monthly quota burn"),
    FIVE_H("five_h", "5hr ▾", "5-Hour Limit %", "Total short-term 5-hour quota burn");

    companion object {
        fun fromKey(raw: String?): PromptTableMetric =
            entries.firstOrNull { it.key.equals(raw, ignoreCase = true) } ?: MPG
    }
}

data class PrecomputedWidgetRow(
    val stableId: String,
    val stableIdHash: Long,
    val source: String,
    val usedDispatch: Boolean,
    val createdAtSec: Double,
    val subCount: Int,
    val dateStr: String,
    val dateWithOriginStr: String,
    val timeStr: String,
    val label: String,
    val mpgCells: List<String>,
    val taxCells: List<String>,
    val perSubCells: List<String>,
    val longCells: List<String>,
    val fiveHourCells: List<String>,
    val longValues: List<Double>,
    val fiveHourValues: List<Double>,
    val outputTokens: List<Long>,
    val effectiveInputTokens: List<Double>,
    val hasUsage: List<Boolean>
) {
    fun cellsFor(metric: PromptTableMetric): List<String> = when (metric) {
        PromptTableMetric.MPG -> mpgCells
        PromptTableMetric.TAX -> taxCells
        PromptTableMetric.PER_SUB -> perSubCells
        PromptTableMetric.LONG -> longCells
        PromptTableMetric.FIVE_H -> fiveHourCells
    }
}

data class PrecomputedWidgetData(
    val node: String,
    val rows: List<PrecomputedWidgetRow>
)

object DispatchPromptClient {
    private val MODEL_KEYS = listOf("gemini", "codex", "claude", "grok", "cursor")
    private val NY_ZONE: ZoneId = ZoneId.of("America/New_York")
    private val DATE_FMT: DateTimeFormatter = DateTimeFormatter.ofPattern("M/d", Locale.US).withZone(NY_ZONE)
    private val TIME_FMT: DateTimeFormatter = DateTimeFormatter.ofPattern("h:mma", Locale.US).withZone(NY_ZONE)

    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val http = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .readTimeout(6, TimeUnit.SECONDS)
        .build()
    private val refreshLock = Mutex()

    private data class MemoryCacheEntry(
        val rawHash: Int,
        val response: DispatchPromptUsageResponse,
        val precomputed: PrecomputedWidgetData
    )

    @Volatile private var memoryCache: MemoryCacheEntry? = null

    /** Warm the in-memory parsed + pre-formatted Long/5h cache on app startup (zero main-thread work). */
    fun preload(context: Context) {
        loadPrecomputed(context)
    }

    fun loadCached(context: Context): DispatchPromptUsageResponse =
        ensureMemoryCache(context).response

    /** Returns O(1) pre-formatted widget rows with both Long and 5h cell strings already computed in RAM. */
    fun loadPrecomputed(context: Context): PrecomputedWidgetData =
        ensureMemoryCache(context).precomputed

    fun findPromptById(context: Context, promptId: String): DispatchPromptRow? =
        loadCached(context).prompts.firstOrNull { it.stableId == promptId || it.goalId == promptId }

    private fun ensureMemoryCache(context: Context): MemoryCacheEntry {
        val settings = AppSettings.get(context)
        val raw = settings.dispatchPromptsCacheJson(settings.dispatchPromptSourceFilter, settings.dispatchPromptOnlyDispatched)
        val hash = raw.hashCode()
        memoryCache?.let { if (it.rawHash == hash) return it }

        val parsed = if (raw.isBlank()) {
            DispatchPromptUsageResponse()
        } else {
            runCatching { json.decodeFromString<DispatchPromptUsageResponse>(raw) }
                .getOrDefault(DispatchPromptUsageResponse())
        }
        val entry = MemoryCacheEntry(hash, parsed, buildPrecomputed(parsed, settings))
        memoryCache = entry
        return entry
    }

    private fun buildPrecomputed(
        resp: DispatchPromptUsageResponse,
        settings: AppSettings
    ): PrecomputedWidgetData {
        val ratios = MODEL_KEYS.associateWith { key -> settings.learnedLongLimitRatio(key) }
        val rows = resp.prompts.map { row ->
            val tsSec = if (row.createdAt > 0.0) row.createdAt else row.updatedAt
            val instant = if (tsSec > 0.0) Instant.ofEpochMilli((tsSec * 1000.0).toLong()) else null
            val dateStr = instant?.let { DATE_FMT.format(it) } ?: "--"
            val timeStr = instant?.let {
                TIME_FMT.format(it).lowercase(Locale.US).replace("am", "a").replace("pm", "p")
            } ?: "--"
            val title = row.title.ifBlank { row.stableId }
            val label = if (row.subCount > 1) "$title (${row.subCount})" else title

            val mpgCells = ArrayList<String>(MODEL_KEYS.size)
            val taxCells = ArrayList<String>(MODEL_KEYS.size)
            val perSubCells = ArrayList<String>(MODEL_KEYS.size)
            val longCells = ArrayList<String>(MODEL_KEYS.size)
            val fiveCells = ArrayList<String>(MODEL_KEYS.size)
            val longValues = ArrayList<Double>(MODEL_KEYS.size)
            val fiveValues = ArrayList<Double>(MODEL_KEYS.size)
            val outputTokens = ArrayList<Long>(MODEL_KEYS.size)
            val effInputTokens = ArrayList<Double>(MODEL_KEYS.size)
            val hasUsage = ArrayList<Boolean>(MODEL_KEYS.size)
            val subs = row.subCount.coerceAtLeast(1)
            for (key in MODEL_KEYS) {
                val u = row.usageForColumn(key)
                val ratio = ratios[key] ?: 0.20
                hasUsage.add(u != null)
                val longVal = if (u != null && u.method != "none") u.displayPct(true, ratio) else 0.0
                val fiveVal = if (u != null && u.method != "none") u.displayPct(false, ratio) else 0.0
                val outTok = if (u != null) (u.outputTokens.toLong() + u.thinkingTokens.toLong()) else 0L
                val inpTok = u?.inputTokens ?: 0
                val cacheTok = u?.cachedTokens ?: 0
                val uncached = if (cacheTok > inpTok) inpTok else (inpTok - cacheTok).coerceAtLeast(0)
                val effIn = uncached.toDouble() + 0.15 * cacheTok.toDouble()

                longValues.add(longVal)
                fiveValues.add(fiveVal)
                outputTokens.add(outTok)
                effInputTokens.add(effIn)

                mpgCells.add(
                    if (u == null) "·"
                    else if (u.method == "none") "✓"
                    else if (longVal > 0.0 && outTok > 0L) formatMpgValue((outTok / 1000.0) / longVal)
                    else "·"
                )
                taxCells.add(
                    if (u == null) "·"
                    else if (outTok > 0L && effIn > 0.0) formatTaxValue(effIn / outTok.toDouble())
                    else if (u.method == "none") "✓"
                    else "·"
                )
                perSubCells.add(
                    if (u == null) "·"
                    else if (u.method == "none") "✓"
                    else formatCompactValue(longVal / subs.toDouble())
                )
                longCells.add(formatCompactPct(u, useLongLimits = true, fallbackRatio = ratio))
                fiveCells.add(formatCompactPct(u, useLongLimits = false, fallbackRatio = ratio))
            }
            PrecomputedWidgetRow(
                stableId = row.stableId,
                stableIdHash = row.stableId.hashCode().toLong(),
                source = row.source,
                usedDispatch = row.usedDispatch,
                createdAtSec = tsSec,
                subCount = subs,
                dateStr = dateStr,
                dateWithOriginStr = "$dateStr·${row.shortOrigin}",
                timeStr = timeStr,
                label = label,
                mpgCells = mpgCells,
                taxCells = taxCells,
                perSubCells = perSubCells,
                longCells = longCells,
                fiveHourCells = fiveCells,
                longValues = longValues,
                fiveHourValues = fiveValues,
                outputTokens = outputTokens,
                effectiveInputTokens = effInputTokens,
                hasUsage = hasUsage
            )
        }
        return PrecomputedWidgetData(node = resp.node, rows = rows)
    }

    fun formatCompactValue(v: Double): String = when {
        v <= 0.0 -> "0%"
        v < 0.005 -> "<.01"
        v < 0.095 -> String.format(Locale.US, "%.2f%%", v).removePrefix("0")
        v < 9.95 -> String.format(Locale.US, "%.1f%%", v)
        else -> String.format(Locale.US, "%.0f%%", v)
    }

    /** Compact formatter for Quota MPG (k output tokens per 1% of long limit, e.g. 14k, 6.5k, 450). */
    fun formatMpgValue(kPerPct: Double): String = when {
        kPerPct <= 0.0 -> "·"
        kPerPct < 0.995 -> "${(kPerPct * 1000.0).toInt().coerceAtLeast(1)}"
        kPerPct < 9.95 -> String.format(Locale.US, "%.1fk", kPerPct)
        kPerPct < 999.5 -> "${Math.round(kPerPct)}k"
        else -> "999k"
    }

    /** Compact formatter for Effective Input Tax (weighted input / output ratio, e.g. 18x, 4.5x, 1.2k). */
    fun formatTaxValue(ratio: Double): String = when {
        ratio <= 0.0 -> "·"
        ratio < 9.95 -> String.format(Locale.US, "%.1fx", ratio)
        ratio < 999.5 -> "${Math.round(ratio)}x"
        else -> String.format(Locale.US, "%.1fk", ratio / 1000.0)
    }

    private fun formatCompactPct(
        usage: DispatchModelUsage?,
        useLongLimits: Boolean,
        fallbackRatio: Double
    ): String {
        if (usage == null) return "·"
        if (usage.method == "none") return "✓"
        return formatCompactValue(usage.displayPct(useLongLimits, fallbackRatio))
    }

    suspend fun refresh(context: Context, limit: Int = 25): Result<DispatchPromptUsageResponse> =
        withContext(Dispatchers.IO) { refreshLock.withLock {
            val settings = AppSettings.get(context)
            val base = settings.dispatchHubUrl.trim().trimEnd('/')
            if (base.isBlank()) {
                return@withLock Result.failure(IllegalStateException("Dispatch Hub URL not set"))
            }
            val source = settings.dispatchPromptSourceFilter
            val onlyDispatched = settings.dispatchPromptOnlyDispatched
            runCatching {
                val url = "$base/api/usage/prompts".toHttpUrl().newBuilder()
                    .addQueryParameter("limit", limit.toString())
                if (source != "all") url.addQueryParameter("source", source)
                if (onlyDispatched) url.addQueryParameter("dispatch_only", "1")
                val req = Request.Builder()
                    .url(url.build())
                    .get()
                    .build()
                http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) {
                        error("HTTP ${resp.code}")
                    }
                    val body = resp.body?.string() ?: error("Empty response")
                    val parsed = json.decodeFromString<DispatchPromptUsageResponse>(body)
                    val encoded = json.encodeToString(parsed)
                    settings.saveDispatchPromptsCache(source, onlyDispatched, encoded)
                    settings.dispatchPromptsFetchedAtMs = System.currentTimeMillis()
                    settings.dispatchPromptsError = null
                    memoryCache = MemoryCacheEntry(
                        rawHash = encoded.hashCode(),
                        response = parsed,
                        precomputed = buildPrecomputed(parsed, settings)
                    )
                    parsed
                }
            }.onFailure { err ->
                settings.dispatchPromptsError = err.message ?: err.javaClass.simpleName
            }
        } }
}
