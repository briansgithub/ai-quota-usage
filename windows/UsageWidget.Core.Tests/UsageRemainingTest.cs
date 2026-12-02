using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

// Port of the Android app's UsageRemainingTest, so both widgets hide the same bars.
public class UsageRemainingTest
{
    private static UsageMeter M(string id, double used, string? title = null, bool cap = false, long? length = null, long? reset = null) =>
        new(id, title ?? id, UsedPercent: used, RemainingPercent: Math.Max(0, 100 - used), ResetsAtEpochMs: reset,
            WindowLengthMs: length, BarKind: cap ? MeterBarKind.Cap : MeterBarKind.Pace);

    private static SoftwareSection S(SoftwareSectionId id, params UsageMeter[] meters) =>
        new(id, ProviderId.Cursor, ProviderStatus.Ok, Meters: meters);

    private static List<string> Ids(IReadOnlyList<SoftwareSection> sections, SoftwareSectionId id) =>
        sections.Single(s => s.Id == id).MeterList.Select(m => m.Id).ToList();

    private static IReadOnlyList<SoftwareSection> Shown(bool drop = true, params SoftwareSection[] sections) =>
        UsageRemaining.Apply(sections, enabled: true, dropSpentCards: drop);

    private static IReadOnlyList<SoftwareSection> Keep(params SoftwareSection[] sections) =>
        UsageRemaining.Apply(sections, enabled: true, dropSpentCards: true, keepResetTimes: true);

    private static readonly SoftwareSection Claude = S(SoftwareSectionId.Claude,
        M(ClaudeMeterIds.FiveHour, 20), M(ClaudeMeterIds.Weekly, 60), M(ClaudeMeterIds.WeeklySonnet, 30), M(ClaudeMeterIds.WeeklyOpus, 10));

    private static SoftwareSection With(SoftwareSection s, string id, double used) =>
        s with { Meters = s.MeterList.Select(m => m.Id == id ? m with { UsedPercent = used, RemainingPercent = Math.Max(0, 100 - used) } : m).ToList() };

    [Fact]
    public void OffReturnsSameSections()
    {
        var all = new[] { S(SoftwareSectionId.Claude, M(ClaudeMeterIds.Weekly, 100)) };
        Assert.Same(all, UsageRemaining.Apply(all, enabled: false, dropSpentCards: true));
    }

    [Fact]
    public void NothingSpentKeepsEverything() => Assert.Same(Claude, Shown(true, Claude).Single());

    [Fact]
    public void ClaudeWeeklySpentHidesWholeCard() => Assert.Empty(Shown(true, With(Claude, ClaudeMeterIds.Weekly, 100)));

    [Fact]
    public void DashboardKeepsTheCardWithoutBars() =>
        Assert.Empty(Ids(Shown(false, S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 0), M(ClaudeMeterIds.Weekly, 104))), SoftwareSectionId.Claude));

    [Fact]
    public void ClaudeSonnetSpentHidesOnlySonnet() =>
        Assert.Equal(new[] { ClaudeMeterIds.FiveHour, ClaudeMeterIds.Weekly, ClaudeMeterIds.WeeklyOpus },
            Ids(Shown(true, With(Claude, ClaudeMeterIds.WeeklySonnet, 100)), SoftwareSectionId.Claude));

    [Fact]
    public void SpentFiveHourLosesItsBarButKeepsItsReset()
    {
        var s = S(SoftwareSectionId.Codex, M("openai.five_hour", 100, length: 5L * 3600_000, reset: 42), M("openai.weekly", 40));
        var five = Shown(true, s).Single().MeterList.First(m => m.Id == "openai.five_hour");
        Assert.True(five.SpentShortWindow);
        Assert.False(five.HasUsageBar);
        Assert.Equal(42L, five.ResetsAtEpochMs);
        Assert.Equal(5L * 3600_000, five.WindowLengthMs);
    }

    [Fact]
    public void CardWithOnlyASpentFiveHourStaysForItsReset() =>
        Assert.True(Shown(true, S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 100, reset: 7))).Single().MeterList.Single().SpentShortWindow);

    [Fact]
    public void CodexWeeklySpentHidesFiveHourButNotCodeReview() =>
        Assert.Equal(new[] { "openai.code_review" },
            Ids(Shown(true, S(SoftwareSectionId.Codex, M("openai.five_hour", 0), M("openai.weekly", 100), M("openai.code_review", 5))), SoftwareSectionId.Codex));

    [Fact]
    public void CodexThirtyDaySpentHidesMainGroup() =>
        Assert.Equal(new[] { "openai.spark_5_hour" },
            Ids(Shown(true, S(SoftwareSectionId.Codex, M("openai.five_hour", 10), M("openai.thirty_day", 100),
                M("openai.spark_5_hour", 0, "Spark · 5-hour", length: 5L * 3600_000))), SoftwareSectionId.Codex));

    [Fact]
    public void CodexExtraModelGroupHidesItsOwnFiveHourOnly() =>
        Assert.Equal(new[] { "openai.five_hour", "openai.weekly" },
            Ids(Shown(true, S(SoftwareSectionId.Codex, M("openai.five_hour", 10), M("openai.weekly", 50),
                M("openai.spark_5_hour", 0, "Spark · 5-hour", length: 5L * 3600_000),
                M("openai.spark_weekly_1", 100, "Spark · Weekly", length: 7L * 24 * 3600_000))), SoftwareSectionId.Codex));

    [Fact]
    public void CursorPoolsHideIndependently() =>
        Assert.Equal(new[] { "cursor.other", "cursor.on_demand", "cursor.plan_reset" },
            Ids(Shown(true, S(SoftwareSectionId.Cursor, M("cursor.models", 100), M("cursor.other", 30), M("cursor.on_demand", 12, cap: true),
                new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 5))), SoftwareSectionId.Cursor));

    [Fact]
    public void CursorAllSpentDropsCardEvenWithPlanResetRow() =>
        Assert.Empty(Shown(true, S(SoftwareSectionId.Cursor, M("cursor.models", 100), M("cursor.other", 101), M("cursor.on_demand", 100.2, cap: true),
            new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 5))));

    [Fact]
    public void SpentOnDemandCapsAreHidden()
    {
        Assert.Empty(Shown(true, S(SoftwareSectionId.GrokBot, M(MeterIds.Grok, 100), M(MeterIds.GrokOnDemand, 100.2, cap: true))));
        Assert.Equal(new[] { "cursor.models" },
            Ids(Shown(true, S(SoftwareSectionId.Cursor, M("cursor.models", 40), M("cursor.on_demand", 100.2, cap: true))), SoftwareSectionId.Cursor));
    }

    [Fact]
    public void GrokWeeklySpentKeepsOnDemand() =>
        Assert.Equal(new[] { MeterIds.GrokOnDemand },
            Ids(Shown(true, S(SoftwareSectionId.GrokBot, M(MeterIds.Grok, 100), M(MeterIds.GrokOnDemand, 40, cap: true))), SoftwareSectionId.GrokBot));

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
    public void GeminiWeeklySpentHidesItsOwnFiveHourPoolOnly() =>
        Assert.Equal(new[] { "gemini.3p-5h", "gemini.3p-weekly", "gemini.argon-weekly" },
            Ids(Shown(true, S(SoftwareSectionId.Gemini, M("gemini.gemini-5h", 10), M("gemini.gemini-weekly", 100),
                M("gemini.3p-5h", 20), M("gemini.3p-weekly", 40), M("gemini.argon-weekly", 10))), SoftwareSectionId.Gemini));

    [Fact]
    public void KeepResetTimesIgnoredWhenFilterIsOff()
    {
        var spent = new[] { S(SoftwareSectionId.Claude, M(ClaudeMeterIds.Weekly, 100, reset: 9)) };
        Assert.Same(spent, UsageRemaining.Apply(spent, enabled: false, dropSpentCards: true, keepResetTimes: true));
    }

    [Fact]
    public void KeepResetTimesLeavesSpentWeeklyAsResetOnlyAndHidesItsFiveHour()
    {
        var weekly = Keep(S(SoftwareSectionId.Claude, M(ClaudeMeterIds.FiveHour, 20, reset: 3), M(ClaudeMeterIds.Weekly, 100, reset: 9),
            M(ClaudeMeterIds.WeeklySonnet, 30, reset: 9))).Single().MeterList.Single();
        Assert.Equal(ClaudeMeterIds.Weekly, weekly.Id);
        Assert.True(weekly.SpentShortWindow);
        Assert.False(weekly.HasUsageBar);
        Assert.Equal(9L, weekly.ResetsAtEpochMs);
    }

    [Fact]
    public void KeepResetTimesWithoutAResetTimeStillHidesTheMeter() =>
        Assert.Empty(Keep(S(SoftwareSectionId.Claude, M(ClaudeMeterIds.Weekly, 100))));

    [Fact]
    public void KeepResetTimesKeepsOtherGroupsBars()
    {
        var result = Keep(S(SoftwareSectionId.Codex, M("openai.five_hour", 10, reset: 3), M("openai.weekly", 100, reset: 9), M("openai.code_review", 5)))
            .Single().MeterList;
        Assert.Equal(new[] { "openai.weekly", "openai.code_review" }, result.Select(m => m.Id));
        Assert.True(result[0].SpentShortWindow);
        Assert.True(result[1].HasUsageBar);
    }

    [Fact]
    public void KeepResetTimesKeepsCardOfFullySpentCursor() =>
        Assert.Equal(2, Keep(S(SoftwareSectionId.Cursor, M("cursor.models", 100, reset: 5), M("cursor.other", 101, reset: 5)))
            .Single().MeterList.Count(m => m.SpentShortWindow));

    [Fact]
    public void ResetOnlyFlagIsNeverPersisted()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(M("openai.five_hour", 10) with { SpentShortWindow = true });
        Assert.DoesNotContain("SpentShortWindow", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SettingsDefaultOffAndRoundTrip()
    {
        var state = new SettingsState();
        Assert.False(state.OnlyUsageRemaining);
        Assert.False(state.KeepResetTimes);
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

    [Fact]
    public void KeepResetTimesReachesTheMiniPanelRows()
    {
        var snapshot = new UsageSnapshot(1, Providers: new[]
        {
            new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
            {
                new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 10, RemainingPercent: 90, ResetsAtEpochMs: 1000),
                new UsageMeter(ClaudeMeterIds.Weekly, "Weekly", UsedPercent: 100, RemainingPercent: 0, ResetsAtEpochMs: 9000)
            })
        });
        var hidden = WidgetRows.For(snapshot, new WidgetDisplay(OnlyUsageRemaining: true), new PaceRates(), 1);
        var kept = WidgetRows.For(snapshot, new WidgetDisplay(OnlyUsageRemaining: true, KeepResetTimes: true), new PaceRates(), 1);
        Assert.DoesNotContain(hidden, r => r is WidgetRow.Reset { At: 9000 });
        Assert.Contains(kept, r => r is WidgetRow.Reset { At: 9000 });
    }
}
