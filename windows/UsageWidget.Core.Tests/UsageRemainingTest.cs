using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class UsageRemainingTest
{
    private static UsageMeter M(string id, double used, string? title = null, bool cap = false, long? lengthMs = null) =>
        new(id, title ?? id, UsedPercent: used, RemainingPercent: Percent.RemainingFromUsed(used),
            WindowLengthMs: lengthMs, BarKind: cap ? MeterBarKind.Cap : MeterBarKind.Pace);

    private static SoftwareSection S(SoftwareSectionId id, params UsageMeter[] meters) =>
        new(id, ProviderId.Cursor, ProviderStatus.Ok, Meters: meters);

    private static IReadOnlyList<string> Ids(IReadOnlyList<SoftwareSection> sections, SoftwareSectionId id) =>
        sections.Single(s => s.Id == id).MeterList.Select(m => m.Id).ToList();

    private static IReadOnlyList<SoftwareSection> Shown(bool drop, params SoftwareSection[] sections) =>
        UsageRemaining.Apply(sections, enabled: true, dropSpentCards: drop);

    private static readonly SoftwareSection Claude = S(SoftwareSectionId.Claude,
        M(ClaudeMeterIds.FiveHour, 20), M(ClaudeMeterIds.Weekly, 60), M(ClaudeMeterIds.WeeklySonnet, 30), M(ClaudeMeterIds.WeeklyOpus, 10));

    private static SoftwareSection Spend(SoftwareSection s, string id) =>
        s with { Meters = s.MeterList.Select(m => m.Id == id ? m with { UsedPercent = 100, RemainingPercent = 0 } : m).ToList() };

    [Fact]
    public void OffReturnsSameSections()
    {
        var all = new[] { S(SoftwareSectionId.Claude, M(ClaudeMeterIds.Weekly, 100)) };
        Assert.Same(all, UsageRemaining.Apply(all, enabled: false, dropSpentCards: true));
    }

    [Fact]
    public void NothingSpentKeepsEverything() => Assert.Same(Claude, Shown(true, Claude).Single());

    [Fact]
    public void ClaudeWeeklySpentHidesWholeCardOnWidget() =>
        Assert.Empty(Shown(true, Spend(Claude, ClaudeMeterIds.Weekly)));

    [Fact]
    public void WithoutDroppingTheCardStaysWithoutBars()
    {
        var spent = S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 0), M(ClaudeMeterIds.Weekly, 104));
        Assert.Empty(Ids(Shown(false, spent), SoftwareSectionId.Claude));
    }

    [Fact]
    public void ClaudeSonnetSpentHidesOnlySonnet() =>
        Assert.Equal(new[] { ClaudeMeterIds.FiveHour, ClaudeMeterIds.Weekly, ClaudeMeterIds.WeeklyOpus },
            Ids(Shown(true, Spend(Claude, ClaudeMeterIds.WeeklySonnet)), SoftwareSectionId.Claude));

    [Fact]
    public void SpentFiveHourLosesItsBarButKeepsItsReset()
    {
        var s = S(SoftwareSectionId.Codex,
            M("openai.five_hour", 100) with { ResetsAtEpochMs = 42, WindowLengthMs = 5L * 3_600_000 },
            M("openai.weekly", 40));
        var five = Shown(true, s).Single().MeterList.First(m => m.Id == "openai.five_hour");
        Assert.True(five.SpentShortWindow);
        Assert.False(five.HasUsageBar);
        Assert.Equal(42L, five.ResetsAtEpochMs);
        Assert.Equal(5L * 3_600_000, five.WindowLengthMs);
    }

    [Fact]
    public void CardWithOnlyASpentFiveHourStaysForItsReset()
    {
        var s = S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 100) with { ResetsAtEpochMs = 7 });
        Assert.True(Shown(true, s).Single().MeterList.Single().SpentShortWindow);
    }

    [Fact]
    public void CodexWeeklySpentHidesFiveHourButNotCodeReview()
    {
        var s = S(SoftwareSectionId.Codex, M("openai.five_hour", 0), M("openai.weekly", 100), M("openai.code_review", 5));
        Assert.Equal(new[] { "openai.code_review" }, Ids(Shown(true, s), SoftwareSectionId.Codex));
    }

    [Fact]
    public void CodexThirtyDaySpentHidesMainGroup()
    {
        var s = S(SoftwareSectionId.Codex, M("openai.five_hour", 10), M("openai.thirty_day", 100),
            M("openai.spark_5_hour", 0, "Spark · 5-hour", lengthMs: 5L * 3_600_000));
        Assert.Equal(new[] { "openai.spark_5_hour" }, Ids(Shown(true, s), SoftwareSectionId.Codex));
    }

    [Fact]
    public void CodexExtraModelGroupHidesItsOwnFiveHourOnly()
    {
        var s = S(SoftwareSectionId.Codex, M("openai.five_hour", 10), M("openai.weekly", 50),
            M("openai.spark_5_hour", 0, "Spark · 5-hour", lengthMs: 5L * 3_600_000),
            M("openai.spark_weekly_1", 100, "Spark · Weekly", lengthMs: 7L * 24 * 3_600_000));
        Assert.Equal(new[] { "openai.five_hour", "openai.weekly" }, Ids(Shown(true, s), SoftwareSectionId.Codex));
    }

    [Fact]
    public void CursorPoolsHideIndependently()
    {
        var s = S(SoftwareSectionId.Cursor, M("cursor.models", 100), M("cursor.other", 30), M("cursor.on_demand", 12, cap: true),
            new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 5));
        Assert.Equal(new[] { "cursor.other", "cursor.on_demand", "cursor.plan_reset" }, Ids(Shown(true, s), SoftwareSectionId.Cursor));
    }

    [Fact]
    public void CursorAllSpentDropsCardEvenWithPlanResetRow()
    {
        var s = S(SoftwareSectionId.Cursor, M("cursor.models", 100), M("cursor.other", 101), M("cursor.on_demand", 100.2, cap: true),
            new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 5));
        Assert.Empty(Shown(true, s));
    }

    [Fact]
    public void SpentOnDemandCapsAreHidden()
    {
        Assert.Empty(Shown(true, S(SoftwareSectionId.GrokBot, M(MeterIds.Grok, 100), M(MeterIds.GrokOnDemand, 100.2, cap: true))));
        var cursor = S(SoftwareSectionId.Cursor, M("cursor.models", 40), M("cursor.on_demand", 100.2, cap: true));
        Assert.Equal(new[] { "cursor.models" }, Ids(Shown(true, cursor), SoftwareSectionId.Cursor));
    }

    [Fact]
    public void GrokWeeklySpentKeepsOnDemand()
    {
        var s = S(SoftwareSectionId.GrokBot, M(MeterIds.Grok, 100), M(MeterIds.GrokOnDemand, 40, cap: true));
        Assert.Equal(new[] { MeterIds.GrokOnDemand }, Ids(Shown(true, s), SoftwareSectionId.GrokBot));
    }

    [Fact]
    public void NinetyNineIsNotSpent()
    {
        var nearly = S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 0), M(ClaudeMeterIds.Weekly, 99));
        Assert.Same(nearly, Shown(true, nearly).Single());
    }

    [Fact]
    public void CardsWithoutBarsAreUntouched()
    {
        var signIn = new SoftwareSection(SoftwareSectionId.Claude, ProviderId.Claude, ProviderStatus.NeedsSignIn);
        Assert.Same(signIn, Shown(true, signIn).Single());
    }

    [Fact]
    public void StacksWithWidgetBarPills()
    {
        var snapshot = new UsageSnapshot(1, Providers: new[]
        {
            new ProviderSnapshot("openai", "Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.five_hour", "5-hour", UsedPercent: 10, RemainingPercent: 90),
                new UsageMeter("openai.weekly", "Weekly", UsedPercent: 100, RemainingPercent: 0),
                new UsageMeter("openai.code_review", "Review", UsedPercent: 10, RemainingPercent: 90)
            })
        });
        var pills = WidgetBars.Apply(UsageSections.From(snapshot, 1), new HashSet<string> { "openai.code_review" });
        Assert.DoesNotContain(UsageRemaining.Apply(pills, enabled: true, dropSpentCards: true), s => s.Id == SoftwareSectionId.Codex);
    }

    [Fact]
    public void GeminiWeeklySpentHidesItsOwnFiveHourPoolOnly()
    {
        var s = S(SoftwareSectionId.Gemini, M("gemini.gemini-5h", 10), M("gemini.gemini-weekly", 100),
            M("gemini.3p-5h", 20), M("gemini.3p-weekly", 40), M("gemini.argon-weekly", 10));
        Assert.Equal(new[] { "gemini.3p-5h", "gemini.3p-weekly", "gemini.argon-weekly" }, Ids(Shown(true, s), SoftwareSectionId.Gemini));
    }

    [Fact]
    public void SpentFlagIsNotPersisted()
    {
        var meter = new UsageMeter("openai.five_hour", "5-hour") { SpentShortWindow = true };
        Assert.DoesNotContain("spent", System.Text.Json.JsonSerializer.Serialize(meter), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GlanceHidesSpentQuotaWhenEnabled()
    {
        var snapshot = new UsageSnapshot(1, Providers: new[]
        {
            new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
            {
                new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 10, RemainingPercent: 90, ResetsAtEpochMs: 1000),
                new UsageMeter(ClaudeMeterIds.Weekly, "Weekly", UsedPercent: 100, RemainingPercent: 0, ResetsAtEpochMs: 9000)
            })
        });
        Assert.Contains(GlanceUsage.From(snapshot, 1).Lines, l => l.Label == "Claude Session");
        Assert.DoesNotContain(GlanceUsage.From(snapshot, 1, onlyUsageRemaining: true).Lines, l => l.Label.StartsWith("Claude", StringComparison.Ordinal));
    }
}
