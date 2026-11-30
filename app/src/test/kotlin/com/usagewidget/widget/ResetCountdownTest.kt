package com.usagewidget.widget

import com.usagewidget.domain.ResetEmphasis
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ResetCountdownTest {
    @Test fun deadlineKeepsTheSameElapsedTimeBaseBetweenFetches() {
        assertEquals(70_000L, ResetCountdown.elapsedDeadline(120_000L, 60_000L, 10_000L))
        assertEquals(70_000L, ResetCountdown.elapsedDeadline(120_000L, 100_000L, 50_000L))
        assertNull(ResetCountdown.elapsedDeadline(120_000L, 120_000L, 70_000L))
        assertNull(ResetCountdown.elapsedDeadline(120_000L, 125_000L, 75_000L))
    }

    @Test fun nextRebindIsTheEarliestFutureUrgencyChangeOrReset() {
        val reset = ResetEmphasis.RELAXED_AFTER_MS + 10_000L
        val soon = reset - ResetEmphasis.SOON_AFTER_MS
        val near = reset - ResetEmphasis.IMMINENT_AFTER_MS
        assertEquals(10_000L, ResetCountdown.nextTransition(sequenceOf(reset), 0L))
        assertEquals(soon, ResetCountdown.nextTransition(sequenceOf(reset), 10_000L))
        assertEquals(near, ResetCountdown.nextTransition(sequenceOf(reset), soon))
        val earlierReset = soon + 30 * 60_000L
        assertEquals(earlierReset, ResetCountdown.nextTransition(sequenceOf(reset, earlierReset), soon))
        assertEquals(reset, ResetCountdown.nextTransition(sequenceOf(reset), near))
        assertNull(ResetCountdown.nextTransition(sequenceOf(reset), reset))
    }
}
