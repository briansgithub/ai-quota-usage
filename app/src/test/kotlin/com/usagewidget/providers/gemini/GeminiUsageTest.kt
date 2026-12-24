package com.usagewidget.providers.gemini

import com.usagewidget.domain.*
import com.usagewidget.loadFixture
import org.junit.Assert.*
import org.junit.Test
import java.time.Instant

class GeminiUsageTest {
    private val GEMINI_5H = "gemini.gemini-5h"
    private fun f(name: String) = loadFixture("gemini-$name.json")
    private val now = Instant.parse("2026-11-25T03:00:00Z").toEpochMilli()

    @Test fun dailyWinsDuplicatesAndProductionFillsMissingWeekly() {
        val meters = GeminiUsageParser.merge(f("daily"), f("production"))
        assertEquals(5, meters.size)
        assertEquals(37, meters[0].displayUsedPercent)
        assertEquals(20, meters[1].displayUsedPercent)
        assertEquals("Gemini 4 Argon weekly", meters[2].title)
        assertEquals(25, meters[2].displayUsedPercent)
        assertTrue(meters.any { it.id == "gemini.3p-5h" && it.displayUsedPercent == 60 })
        assertEquals(GeminiUsageParser.FIVE_HOURS, meters[0].windowLengthMs)
        assertEquals(60.0, PaceWindows.expectedUsedPercent(meters[0], now)!!, 0.001)
        assertEquals(0, GeminiUsageParser.merge(f("production"), f("daily"))[0].displayUsedPercent)
    }

    /** Shapes seen 2026-11-30 21:49 EST while Antigravity showed Gemini weekly 14% left and Claude weekly 50% left. */
    @Test fun productionPlaceholdersAreIgnoredAndDailyModelsGiveTheGeminiWeekly() {
        val t = Instant.parse("2026-12-01T02:49:53Z").toEpochMilli()
        val dailySummary = """{"groups":[{"displayName":"Claude and GPT models","buckets":[
            {"bucketId":"3p-weekly","window":"weekly","remainingFraction":0.5,"resetTime":"2026-12-03T04:33:21Z"},
            {"bucketId":"3p-5h","window":"5h","remainingFraction":1}]}]}"""
        val productionSummary = """{"groups":[{"displayName":"Gemini Models","buckets":[
            {"bucketId":"gemini-weekly","remainingFraction":1,"resetTime":"2026-12-08T02:49:53Z"},
            {"bucketId":"gemini-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]},
            {"displayName":"Claude and GPT models","buckets":[
            {"bucketId":"3p-weekly","remainingFraction":1,"resetTime":"2026-12-08T02:49:53Z"},
            {"bucketId":"3p-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]}]}"""
        val dailyModels = """{"models":{
            "gemini-3-flash":{"displayName":"Gemini 3 Flash","quotaInfo":{"remainingFraction":0.14351593,"resetTime":"2026-12-03T07:02:00Z"}},
            "gemini-3.8-flash-high":{"displayName":"Gemini 3.8 Flash","quotaInfo":{"remainingFraction":0.14351593,"resetTime":"2026-12-03T07:02:00Z"}},
            "claude-opus-5-5-high":{"displayName":"Claude Opus 5.5","quotaInfo":{"remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}}}}"""
        val productionModels = """{"models":{
            "gemini-3-flash":{"displayName":"Gemini 3 Flash","quotaInfo":{"remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}}}}"""

        // Placeholders alone produce no Gemini meters, and the real Claude weekly survives.
        val merged = GeminiUsageParser.merge(dailySummary, productionSummary, nowMs = t)
        assertTrue(merged.none { it.id.startsWith("gemini.gemini") })
        assertEquals(50, merged.first { it.id == "gemini.3p-weekly" }.displayUsedPercent)
        assertNull(GeminiUsageParser.models(productionModels, t))

        val asked = mutableListOf<Pair<String, String>>()
        val client = GeminiQuotaClient(now = { t }) { host, method, _, _ ->
            asked += host to method
            when (method) {
                "loadCodeAssist" -> GeminiResponse(200, """{"cloudaicompanionProject":"p","paidTier":{"id":"g1-pro-tier"}}""")
                "retrieveUserQuotaSummary" -> GeminiResponse(200, if (host == GeminiQuotaClient.DAILY) dailySummary else productionSummary)
                else -> GeminiResponse(200, if (host == GeminiQuotaClient.DAILY) dailyModels else productionModels)
            }
        }
        val meters = client.fetch()!!.meters
        val weekly = meters.first { it.id == "gemini.gemini-weekly" }
        assertEquals("Gemini weekly", weekly.title)
        assertEquals(86, weekly.displayUsedPercent)
        assertEquals(Instant.parse("2026-12-03T07:02:00Z").toEpochMilli(), weekly.resetsAtEpochMs)
        assertTrue(meters.none { it.id == "gemini.gemini-5h" })
        assertEquals(GeminiQuotaClient.DAILY to "fetchAvailableModels", asked.first { it.second == "fetchAvailableModels" })
    }

    /** aicode GetUserQuotaSummary as Antigravity's Models & Usage page received it on 2026-11-30. */
    private val aicode = """[[[null,[[[["gemini-weekly","Weekly Limit Remaining","weekly",0.14351593,null,["1796281320"],"You have used some of your weekly limit."],["gemini-5h","Five Hour Limit Remaining","5h",0.96279013,null,["1796100500"],"You have used some of your 5-hour limit."]],"Gemini Models","Models within this group: Gemini 4 Neon"],[[["3p-weekly","Weekly Limit Remaining","weekly",0.5,null,["1796272401"],"You have used some of your weekly limit."],["3p-5h","Five Hour Limit Remaining","5h",1]],"Claude and GPT models","Models within this group: Claude Opus 5.5"]],"Within each group, models share a weekly limit and a 5-hour limit."]]]"""

    @Test fun antigravityOwnQuotaGivesAllFourPools() {
        val t = Instant.parse("2026-12-01T02:49:53Z").toEpochMilli()
        val meters = GeminiUsageParser.merge(GeminiUsageParser.aicodeSummary(aicode), nowMs = t).associateBy { it.id }
        assertEquals(4, meters[GEMINI_5H]!!.displayUsedPercent)
        assertEquals(1796100500_000L, meters[GEMINI_5H]!!.resetsAtEpochMs)
        assertEquals(86, meters["gemini.gemini-weekly"]!!.displayUsedPercent)
        assertEquals(50, meters["gemini.3p-weekly"]!!.displayUsedPercent)
        assertEquals(0, meters["gemini.3p-5h"]!!.displayUsedPercent)
        assertNull(meters["gemini.3p-5h"]!!.resetsAtEpochMs)
        assertNull(GeminiUsageParser.aicodeSummary("[7,\"Request had insufficient authentication scopes.\"]"))
        assertNull(GeminiUsageParser.aicodeSummary("not json"))
    }

    @Test fun aicodeWinsAndItsScopeRefusalFallsBackWithoutRejectingTheToken() {
        val t = Instant.parse("2026-12-01T02:49:53Z").toEpochMilli()
        val placeholder = """{"groups":[{"displayName":"Gemini Models","buckets":[{"bucketId":"gemini-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]}]}"""
        fun client(aicodeStatus: Int) = GeminiQuotaClient(now = { t }, aicode = { GeminiResponse(aicodeStatus, if (aicodeStatus == 200) aicode else "[7]") }) { _, method, _, _ ->
            GeminiResponse(200, if (method == "retrieveUserQuotaSummary") placeholder else "{}")
        }
        val full = client(200)
        val ids = full.fetch()!!.meters.map { it.id }
        assertEquals(listOf(GEMINI_5H, "gemini.gemini-weekly", "gemini.3p-5h", "gemini.3p-weekly"), ids)
        assertFalse(full.needsAicodeScope)

        val old = client(403)
        assertNull(old.fetch())
        assertTrue(old.needsAicodeScope)
        assertFalse(old.authRejected)
    }

    /**
     * Regression: a Google sign-in made before the aicode scope existed gets 403 from Antigravity's own
     * quota call, and production only answers placeholders for the Gemini pools. The app showed just the
     * third-party bars and never said why. It must now say to sign in again, and stop saying it once the
     * sign-in has the scope.
     */
    @Test fun oldSignInGetsAReauthNoticeInsteadOfSilentlyMissingBars() {
        val t = Instant.parse("2026-12-01T02:49:53Z").toEpochMilli()
        val placeholderPlus3p = """{"groups":[
            {"displayName":"Gemini Models","buckets":[{"bucketId":"gemini-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"},
                {"bucketId":"gemini-weekly","remainingFraction":1,"resetTime":"2026-12-08T02:49:53Z"}]},
            {"displayName":"Claude / GPT","buckets":[{"bucketId":"3p-weekly","remainingFraction":0.5,"resetTime":"2026-12-03T02:00:00Z"}]}]}"""
        fun client(aicodeStatus: Int, summary: String = placeholderPlus3p) =
            GeminiQuotaClient(now = { t }, aicode = { GeminiResponse(aicodeStatus, if (aicodeStatus == 200) aicode else "[7]") }) { _, method, _, _ ->
                GeminiResponse(200, if (method == "retrieveUserQuotaSummary") summary else "{}")
            }

        val old = client(403).fetch()!!
        assertEquals(listOf("gemini.3p-weekly"), old.meters.map { it.id })
        assertEquals(GeminiUsageParser.REAUTH_NOTICE, old.notice)
        assertEquals("OK", old.status)
        assertNull(old.error)

        val current = client(200).fetch()!!
        assertTrue(current.meters.any { it.id == GEMINI_5H })
        assertNull(current.notice)

        // Nothing usable at all: still tell the user why, not just "try again later".
        val onlyPlaceholders = """{"groups":[{"displayName":"Gemini Models","buckets":[{"bucketId":"gemini-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]}]}"""
        var stored: String? = """{"access_token":"synthetic","refresh_token":"synthetic-refresh","expiry_date":${t + 3600_000}}"""
        val result = GeminiOAuth.fetchWith(
            readTokens = { stored }, saveTokens = { stored = it }, now = t,
            quotaPost = { _, _, method, _, _ -> GeminiResponse(200, if (method == "retrieveUserQuotaSummary") onlyPlaceholders else "{}") },
            aicodePost = { GeminiResponse(403, "[7]") }
        )
        assertTrue(result is ProviderResult.Failure)
        assertEquals(GeminiUsageParser.REAUTH_NOTICE, (result as ProviderResult.Failure).message)
    }

    /**
     * Regression (seen on the 9 Pro, 2026-12-01): aicode answered 200 with Gemini's own pools untouched,
     * 100% left and "resetting" exactly one window out. The placeholder rule meant for cloudcode-pa
     * dropped them, leaving only the third-party bars. They must show, at 0% used, without a reset.
     */
    @Test fun untouchedGeminiPoolsFromAicodeAreShownNotDroppedAsPlaceholders() {
        val t = Instant.parse("2026-12-01T14:22:40Z").toEpochMilli()
        val fresh = """[[[null,[[[["gemini-weekly","Weekly Limit Remaining","weekly",1,null,["${(t + GeminiUsageParser.WEEK) / 1000}"]],["gemini-5h","Five Hour Limit Remaining","5h",1,null,["${(t + GeminiUsageParser.FIVE_HOURS) / 1000}"]]],"Gemini Models","x"],[[["3p-weekly","Weekly Limit Remaining","weekly",0.5,null,["1796272401"]],["3p-5h","Five Hour Limit Remaining","5h",1]],"Claude and GPT models","y"]],"z"]]]"""
        val client = GeminiQuotaClient(now = { t }, aicode = { GeminiResponse(200, fresh) }) { _, _, _, _ -> GeminiResponse(200, "{}") }
        val snap = client.fetch()!!
        assertEquals(listOf(GEMINI_5H, "gemini.gemini-weekly", "gemini.3p-5h", "gemini.3p-weekly"), snap.meters.map { it.id })
        val five = snap.meters.first { it.id == GEMINI_5H }
        assertEquals(0, five.displayUsedPercent)
        assertNull(five.resetsAtEpochMs)
        assertNull(snap.notice)
    }

    @Test fun placeholderNeedsAFullPoolResettingExactlyOneWindowAhead() {
        val t = 1_000_000_000_000L
        assertTrue(GeminiUsageParser.isPlaceholder(1.0, t + GeminiUsageParser.FIVE_HOURS, t))
        assertTrue(GeminiUsageParser.isPlaceholder(1.0, t + GeminiUsageParser.WEEK - 30_000, t))
        assertFalse(GeminiUsageParser.isPlaceholder(0.96, t + GeminiUsageParser.FIVE_HOURS, t))
        assertFalse(GeminiUsageParser.isPlaceholder(1.0, null, t))
        assertFalse(GeminiUsageParser.isPlaceholder(1.0, t + 2 * 3_600_000L, t))
    }

    @Test fun disabledMalformedArgonAndInvalidFractionsAreHidden() {
        assertTrue(GeminiUsageParser.merge(f("disabled"), "not json", "[]").isEmpty())
    }

    @Test fun modelsExcludeInternalImageOldAndArgonPools() {
        val meter = GeminiUsageParser.models(f("models"))!!
        assertEquals("gemini.gemini-5h", meter.id)
        assertEquals(30, meter.displayUsedPercent)
        assertNull(GeminiUsageParser.models("{}"))
    }

    @Test fun planUsesPaidNameThenKnownIdThenCurrentTier() {
        assertEquals("Ultra", GeminiUsageParser.plan(GeminiUsageParser.obj(f("plan"))))
        assertEquals("Pro", GeminiUsageParser.plan(GeminiUsageParser.obj("""{"paidTier":{"id":"g1-pro-tier"},"currentTier":{"name":"Free"}}""")))
        assertEquals("Free", GeminiUsageParser.plan(GeminiUsageParser.obj(f("missing-project"))))
    }

    @Test fun missingProjectUsesEmptyBodyAndDailyFirst() {
        val hosts = mutableListOf<String>()
        val client = GeminiQuotaClient { host, method, body, timeout ->
            if (method == "loadCodeAssist") { assertEquals(5, timeout); GeminiResponse(500, "{}") }
            else {
                assertEquals("{}", body)
                assertEquals(10, timeout)
                hosts.add(host)
                GeminiResponse(200, f(if (host == GeminiQuotaClient.DAILY) "daily" else "production"))
            }
        }
        assertNotNull(client.fetch())
        assertEquals(listOf(GeminiQuotaClient.DAILY, GeminiQuotaClient.PRODUCTION), hosts)
    }

    @Test fun refusingHostDoesNotStopOtherHost() {
        for (refusal in listOf(401, 403)) {
            var calls = 0
            val snapshot = GeminiQuotaClient { host, method, body, _ ->
                if (method == "loadCodeAssist") GeminiResponse(200, f("plan"))
                else {
                    calls++
                    assertTrue(body.contains("fixture-project"))
                    if (host == GeminiQuotaClient.DAILY) GeminiResponse(refusal, f("failure")) else GeminiResponse(200, f("production"))
                }
            }.fetch()
            assertEquals(2, calls)
            assertEquals(2, snapshot!!.meters.size)
        }
    }

    @Test fun allProjectRefusalsRetryOnceWithoutProject() {
        var calls = 0
        val client = GeminiQuotaClient { _, method, body, _ ->
            if (method == "loadCodeAssist") GeminiResponse(200, f("plan"))
            else {
                calls++
                if (body == "{}") GeminiResponse(200, f("production")) else GeminiResponse(403, f("failure"))
            }
        }
        assertNotNull(client.fetch())
        assertEquals(4, calls)
        assertFalse(client.authRejected)
    }

    @Test fun otherPoolsUseModelsOnlyForFiveHourGemini() {
        val snapshot = GeminiQuotaClient { _, method, _, _ -> GeminiResponse(200,
            f(when (method) { "loadCodeAssist" -> "missing-project"; "fetchAvailableModels" -> "models"; else -> "other-pools" })) }.fetch()!!
        assertEquals(2, snapshot.meters.size)
        assertTrue(snapshot.meters.any { it.id == "gemini.gemini-5h" })
        assertFalse(snapshot.meters.any { it.id == "gemini.gemini-weekly" })
    }

    @Test fun exceptionsAndAuthFailuresDegradeWithoutThrowing() {
        assertNull(GeminiQuotaClient { _, _, _, _ -> throw java.net.SocketTimeoutException() }.fetch())
        val client = GeminiQuotaClient { _, _, _, _ -> GeminiResponse(401, f("failure")) }
        assertNull(client.fetch())
        assertTrue(client.authRejected)
    }

    @Test fun domainSectionsAndWidgetFilteringIncludeGemini() {
        val meters = GeminiUsageParser.merge(f("daily"), f("production"))
        val snapshot = UsageSnapshot(now, providers = listOf(ProviderSnapshot("gemini", "Gemini", "OK", meters = meters)))
        val section = UsageSections.from(snapshot, now).single { it.id == SoftwareSectionId.GEMINI }
        assertEquals(meters, section.meters)
        assertEquals(ProviderId.GEMINI, section.signInProvider)
        assertTrue(WidgetBars.catalog.any { it.meterId == "gemini.gemini-5h" })
    }

    @Test fun thresholdsDefaultOffHonorMasterAndReportUsed() {
        val rules = QuotaRuleId.entries.filter { it.section == SoftwareSectionId.GEMINI }
        assertEquals(5, rules.size)
        assertTrue(rules.none { it.defaultEnabled })
        val prefs = QuotaThresholdPreferences(enabledRules = rules.map { it.wire }.toSet())
        fun snapshot(remaining: Double) = UsageSnapshot(now, providers = listOf(ProviderSnapshot("gemini", "Gemini", "OK", meters = listOf(
            UsageMeter("gemini.gemini-5h", "Gemini 5-hour", usedPercent = 100 - remaining, remainingPercent = remaining, resetsAtEpochMs = now + 100_000)))))
        val first = QuotaThresholdEngine.evaluate(snapshot(55.0), now, prefs, emptyMap(), false)
        val next = QuotaThresholdEngine.evaluate(snapshot(18.0), now, prefs, first.states, false)
        assertEquals(1, next.alerts.size)
        assertTrue(next.alerts.single().body.contains("80%"))
        assertEquals(SoftwareSectionId.GEMINI, next.alerts.single().section)
        assertTrue(QuotaThresholdEngine.evaluate(snapshot(18.0), now, prefs.copy(masterEnabled = false), first.states, false).alerts.isEmpty())
    }

    @Test fun nullResetTimeAndOffsetTimestampParseWhileMalformedIsRejected() {
        val json = """
            {
              "groups": [
                {
                  "displayName": "Gemini",
                  "buckets": [
                    { "bucketId": "gemini-5h", "remainingFraction": 1.0, "resetTime": null },
                    { "bucketId": "gemini-weekly", "remainingFraction": 0.5, "resetTime": "2026-11-25T05:00:00+00:00" },
                    { "bucketId": "3p-5h", "remainingFraction": 0.5, "resetTime": "not-a-timestamp" }
                  ]
                }
              ]
            }
        """.trimIndent()
        val meters = GeminiUsageParser.merge(json)
        assertEquals(listOf("gemini.gemini-5h", "gemini.gemini-weekly"), meters.map { it.id })
        assertNull(meters[0].resetsAtEpochMs)
        assertNotNull(meters[1].resetsAtEpochMs)
    }

    @Test fun paceWindowsAndStaleGeminiSectionKeepLastGood() {
        assertEquals(GeminiUsageParser.FIVE_HOURS, PaceWindows.knownLengthMs("gemini.gemini-5h"))
        assertEquals(GeminiUsageParser.FIVE_HOURS, PaceWindows.knownLengthMs("gemini.3p-5h"))
        assertEquals(GeminiUsageParser.WEEK, PaceWindows.knownLengthMs("gemini.gemini-weekly"))
        assertEquals(GeminiUsageParser.WEEK, PaceWindows.knownLengthMs("gemini.3p-weekly"))
        assertEquals(GeminiUsageParser.WEEK, PaceWindows.knownLengthMs("gemini.argon-weekly"))

        val cached = listOf(UsageMeter("gemini.gemini-5h", "Gemini 5-hour", usedPercent = 30.0, remainingPercent = 70.0))
        val snapshot = UsageSnapshot(
            fetchedAtEpochMs = now,
            providers = listOf(ProviderSnapshot("gemini", "Gemini", "ERROR")),
            sectionHealth = listOf(
                SectionHealth(
                    sectionId = "gemini",
                    lastAttemptEpochMs = now,
                    lastSuccessEpochMs = now - 60_000,
                    lastOutcome = FetchOutcome.NETWORK.name,
                    shortReason = "Network error",
                    lastGoodMeters = cached,
                    lastGoodPlanLabel = "Ultra",
                    signedIn = true
                )
            )
        )
        val gemini = UsageSections.from(snapshot, now).single { it.id == SoftwareSectionId.GEMINI }
        assertEquals(1, gemini.meters.size)
        assertEquals("Ultra", gemini.subtitle)
        assertEquals("Network error", gemini.error)
        assertTrue(gemini.stale.isStale)
    }

    @Test fun geminiAuthDistinguishesTransientFailureFromAuthExpired() {
        var stored: String? = """{"access_token":"synthetic-old","refresh_token":"synthetic-refresh","expiry_date":1}"""
        val transient = GeminiOAuth.fetchWith(
            readTokens = { stored },
            saveTokens = { stored = it },
            now = now,
            refreshToken = { GeminiOAuth.RefreshResult(GeminiOAuth.RefreshStatus.TRANSIENT_FAILURE, FetchOutcome.TIMEOUT) },
            quotaPost = { _, _, _, _, _ -> error("unreachable") }
        )
        assertTrue(transient is ProviderResult.Failure)
        assertEquals(FetchOutcome.TIMEOUT, (transient as ProviderResult.Failure).attempts.single().outcomeEnum)

        val revoked = GeminiOAuth.fetchWith(
            readTokens = { stored },
            saveTokens = { stored = it },
            now = now,
            refreshToken = { GeminiOAuth.RefreshResult(GeminiOAuth.RefreshStatus.AUTH_REJECTED, FetchOutcome.AUTH_EXPIRED) },
            quotaPost = { _, _, _, _, _ -> error("unreachable") }
        )
        assertTrue(revoked is ProviderResult.NeedsSignIn)
        assertEquals(FetchOutcome.AUTH_EXPIRED, (revoked as ProviderResult.NeedsSignIn).attempts.single().outcomeEnum)

        stored = """{"access_token":"synthetic-rejected","refresh_token":"synthetic-revoked","expiry_date":${now + 3600_000}}"""
        val api401 = GeminiOAuth.fetchWith(
            readTokens = { stored },
            saveTokens = { stored = it },
            now = now,
            refreshToken = { GeminiOAuth.RefreshResult(GeminiOAuth.RefreshStatus.AUTH_REJECTED, FetchOutcome.AUTH_EXPIRED) },
            quotaPost = { _, _, _, _, _ -> GeminiResponse(401, f("failure")) }
        )
        assertTrue(api401 is ProviderResult.NeedsSignIn)
        assertEquals(FetchOutcome.AUTH_EXPIRED, (api401 as ProviderResult.NeedsSignIn).attempts.single().outcomeEnum)
    }

    @Test
    fun ordersFiveHourBeforeWeeklyForThirdPartyPools() {
        val json = """
            {
              "groups": [
                {
                  "displayName": "Third-party",
                  "buckets": [
                    { "bucketId": "3p-weekly", "remainingFraction": 1.0 },
                    { "bucketId": "3p-5h", "remainingFraction": 1.0 }
                  ]
                },
                {
                  "displayName": "Gemini",
                  "buckets": [
                    { "bucketId": "gemini-weekly", "remainingFraction": 0.9 },
                    { "bucketId": "gemini-5h", "remainingFraction": 0.6 }
                  ]
                }
              ]
            }
        """.trimIndent()
        val ids = GeminiUsageParser.merge(json).map { it.id }
        assertEquals(listOf("gemini.gemini-5h", "gemini.gemini-weekly", "gemini.3p-5h", "gemini.3p-weekly"), ids)
    }

    @Test
    fun aicodeDisabledBucketIsSkipped() {
        val raw = """
            [[[null,[
              [[["gemini-5h","5h","5h",0.86,null,["1796166740"],"ok"]],"Gemini Models",""],
              [[["3p-weekly","Weekly","weekly",0,null,["1796272401"],"hit"],["3p-5h","5h","5h",0,null,["1796157926"],"disabled",1]],"Claude and GPT models",""]
            ]]]]
        """.trimIndent()
        val meters = GeminiUsageParser.merge(GeminiUsageParser.aicodeSummary(raw))
        assertEquals(listOf("gemini.gemini-5h", "gemini.3p-weekly"), meters.map { it.id })
    }

    @Test fun credentialFromReferenceReadsPublishedClientAndIgnoresCliOnlyDocs() {
        val published = """
            client_id=${GeminiOAuth.CLIENT_ID}
            &client_secret=GOCSPX-synthetic-test-secret
        """.trimIndent()
        assertEquals("GOCSPX-synthetic-test-secret", GeminiOAuth.credentialFromReference(published))
        assertNull(GeminiOAuth.credentialFromReference("agy usage --json\nGoogle's documented command"))
        assertNull(GeminiOAuth.credentialFromReference("client_id=${GeminiOAuth.CLIENT_ID}"))
        assertTrue(GeminiOAuth.REFERENCE_PINNED.contains("24dd6122332e5f24e095070d4f94ec538a2f2f54"))
    }
}
