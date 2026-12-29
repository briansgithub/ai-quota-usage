package com.usagewidget.domain

import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDateTime
import java.time.ZoneId
import kotlin.random.Random

class UsableHoursTest {
    private val hour = 3_600_000L
    private val zone = ZoneId.of(NyZone.ID)
    private val overnight = UsableHours(enabled = true, zone = zone)

    private fun ny(month: Int, day: Int, h: Int, min: Int = 0, year: Int = 2026): Long =
        LocalDateTime.of(year, month, day, h, min).atZone(zone).toInstant().toEpochMilli()

    @Test
    fun disabledIsPlainWallClock() {
        val a = ny(12, 7, 0)
        val b = ny(12, 8, 0)
        assertEquals(24 * hour, UsableHours.ALWAYS.usableMs(a, b))
        assertEquals(b - 5 * hour, UsableHours.ALWAYS.startForUsable(b, 5 * hour))
        assertEquals(UsableHours.ALWAYS, UsableHours.of(false))
    }

    @Test
    fun cutsOneToTenAmOutOfEveryDay() {
        assertEquals(15 * hour, overnight.usableMs(ny(12, 7, 0), ny(12, 8, 0)))
        assertEquals(0L, overnight.usableMs(ny(12, 7, 2), ny(12, 7, 9)))
        assertEquals(90 * 60_000L, overnight.usableMs(ny(12, 7, 0, 30), ny(12, 7, 11)))
        assertEquals(-90 * 60_000L, overnight.usableMs(ny(12, 7, 11), ny(12, 7, 0, 30)))
        assertEquals(7 * 15 * hour, overnight.usableMs(ny(12, 7, 10), ny(12, 14, 10)))
    }

    @Test
    fun dstDaysStillHaveFifteenUsableHours() {
        // 2026-03-08: clocks jump 2→3 AM inside the blocked hours; 2026-11-01: 2→1 AM.
        assertEquals(15 * hour, overnight.usableMs(ny(3, 8, 0), ny(3, 9, 0)))
        assertEquals(15 * hour, overnight.usableMs(ny(11, 1, 0), ny(11, 2, 0)))
    }

    @Test
    fun startForUsableSkipsBlockedHoursBackwards() {
        assertEquals(ny(12, 6, 22), overnight.startForUsable(ny(12, 7, 12), 5 * hour))
        assertEquals(ny(12, 7, 0), overnight.startForUsable(ny(12, 7, 5), hour))
        assertEquals(ny(12, 7, 0), overnight.startForUsable(ny(12, 7, 1), hour))
        assertEquals(ny(12, 6, 20), overnight.startForUsable(ny(12, 7, 10), 5 * hour))
    }

    @Test
    fun startForUsableInvertsUsableMs() {
        val random = Random(7)
        repeat(500) {
            val end = ny(12, 1, 0) + random.nextLong(30 * 24 * hour)
            val usable = random.nextLong(1, 100 * hour)
            val start = overnight.startForUsable(end, usable)
            assertEquals(usable, overnight.usableMs(start, end))
        }
    }

    @Test
    fun evenPaceAdvancesOnlyDuringUsableHours() {
        val weekly = UsageMeter(
            "claude.weekly", "Weekly", usedPercent = 10.0, remainingPercent = 90.0,
            windowStartEpochMs = ny(12, 7, 10), resetsAtEpochMs = ny(12, 14, 10)
        )
        // 12 usable hours of 105.
        assertEquals(1200.0 / 105, PaceWindows.expectedUsedPercent(weekly, ny(12, 7, 22), overnight)!!, 1e-6)
        assertEquals(1200.0 / 168, PaceWindows.expectedUsedPercent(weekly, ny(12, 7, 22))!!, 1e-6)
        // The marker holds still overnight.
        val atOne = PaceWindows.expectedUsedPercent(weekly, ny(12, 8, 1), overnight)!!
        assertEquals(atOne, PaceWindows.expectedUsedPercent(weekly, ny(12, 8, 9, 59), overnight)!!, 1e-9)
        assertEquals(1500.0 / 105, atOne, 1e-6)
    }

    @Test
    fun shortWindowsAlwaysUseWallClockEvenWhenStraddlingBlockedHours() {
        // Wholly inside 1-10 AM (3-8 AM) -> wall clock.
        val inside = UsageMeter(
            "claude.five_hour", "5-hour", usedPercent = 10.0, remainingPercent = 90.0,
            windowStartEpochMs = ny(12, 7, 3), resetsAtEpochMs = ny(12, 7, 8)
        )
        assertEquals(50.0, PaceWindows.expectedUsedPercent(inside, ny(12, 7, 5, 30), overnight)!!, 1e-6)

        // Starting inside 1-10 AM and ending after (9 AM-2 PM) -> still wall clock, not frozen at 0% until 10 AM.
        val morning = UsageMeter(
            "gemini.gemini-5h", "Gemini 5-hour", usedPercent = 30.0, remainingPercent = 70.0,
            windowStartEpochMs = ny(12, 29, 9), resetsAtEpochMs = ny(12, 29, 14)
        )
        assertEquals(10.0, PaceWindows.expectedUsedPercent(morning, ny(12, 29, 9, 30), overnight)!!, 1e-6)
        assertEquals(20.0, PaceWindows.expectedUsedPercent(morning, ny(12, 29, 10, 0), overnight)!!, 1e-6)
        assertEquals(25.0, PaceWindows.expectedUsedPercent(morning, ny(12, 29, 10, 15), overnight)!!, 1e-6)

        // Starting before 1 AM and ending after (11 PM-4 AM) -> still wall clock, not frozen at 100% after 1 AM.
        val lateNight = UsageMeter(
            "gemini.gemini-5h", "Gemini 5-hour", usedPercent = 30.0, remainingPercent = 70.0,
            windowStartEpochMs = ny(12, 28, 23), resetsAtEpochMs = ny(12, 29, 4)
        )
        assertEquals(60.0, PaceWindows.expectedUsedPercent(lateNight, ny(12, 29, 2, 0), overnight)!!, 1e-6)
    }

    @Test
    fun slackAndLatestStartsCountOnlyUsableHours() {
        fun plan(hours: UsableHours) = PacingPlanner.planFiveAndWeekly(
            weeklyRemaining = 24.0,
            weeklyResetEpochMs = ny(12, 14, 10),
            fiveHourRemaining = 100.0,
            fiveHourResetEpochMs = null,
            nowMs = ny(12, 13, 10),
            percentPerWindow = 12.0,
            hours = hours
        )
        val wall = plan(UsableHours.ALWAYS)
        assertEquals(14 * hour, wall.slackMs)
        assertEquals(listOf(ny(12, 14, 0), ny(12, 14, 5)), wall.latestStarts)

        val usable = plan(overnight)
        assertEquals(2, usable.extraWindowsNeeded)
        assertEquals(5 * hour, usable.slackMs)
        assertEquals(listOf(ny(12, 13, 15), ny(12, 13, 20)), usable.latestStarts)
        assertEquals(ny(12, 13, 15) - PacingPolicy.COMFORTABLE_LEAD_MS, usable.comfortableStartEpochMs)
    }

    @Test
    fun weeklyOnlyEvenPaceAndSlackUseUsableHours() {
        val result = PacingPlanner.planWeeklyOnly(
            remaining = 50.0,
            resetAtEpochMs = ny(12, 14, 10),
            nowMs = ny(12, 10, 22),
            periodMs = PacingPolicy.GROK_PERIOD_MS,
            sectionId = "grok_bot",
            hours = overnight
        )
        assertEquals(48 * hour, result.slackMs)
        assertEquals(50.0 - 4800.0 / 105, result.wasteGap, 1e-6)
    }

    @Test
    fun alertPreferencesCarryUsableHoursIntoPaceRates() {
        assertEquals(UsableHours.ALWAYS, AlertPreferences().paceRates().usableHours)
        val fromPrefs = AlertPreferences(excludeOvernightHours = true).paceRates().usableHours
        assertEquals(true, fromPrefs.enabled)
        assertEquals(ZoneId.systemDefault(), fromPrefs.zone)
    }

    @Test
    fun blockedHoursFollowTheGivenZone() {
        val tokyo = UsableHours.of(true, ZoneId.of("Asia/Tokyo"))
        val start = LocalDateTime.of(2026, 12, 7, 0, 0).atZone(ZoneId.of("Asia/Tokyo")).toInstant().toEpochMilli()
        // 00:00–03:00 Tokyo: only midnight to 1 AM is usable.
        assertEquals(hour, tokyo.usableMs(start, start + 3 * hour))
    }
}
