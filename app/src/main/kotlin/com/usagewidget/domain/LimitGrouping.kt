package com.usagewidget.domain

/** Rate-limit window length class used by the widget's "group by limit" mode. */
enum class LimitKind(val title: String) {
    /** Windows of 24 hours or less (5-hour sessions, daily caps). */
    SHORT("Short limits"),

    /** Everything longer: weekly, 30-day, monthly billing cycles, and spend caps. */
    LONG("Long limits"),

    /** Software with no bars at all (sign-in prompt, error, loading): kept visible at the end. */
    NO_DATA("Needs attention")
}

/**
 * One software's slice of a [LimitGroup]: the meters of that group's window class.
 * [section] is the full original card; [primary] marks the one entry per software that also
 * carries the card-level lines (stale notice, manual resets, pacing, sign-in prompt) so they
 * are shown once, not once per group.
 */
data class LimitGroupEntry(
    val section: SoftwareSection,
    val meters: List<UsageMeter>,
    val primary: Boolean
)

data class LimitGroup(val kind: LimitKind, val entries: List<LimitGroupEntry>)

/**
 * Regroups software cards by rate-limit window length: long windows first, then short, then a
 * trailing group for software with nothing to show. Order inside groups: see [LimitGrouping.group].
 */
object LimitGrouping {
    /** Same cutoff as [UsageRemaining.isShortWindow]: 24 hours. */
    const val SHORT_WINDOW_MAX_MS = 24L * 60 * 60 * 1000

    /**
     * Window length from the data model, best source first: the meter's own length, the span
     * between its window start and reset, then the known length for its id. Null when the
     * window can't be determined.
     */
    fun windowLengthMs(meter: UsageMeter): Long? {
        meter.windowLengthMs?.takeIf { it > 0 }?.let { return it }
        val start = meter.windowStartEpochMs
        val end = meter.resetsAtEpochMs
        if (start != null && end != null && end > start) return end - start
        return PaceWindows.knownLengthMs(meter.id)
    }

    /**
     * SHORT for windows up to 24 h. Everything else is LONG, including odd cases: spend caps
     * (monthly billing cycle) and meters whose window can't be determined, since an unknown
     * window is far more likely a billing-cycle quota than a rolling short one.
     */
    fun classify(meter: UsageMeter): LimitKind {
        if (meter.isCapBar) return LimitKind.LONG
        val length = windowLengthMs(meter) ?: return LimitKind.LONG
        return if (length <= SHORT_WINDOW_MAX_MS) LimitKind.SHORT else LimitKind.LONG
    }

    /**
     * True when a 5-hour/short session window has started and has not yet expired.
     * Expired resets are idle; positive usage in a live window is active; at 0% used,
     * Claude/Antigravity/Gemini Web omit reset times until a session starts, whereas
     * Codex WHAM always returns a sliding future reset_at even when untouched.
     */
    fun isShortWindowActive(meter: UsageMeter, nowMs: Long): Boolean {
        val reset = meter.resetsAtEpochMs
        if (reset != null && reset <= nowMs) return false
        if (meter.spentShortWindow) return true
        val used = meter.usedAmount() ?: 0.0
        if (used > 0.0) return true
        if (meter.id.startsWith("openai.")) return false
        return reset != null && reset > nowMs
    }

    /**
     * Used-% minus the even-pace expected-%. A negative delta means less quota has been used
     * than the elapsed share of the window. Null when
     * there is no pace marker: spend caps, unknown windows, or no used figure.
     */
    fun paceDelta(meter: UsageMeter, nowMs: Long, hours: UsableHours = UsableHours.ALWAYS): Double? {
        if (meter.isCapBar) return null
        val used = meter.usedAmount() ?: return null
        val expected = PaceWindows.expectedUsedPercent(meter, nowMs, hours) ?: return null
        return used - expected
    }

    /** 0 = behind even pace, 1 = on pace or ahead, 2 = no pace data. */
    private fun paceRank(meter: UsageMeter, nowMs: Long, hours: UsableHours): Int {
        val delta = paceDelta(meter, nowMs, hours) ?: return 2
        return if (delta < 0.0) 0 else 1
    }

    /**
     * Groups are ordered Long, Short, then NO_DATA ([shortFirst] swaps Long and Short). Long windows keep software together and
     * order software by its lowest [paceDelta]. Short windows order individual bars by [paceDelta]
     * across all software, combining adjacent bars from the same software under one heading.
     * Ties keep the incoming order, and bars without pace data sort last. [hours] decides which
     * hours count toward even pace.
     */
    fun group(
        sections: List<SoftwareSection>,
        nowMs: Long = System.currentTimeMillis(),
        shortFirst: Boolean = false,
        hours: UsableHours = UsableHours.ALWAYS
    ): List<LimitGroup> {
        val shortEntries = mutableListOf<LimitGroupEntry>()
        val longEntries = mutableListOf<LimitGroupEntry>()
        val noData = mutableListOf<LimitGroupEntry>()
        sections.forEach { section ->
            if (section.meters.isEmpty()) {
                noData += LimitGroupEntry(section, emptyList(), primary = true)
                return@forEach
            }
            val byKind = section.meters.groupBy { classify(it) }
            val short = byKind[LimitKind.SHORT].orEmpty()
            val long = byKind[LimitKind.LONG].orEmpty()
            for (meter in short) {
                shortEntries += LimitGroupEntry(section, listOf(meter), primary = false)
            }
            if (long.isNotEmpty()) longEntries += LimitGroupEntry(section, long.byPace(nowMs, hours), primary = false)
        }
        val seen = mutableSetOf<SoftwareSectionId>()
        fun List<LimitGroupEntry>.ordered() = sortedBy { entry ->
            entry.meters.mapNotNull { paceDelta(it, nowMs, hours) }.minOrNull() ?: Double.POSITIVE_INFINITY
        }
        val long = LimitGroup(LimitKind.LONG, longEntries.ordered())
        val shortOrdered = shortEntries.sortedWith(
            compareBy<LimitGroupEntry>(
                { entry -> if (entry.meters.any { isShortWindowActive(it, nowMs) }) 0 else 1 },
                { entry -> entry.meters.mapNotNull { paceDelta(it, nowMs, hours) }.minOrNull() ?: Double.POSITIVE_INFINITY }
            )
        )
        val short = LimitGroup(LimitKind.SHORT, shortOrdered.mergeAdjacentSoftware())
        // Card-level lines (primary) land under each software's first displayed entry.
        return (if (shortFirst) listOf(short, long) else listOf(long, short))
            .map { group -> group.copy(entries = group.entries.map { it.copy(primary = seen.add(it.section.id)) }) }
            .plus(LimitGroup(LimitKind.NO_DATA, noData))
            .filter { it.entries.isNotEmpty() }
    }

    private fun List<LimitGroupEntry>.mergeAdjacentSoftware(): List<LimitGroupEntry> = buildList {
        for (entry in this@mergeAdjacentSoftware) {
            val previous = lastOrNull()
            if (previous?.section?.id == entry.section.id) {
                this[lastIndex] = previous.copy(meters = previous.meters + entry.meters)
            } else {
                add(entry)
            }
        }
    }

    private fun List<UsageMeter>.byPace(nowMs: Long, hours: UsableHours): List<UsageMeter> =
        sortedBy { paceRank(it, nowMs, hours) }
}
