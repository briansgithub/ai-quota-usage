package com.usagewidget.providers.allmodels

import com.usagewidget.domain.FetchOutcome
import com.usagewidget.domain.MeterBarKind
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.QuotaRuleId
import com.usagewidget.domain.QuotaThresholdEngine
import com.usagewidget.domain.QuotaThresholdPreferences
import com.usagewidget.domain.SectionHealth
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageRemaining
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.widget.WidgetRow
import com.usagewidget.widget.widgetRows
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AllmodelsUsageParserTest {
    private fun fixture(name: String): String =
        requireNotNull(javaClass.getResourceAsStream("/fixtures/$name")) { "Missing fixture $name" }
            .bufferedReader().use { it.readText() }

    @Test
    fun parsesBalanceAndRecentTopupFixturesIntoCapMeter() {
        val snapshot = AllmodelsUsageParser.parseApi(
            fixture("allmodels-balance.json"),
            listOf(fixture("allmodels-history.json"))
        )
        assertEquals(ProviderId.ALLMODELS.wireName, snapshot.id)
        assertEquals(ProviderStatus.OK, snapshot.providerStatus)
        val meter = snapshot.meters.single()
        assertEquals(AllmodelsMeterIds.CREDITS, meter.id)
        assertEquals(MeterBarKind.CAP, meter.barKind)
        // recent topup = $10.00, balance = $9.73403 -> used = $0.26597 ($0.27 / $10.00, 3%)
        assertEquals("$0.27 / $10.00", meter.title)
        assertEquals(3, meter.displayUsedPercent)
        assertEquals(97, meter.displayRemainingPercent)
        assertNull(meter.resetsAtEpochMs)
        // Sensitive Stripe / ref IDs are redacted in diagnosticJson
        assertFalse(snapshot.diagnosticJson.orEmpty().contains("cs_live_REDACTED"))
    }

    @Test
    fun selectsMostRecentTopupAcrossPagesAndFallsBackToGrantWhenNoTopup() {
        val balance = """{"credits": 15000000, "balanceUsd": 15.0}"""
        val page1 = """{"items": [{"type": "grant", "amountCredits": 500000, "createdAt": 3000}, {"type": "topup", "amountCredits": 20000000, "createdAt": 2000}], "nextCursor": "cur_2"}"""
        val page2 = """{"items": [{"type": "topup", "amountCredits": 10000000, "createdAt": 1000}], "nextCursor": null}"""
        val snapshot = AllmodelsUsageParser.parseApi(balance, listOf(page1, page2))
        val meter = snapshot.meters.single()
        assertEquals("$5.00 / $20.00", meter.title)
        assertEquals(25, meter.displayUsedPercent)
        assertEquals(75, meter.displayRemainingPercent)

        val grantOnly = AllmodelsUsageParser.parseApi(
            """{"balanceUsd": 0.15}""",
            listOf("""{"items": [{"type": "grant", "amountCredits": 250000, "createdAt": 1000}], "nextCursor": null}""")
        )
        assertEquals("$0.10 / $0.25", grantOnly.meters.single().title)
        assertEquals(40, grantOnly.meters.single().displayUsedPercent)
    }

    @Test
    fun handlesZeroBalanceCarryoverAndEmptyHistoryEdgeCases() {
        val emptyZero = AllmodelsUsageParser.buildSnapshot(0.0, 0.0)
        assertEquals("$0.00 / $0.00", emptyZero.meters.single().title)
        assertEquals(100, emptyZero.meters.single().displayUsedPercent)
        assertTrue(UsageRemaining.isSpent(emptyZero.meters.single()))

        val balanceWithoutHistory = AllmodelsUsageParser.buildSnapshot(5.0, 0.0)
        assertEquals("$0.00 / $5.00", balanceWithoutHistory.meters.single().title)
        assertEquals(0, balanceWithoutHistory.meters.single().displayUsedPercent)

        // Carryover balance > recent topup clamps used to $0.00 / $10.00 (0%)
        val carryover = AllmodelsUsageParser.buildSnapshot(10.25, 10.0)
        assertEquals("$0.00 / $10.00", carryover.meters.single().title)
        assertEquals(0, carryover.meters.single().displayUsedPercent)
    }

    @Test
    fun parsesWebViewCombinedJsonAndBillingInnerTextFallback() {
        val combined = """{"balance": ${fixture("allmodels-balance.json")}, "historyPages": [${fixture("allmodels-history.json")}]}"""
        val fromJson = AllmodelsUsageParser.parseWebViewPayload(combined)
        assertEquals("$0.27 / $10.00", fromJson.meters.single().title)
        assertEquals(3, fromJson.meters.single().displayUsedPercent)

        val text = """
            Billing
            Credit balance
            $9.73
            9,730,962 credits
            One credit equals $0.000001.
            Transaction history
            Download CSV
            Date Type Amount Reference
            12/25/2026, 3:45:11 PM topup +$10.00 stripe_checkout:cs_123 Receipt
            12/25/2026, 11:32:10 AM grant +$0.25 New account signup:g_1
        """.trimIndent()
        val fromText = AllmodelsUsageParser.parseBillingPageText(text)
        assertEquals("$0.27 / $10.00", fromText.meters.single().title)
        assertEquals(3, fromText.meters.single().displayUsedPercent)
    }

    @Test(expected = IllegalArgumentException::class)
    fun rejectsSkeletonBalanceInBillingText() {
        AllmodelsUsageParser.parseBillingPageText("Billing\nCredit balance\n$00.00\n00,000,000 credits")
    }

    @Test
    fun widgetRowPreservesUsedVsTopupLabelAndNoPaceMarker() {
        val provider = AllmodelsUsageParser.parseApi(
            fixture("allmodels-balance.json"),
            listOf(fixture("allmodels-history.json"))
        )
        val snap = UsageSnapshot(fetchedAtEpochMs = 1000L, providers = listOf(provider))
        val section = UsageSections.from(snap, 1000L).single { it.id == SoftwareSectionId.ALLMODELS }
        val rows = widgetRows(listOf(section), nowMs = 1000L)
        val meterRow = rows.filterIsInstance<WidgetRow.Meter>().single()
        assertEquals("$0.27 / $10.00", meterRow.title)
        assertNull(meterRow.expectedUsedPercent)
        assertTrue(meterRow.meter.isCapBar)
        assertTrue(meterRow.barTooltip.contains("$0.27 / $10.00"))
        assertTrue(meterRow.barTooltip.contains("3% used"))
    }

    @Test
    fun quotaThresholdTriggersWhenEnabledAndSilentByDefault() {
        assertFalse(QuotaRuleId.ALLMODELS_CREDITS.defaultEnabled)
        fun snapAt(balanceUsd: Double, recentTopupUsd: Double, atMs: Long): UsageSnapshot {
            val provider = AllmodelsUsageParser.buildSnapshot(balanceUsd, recentTopupUsd)
            return UsageSnapshot(
                fetchedAtEpochMs = atMs,
                providers = listOf(provider),
                sectionHealth = listOf(
                    SectionHealth(
                        sectionId = SoftwareSectionId.ALLMODELS.wireName,
                        lastAttemptEpochMs = atMs,
                        lastSuccessEpochMs = atMs,
                        lastOutcome = FetchOutcome.SUCCESS.name,
                        lastGoodMeters = provider.meters,
                        signedIn = true
                    )
                )
            )
        }
        val prefs = QuotaThresholdPreferences(
            masterEnabled = true,
            enabledRules = setOf(QuotaRuleId.ALLMODELS_CREDITS.wire)
        )
        val seed = QuotaThresholdEngine.evaluate(snapAt(9.5, 10.0, 1000L), 1000L, prefs, emptyMap(), quiet = false)
        assertTrue(seed.alerts.isEmpty())

        val drop = QuotaThresholdEngine.evaluate(snapAt(7.5, 10.0, 2000L), 2000L, prefs, seed.states, quiet = false)
        assertEquals(1, drop.alerts.size)
        assertEquals(SoftwareSectionId.ALLMODELS, drop.alerts.single().section)
        assertEquals("Allmodels: 20% credit quota used", drop.alerts.single().body)
    }

    @Test
    fun sessionCookieMatcherRecognizesBetterAuthNames() {
        assertTrue(AllmodelsEndpoints.isSessionCookieName("__Secure-better-auth.session_token"))
        assertTrue(AllmodelsEndpoints.isSessionCookieName("better-auth.session_token"))
        assertTrue(AllmodelsEndpoints.isSessionCookieName("allmodels.session_token"))
        assertFalse(AllmodelsEndpoints.isSessionCookieName("__cf_bm"))
    }
}
