package com.usagewidget.domain

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test

class UsageMeterTest {
    private val meter = UsageMeter("test", "Test")

    @Test fun negativeReadingsUseAValidComplementWhenAvailable() {
        val negativeUsed = meter.copy(usedPercent = -5.0, remainingPercent = 82.5)
        assertEquals("18% used", negativeUsed.usedLabel())
        assertEquals("83% left", negativeUsed.remainingLabel())
        val negativeRemaining = meter.copy(usedPercent = 42.0, remainingPercent = -8.0)
        assertEquals("42% used", negativeRemaining.usedLabel())
        assertEquals("58% left", negativeRemaining.remainingLabel())
    }

    @Test fun excessSpendAndSubOneWirePercentKeepTheirMeaning() {
        val excess = meter.copy(usedPercent = 121.7, barKind = MeterBarKind.CAP)
        assertEquals("122% used", excess.usedLabel())
        assertEquals("0% left", excess.remainingLabel())
        val small = meter.copy(usedPercent = 0.71)
        assertEquals("1% used", small.usedLabel())
        assertEquals("99% left", small.remainingLabel())
    }

    @Test fun nonFiniteReadingsDoNotInventAnEmptyBar() {
        val missing = meter.copy(usedPercent = Double.NaN, remainingPercent = Double.POSITIVE_INFINITY)
        assertFalse(missing.hasUsageBar)
        assertNull(missing.usedLabel())
        assertNull(missing.remainingLabel())
    }
}
