package com.usagewidget.widget

import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SectionHealth
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageMeter
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import androidx.datastore.preferences.core.mutablePreferencesOf
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WidgetGlanceStateTest {
    @Test
    fun roundTripKeepsMetersAndStripsDiagnostics() {
        val snapshot = UsageSnapshot(
            fetchedAtEpochMs = 1_783_000_000_000L,
            providers = listOf(
                ProviderSnapshot(
                    id = "cursor",
                    displayName = "Cursor",
                    status = ProviderStatus.OK.name,
                    meters = listOf(
                        UsageMeter("cursor.models", "Cursor Models", usedPercent = 17.0, remainingPercent = 83.0)
                    ),
                    diagnosticJson = """{"secret":"do-not-store"}"""
                )
            ),
            sectionHealth = listOf(
                SectionHealth(
                    sectionId = "cursor",
                    lastGoodDiagnosticJson = """{"token":"nope"}""",
                    lastGoodMeters = listOf(
                        UsageMeter("cursor.models", "Cursor Models", usedPercent = 17.0, remainingPercent = 83.0)
                    )
                )
            ),
            attemptLog = listOf(
                FetchAttempt.of(
                    atEpochMs = 1_783_000_000_000L,
                    sectionId = SoftwareSectionId.CURSOR,
                    outcome = FetchOutcome.SUCCESS
                )
            )
        )
        val encoded = WidgetGlanceState.encodeSnapshot(snapshot)
        val decoded = WidgetGlanceState.decodeSnapshot(encoded)!!
        assertEquals(1_783_000_000_000L, decoded.fetchedAtEpochMs)
        assertEquals(17.0, decoded.providers.single().meters.single().usedPercent)
        assertEquals(83.0, decoded.providers.single().meters.single().remainingPercent)
        assertNull(decoded.providers.single().diagnosticJson)
        assertNull(decoded.sectionHealth.single().lastGoodDiagnosticJson)
        assertEquals(0, decoded.attemptLog.size)
    }

    @Test
    fun blankJsonIsNull() {
        assertNull(WidgetGlanceState.decodeSnapshot(null))
        assertNull(WidgetGlanceState.decodeSnapshot(""))
        assertNull(WidgetGlanceState.decodeSnapshot("not-json"))
    }

    @Test
    fun updatedAgoLabelUsesLastSuccess() {
        val fetched = 1_783_000_000_000L
        val snapshot = UsageSnapshot(
            fetchedAtEpochMs = fetched,
            providers = emptyList(),
            sectionHealth = listOf(
                SectionHealth(
                    sectionId = "codex",
                    lastAttemptEpochMs = fetched,
                    lastSuccessEpochMs = fetched - 3 * 60_000L,
                    lastOutcome = FetchOutcome.SUCCESS.name,
                    signedIn = true
                )
            )
        )
        val sections = UsageSections.from(snapshot, fetched)
        assertEquals("updated 3m ago", updatedAgoLabel(snapshot, sections, fetched, compact = false))
        assertEquals("3m ago", updatedAgoLabel(snapshot, sections, fetched, compact = true))
        assertTrue(updatedAgoLabel(snapshot, sections, fetched, compact = false).contains("ago"))
    }

    @Test
    fun spinnerStartsWithARefreshAndStopsWhenItEnds() {
        val prefs = mutablePreferencesOf()
        assertFalse(WidgetGlanceState.showsSpinner(WidgetGlanceState.refreshingSince(prefs), 1_000L, false))
        WidgetGlanceState.setRefreshing(prefs, true, 1_000L)
        assertTrue(WidgetGlanceState.showsSpinner(WidgetGlanceState.refreshingSince(prefs), 5_000L, true))
        WidgetGlanceState.setRefreshing(prefs, false, 6_000L)
        assertFalse(WidgetGlanceState.showsSpinner(WidgetGlanceState.refreshingSince(prefs), 6_000L, false))
        assertNull(WidgetGlanceState.expireSpinner(prefs, 6_000L, false))
    }

    @Test
    fun aTapWaitingForItsWorkerSpinsUntilTheOrphanCap() {
        val since = 1_000L
        val cap = WidgetGlanceState.ORPHANED_SPINNER_MAX_MS
        assertTrue(WidgetGlanceState.showsSpinner(since, since + cap - 1, refreshLive = false))
        assertFalse(WidgetGlanceState.showsSpinner(since, since + cap, refreshLive = false))
    }

    @Test
    fun aRunningRefreshKeepsSpinningPastTheOrphanCapButNotPastTheHardCap() {
        val since = 1_000L
        assertTrue(WidgetGlanceState.showsSpinner(since, since + WidgetGlanceState.ORPHANED_SPINNER_MAX_MS, true))
        assertTrue(WidgetGlanceState.showsSpinner(since, since + WidgetGlanceState.SPINNER_MAX_MS - 1, true))
        assertFalse(WidgetGlanceState.showsSpinner(since, since + WidgetGlanceState.SPINNER_MAX_MS, true))
    }

    @Test
    fun aRefreshThatDiedWithItsProcessIsClearedAfterTheOrphanCap() {
        val prefs = mutablePreferencesOf()
        WidgetGlanceState.setRefreshing(prefs, true, 1_000L)
        // Still young: kept, with a re-check due at the orphan cap.
        assertEquals(
            1_000L + WidgetGlanceState.ORPHANED_SPINNER_MAX_MS,
            WidgetGlanceState.expireSpinner(prefs, 30_000L, refreshLive = false)
        )
        assertEquals(1_000L, WidgetGlanceState.refreshingSince(prefs))
        // A fresh process (no live refresh) past the cap clears the stale flag.
        assertNull(WidgetGlanceState.expireSpinner(prefs, 1_000L + WidgetGlanceState.ORPHANED_SPINNER_MAX_MS, false))
        assertEquals(0L, WidgetGlanceState.refreshingSince(prefs))
    }

    @Test
    fun aLiveRefreshIsCheckedAtTheOrphanCapThenAtTheHardCap() {
        val prefs = mutablePreferencesOf()
        WidgetGlanceState.setRefreshing(prefs, true, 1_000L)
        // Its process may still die, so the first check comes at the orphan cap.
        assertEquals(
            1_000L + WidgetGlanceState.ORPHANED_SPINNER_MAX_MS,
            WidgetGlanceState.expireSpinner(prefs, 2_000L, refreshLive = true)
        )
        assertEquals(
            1_000L + WidgetGlanceState.SPINNER_MAX_MS,
            WidgetGlanceState.expireSpinner(prefs, 70_000L, refreshLive = true)
        )
        assertNull(WidgetGlanceState.expireSpinner(prefs, 1_000L + WidgetGlanceState.SPINNER_MAX_MS, true))
        assertEquals(0L, WidgetGlanceState.refreshingSince(prefs))
    }

    @Test
    fun aClockSetBackwardsDoesNotLeaveTheSpinnerStuck() {
        val prefs = mutablePreferencesOf()
        WidgetGlanceState.setRefreshing(prefs, true, 10_000L)
        assertNull(WidgetGlanceState.expireSpinner(prefs, 5_000L, refreshLive = true))
        assertEquals(0L, WidgetGlanceState.refreshingSince(prefs))
    }

    @Test
    fun eachSpinnerChangeMakesTheWidgetRedraw() {
        val prefs = mutablePreferencesOf()
        WidgetGlanceState.setRefreshing(prefs, true, 1_000L)
        val first = prefs[WidgetGlanceState.PUSHED_AT]
        WidgetGlanceState.setRefreshing(prefs, false, 2_000L)
        assertNotEquals(first, prefs[WidgetGlanceState.PUSHED_AT])
    }
}
