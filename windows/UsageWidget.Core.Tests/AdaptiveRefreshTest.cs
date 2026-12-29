using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class AdaptiveRefreshTest
{
    private const long Sec = 1_000;
    private const long Min = 60_000;
    private const long T0 = 1_800_000_000_000;

    private static ProviderSnapshot Claude(double fiveHourUsed, long reset = T0 + 3 * 3_600_000) =>
        new(ProviderId.Claude.Wire(), "Claude", "ok", Meters: new[]
        {
            new UsageMeter("five_hour", "5-hour", UsedPercent: fiveHourUsed, ResetsAtEpochMs: reset),
            new UsageMeter("seven_day", "Weekly", UsedPercent: 10, ResetsAtEpochMs: T0 + 5 * 86_400_000L)
        });

    private static ProviderSnapshot Allmodels(double usedPct, string title) =>
        new(ProviderId.Allmodels.Wire(), "Allmodels", "ok", Meters: new[]
        {
            new UsageMeter(AllmodelsMeterIds.Credits, title, UsedPercent: usedPct, RemainingPercent: 100 - usedPct, BarKind: MeterBarKind.Cap)
        });

    private static ProviderCadence Fetched(ProviderCadence c, double rise, long at) =>
        AdaptiveRefresh.AfterFetch(c, rise, FetchOutcome.Success, null, at);

    [Fact]
    public void IdleBaselinesMatchPerProviderWebpageProfiles()
    {
        var c = Fetched(new ProviderCadence(), 0, T0);
        Assert.Equal(CadenceMode.Idle, AdaptiveRefresh.ModeOf(c, T0));
        Assert.Equal(5 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, T0));
        Assert.Equal(6 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Gemini, c, T0));
        Assert.Equal(5 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Allmodels, c, T0));
        Assert.Equal(6 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Cursor, c, T0));
        Assert.Equal(6 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.GeminiWeb, c, T0));
        Assert.Equal(10 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, T0));
    }

    [Fact]
    public void JitterStaysWithinTwentyPercentPlusProportionalOffsetAndRespectsMinGap()
    {
        // Claude idle (10m): +/-20% -> 8m..12m + up to 15s
        Assert.Equal(8 * Min, AdaptiveRefresh.Jittered(10 * Min, 0.0, 0.0, AdaptiveRefresh.ClaudeProfile.MinGapMs));
        Assert.InRange(AdaptiveRefresh.Jittered(10 * Min, 0.9999999999, 0.9999999999, AdaptiveRefresh.ClaudeProfile.MinGapMs), 12 * Min + 14_000, 12 * Min + 15_000);
        Assert.Equal(10 * Min, AdaptiveRefresh.Jittered(10 * Min, 0.5, 0.0, AdaptiveRefresh.ClaudeProfile.MinGapMs));

        // Codex floor (30s): 24s clamped up to 25s min gap; upper bound = 36s + 7.5s = 43.5s
        Assert.Equal(25 * Sec, AdaptiveRefresh.Jittered(AdaptiveRefresh.OpenAiProfile.FloorMs, 0.0, 0.0, AdaptiveRefresh.OpenAiProfile.MinGapMs));
        Assert.InRange(AdaptiveRefresh.Jittered(AdaptiveRefresh.OpenAiProfile.FloorMs, 0.9999999999, 0.9999999999, AdaptiveRefresh.OpenAiProfile.MinGapMs), 43 * Sec, 43_500);
        Assert.Equal(25 * Sec, AdaptiveRefresh.Jittered(10 * Sec, 0.0, 0.0, AdaptiveRefresh.OpenAiProfile.MinGapMs));

        var random = new Random(7);
        var seen = Enumerable.Range(0, 200)
            .Select(_ => AdaptiveRefresh.Schedule(ProviderId.Claude, new ProviderCadence(LastFetchMs: T0), T0, random).NextDueMs - T0)
            .ToList();
        Assert.All(seen, d => Assert.InRange(d, 8 * Min, 12 * Min + 15_000));
        Assert.True(seen.Distinct().Count() > 150);
    }

    [Fact]
    public void AgentActivityWakesIdleAndPullsInSlowActiveWithoutOverridingFailureBackoff()
    {
        var random = new Random(1);
        var c = AdaptiveRefresh.Schedule(ProviderId.OpenAi, Fetched(new ProviderCadence(), 0, T0), T0, random);
        Assert.True(c.NextDueMs >= T0 + 4 * Min);

        // Idle -> Warm: onset delay 10-20s for Codex
        var at = T0 + 2 * Min;
        var woke = AdaptiveRefresh.OnActivity(ProviderId.OpenAi, c, at, at, random);
        Assert.Equal(CadenceMode.Warm, AdaptiveRefresh.ModeOf(woke, at));
        Assert.InRange(woke.NextDueMs - at, 10_000, 20_000);
        Assert.Equal(AdaptiveRefresh.OpenAiProfile.WarmMs, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, woke, at));

        // Already warm with a slow nextDue: new activity pulls nextDue in toward WarmMs (45s), never pushing it back
        var slowWarm = woke with { NextDueMs = at + 3 * Min };
        var pulled = AdaptiveRefresh.OnActivity(ProviderId.OpenAi, slowWarm, at + 5_000, at + 5_000, random);
        Assert.True(pulled.NextDueMs < slowWarm.NextDueMs);
        Assert.True(pulled.NextDueMs >= at + 5_000 + AdaptiveRefresh.OpenAiProfile.MinGapMs);

        // Already due sooner than WarmMs: does not push it back
        var alreadySoon = woke with { NextDueMs = at + 15_000 };
        var untouched = AdaptiveRefresh.OnActivity(ProviderId.OpenAi, alreadySoon, at + 10_000, at + 10_000, random);
        Assert.Equal(at + 15_000, untouched.NextDueMs);

        // Never sooner than the provider's floor after the last fetch
        var justFetched = AdaptiveRefresh.OnActivity(ProviderId.OpenAi, c, T0 + 5_000, T0 + 5_000, random);
        Assert.True(justFetched.NextDueMs >= T0 + AdaptiveRefresh.OpenAiProfile.FloorMs);

        // Rate-limited / failing provider: activity updates timestamp but NEVER short-circuits backoff
        var limited = AdaptiveRefresh.Schedule(ProviderId.Claude,
            AdaptiveRefresh.AfterFetch(new ProviderCadence(), 0, FetchOutcome.Http, 429, T0), T0, random);
        var limitedAfter = AdaptiveRefresh.OnActivity(ProviderId.Claude, limited, T0 + 30_000, T0 + 30_000, random);
        Assert.Equal(limited.NextDueMs, limitedAfter.NextDueMs);
    }

    [Fact]
    public void WhileBarsMoveItChecksAboutOncePerStepWithinProviderBounds()
    {
        var c = Fetched(new ProviderCadence(), 0, T0);
        // 1% in 2 minutes: check every 2 minutes for Claude
        c = Fetched(c, 1.0, T0 + 2 * Min);
        Assert.Equal(CadenceMode.Active, AdaptiveRefresh.ModeOf(c, T0 + 2 * Min));
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, T0 + 2 * Min), 2 * Min - 1_000, 2 * Min + 1_000);

        // Speeds up: 3% in next 2 minutes -> observed 1.5 %/min, smoothed with 0.5 -> 1.0 %/min -> 60s
        c = Fetched(c, 3.0, T0 + 4 * Min);
        Assert.Equal(1.0, c.PercentPerMin, 3);
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, T0 + 4 * Min), 60 * Sec - 1_000, 60 * Sec + 1_000);

        // Very fast use hits each provider's own floor (30s for Codex, 60s for Claude)
        var fast = Fetched(Fetched(new ProviderCadence(), 0, T0), 10.0, T0 + 1 * Min);
        Assert.Equal(30 * Sec, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, fast, T0 + 1 * Min));
        Assert.Equal(60 * Sec, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, fast, T0 + 1 * Min));

        // Very slow use hits each provider's own ActiveMaxMs (2m for Codex, 3m for Claude)
        var slow = Fetched(Fetched(new ProviderCadence(), 0, T0), 1.0, T0 + 14 * Min);
        Assert.Equal(2 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, slow, T0 + 14 * Min));
        Assert.Equal(3 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, slow, T0 + 14 * Min));
    }

    [Fact]
    public void ItBacksOffAsTheBarsStopMoving()
    {
        var c = Fetched(Fetched(new ProviderCadence(), 0, T0), 4.0, T0 + 2 * Min); // 2 %/min
        Assert.Equal(30 * Sec, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, T0 + 2 * Min));
        Assert.Equal(60 * Sec, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, T0 + 2 * Min));

        // No step for 2 minutes: at most 0.5 %/min, so check every 2 minutes
        c = Fetched(c, 0, T0 + 4 * Min);
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, T0 + 4 * Min), 2 * Min - 1_000, 2 * Min + 1_000);

        // Past the 15-minute active window: idle curve per provider
        var quiet = T0 + 2 * Min;
        Assert.Equal(CadenceMode.Idle, AdaptiveRefresh.ModeOf(c, quiet + 16 * Min));
        Assert.Equal(5 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, quiet + 16 * Min));
        Assert.Equal(8 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, quiet + 45 * Min));
        Assert.Equal(10 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.Claude, c, quiet + 61 * Min));

        Assert.Equal(2 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, quiet + 16 * Min));
        Assert.Equal(4 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, quiet + 45 * Min));
        Assert.Equal(5 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, quiet + 61 * Min));

        // A rise after a quiet spell starts a fresh estimate instead of averaging with the old one
        var later = quiet + 120 * Min;
        c = Fetched(c with { LastFetchMs = later - 5 * Min }, 1.0, later);
        Assert.Equal(0.2, c.PercentPerMin, 3);
    }

    [Fact]
    public void FailuresBackOffAndRateLimitsStartLonger()
    {
        var c = Fetched(new ProviderCadence(), 0, T0);
        var expected = new[] { 5, 10, 20, 30, 30 };
        foreach (var minutes in expected)
        {
            c = AdaptiveRefresh.AfterFetch(c, 0, FetchOutcome.Timeout, null, T0);
            Assert.Equal(CadenceMode.Failing, AdaptiveRefresh.ModeOf(c, T0));
            Assert.Equal(minutes * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, c, T0));
        }

        var limited = AdaptiveRefresh.AfterFetch(new ProviderCadence(), 0, FetchOutcome.Http, 429, T0);
        Assert.Equal(15 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, limited, T0));
        limited = AdaptiveRefresh.AfterFetch(limited, 0, FetchOutcome.Http, 429, T0);
        Assert.Equal(30 * Min, AdaptiveRefresh.BaseIntervalMs(ProviderId.OpenAi, limited, T0));

        var ok = Fetched(limited, 0, T0 + Min);
        Assert.Equal(0, ok.FailureStreak);
        Assert.False(ok.RateLimited);
    }

    [Fact]
    public void BarRiseDetectsVisiblePercentTicksAndCapBarSpendWhileIgnoringResets()
    {
        Assert.Equal(3.0, AdaptiveRefresh.BarRise(Claude(20), Claude(23)));
        // Crossing an integer display boundary (20.4 -> 20.6 displays 20% -> 21%) counts as a rise
        Assert.True(AdaptiveRefresh.BarRise(Claude(20.4), Claude(20.6)) >= AdaptiveRefresh.MinRisePercent);
        // Tiny sub-cent noise below display tick stays below threshold
        Assert.True(AdaptiveRefresh.BarRise(Claude(20.1), Claude(20.2)) < AdaptiveRefresh.MinRisePercent);
        // Cap bar ($50 top-up spending $0.05 = 0.1%) counts as a visible step
        Assert.True(AdaptiveRefresh.BarRise(Allmodels(1.0, "$0.50 / $50.00"), Allmodels(1.1, "$0.55 / $50.00")) >= AdaptiveRefresh.StepPercent);
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(Claude(40), Claude(2)));
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(Claude(20), Claude(23, reset: T0 + 8 * 3_600_000)));
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(null, Claude(23)));
    }

    [Fact]
    public void RoundsScheduleOnlyTheFetchedProvidersAndFormatSubMinuteIntervals()
    {
        var before = UsageSnapshot.Empty(T0) with { Providers = new[] { Claude(20) } };
        var health = new SectionHealth(SoftwareSectionId.Claude.Wire(), LastAttemptEpochMs: T0 + Min, LastOutcome: "SUCCESS");
        var after = before with
        {
            Providers = new[] { Claude(22) },
            SectionHealth = before.HealthList.Where(h => h.SectionId != health.SectionId).Append(health).ToList()
        };
        var cadence = new Dictionary<ProviderId, ProviderCadence>
        {
            [ProviderId.Claude] = new(LastFetchMs: T0 - Min),
            [ProviderId.OpenAi] = new(LastFetchMs: T0 - Min, LastActivityMs: T0 + Min, NextDueMs: 42)
        };
        AdaptiveRefresh.AfterRound(cadence, before, after, new[] { ProviderId.Claude, ProviderId.Gemini }, T0, T0 + Min, new Random(3));

        Assert.Equal(CadenceMode.Active, AdaptiveRefresh.ModeOf(cadence[ProviderId.Claude], T0 + Min));
        Assert.Equal(1.0, cadence[ProviderId.Claude].PercentPerMin, 3);
        Assert.Equal(42, cadence[ProviderId.OpenAi].NextDueMs);
        Assert.Equal(1, cadence[ProviderId.Gemini].FailureStreak);

        Assert.Equal("Checking often: Codex ~45s, Claude ~1m", AdaptiveRefresh.Describe(cadence, T0 + Min));
        Assert.Equal("30s", AdaptiveRefresh.FormatInterval(30 * Sec));
        Assert.Equal("1.5m", AdaptiveRefresh.FormatInterval(90 * Sec));
        Assert.Null(AdaptiveRefresh.Describe(new Dictionary<ProviderId, ProviderCadence> { [ProviderId.Cursor] = new() }, T0));
    }
}
