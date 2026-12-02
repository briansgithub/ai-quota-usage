using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class RatioLearnerTest
{
    private const long T0 = 2_000_000_000_000L;
    private const long Min = 60_000L;
    private const long Hour = 3_600_000L;
    private const long Day = 24 * Hour;
    private const long FiveReset = T0 + 4 * Hour;
    private const long WeekReset = T0 + 3 * Day;

    private static UsageMeter M(string id, double used, long? reset, string? title = null) =>
        new(id, title ?? id, UsedPercent: used, ResetsAtEpochMs: reset);

    private static UsageSnapshot Codex(long successAt, params UsageMeter[] meters) => new(
        successAt,
        Providers: new[] { new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: meters) },
        SectionHealth: new[] { new SectionHealth("codex", LastAttemptEpochMs: successAt, LastSuccessEpochMs: successAt, LastOutcome: "SUCCESS") });

    private static UsageSnapshot CodexRound(long at, double five, double week, long fiveReset = FiveReset, long weekReset = WeekReset) =>
        Codex(at, M("openai.five_hour", five, fiveReset), M("openai.weekly", week, weekReset));

    private static readonly PacePair CodexPair =
        RatioLearner.Pairs(CodexRound(T0, 0, 0)).Single(p => p.Key == "codex");

    private static IReadOnlyList<PaceSample> Run(params UsageSnapshot[] rounds)
    {
        IReadOnlyList<PaceSample> samples = Array.Empty<PaceSample>();
        for (var i = 1; i < rounds.Length; i++)
            samples = RatioLearner.Observe(samples, rounds[i - 1], rounds[i], rounds[i].FetchedAtEpochMs);
        return samples;
    }

    private static PaceSample S(double five, double week, long updatedAt = T0, long longReset = WeekReset, long fiveReset = FiveReset, string pair = "codex") =>
        new(pair, fiveReset, longReset, five, week, updatedAt);

    [Fact]
    public void AccumulatesDeltasWithinOneFiveHourWindow()
    {
        var samples = Run(
            CodexRound(T0, 10, 20),
            CodexRound(T0 + 15 * Min, 20, 22),
            CodexRound(T0 + 30 * Min, 35, 25));
        var s = Assert.Single(samples);
        Assert.Equal("codex", s.Pair);
        Assert.Equal(25.0, s.FiveDelta, 6);
        Assert.Equal(5.0, s.LongDelta, 6);
        Assert.Equal(FiveReset, s.FiveResetMs);
        Assert.Equal(T0 + 30 * Min, s.UpdatedAtMs);
    }

    [Fact]
    public void RolloverStartsNewSampleWithoutCrossingTheBoundary()
    {
        var nextReset = FiveReset + 5 * Hour;
        var samples = Run(
            CodexRound(T0, 80, 30),
            CodexRound(T0 + 15 * Min, 90, 32),
            CodexRound(T0 + 30 * Min, 5, 33, fiveReset: nextReset),
            CodexRound(T0 + 45 * Min, 15, 34, fiveReset: nextReset));
        Assert.Equal(2, samples.Count);
        var first = samples.Single(s => s.FiveResetMs == FiveReset);
        var second = samples.Single(s => s.FiveResetMs == nextReset);
        Assert.Equal(10.0, first.FiveDelta, 6);
        Assert.Equal(2.0, first.LongDelta, 6);
        Assert.Equal(10.0, second.FiveDelta, 6);
        Assert.Equal(1.0, second.LongDelta, 6);
    }

    [Fact]
    public void ManualResetOfTheLongWindowIsNotCounted()
    {
        // Weekly window moved (manual reset): that round is skipped.
        var moved = Run(
            CodexRound(T0, 10, 60),
            CodexRound(T0 + 15 * Min, 20, 0, weekReset: T0 + 7 * Day));
        Assert.Empty(moved);
        // Weekly dropped with an unchanged reset: also a reset, also skipped.
        var dropped = Run(
            CodexRound(T0, 10, 60),
            CodexRound(T0 + 15 * Min, 20, 2));
        Assert.Empty(dropped);
    }

    [Fact]
    public void StaleOrFailedRoundsAreIgnored()
    {
        var previous = CodexRound(T0, 10, 20);
        // Same last-success time: this round's meters are last-good copies, not a fresh fetch.
        var stale = CodexRound(T0 + 15 * Min, 30, 25) with
        {
            SectionHealth = new[] { new SectionHealth("codex", LastAttemptEpochMs: T0 + 15 * Min, LastSuccessEpochMs: T0, LastOutcome: "NETWORK") }
        };
        Assert.Empty(RatioLearner.Observe(Array.Empty<PaceSample>(), previous, stale, T0 + 15 * Min));
    }

    [Fact]
    public void IdleWindowThatStartsThisRoundCounts()
    {
        var samples = Run(
            Codex(T0, M("openai.five_hour", 0, null), M("openai.weekly", 20, WeekReset)),
            CodexRound(T0 + 15 * Min, 8, 21));
        var s = Assert.Single(samples);
        Assert.Equal(8.0, s.FiveDelta, 6);
    }

    [Fact]
    public void RatioOfSumsLetsLargeWindowsDominate()
    {
        // One full window at 20%, plus three tiny noisy windows that look like 100%.
        var samples = new[] { S(100, 20), S(3, 3, fiveReset: 1), S(3, 3, fiveReset: 2), S(3, 3, fiveReset: 3) };
        var estimate = RatioLearner.Estimate(samples, CodexPair, 12.0, null, T0);
        // (20 + 9 + 6) / (100 + 9 + 50) = 22%; a mean of ratios would be 80%.
        Assert.Equal(100.0 * 35 / 159, estimate.Rate, 6);
        Assert.Equal(4, estimate.Samples);
        Assert.Equal(109.0, estimate.ObservedFivePoints, 6);
    }

    [Fact]
    public void RecentRateUsesOnlyLastThreeUsableWindowsWithoutPrior()
    {
        var samples = new[]
        {
            S(100, 40, fiveReset: 1),                 // oldest: outside the last three
            S(50, 5, fiveReset: 2),
            S(2, 2, fiveReset: 5),                    // below MinFiveDelta: ignored
            S(30, 6, fiveReset: 3),
            S(20, 4, fiveReset: 4),
            S(40, 99, fiveReset: 4, pair: "claude"),  // other model
        };
        var e = RatioLearner.Estimate(samples, CodexPair, 12.0, null, T0);
        Assert.Equal(100.0 * (5 + 6 + 4) / (50 + 30 + 20), e.RecentRate!.Value, 6);
        Assert.Equal(3, e.RecentSamples);
        // The blended rate is unchanged by the comparison metric
        var blendOnly = 100.0 * (40 + 5 + 6 + 4 + 12.0 / 100.0 * RatioLearner.PriorFivePoints) / (100 + 50 + 30 + 20 + RatioLearner.PriorFivePoints);
        Assert.Equal(blendOnly, e.Rate, 6);
    }

    [Fact]
    public void RecentRateIsNullWithoutUsableWindows()
    {
        var e = RatioLearner.Estimate(new[] { S(2, 1) }, CodexPair, 12.0, null, T0);
        Assert.Null(e.RecentRate);
        Assert.Equal(0, e.RecentSamples);
        var (rate, count) = RatioLearner.Recent(new[] { S(10, 2) }, "codex");
        Assert.Equal(20.0, rate!.Value, 6);
        Assert.Equal(1, count);
    }

    [Fact]
    public void RecentSamplesWeighMoreAndCurrentWeekCountsDouble()
    {
        var old = S(100, 40, updatedAt: T0 - 14 * Day, longReset: WeekReset - 14 * Day, fiveReset: 1);
        var recent = S(100, 10, updatedAt: T0, longReset: WeekReset - 7 * Day, fiveReset: 2);
        var decayed = RatioLearner.Estimate(new[] { old, recent }, CodexPair, 12.0, null, T0);
        // Old sample has weight 0.25: (10 + 10 + 6) / (25 + 100 + 50).
        Assert.Equal(100.0 * 26 / 175, decayed.Rate, 6);

        var thisWeek = S(100, 40, longReset: WeekReset, fiveReset: 3);
        var lastWeek = S(100, 10, longReset: WeekReset - 7 * Day, fiveReset: 4);
        var plain = RatioLearner.Estimate(new[] { thisWeek, lastWeek }, CodexPair, 12.0, null, T0);
        var boosted = RatioLearner.Estimate(new[] { thisWeek, lastWeek }, CodexPair, 12.0, WeekReset, T0);
        Assert.Equal(100.0 * 56 / 250, plain.Rate, 6);
        Assert.Equal(100.0 * 96 / 350, boosted.Rate, 6);
    }

    [Fact]
    public void ShrinksToThePriorWithLittleOrNoData()
    {
        var none = RatioLearner.Estimate(Array.Empty<PaceSample>(), CodexPair, 12.0, null, T0);
        Assert.Equal(12.0, none.Rate, 6);
        Assert.Equal(0, none.Samples);

        // Under 3 points of 5-hour use is ignored.
        var tiny = RatioLearner.Estimate(new[] { S(2, 2) }, CodexPair, 12.0, null, T0);
        Assert.Equal(12.0, tiny.Rate, 6);
        Assert.Equal(0, tiny.Samples);

        // 5 points at 100% barely moves it: (5 + 6) / (5 + 50) = 20%.
        var small = RatioLearner.Estimate(new[] { S(5, 5) }, CodexPair, 12.0, null, T0);
        Assert.Equal(20.0, small.Rate, 6);

        // A full window carries about 2/3 of the weight: (30 + 6) / 150 = 24%.
        var full = RatioLearner.Estimate(new[] { S(100, 30) }, CodexPair, 12.0, null, T0);
        Assert.Equal(24.0, full.Rate, 6);
    }

    [Fact]
    public void LearnedRateIsClampedToTwoToSixtyPercent()
    {
        Assert.Equal(RatioLearner.LearnedMin, RatioLearner.Estimate(new[] { S(1000, 0) }, CodexPair, 12.0, null, T0).Rate, 6);
        Assert.Equal(RatioLearner.LearnedMax, RatioLearner.Estimate(new[] { S(100, 1000) }, CodexPair, 12.0, null, T0).Rate, 6);
    }

    [Fact]
    public void PrunesByAgeAndCountPerPair()
    {
        var old = S(10, 1, updatedAt: T0 - 29 * Day, fiveReset: -1);
        var many = Enumerable.Range(0, 70).Select(i => S(10, 1, updatedAt: T0 - i * Hour, fiveReset: i)).ToList();
        var other = S(10, 1, pair: "claude");
        var pruned = RatioLearner.Prune(many.Append(old).Append(other), T0);
        Assert.Equal(RatioLearner.MaxSamplesPerPair, pruned.Count(s => s.Pair == "codex"));
        Assert.DoesNotContain(pruned, s => s.UpdatedAtMs < T0 - 59 * Hour && s.Pair == "codex");
        Assert.Single(pruned, s => s.Pair == "claude");
    }

    [Fact]
    public void PairsCodexExtraModelsByTitle()
    {
        UsageSnapshot Round(long at, double five, double week) => Codex(at,
            M("openai.five_hour", 10, FiveReset),
            M("openai.weekly", 20, WeekReset),
            M("openai.gpt_5_codex_spark_5_hour", five, FiveReset, "GPT-5 Codex Spark · 5-hour"),
            M("openai.gpt_5_codex_spark_weekly", week, WeekReset, "GPT-5 Codex Spark · Weekly"),
            M("openai.lonely_5_hour", 5, FiveReset, "Lonely · 5-hour"));

        var pairs = RatioLearner.Pairs(Round(T0, 0, 0));
        var spark = Assert.Single(pairs, p => p.Key == "codex:GPT-5 Codex Spark");
        Assert.Equal("openai.gpt_5_codex_spark_5_hour", spark.FiveId);
        Assert.Equal("openai.gpt_5_codex_spark_weekly", spark.LongId);
        Assert.DoesNotContain(pairs, p => p.Key == "codex:Lonely");

        var samples = Run(Round(T0, 10, 4), Round(T0 + 15 * Min, 30, 9));
        var s = Assert.Single(samples);
        Assert.Equal("codex:GPT-5 Codex Spark", s.Pair);
        Assert.Equal(20.0, s.FiveDelta, 6);
        Assert.Equal(5.0, s.LongDelta, 6);
    }

    [Fact]
    public void SettingsRecordSamplesAndExposeLearnedRates()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.True(settings.LearnPaceRate);
        settings.RecordPaceSamples(CodexRound(T0, 0, 10), CodexRound(T0 + 15 * Min, 100, 40), T0 + 15 * Min);
        Assert.Single(settings.PaceSamples());
        // (30 + 6) / (100 + 50) with the current-week ×2: (60 + 6) / (200 + 50) = 26.4%.
        Assert.Equal(26.4, settings.PaceRatesValue().RateFor("codex"), 6);
        Assert.Equal(26.4, settings.AlertPreferencesValue().Rates.RateFor("codex"), 6);
        Assert.Equal(12.0, settings.PaceRatesValue().RateFor("claude"), 6);
        settings.LearnPaceRate = false;
        Assert.Equal(12.0, settings.PaceRatesValue().RateFor("codex"), 6);
    }

    [Fact]
    public void GeminiLearnsFiveHourRateAndPlansSessions()
    {
        UsageSnapshot GeminiRound(long at, double fiveUsed, double weekUsed, double tpFiveUsed, double tpWeekUsed) => new(
            at,
            Providers: new[]
            {
                new ProviderSnapshot("gemini", "Gemini (Antigravity)", "OK", Meters: new[]
                {
                    new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: fiveUsed, RemainingPercent: 100.0 - fiveUsed, ResetsAtEpochMs: FiveReset),
                    new UsageMeter("gemini.gemini-weekly", "Gemini weekly", UsedPercent: weekUsed, RemainingPercent: 100.0 - weekUsed, ResetsAtEpochMs: WeekReset),
                    new UsageMeter("gemini.3p-5h", "Third-party 5-hour", UsedPercent: tpFiveUsed, RemainingPercent: 100.0 - tpFiveUsed, ResetsAtEpochMs: FiveReset),
                    new UsageMeter("gemini.3p-weekly", "Third-party weekly", UsedPercent: tpWeekUsed, RemainingPercent: 100.0 - tpWeekUsed, ResetsAtEpochMs: WeekReset)
                })
            },
            SectionHealth: new[] { new SectionHealth("gemini", LastSuccessEpochMs: at, SignedIn: true) });

        var settings = new AppSettings(new MemorySettingsStore());
        var prev = GeminiRound(T0, 0, 0, 0, 0);
        var cur = GeminiRound(T0 + 15 * Min, 50, 15, 100, 40);
        settings.RecordPaceSamples(prev, cur, cur.FetchedAtEpochMs);

        var rates = settings.PaceRatesValue();
        Assert.Equal(24.0, rates.RateFor("gemini:main"), 6);
        Assert.Equal(34.4, rates.RateFor("gemini:3p"), 6);

        var section = UsageSections.From(cur, cur.FetchedAtEpochMs).Single(s => s.Id == SoftwareSectionId.Gemini);
        var all = PacingPlanner.ForSectionAll(section, cur.FetchedAtEpochMs, rates);
        Assert.Equal(2, all.Count);
        var google = all.Single(x => x.WeeklyMeterId == "gemini.gemini-weekly").Result;
        Assert.Equal(24.0, google.PercentPerWindow, 6);
        Assert.Equal(5, google.WindowsNeeded);
        Assert.Contains("4 more", google.Line);

        var tp = all.Single(x => x.WeeklyMeterId == "gemini.3p-weekly").Result;
        Assert.Equal(34.4, tp.PercentPerWindow, 6);
        Assert.Equal(2, tp.WindowsNeeded);
        Assert.Contains("2 windows", tp.Line);
    }
}
