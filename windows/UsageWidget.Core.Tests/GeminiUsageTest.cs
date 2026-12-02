using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class GeminiUsageTest
{
    private static string F(string name) => Fixture.Load("gemini-" + name + ".json");
    private static readonly long Now = DateTimeOffset.Parse("2026-11-25T03:00:00Z").ToUnixTimeMilliseconds();

    [Fact]
    public void DailyWinsDuplicatesAndProductionFillsMissingWeekly()
    {
        var meters = GeminiUsageParser.Merge(F("daily"), F("production"));
        Assert.Equal(5, meters.Count);
        Assert.Equal(37, meters[0].DisplayUsedPercent);
        Assert.Equal(20, meters[1].DisplayUsedPercent);
        Assert.Equal("Gemini 4 Argon weekly", meters[2].Title);
        Assert.Equal(25, meters[2].DisplayUsedPercent);
        Assert.Contains(meters, m => m.Id == "gemini.3p-5h" && m.DisplayUsedPercent == 60);
        Assert.Equal(GeminiUsageParser.FiveHours, meters[0].WindowLengthMs);
        Assert.Equal(60.0, PaceWindows.ExpectedUsedPercent(meters[0], Now));
        Assert.Equal(0, GeminiUsageParser.Merge(F("production"), F("daily"))[0].DisplayUsedPercent);
    }

    private static long T(string iso) => DateTimeOffset.Parse(iso).ToUnixTimeMilliseconds();

    // aicode GetUserQuotaSummary as Antigravity's Models & Usage page received it on 2026-11-30.
    private const string Aicode = """[[[null,[[[["gemini-weekly","Weekly Limit Remaining","weekly",0.14351593,null,["1796281320"],"You have used some of your weekly limit."],["gemini-5h","Five Hour Limit Remaining","5h",0.96279013,null,["1796100500"],"You have used some of your 5-hour limit."]],"Gemini Models","Models within this group: Gemini 4 Neon"],[[["3p-weekly","Weekly Limit Remaining","weekly",0.5,null,["1796272401"],"You have used some of your weekly limit."],["3p-5h","Five Hour Limit Remaining","5h",1]],"Claude and GPT models","Models within this group: Claude Opus 5.5"]],"Within each group, models share a weekly limit and a 5-hour limit."]]]""";

    private const string DailySummary = """{"groups":[{"displayName":"Claude and GPT models","buckets":[{"bucketId":"3p-weekly","window":"weekly","remainingFraction":0.5,"resetTime":"2026-12-03T04:33:21Z"},{"bucketId":"3p-5h","window":"5h","remainingFraction":1}]}]}""";
    private const string ProductionSummary = """{"groups":[{"displayName":"Gemini Models","buckets":[{"bucketId":"gemini-weekly","remainingFraction":1,"resetTime":"2026-12-08T02:49:53Z"},{"bucketId":"gemini-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]},{"displayName":"Claude and GPT models","buckets":[{"bucketId":"3p-weekly","remainingFraction":1,"resetTime":"2026-12-08T02:49:53Z"},{"bucketId":"3p-5h","remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}]}]}""";
    private const string DailyModels = """{"models":{"gemini-3-flash":{"displayName":"Gemini 3 Flash","quotaInfo":{"remainingFraction":0.14351593,"resetTime":"2026-12-03T07:02:00Z"}},"claude-opus-5-5-high":{"displayName":"Claude Opus 5.5","quotaInfo":{"remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}}}}""";
    private const string ProductionModels = """{"models":{"gemini-3-flash":{"displayName":"Gemini 3 Flash","quotaInfo":{"remainingFraction":1,"resetTime":"2026-12-01T07:49:53Z"}}}}""";

    [Fact]
    public void AntigravityOwnQuotaGivesAllFourPools()
    {
        var meters = GeminiUsageParser.Merge(T("2026-12-01T02:49:53Z"), GeminiUsageParser.AicodeSummary(Aicode)).ToDictionary(m => m.Id);
        Assert.Equal(4, meters["gemini.gemini-5h"].DisplayUsedPercent);
        Assert.Equal(1796100500_000L, meters["gemini.gemini-5h"].ResetsAtEpochMs);
        Assert.Equal(86, meters["gemini.gemini-weekly"].DisplayUsedPercent);
        Assert.Equal(50, meters["gemini.3p-weekly"].DisplayUsedPercent);
        Assert.Equal(0, meters["gemini.3p-5h"].DisplayUsedPercent);
        Assert.Null(meters["gemini.3p-5h"].ResetsAtEpochMs);
        Assert.Null(GeminiUsageParser.AicodeSummary("""[7,"Request had insufficient authentication scopes."]"""));
        Assert.Null(GeminiUsageParser.AicodeSummary("not json"));
    }

    // Shapes seen 2026-11-30 21:49 EST while Antigravity showed Gemini weekly 14% left and Claude weekly 50% left.
    [Fact]
    public void ProductionPlaceholdersAreIgnoredAndDailyModelsGiveTheGeminiWeekly()
    {
        var t = T("2026-12-01T02:49:53Z");
        var merged = GeminiUsageParser.Merge(t, DailySummary, ProductionSummary);
        Assert.DoesNotContain(merged, m => m.Id.StartsWith("gemini.gemini", StringComparison.Ordinal));
        Assert.Equal(50, merged.Single(m => m.Id == "gemini.3p-weekly").DisplayUsedPercent);
        Assert.Null(GeminiUsageParser.Models(ProductionModels, t));

        var asked = new List<(string Host, string Method)>();
        var client = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            asked.Add((host, method));
            return method switch
            {
                "loadCodeAssist" => new(200, """{"cloudaicompanionProject":"p","paidTier":{"id":"g1-pro-tier"}}"""),
                "retrieveUserQuotaSummary" => new(200, host == GeminiQuotaClient.Daily ? DailySummary : ProductionSummary),
                _ => new(200, host == GeminiQuotaClient.Daily ? DailyModels : ProductionModels)
            };
        }, now: () => t);
        var meters = client.Fetch()!.Meters;
        var weekly = meters.Single(m => m.Id == "gemini.gemini-weekly");
        Assert.Equal("Gemini weekly", weekly.Title);
        Assert.Equal(86, weekly.DisplayUsedPercent);
        Assert.Equal(T("2026-12-03T07:02:00Z"), weekly.ResetsAtEpochMs);
        Assert.DoesNotContain(meters, m => m.Id == "gemini.gemini-5h");
        Assert.Equal((GeminiQuotaClient.Daily, "fetchAvailableModels"), asked.First(a => a.Method == "fetchAvailableModels"));
    }

    [Fact]
    public void AicodeWinsAndItsScopeRefusalFallsBackWithoutRejectingTheToken()
    {
        var t = T("2026-12-01T02:49:53Z");
        GeminiQuotaClient Client(int aicodeStatus) => new((h, method, b, timeout) =>
            new(200, method == "retrieveUserQuotaSummary" ? ProductionSummary : "{}"),
            aicode: () => new(aicodeStatus, aicodeStatus == 200 ? Aicode : "[7]"), now: () => t);

        var full = Client(200);
        Assert.Equal(new[] { "gemini.gemini-5h", "gemini.gemini-weekly", "gemini.3p-5h", "gemini.3p-weekly" }, full.Fetch()!.Meters.Select(m => m.Id));
        Assert.False(full.NeedsAicodeScope);

        var old = Client(403);
        Assert.Null(old.Fetch());
        Assert.True(old.NeedsAicodeScope);
        Assert.False(old.AuthRejected);
    }

    [Fact]
    public void PlaceholderNeedsAFullPoolResettingExactlyOneWindowAhead()
    {
        const long t = 1_000_000_000_000;
        Assert.True(GeminiUsageParser.IsPlaceholder(1.0, t + GeminiUsageParser.FiveHours, t));
        Assert.True(GeminiUsageParser.IsPlaceholder(1.0, t + GeminiUsageParser.Week - 30_000, t));
        Assert.False(GeminiUsageParser.IsPlaceholder(0.96, t + GeminiUsageParser.FiveHours, t));
        Assert.False(GeminiUsageParser.IsPlaceholder(1.0, null, t));
        Assert.False(GeminiUsageParser.IsPlaceholder(1.0, t + 2 * 3_600_000L, t));
    }

    [Fact]
    public void DisabledMalformedArgonAndInvalidFractionsAreHidden() => Assert.Empty(GeminiUsageParser.Merge(F("disabled"), "not json", "[]"));

    [Fact]
    public void ModelsExcludeInternalImageOldAndArgonPools()
    {
        var meter = GeminiUsageParser.Models(F("models"));
        Assert.NotNull(meter);
        Assert.Equal("gemini.gemini-5h", meter.Id);
        Assert.Equal(30, meter.DisplayUsedPercent);
        Assert.Null(GeminiUsageParser.Models("{}"));
    }

    [Fact]
    public void PlanUsesPaidNameThenKnownIdThenCurrentTier()
    {
        Assert.Equal("Ultra", GeminiUsageParser.Plan(GeminiUsageParser.Object(F("plan"))));
        Assert.Equal("Pro", GeminiUsageParser.Plan(GeminiUsageParser.Object("""{"paidTier":{"id":"g1-pro-tier"},"currentTier":{"name":"Free"}}""")));
        Assert.Equal("Free", GeminiUsageParser.Plan(GeminiUsageParser.Object(F("missing-project"))));
    }

    [Fact]
    public void MissingProjectUsesEmptyBodyAndDailyFirst()
    {
        var hosts = new List<string>();
        var client = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            if (method == "loadCodeAssist") { Assert.Equal(5, timeout); return new(500, "{}"); }
            Assert.Equal("{}", body);
            Assert.Equal(10, timeout);
            hosts.Add(host);
            return new(200, F(host == GeminiQuotaClient.Daily ? "daily" : "production"));
        });
        Assert.NotNull(client.Fetch());
        Assert.Equal(new[] { GeminiQuotaClient.Daily, GeminiQuotaClient.Production }, hosts);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public void RefusingHostDoesNotStopOtherHost(int refusal)
    {
        var calls = 0;
        var snapshot = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            if (method == "loadCodeAssist") return new(200, F("plan"));
            calls++;
            Assert.Contains("fixture-project", body);
            return host == GeminiQuotaClient.Daily ? new(refusal, F("failure")) : new(200, F("production"));
        }).Fetch();
        Assert.Equal(2, calls);
        Assert.Equal(2, snapshot!.MeterList.Count);
    }

    [Fact]
    public void AllProjectRefusalsRetryOnceWithoutProject()
    {
        var calls = 0;
        var client = new GeminiQuotaClient((host, method, body, timeout) =>
        {
            if (method == "loadCodeAssist") return new(200, F("plan"));
            calls++;
            return body == "{}" ? new(200, F("production")) : new(403, F("failure"));
        });
        Assert.NotNull(client.Fetch());
        Assert.Equal(4, calls);
        Assert.False(client.AuthRejected);
    }

    [Fact]
    public void OtherPoolsUseModelsOnlyForFiveHourGemini()
    {
        var snapshot = new GeminiQuotaClient((h, method, b, t) => new(200,
            method == "loadCodeAssist" ? F("missing-project") : method == "fetchAvailableModels" ? F("models") : F("other-pools"))).Fetch();
        Assert.Equal(2, snapshot!.MeterList.Count);
        Assert.Contains(snapshot.MeterList, m => m.Id == "gemini.gemini-5h");
        Assert.DoesNotContain(snapshot.MeterList, m => m.Id == "gemini.gemini-weekly");
    }

    [Fact]
    public void ExceptionsAndAuthFailuresDegradeWithoutThrowing()
    {
        Assert.Null(new GeminiQuotaClient((h, m, b, t) => throw new TimeoutException()).Fetch());
        var client = new GeminiQuotaClient((h, m, b, t) => new(401, F("failure")));
        Assert.Null(client.Fetch());
        Assert.True(client.AuthRejected);
        Assert.IsType<ProviderResult.NeedsSignIn>(new GeminiUsageClient(new MemoryCookieStore(), Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).Fetch(Now));
    }

    [Fact]
    public void TrayIncludesGeminiPaceAndVisibleExhaustedMeters()
    {
        var meters = GeminiUsageParser.Merge(F("production")).Select(m => m.Id.EndsWith("weekly") ? m with { UsedPercent = 100, RemainingPercent = 0 } : m).ToList();
        var snapshot = new UsageSnapshot(Now, Providers: new[] { new ProviderSnapshot("gemini", "Gemini", "OK", Meters: meters) });
        var lines = GlanceUsage.From(snapshot, Now).Lines;
        Assert.Equal(new[] { "Gemini 5-hour", "Gemini weekly" }, lines.Select(line => line.Label));
        Assert.NotNull(lines[0].ExpectedUsedPercent);
        Assert.Equal(100, lines[1].UsedPercent);
        Assert.Empty(GlanceUsage.From(snapshot, Now, onlyUsageRemaining: true).Lines);
    }

    [Fact]
    public void ThresholdsDefaultOffHonorMasterAndReportUsed()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.False(settings.QuotaGeminiEnabled);
        settings.QuotaGeminiEnabled = true;
        var prefs = settings.QuotaPreferences();
        UsageSnapshot Snapshot(double remaining) => new(Now, Providers: new[] { new ProviderSnapshot("gemini", "Gemini", "OK", Meters: new[] {
            new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 100 - remaining, RemainingPercent: remaining, ResetsAtEpochMs: Now + 100_000) }) });
        var first = QuotaThresholdEngine.Evaluate(Snapshot(55), Now, prefs, new Dictionary<string, QuotaThresholdState>(), false);
        var next = QuotaThresholdEngine.Evaluate(Snapshot(18), Now, prefs, first.States, false);
        Assert.Single(next.Alerts);
        Assert.Contains("80%", next.Alerts[0].Body);
        Assert.Equal(6407, next.Alerts[0].NotificationId);
        Assert.Empty(QuotaThresholdEngine.Evaluate(Snapshot(18), Now, prefs with { MasterEnabled = false }, first.States, false).Alerts);
    }

    [Fact]
    public void NullResetTimeKeepsIdleBucketWhileMalformedResetIsDropped()
    {
        var json = """
            {
              "groups": [
                {
                  "displayName": "Gemini",
                  "buckets": [
                    { "bucketId": "gemini-5h", "remainingFraction": 1.0, "resetTime": null },
                    { "bucketId": "gemini-weekly", "remainingFraction": 0.5, "resetTime": "not-a-timestamp" }
                  ]
                }
              ]
            }
            """;
        var meters = GeminiUsageParser.Merge(json);
        Assert.Single(meters);
        Assert.Equal("gemini.gemini-5h", meters[0].Id);
        Assert.Equal(0, meters[0].DisplayUsedPercent);
        Assert.Null(meters[0].ResetsAtEpochMs);
    }

    [Fact]
    public void PaceWindowsAndStaleGeminiSectionKeepLastGood()
    {
        Assert.Equal(GeminiUsageParser.FiveHours, PaceWindows.KnownLengthMs("gemini.gemini-5h"));
        Assert.Equal(GeminiUsageParser.FiveHours, PaceWindows.KnownLengthMs("gemini.3p-5h"));
        Assert.Equal(GeminiUsageParser.Week, PaceWindows.KnownLengthMs("gemini.gemini-weekly"));
        Assert.Equal(GeminiUsageParser.Week, PaceWindows.KnownLengthMs("gemini.3p-weekly"));
        Assert.Equal(GeminiUsageParser.Week, PaceWindows.KnownLengthMs("gemini.argon-weekly"));

        var cached = new[] { new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 30, RemainingPercent: 70) };
        var snapshot = new UsageSnapshot(
            Now,
            Providers: new[] { new ProviderSnapshot("gemini", "Gemini", "ERROR") },
            SectionHealth: new[]
            {
                new SectionHealth("gemini", LastAttemptEpochMs: Now, LastSuccessEpochMs: Now - 60_000,
                    LastOutcome: "NETWORK", ShortReason: "Network error", LastGoodMeters: cached, LastGoodPlanLabel: "Ultra", SignedIn: true)
            });
        var gemini = UsageSections.From(snapshot, Now).Single(s => s.Id == SoftwareSectionId.Gemini);
        Assert.Single(gemini.MeterList);
        Assert.Equal("Ultra", gemini.Subtitle);
        Assert.Equal("Network error", gemini.Error);
        Assert.True(gemini.StaleValue.IsStale);
    }

    [Fact]
    public void OrdersFiveHourBeforeWeeklyForThirdPartyPools()
    {
        var json = """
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
            """;
        var ids = GeminiUsageParser.Merge(json).Select(m => m.Id).ToArray();
        Assert.Equal(new[] { "gemini.gemini-5h", "gemini.gemini-weekly", "gemini.3p-5h", "gemini.3p-weekly" }, ids);
    }

    [Fact]
    public void AicodeUntouchedPoolsKeepBarWithoutSlidingResetAndSkipDisabled()
    {
        var nowSec = Now / 1000;
        var fiveHSec = nowSec + GeminiUsageParser.FiveHours / 1000;
        var weekSec = nowSec + GeminiUsageParser.Week / 1000;
        var raw = $$"""
            [[[null,[
              [[["gemini-5h","5h","5h",1.0,null,["{{fiveHSec}}"],"untouched"],["gemini-weekly","Weekly","weekly",1.0,null,["{{weekSec}}"],"untouched"]],"Gemini Models",""],
              [[["3p-weekly","Weekly","weekly",0,null,["{{weekSec - 1000}}"],"hit"],["3p-5h","5h","5h",0,null,["{{fiveHSec - 1000}}"],"disabled",1]],"Claude and GPT models",""]
            ]]]]
            """;
        var meters = GeminiUsageParser.Merge(Now, GeminiUsageParser.AicodeSummary(raw));
        Assert.Equal(new[] { "gemini.gemini-5h", "gemini.gemini-weekly", "gemini.3p-weekly" }, meters.Select(m => m.Id).ToArray());
        Assert.All(meters.Where(m => m.Id.StartsWith("gemini.gemini-")), m =>
        {
            Assert.Equal(100, m.RemainingPercent);
            Assert.Null(m.ResetsAtEpochMs);
        });
    }

    [Fact]
    public void Aicode403SetsReauthNoticeOnSnapshotAndSection()
    {
        var client = new GeminiQuotaClient(
            (_, method, _, _) => new(200, method == "loadCodeAssist" ? F("plan") : F("other-pools")),
            aicode: () => new(403, "{}"),
            now: () => Now);
        var snapshot = client.Fetch();
        Assert.NotNull(snapshot);
        Assert.True(client.NeedsAicodeScope);
        Assert.Equal(GeminiUsageParser.ReauthNotice, snapshot!.Notice);

        var usage = new UsageSnapshot(Now, Providers: new[] { snapshot });
        var section = UsageSections.From(usage, Now).Single(s => s.Id == SoftwareSectionId.Gemini);
        Assert.Equal(GeminiUsageParser.ReauthNotice, section.Notice);
    }
}
