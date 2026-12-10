using Xunit;

namespace UsageWidget.Tests;

public class GeminiWebUsageParserTest
{
    private static readonly long FetchedAt = DateTimeOffset.Parse("2026-12-10T18:25:00Z").ToUnixTimeMilliseconds();

    [Fact]
    public void ParsesGraphQlPoolsAndTier()
    {
        var raw = Fixture.Load("gemini-web-usage.json");
        var snap = GeminiWebUsageParser.ParseGraphQl(raw, FetchedAt);

        Assert.Equal(ProviderId.GeminiWeb.Wire(), snap.Id);
        Assert.Equal(ProviderStatus.Ok, snap.ProviderStatus);
        Assert.Equal("Pro", snap.PlanLabel);
        Assert.Equal(2, snap.MeterList.Count);

        var five = snap.MeterList[0];
        Assert.Equal(GeminiWebMeterIds.FiveHour, five.Id);
        Assert.Equal(22, five.DisplayUsedPercent);
        Assert.Equal(78, five.DisplayRemainingPercent);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T20:33:00Z").ToUnixTimeMilliseconds(), five.ResetsAtEpochMs);
        Assert.Equal(GeminiWebMeterIds.FiveHourMs, five.WindowLengthMs);

        var weekly = snap.MeterList[1];
        Assert.Equal(GeminiWebMeterIds.Weekly, weekly.Id);
        Assert.Equal(4, weekly.DisplayUsedPercent);
        Assert.Equal(96, weekly.DisplayRemainingPercent);
        Assert.Equal(DateTimeOffset.Parse("2026-12-15T05:33:00Z").ToUnixTimeMilliseconds(), weekly.ResetsAtEpochMs);
        Assert.Equal(GeminiWebMeterIds.WeekMs, weekly.WindowLengthMs);
    }

    [Fact]
    public void StripsXssiPrefix()
    {
        var raw = ")]}'\n" + Fixture.Load("gemini-web-usage.json");
        var snap = GeminiWebUsageParser.ParseGraphQl(raw, FetchedAt);
        Assert.Equal(2, snap.MeterList.Count);
        Assert.Equal(22, snap.MeterList[0].DisplayUsedPercent);
    }

    [Fact]
    public void RejectsIneligibleAccount()
    {
        var raw = """[{"data":{"viewer":{"status":{"featureGates":{"canSeeUsageLimits":false}},"if_can_see_usage_limits":null}}}]""";
        Assert.Throws<ArgumentException>(() => GeminiWebUsageParser.ParseGraphQl(raw, FetchedAt));
    }

    [Fact]
    public void ExtractsRelayPreloadAndSignatureFromHtml()
    {
        var payload = Fixture.Load("gemini-web-usage.json").Trim();
        var half = payload.Length / 2;
        static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
        var html = $$"""
            <html><body>
            <script type="application/json" data-bg3-relay-preload="">{"expected":[{"id":"usage:0","querySignature":"NEW_SIG_123="}]}</script>
            <script type="application/json" data-bg3-relay-preload="">{"events":[{"id":"usage:0","kind":"chunk","chunk":"{{Esc(payload[..half])}}"}]}</script>
            <script type="application/json" data-bg3-relay-preload="">{"events":[{"id":"usage:0","kind":"chunk","chunk":"{{Esc(payload[half..])}}"},{"id":"usage:0","kind":"complete"}]}</script>
            </body></html>
            """;

        var extract = GeminiWebUsageParser.ExtractPreloadFromHtml(html);
        Assert.Equal("NEW_SIG_123=", extract.QuerySignature);
        Assert.NotNull(extract.PayloadJson);

        var snap = GeminiWebUsageParser.ParseGraphQl(extract.PayloadJson!, FetchedAt, "ssr");
        Assert.Equal("ssr", snap.Source);
        Assert.Equal(22, snap.MeterList[0].DisplayUsedPercent);
        Assert.Equal(4, snap.MeterList[1].DisplayUsedPercent);
    }

    [Fact]
    public void DetectsSignedOutHtml()
    {
        Assert.True(GeminiWebUsageParser.IsSignedOutHtml("<html></html>", "https://accounts.google.com/v3/signin"));
        Assert.True(GeminiWebUsageParser.IsSignedOutHtml("""<script>WIZ_global_data={"Lz8rbb":false};</script>"""));
        Assert.False(GeminiWebUsageParser.IsSignedOutHtml("""<script>WIZ_global_data={"Lz8rbb":true};</script>""", "https://gemini.google.com/usage"));
    }

    [Fact]
    public void ParsesPageTextFallback()
    {
        var text = """
            Usage limits PRO
            Current usage
            22% used
            Resets at 3:32 PM
            Weekly limit
            Resets Dec 15 at 12:32 AM
            4% used
            """;
        var snap = GeminiWebUsageParser.ParsePageText(text, FetchedAt);
        Assert.Equal(2, snap.MeterList.Count);
        Assert.Equal(22, snap.MeterList[0].DisplayUsedPercent);
        Assert.NotNull(snap.MeterList[0].ResetsAtEpochMs);
        Assert.Equal(4, snap.MeterList[1].DisplayUsedPercent);
        Assert.NotNull(snap.MeterList[1].ResetsAtEpochMs);
    }

    [Fact]
    public void IntegratesWithSectionsPacingAndUsageRemaining()
    {
        var raw = Fixture.Load("gemini-web-usage.json");
        var provider = GeminiWebUsageParser.ParseGraphQl(raw, FetchedAt);
        var snapshot = new UsageSnapshot(FetchedAt, Providers: new[] { provider });
        var sections = UsageSections.From(snapshot, FetchedAt);
        var section = sections.First(s => s.Id == SoftwareSectionId.GeminiWeb);

        Assert.Equal(ProviderStatus.Ok, section.Status);
        Assert.Equal(2, section.MeterList.Count);
        Assert.NotNull(PacingPlanner.ForSection(section, FetchedAt));
        Assert.Contains(WidgetBars.Catalog, o => o.MeterId == GeminiWebMeterIds.FiveHour);
        Assert.Contains(WidgetBars.Catalog, o => o.MeterId == GeminiWebMeterIds.Weekly);
        Assert.Equal("gemini_web.five_hour", ResetDetector.NotifyGroup(GeminiWebMeterIds.FiveHour));

        var spentWeekly = section with
        {
            Meters = section.MeterList.Select(m => m.Id == GeminiWebMeterIds.Weekly ? m with { UsedPercent = 100.0, RemainingPercent = 0.0 } : m).ToList()
        };
        var spent = UsageRemaining.SpentMeterIds(spentWeekly);
        Assert.Contains(GeminiWebMeterIds.FiveHour, spent);
        Assert.Contains(GeminiWebMeterIds.Weekly, spent);
    }

    [Fact]
    public void SessionStoreAndPasteRecognizeGeminiWebCookies()
    {
        var store = new MemoryCookieStore();
        Assert.False(store.HasSession(ProviderId.GeminiWeb));
        Assert.True(store.ImportRawCookies(ProviderId.GeminiWeb, "Cookie: __Secure-1PSID=abc; SID=def"));
        Assert.True(store.HasSession(ProviderId.GeminiWeb));
        store.Clear(ProviderId.GeminiWeb);
        Assert.False(store.HasSession(ProviderId.GeminiWeb));
    }

    [Fact]
    public void SnapshotMergerKeepsGeminiWebProviderAndMeters()
    {
        var raw = Fixture.Load("gemini-web-usage.json");
        var provider = GeminiWebUsageParser.ParseGraphQl(raw, FetchedAt);
        var merged = SnapshotMerger.Merge(
            UsageSnapshot.Empty(FetchedAt - 1000),
            new[]
            {
                new SnapshotMerger.ProviderRound(
                    ProviderId.GeminiWeb,
                    new ProviderResult.Success(provider),
                    SignedIn: true)
            },
            FetchedAt);

        var kept = merged.Provider(ProviderId.GeminiWeb);
        Assert.NotNull(kept);
        Assert.Equal(ProviderStatus.Ok, kept!.ProviderStatus);
        Assert.Equal(2, kept.MeterList.Count);

        var section = UsageSections.From(merged, FetchedAt).First(s => s.Id == SoftwareSectionId.GeminiWeb);
        Assert.Equal(ProviderStatus.Ok, section.Status);
        Assert.Equal(22, section.MeterList[0].DisplayUsedPercent);
        Assert.Equal(4, section.MeterList[1].DisplayUsedPercent);
    }
}
