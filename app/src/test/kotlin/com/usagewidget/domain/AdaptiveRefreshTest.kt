package com.usagewidget.domain

import com.usagewidget.data.LedgerRow
import com.usagewidget.data.PromptLedger
import com.usagewidget.providers.allmodels.AllmodelsMeterIds
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

/** Same cases as the Windows AdaptiveRefreshTest. */
class AdaptiveRefreshTest {
    private val sec = 1_000L
    private val min = 60_000L
    private val t0 = 1_800_000_000_000L

    private fun claude(fiveHourUsed: Double, reset: Long = t0 + 3 * 3_600_000L) = ProviderSnapshot(
        id = ProviderId.CLAUDE.wireName,
        displayName = "Claude",
        status = ProviderStatus.OK.name,
        meters = listOf(
            UsageMeter("five_hour", "5-hour", usedPercent = fiveHourUsed, resetsAtEpochMs = reset),
            UsageMeter("seven_day", "Weekly", usedPercent = 10.0, resetsAtEpochMs = t0 + 5 * 86_400_000L)
        )
    )

    private fun allmodels(usedPct: Double, title: String) = ProviderSnapshot(
        id = ProviderId.ALLMODELS.wireName,
        displayName = "Allmodels",
        status = ProviderStatus.OK.name,
        meters = listOf(
            UsageMeter(AllmodelsMeterIds.CREDITS, title, usedPercent = usedPct, remainingPercent = 100.0 - usedPct, barKind = MeterBarKind.CAP)
        )
    )

    private fun fetched(c: ProviderCadence, rise: Double, at: Long) =
        AdaptiveRefresh.afterFetch(c, rise, FetchOutcome.SUCCESS, null, at)

    private fun assertNear(expected: Long, actual: Long, tolerance: Long = 1_000L) =
        assertTrue("expected ~$expected, was $actual", kotlin.math.abs(expected - actual) <= tolerance)

    @Test
    fun idleBaselinesMatchPerProviderWebpageProfiles() {
        val c = fetched(ProviderCadence(), 0.0, t0)
        assertEquals(CadenceMode.IDLE, AdaptiveRefresh.modeOf(c, t0))
        assertEquals(5 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, t0))
        assertEquals(6 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.GEMINI, c, t0))
        assertEquals(5 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.ALLMODELS, c, t0))
        assertEquals(6 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CURSOR, c, t0))
        assertEquals(6 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.GEMINI_WEB, c, t0))
        assertEquals(10 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, t0))
    }

    @Test
    fun jitterStaysWithinTwentyPercentPlusProportionalOffsetAndRespectsMinGap() {
        assertEquals(8 * min, AdaptiveRefresh.jittered(10 * min, 0.0, 0.0, AdaptiveRefresh.CLAUDE_PROFILE.minGapMs))
        assertNear(12 * min + 15_000, AdaptiveRefresh.jittered(10 * min, 0.9999999999, 0.9999999999, AdaptiveRefresh.CLAUDE_PROFILE.minGapMs))
        assertEquals(10 * min, AdaptiveRefresh.jittered(10 * min, 0.5, 0.0, AdaptiveRefresh.CLAUDE_PROFILE.minGapMs))

        assertEquals(25 * sec, AdaptiveRefresh.jittered(AdaptiveRefresh.OPEN_AI_PROFILE.floorMs, 0.0, 0.0, AdaptiveRefresh.OPEN_AI_PROFILE.minGapMs))
        assertTrue(AdaptiveRefresh.jittered(AdaptiveRefresh.OPEN_AI_PROFILE.floorMs, 0.9999999999, 0.9999999999, AdaptiveRefresh.OPEN_AI_PROFILE.minGapMs) in (43 * sec)..43_500L)
        assertEquals(25 * sec, AdaptiveRefresh.jittered(10 * sec, 0.0, 0.0, AdaptiveRefresh.OPEN_AI_PROFILE.minGapMs))

        val random = Random(7)
        val seen = (0 until 200).map {
            AdaptiveRefresh.schedule(ProviderId.CLAUDE, ProviderCadence(lastFetchMs = t0), t0, random).nextDueMs - t0
        }
        assertTrue(seen.all { it in (8 * min)..(12 * min + 15_000) })
        assertTrue(seen.distinct().size > 150)
    }

    @Test
    fun agentActivityWakesIdleAndPullsInSlowActiveWithoutOverridingFailureBackoff() {
        val random = Random(1)
        val c = AdaptiveRefresh.schedule(ProviderId.OPENAI, fetched(ProviderCadence(), 0.0, t0), t0, random)
        assertTrue(c.nextDueMs >= t0 + 4 * min)

        val at = t0 + 2 * min
        val woke = AdaptiveRefresh.onActivity(ProviderId.OPENAI, c, at, at, random)
        assertEquals(CadenceMode.WARM, AdaptiveRefresh.modeOf(woke, at))
        assertTrue(woke.nextDueMs - at in 10_000L..20_000L)
        assertEquals(AdaptiveRefresh.OPEN_AI_PROFILE.warmMs, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, woke, at))

        val slowWarm = woke.copy(nextDueMs = at + 3 * min)
        val pulled = AdaptiveRefresh.onActivity(ProviderId.OPENAI, slowWarm, at + 5_000, at + 5_000, random)
        assertTrue(pulled.nextDueMs < slowWarm.nextDueMs)
        assertTrue(pulled.nextDueMs >= at + 5_000 + AdaptiveRefresh.OPEN_AI_PROFILE.minGapMs)

        val alreadySoon = woke.copy(nextDueMs = at + 15_000)
        val untouched = AdaptiveRefresh.onActivity(ProviderId.OPENAI, alreadySoon, at + 10_000, at + 10_000, random)
        assertEquals(at + 15_000, untouched.nextDueMs)

        val justFetched = AdaptiveRefresh.onActivity(ProviderId.OPENAI, c, t0 + 5_000, t0 + 5_000, random)
        assertTrue(justFetched.nextDueMs >= t0 + AdaptiveRefresh.OPEN_AI_PROFILE.floorMs)

        val limited = AdaptiveRefresh.schedule(
            ProviderId.CLAUDE,
            AdaptiveRefresh.afterFetch(ProviderCadence(), 0.0, FetchOutcome.HTTP, 429, t0),
            t0,
            random
        )
        val limitedAfter = AdaptiveRefresh.onActivity(ProviderId.CLAUDE, limited, t0 + 30_000, t0 + 30_000, random)
        assertEquals(limited.nextDueMs, limitedAfter.nextDueMs)
    }

    @Test
    fun whileBarsMoveItChecksAboutOncePerStepWithinProviderBounds() {
        var c = fetched(ProviderCadence(), 0.0, t0)
        c = fetched(c, 1.0, t0 + 2 * min)
        assertEquals(CadenceMode.ACTIVE, AdaptiveRefresh.modeOf(c, t0 + 2 * min))
        assertNear(2 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, t0 + 2 * min))

        c = fetched(c, 3.0, t0 + 4 * min)
        assertEquals(1.0, c.percentPerMin, 0.001)
        assertNear(60 * sec, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, t0 + 4 * min))

        val fast = fetched(fetched(ProviderCadence(), 0.0, t0), 10.0, t0 + 1 * min)
        assertEquals(30 * sec, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, fast, t0 + 1 * min))
        assertEquals(60 * sec, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, fast, t0 + 1 * min))

        val slow = fetched(fetched(ProviderCadence(), 0.0, t0), 1.0, t0 + 14 * min)
        assertEquals(2 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, slow, t0 + 14 * min))
        assertEquals(3 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, slow, t0 + 14 * min))
    }

    @Test
    fun itBacksOffAsTheBarsStopMoving() {
        var c = fetched(fetched(ProviderCadence(), 0.0, t0), 4.0, t0 + 2 * min)
        assertEquals(30 * sec, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, t0 + 2 * min))
        assertEquals(60 * sec, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, t0 + 2 * min))

        c = fetched(c, 0.0, t0 + 4 * min)
        assertNear(2 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, t0 + 4 * min))

        val quiet = t0 + 2 * min
        assertEquals(CadenceMode.IDLE, AdaptiveRefresh.modeOf(c, quiet + 16 * min))
        assertEquals(5 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, quiet + 16 * min))
        assertEquals(8 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, quiet + 45 * min))
        assertEquals(10 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.CLAUDE, c, quiet + 61 * min))

        assertEquals(2 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, quiet + 16 * min))
        assertEquals(4 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, quiet + 45 * min))
        assertEquals(5 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, quiet + 61 * min))

        val later = quiet + 120 * min
        c = fetched(c.copy(lastFetchMs = later - 5 * min), 1.0, later)
        assertEquals(0.2, c.percentPerMin, 0.001)
    }

    @Test
    fun failuresBackOffAndRateLimitsStartLonger() {
        var c = fetched(ProviderCadence(), 0.0, t0)
        for (minutes in listOf(5L, 10L, 20L, 30L, 30L)) {
            c = AdaptiveRefresh.afterFetch(c, 0.0, FetchOutcome.TIMEOUT, null, t0)
            assertEquals(CadenceMode.FAILING, AdaptiveRefresh.modeOf(c, t0))
            assertEquals(minutes * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, c, t0))
        }

        var limited = AdaptiveRefresh.afterFetch(ProviderCadence(), 0.0, FetchOutcome.HTTP, 429, t0)
        assertEquals(15 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, limited, t0))
        limited = AdaptiveRefresh.afterFetch(limited, 0.0, FetchOutcome.HTTP, 429, t0)
        assertEquals(30 * min, AdaptiveRefresh.baseIntervalMs(ProviderId.OPENAI, limited, t0))

        val ok = fetched(limited, 0.0, t0 + min)
        assertEquals(0, ok.failureStreak)
        assertFalse(ok.rateLimited)
    }

    @Test
    fun barRiseDetectsVisiblePercentTicksAndCapBarSpendWhileIgnoringResets() {
        assertEquals(3.0, AdaptiveRefresh.barRise(claude(20.0), claude(23.0)), 0.0)
        assertTrue(AdaptiveRefresh.barRise(claude(20.4), claude(20.6)) >= AdaptiveRefresh.MIN_RISE_PERCENT)
        assertTrue(AdaptiveRefresh.barRise(claude(20.1), claude(20.2)) < AdaptiveRefresh.MIN_RISE_PERCENT)
        assertTrue(AdaptiveRefresh.barRise(allmodels(1.0, "$0.50 / $50.00"), allmodels(1.1, "$0.55 / $50.00")) >= AdaptiveRefresh.STEP_PERCENT)
        assertEquals(0.0, AdaptiveRefresh.barRise(claude(40.0), claude(2.0)), 0.0)
        assertEquals(0.0, AdaptiveRefresh.barRise(claude(20.0), claude(23.0, reset = t0 + 8 * 3_600_000L)), 0.0)
        assertEquals(0.0, AdaptiveRefresh.barRise(null, claude(23.0)), 0.0)
    }

    @Test
    fun roundsScheduleOnlyTheFetchedProvidersAndFormatSubMinuteIntervals() {
        val before = UsageSnapshot.empty(t0).copy(providers = listOf(claude(20.0)))
        val health = SectionHealth(SoftwareSectionId.CLAUDE.wireName, lastAttemptEpochMs = t0 + min, lastOutcome = FetchOutcome.SUCCESS.name)
        val after = before.copy(providers = listOf(claude(22.0)), sectionHealth = listOf(health))
        val cadence = mapOf(
            ProviderId.CLAUDE to ProviderCadence(lastFetchMs = t0 - min),
            ProviderId.OPENAI to ProviderCadence(lastFetchMs = t0 - min, lastActivityMs = t0 + min, nextDueMs = 42)
        )
        val out = AdaptiveRefresh.afterRound(cadence, before, after, listOf(ProviderId.CLAUDE, ProviderId.GEMINI), t0, t0 + min, Random(3))

        assertEquals(CadenceMode.ACTIVE, AdaptiveRefresh.modeOf(out.getValue(ProviderId.CLAUDE), t0 + min))
        assertEquals(1.0, out.getValue(ProviderId.CLAUDE).percentPerMin, 0.001)
        assertEquals(42L, out.getValue(ProviderId.OPENAI).nextDueMs)
        assertEquals(1, out.getValue(ProviderId.GEMINI).failureStreak)

        assertEquals("Checking often: Codex ~45s, Claude ~1m", AdaptiveRefresh.describe(out, t0 + min))
        assertEquals("30s", AdaptiveRefresh.formatInterval(30 * sec))
        assertEquals("1.5m", AdaptiveRefresh.formatInterval(90 * sec))
        assertNull(AdaptiveRefresh.describe(mapOf(ProviderId.CURSOR to ProviderCadence()), t0))
    }

    @Test
    fun hubPromptsMapToTheProviderWhoseQuotaTheySpend() {
        val rows = listOf(
            LedgerRow("a", 1_800_000_000.0, "bigboy", "claude", "{}"),
            LedgerRow("b", 1_800_000_100.5, "machine1", "claude", "{}"),
            LedgerRow("c", 1_800_000_050.0, "bigboy", "codex", "{}"),
            LedgerRow("d", 1_800_000_060.0, "bigboy", "antigravity", "{}"),
            LedgerRow("e", 1_800_000_900.0, "bigboy", "dispatch", "{}"),
            LedgerRow("f", 1_800_000_900.0, "bigboy", null, "{}")
        )
        assertEquals(
            mapOf(
                ProviderId.CLAUDE to 1_800_000_100_500L,
                ProviderId.OPENAI to 1_800_000_050_000L,
                ProviderId.GEMINI to 1_800_000_060_000L
            ),
            PromptLedger.latestBySource(rows)
        )
    }
}
