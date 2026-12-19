package com.usagewidget.widget

import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.FetchAttempt
import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.ManualResetCredit
import com.usagewidget.domain.ManualResets
import com.usagewidget.domain.MeterBarKind
import com.usagewidget.domain.MeterIds
import com.usagewidget.domain.PaceRates
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderResult
import com.usagewidget.domain.ProviderSnapshot
import com.usagewidget.domain.SnapshotMerger
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.SoftwareSection
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageMeter
import com.usagewidget.domain.UsageRemaining
import com.usagewidget.domain.UsageSnapshot
import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class WidgetRowsTest {
    private fun meter(id: String, title: String, reset: Long) = UsageMeter(
        id = id, title = title, usedPercent = 40.0, resetsAtEpochMs = reset
    )

    @Test fun groupedWindowAppearsOnce() {
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(meter("openai.weekly", "Weekly", 1000))
        )
        val rows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        assertEquals(listOf(HEADING_LONG_LIMITS), rows.filterIsInstance<WidgetRow.Heading>().filter { !it.software }.map { it.title })
        val brandHeading = rows.filterIsInstance<WidgetRow.Heading>().single { it.software }
        assertEquals(SoftwareSectionId.CODEX, brandHeading.section)
        assertEquals(WidgetStatusIcon.NONE, brandHeading.statusIcon)
        assertEquals(false, brandHeading.showStatusIcon)
        val bar = rows.filterIsInstance<WidgetRow.Meter>().single()
        assertEquals(SoftwareSectionId.CODEX, bar.section)
        assertEquals("", bar.title)
        assertEquals(WidgetStatusIcon.NONE, bar.statusIcon)
        assertTrue(bar.statusFirst)
        assertEquals(false, bar.showStatusIcon)
        assertEquals(false, bar.showBrandIcon)
        assertEquals(1000L, rows.filterIsInstance<WidgetRow.Reset>().single().at)
    }

    @Test fun spentFiveHourShowsSoftwareAndResetWithoutBar() {
        val fiveHour = 5L * 3_600_000
        val spent = UsageMeter(
            id = "openai.five_hour", title = "5-hour", resetsAtEpochMs = 1000,
            windowLengthMs = fiveHour, spentShortWindow = true
        )
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(spent, meter("openai.weekly", "Weekly", 5000).copy(windowLengthMs = 7 * 24 * 3_600_000L))
        )
        val rows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        val five = rows.indexOfFirst { it is WidgetRow.Heading && !it.software && it.title == HEADING_FIVE_HOUR_LIMITS }
        assertTrue(five >= 0)
        assertEquals(
            WidgetRow.Heading("", software = true, section = SoftwareSectionId.CODEX, accessibilityLabel = "Codex", statusFirst = true),
            rows[five + 1]
        )
        assertEquals(WidgetRow.Reset(1000, indented = true), rows[five + 2])
        val weeklyBar = rows.filterIsInstance<WidgetRow.Meter>().single()
        assertEquals(SoftwareSectionId.CODEX, weeklyBar.section)
        assertEquals("", weeklyBar.title)
    }

    @Test fun keepResetTimesShowsResetOfSpentCursorPoolWithoutDuplicatingPlanRow() {
        val section = SoftwareSection(
            SoftwareSectionId.CURSOR, ProviderId.CURSOR, ProviderStatus.OK,
            meters = listOf(
                UsageMeter(id = "cursor.models", title = "Models", usedPercent = 100.0, remainingPercent = 0.0, resetsAtEpochMs = 5000),
                UsageMeter(id = "cursor.other", title = "Other models", usedPercent = 100.0, remainingPercent = 0.0, resetsAtEpochMs = 5000),
                UsageMeter(id = "cursor.plan_reset", title = "Plan reset", resetsAtEpochMs = 5000)
            )
        )
        val hidden = UsageRemaining.apply(listOf(section), enabled = true, dropSpentCards = true)
        assertEquals(emptyList<WidgetRow.Reset>(), widgetRows(hidden, nowMs = 0).filterIsInstance<WidgetRow.Reset>())

        val kept = UsageRemaining.apply(listOf(section), enabled = true, dropSpentCards = true, keepResetTimes = true)
        val rows = widgetRows(kept, nowMs = 0)
        assertEquals(emptyList<WidgetRow.Meter>(), rows.filterIsInstance<WidgetRow.Meter>())
        assertEquals(listOf(5000L, 5000L), rows.filterIsInstance<WidgetRow.Reset>().map { it.at })
        assertEquals(
            WidgetRow.Heading("", software = true, section = SoftwareSectionId.CURSOR, accessibilityLabel = "Cursor"),
            rows.first()
        )
    }

    @Test fun identicalResetsShareOneCaptionWithinGemini() {
        val section = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(
                meter("gemini.gemini-5h", "Gemini 5-hour", 1000),
                meter("gemini.3p-5h", "Third-party 5-hour", 1000),
                meter("gemini.gemini-weekly", "Gemini weekly", 2000)
            )
        )
        val rows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        val thirdParty = rows.filterIsInstance<WidgetRow.Meter>().single { it.meter.id == "gemini.3p-5h" }
        assertEquals(true, thirdParty.indented)
        assertEquals(SoftwareSectionId.GEMINI, thirdParty.section)
        assertEquals("", thirdParty.title)
        assertTrue(thirdParty.isOtherPool)
        assertEquals("3rd-party models (Claude / GPT)", thirdParty.otherTooltip)
        assertEquals(WidgetStatusIcon.NONE, thirdParty.statusIcon)
        assertEquals(false, thirdParty.showStatusIcon)
        assertEquals(false, thirdParty.showBrandIcon)
        val shortHeading = rows.indexOfFirst { it is WidgetRow.Heading && it.title == HEADING_FIVE_HOUR_LIMITS }
        val brandHeading = rows[shortHeading + 1] as WidgetRow.Heading
        assertTrue(brandHeading.software)
        assertEquals(SoftwareSectionId.GEMINI, brandHeading.section)
        assertEquals(false, brandHeading.showStatusIcon)
        val googleBar = rows[shortHeading + 2] as WidgetRow.Meter
        assertEquals("", googleBar.title)
        assertEquals(WidgetStatusIcon.NONE, googleBar.statusIcon)
        assertEquals(false, googleBar.showStatusIcon)
        assertEquals(false, googleBar.showBrandIcon)
        assertEquals(thirdParty, rows[shortHeading + 3])
        assertEquals(listOf(2000L, 1000L), rows.filterIsInstance<WidgetRow.Reset>().map { it.at })

        val thirdPartyOnly = section.copy(meters = listOf(thirdParty.meter))
        val singleRows = widgetRows(listOf(thirdPartyOnly), nowMs = 0, groupByLimit = true)
        assertEquals(HEADING_FIVE_HOUR_LIMITS, (singleRows[0] as WidgetRow.Heading).title)
        val singleBrand = singleRows[1] as WidgetRow.Heading
        assertTrue(singleBrand.software)
        assertEquals(SoftwareSectionId.GEMINI, singleBrand.section)
        val singleBar = singleRows[2] as WidgetRow.Meter
        assertEquals(SoftwareSectionId.GEMINI, singleBar.section)
        assertEquals("", singleBar.title)
        assertTrue(singleBar.isOtherPool)
        assertEquals(false, singleBar.showBrandIcon)
        assertEquals(false, singleBar.showStatusIcon)
        assertEquals(WidgetStatusIcon.NONE, singleBar.statusIcon)
    }

    @Test fun thirdPartyBarKeepsItsGeminiSectionWhenPaceSeparatesItFromGoogle() {
        val hour = 3_600_000L
        val now = 100 * hour
        val reset = now + 2 * hour
        val gemini = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(
                meter("gemini.gemini-5h", "Gemini 5-hour", reset).copy(usedPercent = 90.0),
                meter("gemini.3p-5h", "Third-party 5-hour", reset).copy(usedPercent = 15.0)
            )
        )
        val codex = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(meter("openai.five_hour", "5-hour", reset))
        )
        val rows = widgetRows(listOf(gemini, codex), nowMs = now, groupByLimit = true)
        val bars = rows.filterIsInstance<WidgetRow.Meter>()
        assertEquals(listOf("gemini.3p-5h", "openai.five_hour", "gemini.gemini-5h"), bars.map { it.meter.id })
        assertEquals(listOf(HEADING_FIVE_HOUR_LIMITS), rows.filterIsInstance<WidgetRow.Heading>().filter { !it.software }.map { it.title })
        assertEquals(
            listOf(SoftwareSectionId.GEMINI, SoftwareSectionId.CODEX, SoftwareSectionId.GEMINI),
            rows.filterIsInstance<WidgetRow.Heading>().filter { it.software }.map { it.section }
        )
        assertEquals(SoftwareSectionId.GEMINI, bars.first().section)
        assertEquals("", bars.first().title)
        assertTrue(bars.first().isOtherPool)
        assertEquals(listOf(false, false, false), bars.map { it.showStatusIcon })
        assertEquals(listOf(false, false, false), bars.map { it.showBrandIcon })
        assertEquals(WidgetStatusIcon.NONE, bars.first().statusIcon)
    }

    @Test fun manualResetCreditsAppearOnWeeklyCaptionInBothLayouts() {
        val expiry = Instant.parse("2026-11-12T02:00:00Z").toEpochMilli()
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(
                meter("openai.weekly", "Weekly", 1000),
                meter("openai.five_hour", "5-hour", 2000)
            ),
            manualResets = ManualResets(2, List(2) { ManualResetCredit(expiresAtEpochMs = expiry) })
        )
        for (grouped in listOf(false, true)) {
            val captions = widgetRows(listOf(section), nowMs = 0, groupByLimit = grouped)
                .filterIsInstance<WidgetRow.Reset>()
            assertEquals(listOf(1000L, 2000L), captions.map { it.at })
            assertEquals(listOf("[2] 11/11, 11/11", null), captions.map { it.credits })
        }
    }

    @Test fun creditsFollowTheSharedCaptionEvenIfAnotherMeterEndsTheRun() {
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(
                meter("openai.weekly", "Weekly", 1000),
                meter("openai.code_review", "Review", 1000),
                meter("openai.five_hour", "5-hour", 2000)
            ),
            manualResets = ManualResets(2)
        )
        val rows = widgetRows(listOf(section), nowMs = 0)
        val captions = rows.filterIsInstance<WidgetRow.Reset>()
        assertEquals(listOf(1000L, 2000L), captions.map { it.at })
        assertEquals(listOf("[2]", null), captions.map { it.credits })
        val reviewBar = rows[rows.indexOf(captions.first()) - 1] as WidgetRow.Meter
        assertEquals("Review", reviewBar.title)
        assertEquals(WidgetStatusIcon.LONG_CALENDAR, reviewBar.statusIcon)
    }

    @Test fun creditsUseVisibleSessionWhenWeeklyResetIsUnavailable() {
        val weekly = meter("openai.weekly", "Weekly", 1000).copy(resetsAtEpochMs = null)
        val session = UsageMeter(
            id = "openai.five_hour", title = "5-hour", resetsAtEpochMs = 2000, spentShortWindow = true
        )
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(weekly, session), manualResets = ManualResets(1)
        )
        val rows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        assertEquals(WidgetRow.Reset(2000, indented = true, credits = "[1]"), rows.filterIsInstance<WidgetRow.Reset>().single())
        val noReset = widgetRows(listOf(section.copy(meters = listOf(weekly))), nowMs = 0)
        assertEquals(
            WidgetRow.Heading("[1]", software = true, section = SoftwareSectionId.CODEX, accessibilityLabel = "Codex · [1]"),
            noReset.first()
        )
    }

    @Test fun slackAppliesToWeeklyBarAndUsesTheHiddenSession() {
        val hour = 3_600_000L
        val weekly = meter("openai.weekly", "Weekly", 40 * hour)
        val session = meter("openai.five_hour", "5-hour", 3 * hour)
        val section = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK, meters = listOf(weekly, session)
        )
        val allRows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        assertEquals(listOf(12 * hour, null), allRows.filterIsInstance<WidgetRow.Meter>().map { it.slackMs })
        val filtered = section.copy(meters = listOf(weekly))
        val rows = widgetRows(listOf(filtered), nowMs = 0, pacingSections = listOf(section))
        val weeklyRow = rows.filterIsInstance<WidgetRow.Meter>().single()
        assertEquals(12 * hour, weeklyRow.slackMs)
        assertEquals(6, weeklyRow.windowsNeeded)
        assertEquals(
            "6 windows · 12h slack",
            com.usagewidget.domain.PacingPlanner.formatSlackWithWindows(weeklyRow.slackMs!!, weeklyRow.windowsNeeded)
        )
    }

    @Test fun thePreviewAndWidgetRowsUseBothOnDemandTogglesAndPerBarVisibility() {
        val cursorCap = "cursor.on_demand"
        val grokCap = MeterIds.GROK_ON_DEMAND
        val snapshot = UsageSnapshot(
            fetchedAtEpochMs = 1,
            providers = listOf(
                ProviderSnapshot("cursor", "Cursor", "OK", meters = listOf(
                    UsageMeter("cursor.models", "Models", usedPercent = 20.0),
                    UsageMeter(MeterIds.GROK, "Weekly", usedPercent = 30.0),
                    UsageMeter(cursorCap, "Cursor on-demand", usedPercent = 40.0, barKind = MeterBarKind.CAP),
                    UsageMeter(grokCap, "Grok Bot on-demand", usedPercent = 50.0, barKind = MeterBarKind.CAP)
                ))
            )
        )

        fun visibleCaps(preferences: DisplayPreferences) =
            widgetRowsFor(snapshot, preferences, PaceRates(), nowMs = 1)
                .filterIsInstance<WidgetRow.Meter>()
                .map { it.meter }
                .filter { it.isCapBar }
                .map { it.id }

        val display = DisplayPreferences(onlyUsageRemaining = true)
        assertEquals(listOf(cursorCap, grokCap), visibleCaps(display))
        assertEquals(listOf(grokCap), visibleCaps(display.copy(showCursorOnDemand = false)))
        assertEquals(listOf(cursorCap), visibleCaps(display.copy(showGrokOnDemand = false)))
        assertEquals(emptyList<String>(), visibleCaps(display.copy(
            showCursorOnDemand = false, hiddenWidgetBars = setOf(grokCap)
        )))
    }

    @Test fun cachedPercentagesStayNonnegativeAfterANetworkFailure() {
        val fetched = Instant.parse("2026-11-30T18:00:00Z").toEpochMilli()
        val first = meter("openai.five_hour", "5-hour", fetched + 3_600_000).copy(usedPercent = -5.0)
        val second = meter("openai.weekly", "Weekly", fetched + 604_800_000).copy(
            usedPercent = null, remainingPercent = -2.0
        )
        val original = UsageSnapshot(
            fetchedAtEpochMs = fetched,
            providers = listOf(ProviderSnapshot("openai", "Codex", "OK", meters = listOf(first, second)))
        )
        val cached = requireNotNull(WidgetGlanceState.decodeSnapshot(WidgetGlanceState.encodeSnapshot(original)))
        val current = fetched + 900_000
        val failure = ProviderResult.Failure(
            "Offline", attempts = listOf(FetchAttempt.of(current, SoftwareSectionId.CODEX, FetchOutcome.NETWORK))
        )
        val failed = SnapshotMerger.merge(
            cached, listOf(SnapshotMerger.ProviderRound(ProviderId.OPENAI, failure, signedIn = true)), current
        )

        val rows = widgetRowsFor(failed, DisplayPreferences(), PaceRates(), current)
            .filterIsInstance<WidgetRow.Meter>()
        assertEquals(listOf("0% used", "100% used"), rows.map { it.meter.usedLabel() })
        assertEquals(listOf("100% left", "0% left"), rows.map { it.meter.remainingLabel() })
        assertTrue(rows.all { it.stale })
        assertEquals(listOf(first, second), failed.health(SoftwareSectionId.CODEX).lastGoodMeters)
    }

    @Test fun distinctPlanResetIsVisibleEvenWithoutBars() {
        val section = SoftwareSection(
            SoftwareSectionId.CURSOR, ProviderId.CURSOR, ProviderStatus.OK,
            meters = listOf(UsageMeter(id = "cursor.plan_reset", title = "Plan reset", resetsAtEpochMs = 3000))
        )
        val rows = widgetRows(listOf(section), nowMs = 0, groupByLimit = true)
        assertEquals(
            listOf(
                WidgetRow.Heading("", software = true, section = SoftwareSectionId.CURSOR, accessibilityLabel = "Cursor", statusFirst = true),
                WidgetRow.Reset(3000, "Plan", indented = true)
            ),
            rows
        )
    }

    @Test fun geminiReauthNoticeBecomesATappableSignInRowOnlyWhileItApplies() {
        fun gemini(notice: String?) = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(meter("gemini.3p-weekly", "Third-party weekly", 1000)),
            notice = notice
        )
        val withNotice = widgetRows(listOf(gemini("Sign in again for Gemini's own bars")), nowMs = 0)
        val row = withNotice.filterIsInstance<WidgetRow.SignIn>().single()
        assertEquals("Sign in again for Gemini's own bars", row.title)
        assertEquals("gemini", row.providerId)
        assertTrue(!row.withSuffix)
        assertTrue(widgetRows(listOf(gemini(null)), nowMs = 0).none { it is WidgetRow.SignIn })
    }

    @Test fun geminiWeeklyBarsShowLearnedFiveHourWindowsAndSlack() {
        val hour = 3_600_000L
        val section = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(
                UsageMeter("gemini.gemini-5h", "Gemini 5-hour", usedPercent = 0.0, remainingPercent = 100.0, resetsAtEpochMs = 5 * hour),
                UsageMeter("gemini.gemini-weekly", "Gemini weekly", usedPercent = 40.0, remainingPercent = 60.0, resetsAtEpochMs = 40 * hour),
                UsageMeter("gemini.3p-5h", "Third-party 5-hour", usedPercent = 0.0, remainingPercent = 100.0, resetsAtEpochMs = 5 * hour),
                UsageMeter("gemini.3p-weekly", "Third-party weekly", usedPercent = 60.0, remainingPercent = 40.0, resetsAtEpochMs = 40 * hour)
            )
        )
        val rates = PaceRates(12.0, mapOf("gemini:main" to 20.0, "gemini:3p" to 10.0))
        val rows = widgetRows(listOf(section), nowMs = 0, rates = rates).filterIsInstance<WidgetRow.Meter>()
        val googleWeekly = rows.single { it.meter.id == "gemini.gemini-weekly" }
        val thirdPartyWeekly = rows.single { it.meter.id == "gemini.3p-weekly" }
        // 60% / 20% = 3 windows -> 40h - 15h = 25h slack
        assertEquals(3, googleWeekly.windowsNeeded)
        assertEquals(25 * hour, googleWeekly.slackMs)
        // 40% / 10% = 4 windows -> 40h - 20h = 20h slack
        assertEquals(4, thirdPartyWeekly.windowsNeeded)
        assertEquals(20 * hour, thirdPartyWeekly.slackMs)
    }

    @Test fun activeFiveHourShowsResetAndGroupedModeOmitsStatusIcons() {
        val hour = 3_600_000L
        val now = 100 * hour
        val activeClaude = SoftwareSection(
            SoftwareSectionId.CLAUDE, ProviderId.CLAUDE, ProviderStatus.OK,
            meters = listOf(UsageMeter("claude.five_hour", "Session", usedPercent = 15.0, resetsAtEpochMs = now + 2 * hour))
        )
        val idleAntigravity = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(UsageMeter("gemini.gemini-5h", "Gemini 5-hour", usedPercent = 0.0, resetsAtEpochMs = null))
        )
        val idleCodex = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(UsageMeter("openai.five_hour", "5-hour", usedPercent = 0.0, resetsAtEpochMs = now + 5 * hour))
        )
        val expiredGeminiWeb = SoftwareSection(
            SoftwareSectionId.GEMINI_WEB, ProviderId.GEMINI_WEB, ProviderStatus.OK,
            meters = listOf(UsageMeter("gemini_web.five_hour", "5-hour", usedPercent = 25.0, resetsAtEpochMs = now - 1000))
        )

        val allIdle = widgetRows(listOf(idleAntigravity, idleCodex, expiredGeminiWeb), nowMs = now, groupByLimit = true)
        assertEquals(listOf(HEADING_FIVE_HOUR_LIMITS), allIdle.filterIsInstance<WidgetRow.Heading>().filter { !it.software }.map { it.title })
        assertTrue(allIdle.filterIsInstance<WidgetRow.Meter>().all { it.statusIcon == WidgetStatusIcon.NONE && !it.showStatusIcon && it.title.isEmpty() })
        assertEquals(emptyList<WidgetRow.Reset>(), allIdle.filterIsInstance<WidgetRow.Reset>())

        val mixed = widgetRows(listOf(activeClaude, idleAntigravity, idleCodex), nowMs = now, groupByLimit = true)
        assertEquals(listOf(HEADING_FIVE_HOUR_LIMITS), mixed.filterIsInstance<WidgetRow.Heading>().filter { !it.software }.map { it.title })
        val mixedBars = mixed.filterIsInstance<WidgetRow.Meter>()
        // Active sorts before idle, no status icons in grouped mode, and only active emits a reset row.
        assertEquals(SoftwareSectionId.CLAUDE, mixedBars.first().section)
        assertTrue(mixedBars.all { it.statusIcon == WidgetStatusIcon.NONE && !it.showStatusIcon })
        assertEquals(listOf(now + 2 * hour), mixed.filterIsInstance<WidgetRow.Reset>().map { it.at })
    }

    @Test fun mixedLongLimitsUseBrandHeadingsAndOtherIconWithoutStatusIcons() {
        val now = 1_000L
        val cursor = SoftwareSection(
            SoftwareSectionId.CURSOR, ProviderId.CURSOR, ProviderStatus.OK,
            meters = listOf(
                UsageMeter("cursor.models", "Models", usedPercent = 17.0, resetsAtEpochMs = now + 10_000),
                UsageMeter("cursor.other", "Other models", usedPercent = 50.0, resetsAtEpochMs = now + 10_000)
            )
        )
        val codex = SoftwareSection(
            SoftwareSectionId.CODEX, ProviderId.OPENAI, ProviderStatus.OK,
            meters = listOf(UsageMeter("openai.weekly", "Weekly", usedPercent = 40.0, resetsAtEpochMs = now + 20_000))
        )
        val rows = widgetRows(listOf(cursor, codex), nowMs = now, groupByLimit = true)
        assertEquals(listOf(HEADING_LONG_LIMITS), rows.filterIsInstance<WidgetRow.Heading>().filter { !it.software }.map { it.title })
        assertEquals(
            listOf(SoftwareSectionId.CURSOR, SoftwareSectionId.CODEX),
            rows.filterIsInstance<WidgetRow.Heading>().filter { it.software }.map { it.section }
        )
        val bars = rows.filterIsInstance<WidgetRow.Meter>()
        assertEquals(listOf("", "", ""), bars.map { it.title })
        assertEquals(listOf(false, true, false), bars.map { it.isOtherPool })
        assertEquals("Other models (non-Cursor)", bars[1].otherTooltip)
        assertTrue(bars[0].barTooltip.contains("Cursor Models"))
        assertTrue(bars[1].barTooltip.contains("Cursor Other models"))
        assertEquals(listOf(false, false, false), bars.map { it.showStatusIcon })
        assertEquals(listOf(false, false, false), bars.map { it.showBrandIcon })
        assertTrue(bars.all { it.statusIcon == WidgetStatusIcon.NONE && it.statusFirst })
    }

    @Test fun ungroupedModeShowsBrandHeadingAndStatusIconOnEveryBar() {
        val now = 100 * 3_600_000L
        val gemini = SoftwareSection(
            SoftwareSectionId.GEMINI, ProviderId.GEMINI, ProviderStatus.OK,
            meters = listOf(
                UsageMeter("gemini.gemini-5h", "Gemini 5-hour", usedPercent = 30.0, resetsAtEpochMs = now + 3_600_000L),
                UsageMeter("gemini.3p-5h", "Third-party 5-hour", usedPercent = 15.0, resetsAtEpochMs = now + 3_600_000L),
                UsageMeter("gemini.gemini-weekly", "Gemini weekly", usedPercent = 40.0, resetsAtEpochMs = now + 50 * 3_600_000L),
                UsageMeter("gemini.3p-weekly", "Third-party weekly", usedPercent = 60.0, resetsAtEpochMs = now + 50 * 3_600_000L)
            )
        )
        val rows = widgetRows(listOf(gemini), nowMs = now, groupByLimit = false)
        assertEquals(
            listOf(SoftwareSectionId.GEMINI),
            rows.filterIsInstance<WidgetRow.Heading>().filter { it.software }.map { it.section }
        )
        val bars = rows.filterIsInstance<WidgetRow.Meter>()
        assertTrue(bars.all { !it.statusFirst })
        assertEquals(listOf(false, false, false, false), bars.map { it.showBrandIcon })
        assertEquals(listOf(true, true, true, true), bars.map { it.showStatusIcon })
        assertEquals(
            listOf(WidgetStatusIcon.FIVE_HOUR, WidgetStatusIcon.FIVE_HOUR, WidgetStatusIcon.LONG_CALENDAR, WidgetStatusIcon.LONG_CALENDAR),
            bars.map { it.statusIcon }
        )
        assertEquals(listOf(false, true, false, true), bars.map { it.isOtherPool })
    }
}
