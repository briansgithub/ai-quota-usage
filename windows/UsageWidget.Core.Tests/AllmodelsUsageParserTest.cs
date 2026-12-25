using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class AllmodelsUsageParserTest
{
    [Fact]
    public void ParsesBalanceAndHistoryFixturesIntoCapMeter()
    {
        var snapshot = AllmodelsUsageParser.ParseApi(
            Fixture.Load("allmodels-balance.json"),
            new[] { Fixture.Load("allmodels-history.json") });

        Assert.Equal(ProviderId.Allmodels.Wire(), snapshot.Id);
        Assert.Equal(ProviderStatus.Ok, snapshot.ProviderStatus);
        var meter = Assert.Single(snapshot.MeterList);
        Assert.Equal(AllmodelsMeterIds.Credits, meter.Id);
        Assert.Equal(MeterBarKind.Cap, meter.BarKind);
        Assert.Equal("$9.73 / $10.25 left", meter.Title);
        Assert.Equal(5, meter.DisplayUsedPercent);
        Assert.Equal(95, meter.DisplayRemainingPercent);
        Assert.Null(meter.ResetsAtEpochMs);
        Assert.DoesNotContain("cs_live_REDACTED", snapshot.DiagnosticJson ?? "");
    }

    [Fact]
    public void AggregatesMultipleHistoryPagesAndIgnoresNegativeEntries()
    {
        const string balance = """{"credits": 15000000, "balanceUsd": 15.0}""";
        const string page1 = """{"items": [{"amountCredits": 10000000}, {"amountCredits": -2500000}], "nextCursor": "cur_2"}""";
        const string page2 = """{"items": [{"amountCredits": 10000000}], "nextCursor": null}""";

        var snapshot = AllmodelsUsageParser.ParseApi(balance, new[] { page1, page2 });
        var meter = Assert.Single(snapshot.MeterList);
        Assert.Equal("$15.00 / $20.00 left", meter.Title);
        Assert.Equal(25, meter.DisplayUsedPercent);
        Assert.Equal(75, meter.DisplayRemainingPercent);
    }

    [Fact]
    public void HandlesZeroBalanceAndEmptyHistoryEdgeCases()
    {
        var emptyZero = AllmodelsUsageParser.BuildSnapshot(0.0, 0.0);
        Assert.Equal("$0.00 / $0.00 left", emptyZero.MeterList[0].Title);
        Assert.Equal(100, emptyZero.MeterList[0].DisplayUsedPercent);
        Assert.True(UsageRemaining.IsSpent(emptyZero.MeterList[0]));

        var balanceWithoutHistory = AllmodelsUsageParser.BuildSnapshot(5.0, 0.0);
        Assert.Equal("$5.00 / $5.00 left", balanceWithoutHistory.MeterList[0].Title);
        Assert.Equal(0, balanceWithoutHistory.MeterList[0].DisplayUsedPercent);

        var balanceExceedingHistory = AllmodelsUsageParser.BuildSnapshot(12.0, 10.0);
        Assert.Equal("$12.00 / $10.00 left", balanceExceedingHistory.MeterList[0].Title);
        Assert.Equal(0, balanceExceedingHistory.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void ParsesWebViewCombinedJsonAndBillingInnerTextFallback()
    {
        var combined = "{\"balance\": " + Fixture.Load("allmodels-balance.json") +
                       ", \"historyPages\": [" + Fixture.Load("allmodels-history.json") + "]}";
        var fromJson = AllmodelsUsageParser.ParseWebViewPayload(combined);
        Assert.Equal("$9.73 / $10.25 left", fromJson.MeterList[0].Title);
        Assert.Equal(5, fromJson.MeterList[0].DisplayUsedPercent);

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
        Assert.Equal("$9.73 / $10.25 left", fromText.MeterList[0].Title);
        Assert.Equal(5, fromText.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void RejectsSkeletonBalanceInBillingText()
    {
        Assert.Throws<ArgumentException>(() =>
            AllmodelsUsageParser.ParseBillingPageText("Billing\nCredit balance\n$00.00\n00,000,000 credits"));
    }

    [Fact]
    public void WidgetRowAndGlancePreserveRemainingDollarLabel()
    {
        var provider = AllmodelsUsageParser.ParseApi(
            Fixture.Load("allmodels-balance.json"),
            new[] { Fixture.Load("allmodels-history.json") });
        var snap = new UsageSnapshot(1000L, Providers: new[] { provider });
        var section = UsageSections.From(snap, 1000L).Single(s => s.Id == SoftwareSectionId.Allmodels);
        var rows = WidgetRows.Build(new[] { section }, 1000L);
        var meterRow = rows.OfType<WidgetRow.Meter>().Single();

        Assert.Equal("$9.73 / $10.25 left", meterRow.Title);
        Assert.Null(meterRow.ExpectedUsedPercent);
        Assert.True(meterRow.Value.IsCapBar);
        Assert.Contains("$9.73 / $10.25 left", meterRow.BarTooltip);
        Assert.Contains("5% used", meterRow.BarTooltip);

        var glance = GlanceUsage.From(snap, 1000L);
        var line = glance.Lines.Single(l => l.Section == SoftwareSectionId.Allmodels);
        Assert.Equal("Allmodels", line.Label);
        Assert.Equal("$9.73 / $10.25 left", line.DisplayTitle);
        Assert.True(line.IsCapBar);
    }

    [Fact]
    public void QuotaThresholdTriggersWhenEnabledAndSilentByDefault()
    {
        Assert.False(QuotaRuleId.AllmodelsCredits.DefaultEnabled());

        static UsageSnapshot SnapAt(double balanceUsd, double totalUsd, long atMs)
        {
            var provider = AllmodelsUsageParser.BuildSnapshot(balanceUsd, totalUsd);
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
