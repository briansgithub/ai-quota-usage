package com.usagewidget.data

import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.OkHttpClient
import okhttp3.Request
import java.util.concurrent.TimeUnit

@Serializable
data class EfficiencyBucketKpis(
    val count: Int = 0,
    @SerialName("total_sub_tasks") val totalSubTasks: Int = 0,
    @SerialName("avg_sub_tasks") val avgSubTasks: Double = 0.0,
    @SerialName("total_input_tokens") val totalInputTokens: Long = 0L,
    @SerialName("total_cached_tokens") val totalCachedTokens: Long = 0L,
    @SerialName("total_output_tokens") val totalOutputTokens: Long = 0L,
    @SerialName("total_long_pct") val totalLongPct: Double = 0.0,
    @SerialName("total_five_h_pct") val totalFiveHPct: Double = 0.0,
    @SerialName("long_pct_per_1k_out") val longPctPer1kOut: Double = 0.0,
    @SerialName("five_h_pct_per_1k_out") val fiveHPctPer1kOut: Double = 0.0,
    @SerialName("effective_input_per_output") val effectiveInputPerOutput: Double = 0.0,
    @SerialName("signal_pct") val signalPct: Double = 0.0,
    @SerialName("long_pct_per_deliverable") val longPctPerDeliverable: Double = 0.0,
    @SerialName("five_h_pct_per_deliverable") val fiveHPctPerDeliverable: Double = 0.0,
    @SerialName("median_long_pct") val medianLongPct: Double = 0.0,
    @SerialName("mean_long_pct") val meanLongPct: Double = 0.0,
    @SerialName("median_five_h_pct") val medianFiveHPct: Double = 0.0,
    @SerialName("mean_five_h_pct") val meanFiveHPct: Double = 0.0,
    @SerialName("cache_hit_pct") val cacheHitPct: Double = 0.0,
    @SerialName("avg_duration_s") val avgDurationS: Double = 0.0,
    @SerialName("median_duration_s") val medianDurationS: Double = 0.0,
    @SerialName("total_duration_s") val totalDurationS: Double = 0.0,
    @SerialName("sec_per_deliverable") val secPerDeliverable: Double = 0.0,
    @SerialName("avg_worker_duration_s") val avgWorkerDurationS: Double = 0.0,
    @SerialName("avg_parallel_speedup") val avgParallelSpeedup: Double = 0.0,
    @SerialName("orchestrator_overhead_pct") val orchestratorOverheadPct: Double = 0.0,
    @SerialName("worker_share_pct") val workerSharePct: Double = 0.0,
    @SerialName("primary_pool_offload_pct") val primaryPoolOffloadPct: Double = 0.0
) {
    fun pctPer1kOut(useLong: Boolean): Double = if (useLong) longPctPer1kOut else fiveHPctPer1kOut
    fun pctPerDeliverable(useLong: Boolean): Double = if (useLong) longPctPerDeliverable else fiveHPctPerDeliverable
    fun medianPct(useLong: Boolean): Double = if (useLong) medianLongPct else medianFiveHPct
    fun meanPct(useLong: Boolean): Double = if (useLong) meanLongPct else meanFiveHPct
}

@Serializable
data class EfficiencyDeltas(
    @SerialName("long_pct_per_1k_out_delta_pct") val longPctPer1kOutDeltaPct: Double? = null,
    @SerialName("five_h_pct_per_1k_out_delta_pct") val fiveHPctPer1kOutDeltaPct: Double? = null,
    @SerialName("effective_input_per_output_delta_pct") val effectiveInputPerOutputDeltaPct: Double? = null,
    @SerialName("signal_pct_delta_pct") val signalPctDeltaPct: Double? = null,
    @SerialName("long_pct_per_deliverable_delta_pct") val longPctPerDeliverableDeltaPct: Double? = null,
    @SerialName("five_h_pct_per_deliverable_delta_pct") val fiveHPctPerDeliverableDeltaPct: Double? = null,
    @SerialName("median_long_pct_delta_pct") val medianLongPctDeltaPct: Double? = null,
    @SerialName("median_five_h_pct_delta_pct") val medianFiveHPctDeltaPct: Double? = null,
    @SerialName("sec_per_deliverable_delta_pct") val secPerDeliverableDeltaPct: Double? = null
) {
    fun per1kOutDelta(useLong: Boolean): Double? = if (useLong) longPctPer1kOutDeltaPct else fiveHPctPer1kOutDeltaPct
    fun perDeliverableDelta(useLong: Boolean): Double? = if (useLong) longPctPerDeliverableDeltaPct else fiveHPctPerDeliverableDeltaPct
    fun medianDelta(useLong: Boolean): Double? = if (useLong) medianLongPctDeltaPct else medianFiveHPctDeltaPct
}

@Serializable
data class HostEfficiencyRow(
    val host: String = "",
    val label: String = "",
    val direct: EfficiencyBucketKpis = EfficiencyBucketKpis(),
    val dispatch: EfficiencyBucketKpis = EfficiencyBucketKpis()
)

@Serializable
data class DailyTrendPoint(
    val date: String = "",
    @SerialName("direct_count") val directCount: Int = 0,
    @SerialName("dispatch_count") val dispatchCount: Int = 0,
    @SerialName("direct_long_per_1k_out") val directLongPer1kOut: Double = 0.0,
    @SerialName("dispatch_long_per_1k_out") val dispatchLongPer1kOut: Double = 0.0,
    @SerialName("direct_five_h_per_1k_out") val directFiveHPer1kOut: Double = 0.0,
    @SerialName("dispatch_five_h_per_1k_out") val dispatchFiveHPer1kOut: Double = 0.0,
    @SerialName("direct_long_per_deliverable") val directLongPerDeliverable: Double = 0.0,
    @SerialName("dispatch_long_per_deliverable") val dispatchLongPerDeliverable: Double = 0.0,
    @SerialName("orchestrator_overhead_pct") val orchestratorOverheadPct: Double = 0.0
)

@Serializable
data class EfficiencyAnalyticsResponse(
    val node: String = "bigboy",
    @SerialName("generated_at") val generatedAt: Double = 0.0,
    val range: String = "all",
    val host: String = "all",
    @SerialName("total_prompts") val totalPrompts: Int = 0,
    @SerialName("low_sample_warning") val lowSampleWarning: Boolean = false,
    val verdict: String = "",
    val direct: EfficiencyBucketKpis = EfficiencyBucketKpis(),
    val dispatch: EfficiencyBucketKpis = EfficiencyBucketKpis(),
    val deltas: EfficiencyDeltas = EfficiencyDeltas(),
    @SerialName("by_host") val byHost: List<HostEfficiencyRow> = emptyList(),
    @SerialName("daily_trend") val dailyTrend: List<DailyTrendPoint> = emptyList()
)

@Serializable
data class RankedPromptModel(
    val pool: String = "",
    @SerialName("model_name") val modelName: String? = null,
    @SerialName("thinking_level") val thinkingLevel: String? = null,
    @SerialName("pct_used") val pctUsed: Double = 0.0,
    @SerialName("long_pct_used") val longPctUsed: Double = 0.0,
    val method: String = "none",
    @SerialName("input_tokens") val inputTokens: Long = 0L,
    @SerialName("cached_tokens") val cachedTokens: Long = 0L,
    @SerialName("output_tokens") val outputTokens: Long = 0L,
    @SerialName("thinking_tokens") val thinkingTokens: Long = 0L
)

@Serializable
data class RankedPromptItem(
    val rank: Int = 0,
    @SerialName("prompt_id") val promptId: String = "",
    @SerialName("created_at") val createdAt: Double = 0.0,
    @SerialName("iso_date") val isoDate: String = "",
    val source: String = "dispatch",
    @SerialName("used_dispatch") val usedDispatch: Boolean = false,
    @SerialName("model_name") val modelName: String? = null,
    @SerialName("thinking_level") val thinkingLevel: String? = null,
    @SerialName("conv_prompt_index") val convPromptIndex: Int? = null,
    /** Seconds the conversation sat idle (prompt cache cooling) before this prompt; null = first prompt or unknown. */
    @SerialName("idle_before_s") val idleBeforeS: Double? = null,
    val workspace: String = "",
    val title: String = "",
    @SerialName("sub_count") val subCount: Int = 1,
    @SerialName("input_tokens") val inputTokens: Long = 0L,
    @SerialName("cached_tokens") val cachedTokens: Long = 0L,
    @SerialName("output_tokens") val outputTokens: Long = 0L,
    @SerialName("cache_hit_pct") val cacheHitPct: Double = 0.0,
    @SerialName("long_pct_used") val longPctUsed: Double = 0.0,
    @SerialName("five_h_pct_used") val fiveHPctUsed: Double = 0.0,
    @SerialName("long_pct_per_deliverable") val longPctPerDeliverable: Double = 0.0,
    @SerialName("five_h_pct_per_deliverable") val fiveHPctPerDeliverable: Double = 0.0,
    val mpg: Double = 0.0,
    @SerialName("input_tax") val inputTax: Double = 0.0,
    @SerialName("signal_pct") val signalPct: Double = 0.0,
    @SerialName("duration_s") val durationS: Double? = null,
    @SerialName("worker_duration_s") val workerDurationS: Double? = null,
    @SerialName("parallel_speedup") val parallelSpeedup: Double? = null,
    @SerialName("sec_per_deliverable") val secPerDeliverable: Double? = null,
    @SerialName("orchestrator_overhead_pct") val orchestratorOverheadPct: Double = 0.0,
    @SerialName("offload_pct") val offloadPct: Double = 0.0,
    @SerialName("efficiency_score") val efficiencyScore: Double = 0.0,
    val tier: String = "fair",
    val reasons: List<String> = emptyList(),
    @SerialName("reason_summary") val reasonSummary: String = "",
    val models: List<RankedPromptModel> = emptyList()
)

@Serializable
data class RankedPromptsResponse(
    val node: String = "bigboy",
    val range: String = "all",
    val host: String = "all",
    @SerialName("dispatch_filter") val dispatchFilter: String = "all",
    @SerialName("sort_by") val sortBy: String = "score",
    val order: String = "best",
    @SerialName("total_count") val totalCount: Int = 0,
    val prompts: List<RankedPromptItem> = emptyList()
)

object EfficiencyAnalyticsClient {
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val http = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .readTimeout(8, TimeUnit.SECONDS)
        .build()

    fun parse(raw: String): EfficiencyAnalyticsResponse =
        json.decodeFromString<EfficiencyAnalyticsResponse>(raw)

    fun parseRanked(raw: String): RankedPromptsResponse =
        json.decodeFromString<RankedPromptsResponse>(raw)

    fun loadCached(context: Context): EfficiencyAnalyticsResponse? {
        val raw = AppSettings.get(context).efficiencyAnalyticsCacheJson
        if (raw.isBlank()) return null
        return runCatching { parse(raw) }.getOrNull()
    }

    fun loadCachedRanked(context: Context): RankedPromptsResponse? {
        val raw = AppSettings.get(context).rankedPromptsCacheJson
        if (raw.isBlank()) return null
        return runCatching { parseRanked(raw) }.getOrNull()
    }

    suspend fun fetch(
        context: Context,
        range: String = "all",
        host: String = "all"
    ): Result<EfficiencyAnalyticsResponse> = withContext(Dispatchers.IO) {
        val settings = AppSettings.get(context)
        val base = settings.dispatchHubUrl.trim().trimEnd('/')
        if (base.isBlank()) {
            return@withContext Result.failure(IllegalStateException("Dispatch Hub URL not set"))
        }
        runCatching {
            val req = Request.Builder()
                .url("$base/api/analytics/efficiency?range=$range&host=$host")
                .get()
                .build()
            http.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) error("HTTP ${resp.code}")
                val body = resp.body?.string() ?: error("Empty response")
                val parsed = parse(body)
                if (range == "all" && host == "all") {
                    settings.efficiencyAnalyticsCacheJson = json.encodeToString(parsed)
                }
                parsed
            }
        }
    }

    suspend fun fetchRanked(
        context: Context,
        range: String = "all",
        host: String = "all",
        dispatchFilter: String = "all",
        sortBy: String = "score",
        order: String = "best",
        limit: Int = 250
    ): Result<RankedPromptsResponse> = withContext(Dispatchers.IO) {
        val settings = AppSettings.get(context)
        val base = settings.dispatchHubUrl.trim().trimEnd('/')
        if (base.isBlank()) {
            return@withContext Result.failure(IllegalStateException("Dispatch Hub URL not set"))
        }
        runCatching {
            val url = "$base/api/analytics/prompts?range=$range&host=$host&dispatch=$dispatchFilter&sort=$sortBy&order=$order&limit=$limit"
            val req = Request.Builder().url(url).get().build()
            http.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) error("HTTP ${resp.code}")
                val body = resp.body?.string() ?: error("Empty response")
                val parsed = parseRanked(body)
                if (range == "all" && host == "all" && dispatchFilter == "all" && sortBy == "score" && order == "best") {
                    settings.rankedPromptsCacheJson = json.encodeToString(parsed)
                }
                parsed
            }
        }
    }
}
