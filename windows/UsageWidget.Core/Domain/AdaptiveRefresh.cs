namespace UsageWidget;

/// <summary>How often one provider is being checked right now.</summary>
public enum CadenceMode
{
    /// <summary>Nothing happening: back off from 5 to 15 minutes.</summary>
    Idle,
    /// <summary>A coding agent is writing logs but the bars have not moved yet: every 3 minutes.</summary>
    Warm,
    /// <summary>A bar went up recently: about as often as the bars move (1.5–5 minutes).</summary>
    Active,
    /// <summary>The last fetch failed: 5, 10, 20, 30 minutes (429 starts at 15).</summary>
    Failing
}

/// <summary>Refresh state of one provider, kept in memory by the app.</summary>
public sealed record ProviderCadence(
    long LastFetchMs = 0,
    /// <summary>Last fetch where one of the provider's bars went up.</summary>
    long LastRiseMs = 0,
    /// <summary>How fast the fastest bar is moving, in percent per minute (smoothed).</summary>
    double PercentPerMin = 0,
    /// <summary>Last time a coding agent for this provider was seen working (local logs or the hub).</summary>
    long LastActivityMs = 0,
    int FailureStreak = 0,
    bool RateLimited = false,
    long NextDueMs = 0);

/// <summary>
/// Activity-driven refresh schedule, per provider. While a provider's quota is moving it is checked
/// about once per bar step (one percent of its fastest bar), never sooner than <see cref="FloorMs"/>
/// and never later than <see cref="ActiveMaxMs"/>. When a coding agent starts working (its logs
/// change) the provider is checked within a minute and then every <see cref="WarmMs"/> until a bar
/// moves. With nothing happening it backs off to the 15-minute baseline. Every interval gets ±20%
/// random jitter plus up to 15 seconds, so checks never land on a fixed beat.
/// Kept identical to Android <c>AdaptiveRefresh</c>.
/// </summary>
public static class AdaptiveRefresh
{
    public const long FloorMs = 90_000;
    public const long WarmMs = 3 * 60_000;
    public const long ActiveMaxMs = 5 * 60_000;
    /// <summary>A provider stays Active/Warm this long after its last bar rise or agent activity.</summary>
    public const long ActiveWindowMs = 15 * 60_000;
    public const long IdleMinMs = 5 * 60_000;
    public const long IdleMaxMs = RefreshSchedule.IntervalMs;
    public const long FailureBaseMs = 5 * 60_000;
    public const long FailureMaxMs = 30 * 60_000;
    public const double JitterFraction = 0.2;
    public const long JitterExtraMs = 15_000;
    /// <summary>No jittered interval is ever shorter than this.</summary>
    public const long MinGapMs = 60_000;
    /// <summary>One visible step of a bar.</summary>
    public const double StepPercent = 1.0;
    /// <summary>Rises smaller than this are rounding noise.</summary>
    public const double MinRisePercent = 0.5;
    /// <summary>When an agent starts working, the next check lands this soon (plus up to as much again).</summary>
    public const long OnsetDelayMs = 20_000;

    /// <summary>The largest increase of any of the provider's bars between two fetches; 0 for none or a reset.</summary>
    public static double BarRise(ProviderSnapshot? before, ProviderSnapshot? after)
    {
        if (before is null || after is null) return 0.0;
        var rise = 0.0;
        foreach (var meter in after.MeterList)
        {
            if (Used(meter) is not { } now) continue;
            var old = before.MeterList.FirstOrDefault(m => m.Id == meter.Id);
            if (old is null || Used(old) is not { } then) continue;
            if (old.ResetsAtEpochMs is { } a && meter.ResetsAtEpochMs is { } b && Math.Abs(a - b) > 10 * 60_000L) continue;
            rise = Math.Max(rise, now - then);
        }
        return rise;
    }

    public static CadenceMode ModeOf(ProviderCadence c, long nowMs)
    {
        if (c.FailureStreak > 0) return CadenceMode.Failing;
        if (c.LastRiseMs > 0 && nowMs - c.LastRiseMs <= ActiveWindowMs) return CadenceMode.Active;
        if (c.LastActivityMs > 0 && nowMs - c.LastActivityMs <= ActiveWindowMs) return CadenceMode.Warm;
        return CadenceMode.Idle;
    }

    /// <summary>Records one fetch of the provider: its outcome and how far its bars rose since the last one.</summary>
    public static ProviderCadence AfterFetch(ProviderCadence c, double rise, FetchOutcome outcome, int? httpStatus, long nowMs)
    {
        if (outcome.IsFailure())
        {
            return c with
            {
                LastFetchMs = nowMs,
                FailureStreak = c.FailureStreak + 1,
                RateLimited = outcome == FetchOutcome.Http && httpStatus == 429
            };
        }
        var rate = c.PercentPerMin;
        var lastRise = c.LastRiseMs;
        if (rise >= MinRisePercent && c.LastFetchMs > 0 && nowMs > c.LastFetchMs)
        {
            var observed = rise / ((nowMs - c.LastFetchMs) / 60_000.0);
            // A rise after a quiet spell starts a fresh estimate; during a session, smooth it.
            rate = lastRise > 0 && nowMs - lastRise <= ActiveWindowMs && rate > 0 ? 0.5 * rate + 0.5 * observed : observed;
            lastRise = nowMs;
        }
        else if (rise >= MinRisePercent)
        {
            lastRise = nowMs;
        }
        else if (lastRise > 0 && rate > 0 && nowMs > lastRise)
        {
            // No step since the last rise: the bars are moving at most one step per that long.
            rate = Math.Min(rate, StepPercent / ((nowMs - lastRise) / 60_000.0));
        }
        return c with { LastFetchMs = nowMs, LastRiseMs = lastRise, PercentPerMin = rate, FailureStreak = 0, RateLimited = false };
    }

    /// <summary>The interval before jitter.</summary>
    public static long BaseIntervalMs(ProviderCadence c, long nowMs)
    {
        switch (ModeOf(c, nowMs))
        {
            case CadenceMode.Failing:
            {
                var start = c.RateLimited ? IdleMaxMs : FailureBaseMs;
                var shift = Math.Min(c.FailureStreak - 1, 6);
                return Math.Min(FailureMaxMs, start << shift);
            }
            case CadenceMode.Active:
            {
                if (c.PercentPerMin <= 0) return WarmMs;
                var stepMs = (long)(StepPercent / c.PercentPerMin * 60_000.0);
                return Math.Clamp(stepMs, FloorMs, ActiveMaxMs);
            }
            case CadenceMode.Warm:
                return WarmMs;
            default:
            {
                var lastSign = Math.Max(c.LastRiseMs, c.LastActivityMs);
                if (lastSign <= 0) return IdleMaxMs;
                var quiet = nowMs - lastSign;
                return quiet < 30 * 60_000L ? IdleMinMs : quiet < 60 * 60_000L ? 2 * IdleMinMs : IdleMaxMs;
            }
        }
    }

    /// <summary><paramref name="baseMs"/> with ±<see cref="JitterFraction"/> and up to <see cref="JitterExtraMs"/>; u1 and u2 in [0, 1).</summary>
    public static long Jittered(long baseMs, double u1, double u2)
    {
        var scaled = baseMs * (1.0 + JitterFraction * (2.0 * u1 - 1.0)) + u2 * JitterExtraMs;
        return Math.Max(MinGapMs, (long)scaled);
    }

    public static ProviderCadence Schedule(ProviderCadence c, long nowMs, Random random) =>
        c with { NextDueMs = nowMs + Jittered(BaseIntervalMs(c, nowMs), random.NextDouble(), random.NextDouble()) };

    /// <summary>
    /// A coding agent for this provider was seen working at <paramref name="atMs"/>. If the provider
    /// was idle, its next check moves up to within a minute (but never sooner than
    /// <see cref="FloorMs"/> after the last fetch); if it is already Warm or Active nothing changes.
    /// </summary>
    public static ProviderCadence OnActivity(ProviderCadence c, long atMs, long nowMs, Random random)
    {
        if (atMs <= c.LastActivityMs) return c;
        var wasIdle = ModeOf(c, nowMs) == CadenceMode.Idle;
        var next = c with { LastActivityMs = atMs };
        if (!wasIdle) return next;
        var soon = Math.Max(c.LastFetchMs + FloorMs, nowMs + OnsetDelayMs + (long)(random.NextDouble() * OnsetDelayMs));
        return next with { NextDueMs = c.NextDueMs <= 0 ? soon : Math.Min(c.NextDueMs, soon) };
    }

    /// <summary>
    /// Feeds one round's results into the cadences of the providers it fetched and schedules each
    /// one's next check. A provider whose health was not updated this round (the fetch threw) counts
    /// as a network failure.
    /// </summary>
    public static void AfterRound(
        IDictionary<ProviderId, ProviderCadence> cadence,
        UsageSnapshot before,
        UsageSnapshot after,
        IEnumerable<ProviderId> fetched,
        long roundStartMs,
        long nowMs,
        Random random)
    {
        foreach (var p in fetched)
        {
            var c = cadence.TryGetValue(p, out var known) ? known : new ProviderCadence();
            var health = after.Health(SnapshotMerger.SectionsOf(p)[0]);
            var updated = health.LastAttemptEpochMs >= roundStartMs;
            var outcome = updated ? health.OutcomeEnum : FetchOutcome.Network;
            var rise = updated && outcome == FetchOutcome.Success ? BarRise(before.Provider(p), after.Provider(p)) : 0.0;
            cadence[p] = Schedule(AfterFetch(c, rise, outcome, updated ? health.HttpStatus : null, nowMs), nowMs, random);
        }
    }

    /// <summary>The dashboard note, e.g. <c>Checking often: Claude ~1.5m, Codex ~3m</c>; null while all are idle.</summary>
    public static string? Describe(IReadOnlyDictionary<ProviderId, ProviderCadence> cadence, long nowMs)
    {
        var parts = cadence
            .Where(kv => ModeOf(kv.Value, nowMs) is CadenceMode.Active or CadenceMode.Warm)
            .OrderBy(kv => BaseIntervalMs(kv.Value, nowMs))
            .Select(kv => $"{SnapshotMerger.SectionsOf(kv.Key)[0].Title()} ~{FormatMinutes(BaseIntervalMs(kv.Value, nowMs))}")
            .ToList();
        return parts.Count == 0 ? null : "Checking often: " + string.Join(", ", parts);
    }

    public static string FormatMinutes(long ms) =>
        (Math.Round(ms / 30_000.0) / 2.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "m";

    private static double? Used(UsageMeter m) =>
        m.UsedPercent ?? (m.RemainingPercent is { } r ? 100.0 - r : null);
}
