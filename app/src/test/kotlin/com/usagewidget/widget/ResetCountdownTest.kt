package com.usagewidget.widget

import com.usagewidget.domain.ResetEmphasis
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ResetCountdownTest {
    private val minute = 60_000L
    private val hour = 60 * minute
    private val day = 24 * hour

    @Test fun durationUsesDaysHoursAndMinutesWithNoSeconds() {
        assertEquals("2d 5h", ResetCountdown.remainingLabel(2 * day + 5 * hour + 7 * minute, 0L))
        assertEquals("4h", ResetCountdown.remainingLabel(4 * hour + 15 * minute, 0L))
        assertEquals("2h 15m", ResetCountdown.remainingLabel(2 * hour + 15 * minute + 25_000L, 0L))
        assertEquals("8m", ResetCountdown.remainingLabel(8 * minute + 59_000L, 0L))
        assertEquals("0m", ResetCountdown.remainingLabel(59_999L, 0L))
    }

    @Test fun aCachedDeadlineBecomesDueAndStaysDueWithoutNewQuotaData() {
        val reset = 2 * minute
        assertEquals("2m", ResetCountdown.remainingLabel(reset, 0L))
        assertEquals("1m", ResetCountdown.remainingLabel(reset, 1L))
        assertEquals("0m", ResetCountdown.remainingLabel(reset, reset - 1))
        assertNull(ResetCountdown.remainingLabel(reset, reset))
        assertNull(ResetCountdown.remainingLabel(reset, reset + day))
        assertNull(ResetCountdown.nextLabelChange(reset, reset))
        assertNull(ResetCountdown.nextTransition(sequenceOf(reset), reset + day))
    }

    @Test fun longerCountdownsScheduleOnlyChangesInVisibleUnits() {
        val now = 2000L
        assertEquals(now + 17 * minute + 1, ResetCountdown.nextLabelChange(now + day + 17 * minute, now))
        assertEquals(now + 9 * minute + 1, ResetCountdown.nextLabelChange(now + 4 * hour + 9 * minute, now))
        assertEquals(now + 3_001L, ResetCountdown.nextLabelChange(now + 8 * minute + 3000L, now))
        assertEquals(now + 23_000L, ResetCountdown.nextLabelChange(now + 23_000L, now))
    }

    @Test fun updatesAlsoRespectUrgencyAndTheEarliestOfSeveralDeadlines() {
        val reset = ResetEmphasis.RELAXED_AFTER_MS + 10_000L
        assertEquals(10_000L, ResetCountdown.nextTransition(sequenceOf(reset), 0L))
        assertEquals(10_001L, ResetCountdown.nextTransition(sequenceOf(reset), 10_000L))
        val earlierReset = 22_000L
        assertEquals(earlierReset, ResetCountdown.nextTransition(sequenceOf(reset, earlierReset), 12_000L))
    }
}
