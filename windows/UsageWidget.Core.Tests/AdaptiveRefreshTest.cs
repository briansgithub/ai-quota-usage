using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class AdaptiveRefreshTest
{
    private const long Min = 60_000;
    private const long T0 = 1_800_000_000_000;

    private static ProviderSnapshot Claude(double fiveHourUsed, long reset = T0 + 3 * 3_600_000) =>
        new(ProviderId.Claude.Wire(), "Claude", "ok", Meters: new[]
        {
            new UsageMeter("five_hour", "5-hour", UsedPercent: fiveHourUsed, ResetsAtEpochMs: reset),
            new UsageMeter("seven_day", "Weekly", UsedPercent: 10, ResetsAtEpochMs: T0 + 5 * 86_400_000L)
        });

    private static ProviderCadence Fetched(ProviderCadence c, double rise, long at) =>
        AdaptiveRefresh.AfterFetch(c, rise, FetchOutcome.Success, null, at);

    [Fact]
    public void NothingHappeningMeansTheFifteenMinuteBaseline()
    {
        var c = Fetched(new ProviderCadence(), 0, T0);
        Assert.Equal(CadenceMode.Idle, AdaptiveRefresh.ModeOf(c, T0));
        Assert.Equal(15 * Min, AdaptiveRefresh.BaseIntervalMs(c, T0));
    }

    [Fact]
    public void JitterStaysWithinTwentyPercentPlusFifteenSeconds()
    {
        Assert.Equal(12 * Min, AdaptiveRefresh.Jittered(15 * Min, 0.0, 0.0));
        Assert.InRange(AdaptiveRefresh.Jittered(15 * Min, 0.9999999999, 0.9999999999), 18 * Min + 14_000, 18 * Min + 15_000);
        Assert.Equal(15 * Min, AdaptiveRefresh.Jittered(15 * Min, 0.5, 0.0));
        // Never below a minute, even from the 90-second floor
        Assert.Equal(72_000, AdaptiveRefresh.Jittered(AdaptiveRefresh.FloorMs, 0.0, 0.0));
        Assert.Equal(Min, AdaptiveRefresh.Jittered(10_000, 0.0, 0.0));

        var random = new Random(7);
        var seen = Enumerable.Range(0, 200)
            .Select(_ => AdaptiveRefresh.Schedule(new ProviderCadence(LastFetchMs: T0), T0, random).NextDueMs - T0)
            .ToList();
        Assert.All(seen, d => Assert.InRange(d, 12 * Min, 18 * Min + 15_000));
        Assert.True(seen.Distinct().Count() > 150);
    }

    [Fact]
    public void AgentActivityWhileIdleBringsTheNextCheckWithinAMinute()
    {
        var random = new Random(1);
        var c = AdaptiveRefresh.Schedule(Fetched(new ProviderCadence(), 0, T0), T0, random);
        Assert.True(c.NextDueMs >= T0 + 12 * Min);

        var at = T0 + 5 * Min;
        var woke = AdaptiveRefresh.OnActivity(c, at, at, random);
        Assert.Equal(CadenceMode.Warm, AdaptiveRefresh.ModeOf(woke, at));
        Assert.InRange(woke.NextDueMs - at, 20_000, 40_000);

        // Already warm: more log writes don't keep pulling the check closer
        var again = AdaptiveRefresh.OnActivity(woke with { NextDueMs = at + 2 * Min }, at + 10_000, at + 10_000, random);
        Assert.Equal(at + 2 * Min, again.NextDueMs);

        // Never sooner than the 90-second floor after the last fetch
        var justFetched = AdaptiveRefresh.OnActivity(c, T0 + 5_000, T0 + 5_000, random);
        Assert.True(justFetched.NextDueMs >= T0 + AdaptiveRefresh.FloorMs);

        Assert.Equal(AdaptiveRefresh.WarmMs, AdaptiveRefresh.BaseIntervalMs(woke, at));
    }

    [Fact]
    public void WhileBarsMoveItChecksAboutOncePerStep()
    {
        var c = Fetched(new ProviderCadence(), 0, T0);
        // 1% in 4 minutes: check every 4 minutes
        c = Fetched(c, 1.0, T0 + 4 * Min);
        Assert.Equal(CadenceMode.Active, AdaptiveRefresh.ModeOf(c, T0 + 4 * Min));
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(c, T0 + 4 * Min), 4 * Min - 1_000, 4 * Min + 1_000);

        // Speeds up: 3% in the next 4 minutes, smoothed with the last estimate (0.25 and 0.75 %/min)
        c = Fetched(c, 3.0, T0 + 8 * Min);
        Assert.Equal(0.5, c.PercentPerMin, 3);
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(c, T0 + 8 * Min), 2 * Min - 1_000, 2 * Min + 1_000);

        // Very fast use is capped at the 90-second floor, very slow at 5 minutes
        var fast = Fetched(Fetched(new ProviderCadence(), 0, T0), 6.0, T0 + 2 * Min);
        Assert.Equal(AdaptiveRefresh.FloorMs, AdaptiveRefresh.BaseIntervalMs(fast, T0 + 2 * Min));
        var slow = Fetched(Fetched(new ProviderCadence(), 0, T0), 1.0, T0 + 14 * Min);
        Assert.Equal(AdaptiveRefresh.ActiveMaxMs, AdaptiveRefresh.BaseIntervalMs(slow, T0 + 14 * Min));
    }

    [Fact]
    public void ItBacksOffAsTheBarsStopMoving()
    {
        var c = Fetched(Fetched(new ProviderCadence(), 0, T0), 4.0, T0 + 2 * Min); // 2 %/min
        Assert.Equal(AdaptiveRefresh.FloorMs, AdaptiveRefresh.BaseIntervalMs(c, T0 + 2 * Min));

        // No step for 4 minutes: at most 0.25 %/min, so check every 4 minutes
        c = Fetched(c, 0, T0 + 6 * Min);
        Assert.InRange(AdaptiveRefresh.BaseIntervalMs(c, T0 + 6 * Min), 4 * Min - 1_000, 4 * Min + 1_000);

        // Past the 15-minute active window: idle, 5 then 10 then 15 minutes
        var quiet = T0 + 2 * Min;
        Assert.Equal(CadenceMode.Idle, AdaptiveRefresh.ModeOf(c, quiet + 16 * Min));
        Assert.Equal(5 * Min, AdaptiveRefresh.BaseIntervalMs(c, quiet + 16 * Min));
        Assert.Equal(10 * Min, AdaptiveRefresh.BaseIntervalMs(c, quiet + 45 * Min));
        Assert.Equal(15 * Min, AdaptiveRefresh.BaseIntervalMs(c, quiet + 61 * Min));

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
            Assert.Equal(minutes * Min, AdaptiveRefresh.BaseIntervalMs(c, T0));
        }

        var limited = AdaptiveRefresh.AfterFetch(new ProviderCadence(), 0, FetchOutcome.Http, 429, T0);
        Assert.Equal(15 * Min, AdaptiveRefresh.BaseIntervalMs(limited, T0));
        limited = AdaptiveRefresh.AfterFetch(limited, 0, FetchOutcome.Http, 429, T0);
        Assert.Equal(30 * Min, AdaptiveRefresh.BaseIntervalMs(limited, T0));

        var ok = Fetched(limited, 0, T0 + Min);
        Assert.Equal(0, ok.FailureStreak);
        Assert.False(ok.RateLimited);
    }

    [Fact]
    public void BarRiseIgnoresResetsAndDrops()
    {
        Assert.Equal(3.0, AdaptiveRefresh.BarRise(Claude(20), Claude(23)));
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(Claude(40), Claude(2)));
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(Claude(20), Claude(23, reset: T0 + 8 * 3_600_000)));
        Assert.Equal(0.0, AdaptiveRefresh.BarRise(null, Claude(23)));
    }

    [Fact]
    public void RoundsScheduleOnlyTheFetchedProvidersAndTreatMissingHealthAsNetworkFailure()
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
            [ProviderId.OpenAi] = new(LastFetchMs: T0 - Min, NextDueMs: 42)
        };
        AdaptiveRefresh.AfterRound(cadence, before, after, new[] { ProviderId.Claude, ProviderId.Gemini }, T0, T0 + Min, new Random(3));

        Assert.Equal(CadenceMode.Active, AdaptiveRefresh.ModeOf(cadence[ProviderId.Claude], T0 + Min));
        Assert.Equal(1.0, cadence[ProviderId.Claude].PercentPerMin, 3);
        Assert.Equal(42, cadence[ProviderId.OpenAi].NextDueMs);
        Assert.Equal(1, cadence[ProviderId.Gemini].FailureStreak);

        Assert.Equal("Checking often: Claude ~1.5m", AdaptiveRefresh.Describe(cadence, T0 + Min));
        Assert.Null(AdaptiveRefresh.Describe(new Dictionary<ProviderId, ProviderCadence> { [ProviderId.Cursor] = new() }, T0));
    }
}
