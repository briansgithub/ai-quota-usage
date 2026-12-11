package com.usagewidget.domain

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class UsageHistoryTest {
    private val t0 = 1_765_400_000_000L
    private val fiveHours = 5L * 3_600_000L
    private val sevenDays = 7L * 86_400_000L

    private fun snapshotAt(
        atMs: Long,
        claudeFive: Double = 25.0,
        claudeWeekly: Double = 40.0,
        codexFive: Double? = 10.0,
        codexOutcome: FetchOutcome = FetchOutcome.SUCCESS,
        codexLastSuccess: Long = atMs
    ): UsageSnapshot {
        val claudeMeters = listOf(
            UsageMeter(
                id = "claude.five_hour",
                title = "Session",
                usedPercent = claudeFive,
                resetsAtEpochMs = atMs + fiveHours,
                windowLengthMs = fiveHours
            ),
            UsageMeter(
                id = "claude.weekly",
                title = "Weekly",
                usedPercent = claudeWeekly,
                resetsAtEpochMs = atMs + sevenDays,
                windowLengthMs = sevenDays
            )
        )
        val codexMeters = listOfNotNull(
            codexFive?.let {
                UsageMeter(
                    id = "openai.five_hour",
                    title = "5-hour",
                    usedPercent = it,
                    resetsAtEpochMs = atMs + fiveHours,
                    windowLengthMs = fiveHours
                )
            }
        )
        return UsageSnapshot(
            fetchedAtEpochMs = atMs,
            providers = listOf(
                ProviderSnapshot(
                    id = ProviderId.CLAUDE.wireName,
                    displayName = ProviderId.CLAUDE.displayName,
                    status = ProviderStatus.OK.name,
                    meters = claudeMeters
                ),
                ProviderSnapshot(
                    id = ProviderId.OPENAI.wireName,
                    displayName = ProviderId.OPENAI.displayName,
                    status = if (codexOutcome == FetchOutcome.SUCCESS) ProviderStatus.OK.name else ProviderStatus.ERROR.name,
                    meters = codexMeters
                )
            ),
            sectionHealth = listOf(
                SectionHealth(
                    sectionId = SoftwareSectionId.CLAUDE.wireName,
                    lastAttemptEpochMs = atMs,
                    lastSuccessEpochMs = atMs,
                    lastOutcome = FetchOutcome.SUCCESS.name
                ),
                SectionHealth(
                    sectionId = SoftwareSectionId.CODEX.wireName,
                    lastAttemptEpochMs = atMs,
                    lastSuccessEpochMs = codexLastSuccess,
                    lastOutcome = codexOutcome.name
                )
            )
        )
    }

    @Test
    fun `extractSamples records only sections with fresh success`() {
        val prev = snapshotAt(t0, claudeFive = 20.0, codexFive = 10.0, codexLastSuccess = t0)
        // Partial refresh: Claude updated at t0+5m, Codex stayed at t0 (failed or untouched).
        val cur = snapshotAt(
            atMs = t0 + 300_000L,
            claudeFive = 28.0,
            codexFive = 10.0,
            codexOutcome = FetchOutcome.NETWORK,
            codexLastSuccess = t0
        )
        val samples = UsageHistory.extractSamples(prev, cur, t0 + 300_000L)
        assertEquals(2, samples.size)
        assertTrue(samples.all { it.sectionId == SoftwareSectionId.CLAUDE.wireName })
        assertEquals(28.0, samples.first { it.meterId == "claude.five_hour" }.usedPercent, 0.001)
    }

    @Test
    fun `extractSamples seeds all successful sections when previous is null`() {
        val cur = snapshotAt(t0, claudeFive = 12.345, codexFive = 50.0)
        val samples = UsageHistory.extractSamples(null, cur, t0)
        assertEquals(3, samples.size)
        assertEquals(12.35, samples.first { it.meterId == "claude.five_hour" }.usedPercent, 0.001)
    }

    @Test
    fun `mergePoints coalesces flat plateaus losslessly and preserves sleep gaps`() {
        val reset = t0 + fiveHours
        fun pt(minOffset: Long, used: Double) = UsageHistoryPoint(
            timestampMs = t0 + minOffset * 60_000L,
            meterId = "claude.five_hour",
            sectionId = "claude",
            title = "Session",
            usedPercent = used,
            resetsAtEpochMs = reset,
            windowLengthMs = fiveHours
        )
        // Flat at 20% for 0, 15, 30, 45 min, then jumps to 35% at 60 min
        var points = UsageHistory.mergePoints(emptyList(), listOf(pt(0, 20.0)), t0)
        points = UsageHistory.mergePoints(points, listOf(pt(15, 20.0)), t0 + 15 * 60_000L)
        points = UsageHistory.mergePoints(points, listOf(pt(30, 20.0)), t0 + 30 * 60_000L)
        points = UsageHistory.mergePoints(points, listOf(pt(45, 20.0)), t0 + 45 * 60_000L)
        points = UsageHistory.mergePoints(points, listOf(pt(60, 35.0)), t0 + 60 * 60_000L)

        // Expect [0m->20, 45m->20, 60m->35]
        assertEquals(3, points.size)
        assertEquals(t0, points[0].timestampMs)
        assertEquals(t0 + 45 * 60_000L, points[1].timestampMs)
        assertEquals(t0 + 60 * 60_000L, points[2].timestampMs)
        assertEquals(35.0, points[2].usedPercent, 0.001)

        // Now add a post-sleep point 3 hours later at 35% -> must NOT coalesce across the >45m gap
        points = UsageHistory.mergePoints(points, listOf(pt(75, 35.0)), t0 + 75 * 60_000L)
        points = UsageHistory.mergePoints(points, listOf(pt(260, 35.0)), t0 + 260 * 60_000L)
        assertEquals(5, points.size)
        assertEquals(t0 + 75 * 60_000L, points[3].timestampMs)
        assertEquals(t0 + 260 * 60_000L, points[4].timestampMs)
    }

    @Test
    fun `mergePoints prunes samples older than 30 days`() {
        val old = UsageHistoryPoint(
            timestampMs = t0 - UsageHistory.MAX_RETENTION_MS - 1_000L,
            meterId = "openai.weekly",
            sectionId = "codex",
            title = "Weekly",
            usedPercent = 80.0
        )
        val fresh = old.copy(timestampMs = t0, usedPercent = 15.0)
        val merged = UsageHistory.mergePoints(listOf(old), listOf(fresh), t0)
        assertEquals(1, merged.size)
        assertEquals(15.0, merged[0].usedPercent, 0.001)
    }

    @Test
    fun `buildSeries filters by window length and anchors left edge`() {
        val now = t0 + 6L * 3_600_000L
        val start = now - UsageHistoryRange.HOURS_6.durationMs
        val points = listOf(
            UsageHistoryPoint(start - 30 * 60_000L, "claude.five_hour", "claude", "Session", 10.0, windowLengthMs = fiveHours),
            UsageHistoryPoint(start + 30 * 60_000L, "claude.five_hour", "claude", "Session", 25.0, windowLengthMs = fiveHours),
            UsageHistoryPoint(start + 60 * 60_000L, "claude.weekly", "claude", "Weekly", 40.0, windowLengthMs = sevenDays)
        )

        val shortOnly = UsageHistory.buildSeries(points, UsageHistoryRange.HOURS_6, UsageHistoryWindowFilter.SHORT, now)
        assertEquals(1, shortOnly.size)
        assertEquals("claude.five_hour", shortOnly[0].meterId)
        assertEquals(2, shortOnly[0].points.size)
        assertEquals(start, shortOnly[0].points[0].timestampMs)

        val longOnly = UsageHistory.buildSeries(points, UsageHistoryRange.HOURS_6, UsageHistoryWindowFilter.LONG, now)
        assertEquals(1, longOnly.size)
        assertEquals("claude.weekly", longOnly[0].meterId)
    }

    @Test
    fun `inspectAt snaps to nearest observation and reports visible models`() {
        val now = t0 + 3_600_000L
        val points = listOf(
            UsageHistoryPoint(t0, "claude.five_hour", "claude", "Session", 15.0, windowLengthMs = fiveHours),
            UsageHistoryPoint(t0 + 1_800_000L, "claude.five_hour", "claude", "Session", 42.0, windowLengthMs = fiveHours),
            UsageHistoryPoint(t0 + 1_800_000L, "openai.five_hour", "codex", "5-hour", 65.0, windowLengthMs = fiveHours)
        )
        val series = UsageHistory.buildSeries(points, UsageHistoryRange.HOURS_6, UsageHistoryWindowFilter.ALL, now)
        val readout = UsageHistory.inspectAt(series, t0 + 1_750_000L, UsageHistoryRange.HOURS_6)
        assertNotNull(readout)
        assertEquals(t0 + 1_800_000L, readout!!.timestampMs)
        assertEquals(2, readout.entries.size)
        assertEquals(65.0, readout.entries.first { it.meterId == "openai.five_hour" }.usedPercent, 0.001)
        assertEquals(42.0, readout.entries.first { it.meterId == "claude.five_hour" }.usedPercent, 0.001)
    }

    @Test
    fun `isResetDrop detects quota resets accurately`() {
        val a = UsageHistoryPoint(t0, "claude.five_hour", "claude", "Session", 95.0, resetsAtEpochMs = t0 + 60_000L)
        val b = UsageHistoryPoint(t0 + 120_000L, "claude.five_hour", "claude", "Session", 0.0, resetsAtEpochMs = t0 + fiveHours)
        assertTrue(UsageHistory.isResetDrop(a, b))
        val c = UsageHistoryPoint(t0 + 120_000L, "claude.five_hour", "claude", "Session", 90.0, resetsAtEpochMs = t0 + 60_000L)
        assertFalse(UsageHistory.isResetDrop(a, c))
    }

    @Test
    fun `displayLabel avoids duplicate service prefix`() {
        assertEquals("Gemini 5-hour", UsageHistory.displayLabel("gemini.gemini-5h", "gemini", "Gemini 5-hour"))
        assertEquals("Claude · Session", UsageHistory.displayLabel("claude.five_hour", "claude", "Session"))
        assertEquals("Codex · Spark · 5-hour", UsageHistory.displayLabel("openai.extra.spark_5h", "codex", "Spark · 5-hour"))
    }
}
