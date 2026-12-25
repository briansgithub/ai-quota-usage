using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class AllmodelsUsageParserTest
{
    [Fact]
    public void ParsesBalanceAndRecentTopupFixturesIntoCapMeter()
    {
        var snapshot = AllmodelsUsageParser.ParseApi(
            Fixture.Load("allmodels-balance.json"),
            new[] { Fixture.Load("allmodels-history.json") });

        Assert.Equal(ProviderId.Allmodels.Wire(), snapshot.Id);
        Assert.Equal(ProviderStatus.Ok, snapshot.ProviderStatus);
        var meter = Assert.Single(snapshot.MeterList);
        Assert.Equal(AllmodelsMeterIds.Credits, meter.Id);
        Assert.Equal(MeterBarKind.Cap, meter.BarKind);
        // recent topup = $10.00, balance = $9.73403 -> used = $0.26597 ($0.27 / $10.00, 3%)
        Assert.Equal("$0.27 / $10.00", meter.Title);
        Assert.Equal(3, meter.DisplayUsedPercent);
        Assert.Equal(97, meter.DisplayRemainingPercent);
        Assert.Null(meter.ResetsAtEpochMs);
        Assert.DoesNotContain("cs_live_REDACTED", snapshot.DiagnosticJson ?? "");
    }

    [Fact]
    public void SelectsMostRecentTopupAcrossPagesAndFallsBackToGrantWhenNoTopup()
    {
        const string balance = """{"credits": 15000000, "balanceUsd": 15.0}""";
        const string page1 = """{"items": [{"type": "grant", "amountCredits": 500000, "createdAt": 3000}, {"type": "topup", "amountCredits": 20000000, "createdAt": 2000}], "nextCursor": "cur_2"}""";
        const string page2 = """{"items": [{"type": "topup", "amountCredits": 10000000, "createdAt": 1000}], "nextCursor": null}""";

        var snapshot = AllmodelsUsageParser.ParseApi(balance, new[] { page1, page2 });
        var meter = Assert.Single(snapshot.MeterList);
        Assert.Equal("$5.00 / $20.00", meter.Title);
        Assert.Equal(25, meter.DisplayUsedPercent);
        Assert.Equal(75, meter.DisplayRemainingPercent);

        var grantOnly = AllmodelsUsageParser.ParseApi(
            """{"balanceUsd": 0.15}""",
            new[] { """{"items": [{"type": "grant", "amountCredits": 250000, "createdAt": 1000}], "nextCursor": null}""" });
        Assert.Equal("$0.10 / $0.25", grantOnly.MeterList[0].Title);
        Assert.Equal(40, grantOnly.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void HandlesZeroBalanceCarryoverAndEmptyHistoryEdgeCases()
    {
        var emptyZero = AllmodelsUsageParser.BuildSnapshot(0.0, 0.0);
        Assert.Equal("$0.00 / $0.00", emptyZero.MeterList[0].Title);
        Assert.Equal(100, emptyZero.MeterList[0].DisplayUsedPercent);
        Assert.True(UsageRemaining.IsSpent(emptyZero.MeterList[0]));

        var balanceWithoutHistory = AllmodelsUsageParser.BuildSnapshot(5.0, 0.0);
        Assert.Equal("$0.00 / $5.00", balanceWithoutHistory.MeterList[0].Title);
        Assert.Equal(0, balanceWithoutHistory.MeterList[0].DisplayUsedPercent);

        // Carryover balance > recent topup clamps used to $0.00 / $10.00 (0%)
        var carryover = AllmodelsUsageParser.BuildSnapshot(10.25, 10.0);
        Assert.Equal("$0.00 / $10.00", carryover.MeterList[0].Title);
        Assert.Equal(0, carryover.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void ParsesWebViewCombinedJsonAndBillingInnerTextFallback()
    {
        var combined = "{\"balance\": " + Fixture.Load("allmodels-balance.json") +
                       ", \"historyPages\": [" + Fixture.Load("allmodels-history.json") + "]}";
        var fromJson = AllmodelsUsageParser.ParseWebViewPayload(combined);
        Assert.Equal("$0.27 / $10.00", fromJson.MeterList[0].Title);
        Assert.Equal(3, fromJson.MeterList[0].DisplayUsedPercent);

        const string text = """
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
            """;
        var fromText = AllmodelsUsageParser.ParseBillingPageText(text);
        Assert.Equal("$0.27 / $10.00", fromText.MeterList[0].Title);
        Assert.Equal(3, fromText.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void RejectsSkeletonBalanceInBillingText()
    {
        Assert.Throws<ArgumentException>(() =>
            AllmodelsUsageParser.ParseBillingPageText("Billing\nCredit balance\n$00.00\n00,000,000 credits"));
    }

    [Fact]
    public void WidgetRowAndGlancePreserveUsedVsTopupLabel()
    {
        var provider = AllmodelsUsageParser.ParseApi(
            Fixture.Load("allmodels-balance.json"),
            new[] { Fixture.Load("allmodels-history.json") });
        var snap = new UsageSnapshot(1000L, Providers: new[] { provider });
        var section = UsageSections.From(snap, 1000L).Single(s => s.Id == SoftwareSectionId.Allmodels);
        var rows = WidgetRows.Build(new[] { section }, 1000L);
        var meterRow = rows.OfType<WidgetRow.Meter>().Single();

        Assert.Equal("$0.27 / $10.00", meterRow.Title);
        Assert.Null(meterRow.ExpectedUsedPercent);
        Assert.True(meterRow.Value.IsCapBar);
        Assert.Contains("$0.27 / $10.00", meterRow.BarTooltip);
        Assert.Contains("3% used", meterRow.BarTooltip);

        var glance = GlanceUsage.From(snap, 1000L);
        var line = glance.Lines.Single(l => l.Section == SoftwareSectionId.Allmodels);
        Assert.Equal("Allmodels", line.Label);
        Assert.Equal("$0.27 / $10.00", line.DisplayTitle);
        Assert.True(line.IsCapBar);
    }

    [Fact]
    public void QuotaThresholdTriggersWhenEnabledAndSilentByDefault()
    {
        Assert.False(QuotaRuleId.AllmodelsCredits.DefaultEnabled());

        static UsageSnapshot SnapAt(double balanceUsd, double recentTopupUsd, long atMs)
        {
            var provider = AllmodelsUsageParser.BuildSnapshot(balanceUsd, recentTopupUsd);
            return new UsageSnapshot(
                atMs,
                Providers: new[] { provider },
                SectionHealth: new[]
                {
                    new SectionHealth(
                        SoftwareSectionId.Allmodels.Wire(),
                        LastAttemptEpochMs: atMs,
                        LastSuccessEpochMs: atMs,
                        LastOutcome: "SUCCESS",
                        LastGoodMeters: provider.MeterList,
                        SignedIn: true)
                });
        }

        var prefs = new QuotaThresholdPreferences(
            MasterEnabled: true,
            EnabledRules: new HashSet<string> { QuotaRuleId.AllmodelsCredits.Wire() });

        var seed = QuotaThresholdEngine.Evaluate(SnapAt(9.5, 10.0, 1000L), 1000L, prefs, new Dictionary<string, QuotaThresholdState>(), quiet: false);
        Assert.Empty(seed.Alerts);

        var drop = QuotaThresholdEngine.Evaluate(SnapAt(7.5, 10.0, 2000L), 2000L, prefs, seed.States, quiet: false);
        var alert = Assert.Single(drop.Alerts);
        Assert.Equal(SoftwareSectionId.Allmodels, alert.Section);
        Assert.Equal("Allmodels: 20% credit quota used", alert.Body);
    }

    [Fact]
    public void SessionCookieMatcherRecognizesBetterAuthNames()
    {
        Assert.True(AllmodelsEndpoints.IsSessionCookieName("__Secure-better-auth.session_token"));
        Assert.True(AllmodelsEndpoints.IsSessionCookieName("better-auth.session_token"));
        Assert.True(AllmodelsEndpoints.IsSessionCookieName("allmodels.session_token"));
        Assert.False(AllmodelsEndpoints.IsSessionCookieName("__cf_bm"));
    }
}
