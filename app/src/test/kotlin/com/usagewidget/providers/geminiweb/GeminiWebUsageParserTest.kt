package com.usagewidget.providers.geminiweb

import com.usagewidget.loadFixture
import com.usagewidget.auth.SessionPaste
import com.usagewidget.domain.PacingPlanner
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.ProviderResult
import com.usagewidget.domain.ProviderStatus
import com.usagewidget.domain.ResetDetector
import com.usagewidget.domain.SnapshotMerger
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.UsageRemaining
import com.usagewidget.domain.UsageSections
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.domain.WidgetBars
import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class GeminiWebUsageParserTest {
    private val fetchedAt = Instant.parse("2026-12-10T18:25:00Z").toEpochMilli()

    @Test
    fun parsesGraphQlPoolsAndTier() {
        val raw = loadFixture("gemini-web-usage.json")
        val snap = GeminiWebUsageParser.parseGraphQl(raw, fetchedAt)

        assertEquals(ProviderId.GEMINI_WEB.wireName, snap.id)
        assertEquals(ProviderStatus.OK, snap.providerStatus)
        assertEquals("Pro", snap.planLabel)
        assertEquals(2, snap.meters.size)

        val five = snap.meters[0]
        assertEquals(GeminiWebMeterIds.FIVE_HOUR, five.id)
        assertEquals(22, five.displayUsedPercent)
        assertEquals(78, five.displayRemainingPercent)
        assertEquals(Instant.parse("2026-12-10T20:33:00Z").toEpochMilli(), five.resetsAtEpochMs)
        assertEquals(GeminiWebMeterIds.FIVE_HOUR_MS, five.windowLengthMs)

        val weekly = snap.meters[1]
        assertEquals(GeminiWebMeterIds.WEEKLY, weekly.id)
        assertEquals(4, weekly.displayUsedPercent)
        assertEquals(96, weekly.displayRemainingPercent)
        assertEquals(Instant.parse("2026-12-15T05:33:00Z").toEpochMilli(), weekly.resetsAtEpochMs)
        assertEquals(GeminiWebMeterIds.WEEK_MS, weekly.windowLengthMs)
    }

    @Test
    fun stripsXssiPrefix() {
        val raw = ")]}'\n" + loadFixture("gemini-web-usage.json")
        val snap = GeminiWebUsageParser.parseGraphQl(raw, fetchedAt)
        assertEquals(2, snap.meters.size)
        assertEquals(22, snap.meters[0].displayUsedPercent)
    }

    @Test(expected = IllegalArgumentException::class)
    fun rejectsIneligibleAccount() {
        val raw = """[{"data":{"viewer":{"status":{"featureGates":{"canSeeUsageLimits":false}},"if_can_see_usage_limits":null}}}]"""
        GeminiWebUsageParser.parseGraphQl(raw, fetchedAt)
    }

    @Test
    fun extractsRelayPreloadAndSignatureFromHtml() {
        val payload = loadFixture("gemini-web-usage.json").trim()
        val half = payload.length / 2
        val part1 = payload.substring(0, half).replace("\\", "\\\\").replace("\"", "\\\"").replace("\n", "\\n").replace("\r", "")
        val part2 = payload.substring(half).replace("\\", "\\\\").replace("\"", "\\\"").replace("\n", "\\n").replace("\r", "")
        val html = """
            <html><body>
            <script type="application/json" data-bg3-relay-preload="">{"expected":[{"id":"usage:0","querySignature":"NEW_SIG_123="}]}</script>
            <script type="application/json" data-bg3-relay-preload="">{"events":[{"id":"usage:0","kind":"chunk","chunk":"$part1"}]}</script>
            <script type="application/json" data-bg3-relay-preload="">{"events":[{"id":"usage:0","kind":"chunk","chunk":"$part2"},{"id":"usage:0","kind":"complete"}]}</script>
            </body></html>
        """.trimIndent()

        val extract = GeminiWebUsageParser.extractPreloadFromHtml(html)
        assertEquals("NEW_SIG_123=", extract.querySignature)
        assertNotNull(extract.payloadJson)

        val snap = GeminiWebUsageParser.parseGraphQl(extract.payloadJson!!, fetchedAt, source = "ssr")
        assertEquals("ssr", snap.source)
        assertEquals(22, snap.meters[0].displayUsedPercent)
        assertEquals(4, snap.meters[1].displayUsedPercent)
    }

    @Test
    fun detectsSignedOutHtml() {
        assertTrue(GeminiWebUsageParser.isSignedOutHtml("<html></html>", "https://accounts.google.com/v3/signin"))
        assertTrue(GeminiWebUsageParser.isSignedOutHtml("""<script>WIZ_global_data={"Lz8rbb":false};</script>"""))
        assertFalse(GeminiWebUsageParser.isSignedOutHtml("""<script>WIZ_global_data={"Lz8rbb":true};</script>""", "https://gemini.google.com/usage"))
    }

    @Test
    fun parsesPageTextFallback() {
        val text = """
            Usage limits PRO
            Current usage
            22% used
            Resets at 3:32 PM
            Weekly limit
            Resets Dec 15 at 12:32 AM
            4% used
        """.trimIndent()
        val snap = GeminiWebUsageParser.parsePageText(text, fetchedAt)
        assertEquals(2, snap.meters.size)
        assertEquals(22, snap.meters[0].displayUsedPercent)
        assertNotNull(snap.meters[0].resetsAtEpochMs)
        assertEquals(4, snap.meters[1].displayUsedPercent)
        assertNotNull(snap.meters[1].resetsAtEpochMs)
    }

    @Test
    fun integratesWithSectionsPacingAndUsageRemaining() {
        val raw = loadFixture("gemini-web-usage.json")
        val provider = GeminiWebUsageParser.parseGraphQl(raw, fetchedAt)
        val snapshot = UsageSnapshot(fetchedAtEpochMs = fetchedAt, providers = listOf(provider))
        val sections = UsageSections.from(snapshot, fetchedAt)
        val section = sections.first { it.id == SoftwareSectionId.GEMINI_WEB }

        assertEquals(ProviderStatus.OK, section.status)
        assertEquals(2, section.meters.size)
        assertNotNull(PacingPlanner.forSection(section, fetchedAt))
        assertTrue(WidgetBars.catalog.any { it.meterId == GeminiWebMeterIds.FIVE_HOUR })
        assertTrue(WidgetBars.catalog.any { it.meterId == GeminiWebMeterIds.WEEKLY })
        assertEquals("gemini_web.five_hour", ResetDetector.notifyGroup(GeminiWebMeterIds.FIVE_HOUR))

        val spentWeekly = section.copy(
            meters = section.meters.map {
                if (it.id == GeminiWebMeterIds.WEEKLY) it.copy(usedPercent = 100.0, remainingPercent = 0.0) else it
            }
        )
        assertEquals(setOf(GeminiWebMeterIds.FIVE_HOUR, GeminiWebMeterIds.WEEKLY), UsageRemaining.spentMeterIds(spentWeekly))
    }

    @Test
    fun parsesSessionPasteForGeminiWeb() {
        val parsed = SessionPaste.parse(ProviderId.GEMINI_WEB, "Cookie: __Secure-1PSID=abc; SID=def")
        assertEquals("abc", parsed["__Secure-1PSID"])
        assertEquals("def", parsed["SID"])
        val bare = SessionPaste.parse(ProviderId.GEMINI_WEB, "token123")
        assertEquals("token123", bare[GeminiWebEndpoints.PRIMARY_SESSION_COOKIE])
    }

    @Test
    fun snapshotMergerKeepsGeminiWebProviderAndMeters() {
        val raw = loadFixture("gemini-web-usage.json")
        val provider = GeminiWebUsageParser.parseGraphQl(raw, fetchedAt)
        val merged = SnapshotMerger.merge(
            previous = UsageSnapshot.empty(fetchedAt - 1000),
            rounds = listOf(
                SnapshotMerger.ProviderRound(
                    provider = ProviderId.GEMINI_WEB,
                    result = ProviderResult.Success(provider),
                    signedIn = true
                )
            ),
            nowMs = fetchedAt
        )

        val kept = merged.provider(ProviderId.GEMINI_WEB)
        assertNotNull(kept)
        assertEquals(ProviderStatus.OK, kept!!.providerStatus)
        assertEquals(2, kept.meters.size)

        val section = UsageSections.from(merged, fetchedAt).first { it.id == SoftwareSectionId.GEMINI_WEB }
        assertEquals(ProviderStatus.OK, section.status)
        assertEquals(22, section.meters[0].displayUsedPercent)
        assertEquals(4, section.meters[1].displayUsedPercent)
    }
}
