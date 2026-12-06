package com.usagewidget.domain

import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId

/**
 * Daily hours treated as unusable for pacing: by default 01:00–10:00 in the phone's time zone, when the
 * user is asleep. When [enabled], those hours are cut out of every quota window, so even pace
 * only advances during usable hours and slack only counts time that can actually be used.
 * Disabled, every hour counts and all results match plain wall-clock math.
 *
 * Blocked hours are `[blockStartHour, blockEndHour)` local time, with start < end (no wrap past
 * midnight). Each day's interval is resolved in [zone], so DST days stay correct.
 */
data class UsableHours(
    val enabled: Boolean = false,
    val blockStartHour: Int = DEFAULT_BLOCK_START_HOUR,
    val blockEndHour: Int = DEFAULT_BLOCK_END_HOUR,
    val zone: ZoneId = ZoneId.systemDefault()
) {
    init {
        require(blockStartHour in 0..23 && blockEndHour in 1..24 && blockStartHour < blockEndHour) {
            "Blocked hours must be a same-day range: $blockStartHour–$blockEndHour"
        }
    }

    /** Usable milliseconds between [fromMs] and [toMs]; negative when [toMs] is before [fromMs]. */
    fun usableMs(fromMs: Long, toMs: Long): Long {
        if (toMs < fromMs) return -usableMs(toMs, fromMs)
        val total = toMs - fromMs
        if (!enabled || total == 0L) return total
        var blocked = 0L
        var date = localDate(fromMs).minusDays(1)
        val lastDate = localDate(toMs)
        while (!date.isAfter(lastDate)) {
            val (start, end) = blockedOn(date)
            blocked += (minOf(end, toMs) - maxOf(start, fromMs)).coerceAtLeast(0L)
            date = date.plusDays(1)
        }
        return total - blocked
    }

    /**
     * Latest time T at or before [endMs] with `usableMs(T, endMs) == usableMs`: the wall-clock
     * moment that lies [usableMs] of usable time before [endMs].
     */
    fun startForUsable(endMs: Long, usableMs: Long): Long {
        if (!enabled || usableMs <= 0L) return endMs - usableMs
        var cursor = endMs
        var remaining = usableMs
        while (true) {
            val (blockStart, blockEnd) = latestBlockAtOrBefore(cursor)
            if (cursor < blockEnd) {
                // Inside a blocked interval: nothing usable until its start.
                cursor = blockStart
                continue
            }
            val segment = cursor - blockEnd
            if (remaining <= segment) return cursor - remaining
            remaining -= segment
            cursor = blockStart
        }
    }

    /** The latest blocked interval starting strictly before [t] (it may contain [t] or end before it). */
    private fun latestBlockAtOrBefore(t: Long): Pair<Long, Long> {
        val today = blockedOn(localDate(t))
        return if (today.first < t) today else blockedOn(localDate(t).minusDays(1))
    }

    private fun localDate(epochMs: Long): LocalDate = Instant.ofEpochMilli(epochMs).atZone(zone).toLocalDate()

    private fun blockedOn(date: LocalDate): Pair<Long, Long> {
        val start = date.atTime(blockStartHour, 0).atZone(zone)
        val end = if (blockEndHour == 24) date.plusDays(1).atStartOfDay(zone) else date.atTime(blockEndHour, 0).atZone(zone)
        return start.toInstant().toEpochMilli() to end.toInstant().toEpochMilli()
    }

    companion object {
        const val DEFAULT_BLOCK_START_HOUR = 1
        const val DEFAULT_BLOCK_END_HOUR = 10

        /** Every hour usable: plain wall-clock pacing. */
        val ALWAYS = UsableHours(enabled = false)

        /** Overnight hours follow the phone's current time zone, read on each call so travel is picked up. */
        fun of(excludeOvernight: Boolean, zone: ZoneId = ZoneId.systemDefault()): UsableHours =
            if (excludeOvernight) UsableHours(enabled = true, zone = zone) else ALWAYS
    }
}
