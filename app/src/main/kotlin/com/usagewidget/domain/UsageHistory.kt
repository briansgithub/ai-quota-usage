package com.usagewidget.domain

import kotlinx.serialization.Serializable
import kotlin.math.abs
import kotlin.math.floor

enum class UsageHistoryRange(
    val label: String,
    val durationMs: Long,
    val gapBreakMs: Long
) {
    HOURS_6("6h", 6L * 3_600_000L, 2L * 3_600_000L),
    HOURS_24("24h", 24L * 3_600_000L, 3L * 3_600_000L),
    DAYS_7("7d", 7L * 86_400_000L, 8L * 3_600_000L),
    DAYS_30("30d", 30L * 86_400_000L, 24L * 3_600_000L)
}

enum class UsageHistoryWindowFilter(val label: String) {
    ALL("All"),
    SHORT("5-hour"),
    LONG("Weekly+")
}

@Serializable
data class UsageHistoryPoint(
    val timestampMs: Long,
    val meterId: String,
    val sectionId: String,
    val title: String,
    val usedPercent: Double,
    val resetsAtEpochMs: Long? = null,
    val windowLengthMs: Long? = null,
    val barKind: MeterBarKind = MeterBarKind.PACE
)

data class UsageHistorySeries(
    val meterId: String,
    val sectionId: String,
    val label: String,
    val colorRgb: Int,
    val barKind: MeterBarKind,
    val isShortWindow: Boolean,
    val points: List<UsageHistoryPoint>
) {
    val latestUsedPercent: Double get() = points.last().usedPercent
    val latestTimestampMs: Long get() = points.last().timestampMs
    val maxUsedPercent: Double get() = points.maxOf { it.usedPercent }
}

data class UsageHistoryReadoutEntry(
    val meterId: String,
    val label: String,
    val colorRgb: Int,
    val usedPercent: Double,
    val timestampMs: Long
)

data class UsageHistoryReadout(
    val timestampMs: Long,
    val entries: List<UsageHistoryReadoutEntry>
)

/**
 * Pure domain logic for recording and plotting per-model quota usage over time.
 * Matches Windows `UsageHistory`.
 */
object UsageHistory {
    const val MAX_RETENTION_MS = 30L * 24 * 60 * 60 * 1000
    const val PLATEAU_MAX_GAP_MS = 45L * 60 * 1000
    const val SAME_RESET_TOLERANCE_MS = 10L * 60 * 1000
    private const val SHORT_WINDOW_MAX_MS = 8L * 3_600_000L

    private val catalogIndex: Map<String, Int> =
        WidgetBars.catalog.withIndex().associate { (i, o) -> o.meterId to i }

    private val catalogOption: Map<String, WidgetBarOption> =
        WidgetBars.catalog.associateBy { it.meterId }

    private val fixedColors: Map<String, Int> = mapOf(
        "claude.five_hour" to 0xE08A5B,
        "claude.weekly" to 0xF2B880,
        "claude.weekly_sonnet" to 0xD46A6A,
        "claude.weekly_opus" to 0xC77DFF,
        "openai.five_hour" to 0x3FB950,
        "openai.weekly" to 0x7EE787,
        "openai.thirty_day" to 0x2EA043,
        "openai.code_review" to 0x56D364,
        "gemini.gemini-5h" to 0x58A6FF,
        "gemini.gemini-weekly" to 0x79C0FF,
        "gemini.3p-5h" to 0x39C5CF,
        "gemini.3p-weekly" to 0x56D4DD,
        "gemini.argon-weekly" to 0xA371F7,
        "gemini_web.five_hour" to 0x8B94FF,
        "gemini_web.weekly" to 0xB3B9FF,
        "allmodels.credits" to 0x60A5FA,
        "cursor.models" to 0xE6B84C,
        "cursor.other" to 0xF0CE75,
        "cursor.on_demand" to 0xFF8A65,
        "cursor.grok_bot" to 0xF778BA,
        "cursor.grok_on_demand" to 0xFF9BCE
    )

    private val fallbackPalette = intArrayOf(
        0x58A6FF, 0x3FB950, 0xE6B84C, 0xE08A5B,
        0xF778BA, 0x39C5CF, 0xA371F7, 0x7EE787
    )

    fun colorRgb(meterId: String): Int {
        fixedColors[meterId]?.let { return it }
        var hash = 0
        for (ch in meterId) hash = hash * 31 + ch.code
        val idx = ((hash % fallbackPalette.size) + fallbackPalette.size) % fallbackPalette.size
        return fallbackPalette[idx]
    }

    fun displayLabel(meterId: String, sectionId: String, title: String): String {
        val option = catalogOption[meterId]
        val sectionTitle = option?.section?.title
            ?: runCatching { SoftwareSectionId.fromWire(sectionId).title }.getOrDefault(sectionId)
        val rawTitle = option?.label ?: title
        if (rawTitle.startsWith(sectionTitle, ignoreCase = true) && rawTitle.length > sectionTitle.length) {
            return rawTitle
        }
        return "$sectionTitle · $rawTitle"
    }

    fun isShortWindow(point: UsageHistoryPoint): Boolean {
        if (point.barKind == MeterBarKind.CAP) return false
        val len = point.windowLengthMs
        if (len != null && len > 0L) return len <= SHORT_WINDOW_MAX_MS
        val id = point.meterId.lowercase()
        return id.endsWith("five_hour") || id.endsWith("-5h") ||
            point.title.contains("5-hour", ignoreCase = true) ||
            point.title.equals("Session", ignoreCase = true)
    }

    fun matchesFilter(point: UsageHistoryPoint, filter: UsageHistoryWindowFilter): Boolean = when (filter) {
        UsageHistoryWindowFilter.ALL -> true
        UsageHistoryWindowFilter.SHORT -> isShortWindow(point)
        UsageHistoryWindowFilter.LONG -> point.barKind == MeterBarKind.PACE && !isShortWindow(point)
    }

    fun sameReset(a: Long?, b: Long?): Boolean {
        if (a == null && b == null) return true
        if (a == null || b == null) return false
        return abs(a - b) <= SAME_RESET_TOLERANCE_MS
    }

    fun isResetDrop(previous: UsageHistoryPoint, current: UsageHistoryPoint): Boolean {
        val drop = previous.usedPercent - current.usedPercent
        if (drop < 10.0) return false
        if (previous.resetsAtEpochMs != null && current.resetsAtEpochMs != null &&
            !sameReset(previous.resetsAtEpochMs, current.resetsAtEpochMs)
        ) {
            return true
        }
        return drop >= 25.0
    }

    /**
     * Extracts fresh successful usage samples from [current].
     * When [previous] is supplied, only sections whose [SectionHealth.lastSuccessEpochMs] advanced
     * are recorded, so partial refreshes and stale/failed sections never emit duplicate or stale points.
     */
    fun extractSamples(
        previous: UsageSnapshot?,
        current: UsageSnapshot,
        nowMs: Long = current.fetchedAtEpochMs
    ): List<UsageHistoryPoint> {
        val sections = UsageSections.from(current, nowMs)
        val out = mutableListOf<UsageHistoryPoint>()
        for (section in sections) {
            val health = section.health
            if (health.outcomeEnum != FetchOutcome.SUCCESS) continue
            val sampleAt = health.lastSuccessEpochMs
            if (sampleAt <= 0L) continue
            if (previous != null && sampleAt <= previous.health(section.id).lastSuccessEpochMs) continue
            for (meter in section.meters) {
                val used = meter.usedAmount() ?: continue
                if (!used.isFinite()) continue
                val rounded = floor(used.coerceAtLeast(0.0) * 100.0 + 0.5) / 100.0
                out += UsageHistoryPoint(
                    timestampMs = sampleAt,
                    meterId = meter.id,
                    sectionId = section.id.wireName,
                    title = meter.title,
                    usedPercent = rounded,
                    resetsAtEpochMs = meter.resetsAtEpochMs,
                    windowLengthMs = meter.windowLengthMs,
                    barKind = meter.barKind
                )
            }
        }
        return out
    }

    /**
     * Checks whether [incoming] can replace [p1] in place (losslessly extending a flat plateau
     * `[p0, p1] -> [p0, incoming]`) without losing any visual or timing fidelity.
     */
    fun shouldCoalescePlateau(
        p0: UsageHistoryPoint,
        p1: UsageHistoryPoint,
        incoming: UsageHistoryPoint
    ): Boolean {
        if (incoming.timestampMs <= p1.timestampMs) return false
        if (incoming.timestampMs - p1.timestampMs > PLATEAU_MAX_GAP_MS) return false
        if (abs(p0.usedPercent - p1.usedPercent) >= 0.01) return false
        if (abs(p1.usedPercent - incoming.usedPercent) >= 0.01) return false
        if (!sameReset(p0.resetsAtEpochMs, p1.resetsAtEpochMs)) return false
        if (!sameReset(p1.resetsAtEpochMs, incoming.resetsAtEpochMs)) return false
        return p0.barKind == p1.barKind && p1.barKind == incoming.barKind
    }

    /**
     * Pure in-memory merge with plateau coalescing and 30-day retention pruning.
     */
    fun mergePoints(
        existing: List<UsageHistoryPoint>,
        incoming: List<UsageHistoryPoint>,
        nowMs: Long
    ): List<UsageHistoryPoint> {
        val cutoff = nowMs - MAX_RETENTION_MS
        val byMeter = LinkedHashMap<String, MutableList<UsageHistoryPoint>>()
        for (p in existing) {
            if (p.timestampMs >= cutoff) {
                byMeter.getOrPut(p.meterId) { mutableListOf() }.add(p)
            }
        }
        for (list in byMeter.values) {
            list.sortBy { it.timestampMs }
        }
        for (p in incoming.sortedBy { it.timestampMs }) {
            if (p.timestampMs < cutoff) continue
            val list = byMeter.getOrPut(p.meterId) { mutableListOf() }
            val dupIdx = list.indexOfLast { it.timestampMs == p.timestampMs }
            if (dupIdx >= 0) {
                list[dupIdx] = p
                continue
            }
            if (list.size >= 2 && shouldCoalescePlateau(list[list.size - 2], list[list.size - 1], p)) {
                list[list.size - 1] = p
            } else {
                list.add(p)
                if (list.size >= 2 && list[list.size - 2].timestampMs > p.timestampMs) {
                    list.sortBy { it.timestampMs }
                }
            }
        }
        return byMeter.values.flatten().sortedWith(compareBy<UsageHistoryPoint> { it.timestampMs }.thenBy { it.meterId })
    }

    /**
     * Builds display-ready series for the given [range] and [filter].
     * Series are ordered to match [WidgetBars.catalog], then alphabetically.
     */
    fun buildSeries(
        points: List<UsageHistoryPoint>,
        range: UsageHistoryRange,
        filter: UsageHistoryWindowFilter,
        nowMs: Long
    ): List<UsageHistorySeries> {
        val startMs = nowMs - range.durationMs
        val grouped = points.groupBy { it.meterId }
        val result = mutableListOf<UsageHistorySeries>()
        for ((meterId, raw) in grouped) {
            val sorted = raw.sortedBy { it.timestampMs }
            val latest = sorted.lastOrNull() ?: continue
            if (!matchesFilter(latest, filter)) continue
            val inRange = sorted.filter { it.timestampMs in startMs..nowMs }
            if (inRange.isEmpty()) continue
            val before = sorted.lastOrNull { it.timestampMs < startMs }
            val seriesPoints = buildList {
                if (before != null && (inRange.first().timestampMs - before.timestampMs) <= range.gapBreakMs) {
                    add(before.copy(timestampMs = startMs))
                }
                addAll(inRange)
            }
            result += UsageHistorySeries(
                meterId = meterId,
                sectionId = latest.sectionId,
                label = displayLabel(meterId, latest.sectionId, latest.title),
                colorRgb = colorRgb(meterId),
                barKind = latest.barKind,
                isShortWindow = isShortWindow(latest),
                points = seriesPoints
            )
        }
        return result.sortedWith(
            compareBy<UsageHistorySeries> { catalogIndex[it.meterId] ?: Int.MAX_VALUE }
                .thenBy { it.label.lowercase() }
        )
    }

    /**
     * Finds the nearest observed values across [series] around [targetMs] for interactive scrubbing/hover.
     */
    fun inspectAt(
        series: List<UsageHistorySeries>,
        targetMs: Long,
        range: UsageHistoryRange
    ): UsageHistoryReadout? {
        if (series.isEmpty()) return null
        val snapTolerance = (range.durationMs / 24L).coerceAtLeast(5L * 60_000L)
        var bestTimestamp: Long? = null
        var bestDist = Long.MAX_VALUE
        for (s in series) {
            for (p in s.points) {
                val d = abs(p.timestampMs - targetMs)
                if (d < bestDist) {
                    bestDist = d
                    bestTimestamp = p.timestampMs
                }
            }
        }
        val anchorMs = if (bestTimestamp != null && bestDist <= snapTolerance) bestTimestamp else targetMs
        val matchWindow = range.gapBreakMs
        val entries = series.mapNotNull { s ->
            val nearest = s.points.minByOrNull { abs(it.timestampMs - anchorMs) } ?: return@mapNotNull null
            if (abs(nearest.timestampMs - anchorMs) > matchWindow) return@mapNotNull null
            UsageHistoryReadoutEntry(
                meterId = s.meterId,
                label = s.label,
                colorRgb = s.colorRgb,
                usedPercent = nearest.usedPercent,
                timestampMs = nearest.timestampMs
            )
        }
        if (entries.isEmpty()) return null
        return UsageHistoryReadout(anchorMs, entries)
    }

    /**
     * Computes the Y-axis maximum (usually 100%, raised smoothly only when an on-demand cap exceeds 100%).
     */
    fun yAxisMax(series: List<UsageHistorySeries>): Double {
        val peak = series.maxOfOrNull { it.maxUsedPercent } ?: 100.0
        if (peak <= 100.0) return 100.0
        val step = 25.0
        return (kotlin.math.ceil(peak / step) * step).coerceAtLeast(100.0)
    }
}
