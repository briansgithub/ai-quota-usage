namespace UsageWidget;

/// <summary>How often one provider is being checked right now.</summary>
public enum CadenceMode
{
    /// <summary>Nothing happening: back off along the provider's idle curve.</summary>
    Idle,
    /// <summary>A coding agent is writing logs but the bars have not moved yet.</summary>
    Warm,
    /// <summary>A bar went up recently: about as often as the bars move.</summary>
    Active,
    /// <summary>The last fetch failed: 5, 10, 20, 30 minutes (429 starts at 15).</summary>
    Failing
}

/// <summary>
/// Per-provider refresh bounds grounded in how each service's own usage page behaves:
/// fast when bars are moving or an agent is working, yet gentler than leaving the site open
/// (or respecting its frontend <c>staleTime</c> / Cloudflare sensitivity when idle).
/// </summary>
public sealed record CadenceProfile(
    long FloorMs,
    long MinGapMs,
    long WarmMs,
    long ActiveMaxMs,
    long IdleMinMs,
    long IdleMidMs,
    long IdleMaxMs,
    long OnsetDelayMs);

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
/// about once per bar step (one percent of its fastest bar), clamped to that provider's
/// <see cref="CadenceProfile.FloorMs"/>..<see cref="CadenceProfile.ActiveMaxMs"/>. When a coding
/// agent starts working (its logs change) an idle provider is checked within seconds and then
/// every <see cref="CadenceProfile.WarmMs"/> until a bar moves; slow active checks are also pulled
/// in when new agent activity arrives. With nothing happening it backs off along the provider's
/// idle curve. Every interval gets ±20% random jitter plus a small random offset, so checks never
/// land on a fixed beat. Kept identical to Android <c>AdaptiveRefresh</c>.
/// </summary>
public static class AdaptiveRefresh
{
    public const long ActiveWindowMs = 15 * 60_000;
    public const long FailureBaseMs = 5 * 60_000;
    public const long RateLimitBaseMs = RefreshSchedule.IntervalMs;
    public const long FailureMaxMs = 30 * 60_000;
    public const double JitterFraction = 0.2;
    public const long JitterExtraMs = 15_000;
    /// <summary>One visible step of a bar.</summary>
    public const double StepPercent = 1.0;
    /// <summary>Rises smaller than this on percentage bars are rounding noise unless the integer % ticks up.</summary>
    public const double MinRisePercent = 0.5;
    /// <summary>Cap/dollar bars (Allmodels, Cursor on-demand) have cent-level precision.</summary>
    public const double CapMinRisePercent = 0.05;

    // Empirically tuned per provider (2026-12-29 live site monitoring):
    // - OpenAI Codex: chatgpt.com polls /wham/usage every 30s->5s even in background; 30s..5m is fast yet gentler.
    // - Gemini (Antigravity): first-party OAuth RPC with instant local transcript signal; 30s..6m.
    // - Allmodels: frontend staleTime 30s, single tiny /api/me/balance GET with cached top-up; 30s..5m.
    // - Cursor / Grok Bot: /api/usage-summary staleTime 60s, no site auto-poll; 60s..6m.
    // - Gemini Web: no site auto-poll, lightweight 3.8KB GraphQL GET; 60s..6m.
    // - Claude: foreground 5m poll (stops in background) behind Cloudflare; 60s..10m with instant local log onset.
    public static readonly CadenceProfile OpenAiProfile = new(
        FloorMs: 30_000, MinGapMs: 25_000, WarmMs: 45_000, ActiveMaxMs: 2 * 60_000,
        IdleMinMs: 2 * 60_000, IdleMidMs: 4 * 60_000, IdleMaxMs: 5 * 60_000, OnsetDelayMs: 10_000);

    public static readonly CadenceProfile GeminiProfile = new(
        FloorMs: 30_000, MinGapMs: 25_000, WarmMs: 45_000, ActiveMaxMs: 2 * 60_000,
        IdleMinMs: 2 * 60_000, IdleMidMs: 4 * 60_000, IdleMaxMs: 6 * 60_000, OnsetDelayMs: 10_000);

    public static readonly CadenceProfile AllmodelsProfile = new(
        FloorMs: 30_000, MinGapMs: 25_000, WarmMs: 60_000, ActiveMaxMs: 2 * 60_000,
        IdleMinMs: 2 * 60_000, IdleMidMs: 4 * 60_000, IdleMaxMs: 5 * 60_000, OnsetDelayMs: 10_000);

    public static readonly CadenceProfile CursorProfile = new(
        FloorMs: 60_000, MinGapMs: 45_000, WarmMs: 90_000, ActiveMaxMs: 150_000,
        IdleMinMs: 3 * 60_000, IdleMidMs: 5 * 60_000, IdleMaxMs: 6 * 60_000, OnsetDelayMs: 15_000);

    public static readonly CadenceProfile GeminiWebProfile = new(
        FloorMs: 60_000, MinGapMs: 45_000, WarmMs: 2 * 60_000, ActiveMaxMs: 3 * 60_000,
        IdleMinMs: 3 * 60_000, IdleMidMs: 5 * 60_000, IdleMaxMs: 6 * 60_000, OnsetDelayMs: 15_000);

    public static readonly CadenceProfile ClaudeProfile = new(
        FloorMs: 60_000, MinGapMs: 50_000, WarmMs: 90_000, ActiveMaxMs: 3 * 60_000,
        IdleMinMs: 5 * 60_000, IdleMidMs: 8 * 60_000, IdleMaxMs: 10 * 60_000, OnsetDelayMs: 15_000);

    public static CadenceProfile ProfileFor(ProviderId provider) => provider switch
    {
        ProviderId.OpenAi => OpenAiProfile,
        ProviderId.Gemini => GeminiProfile,
        ProviderId.Allmodels => AllmodelsProfile,
        ProviderId.Cursor => CursorProfile,
        ProviderId.GeminiWeb => GeminiWebProfile,
        ProviderId.Claude => ClaudeProfile,
        _ => CursorProfile
    };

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
            var delta = now - then;
            if (delta <= 0) continue;
            if (meter.IsCapBar)
            {
                if (delta >= CapMinRisePercent || !string.Equals(meter.Title, old.Title, StringComparison.Ordinal))
                    rise = Math.Max(rise, Math.Max(delta, StepPercent));
            }
            else if (Math.Round(now, MidpointRounding.AwayFromZero) > Math.Round(then, MidpointRounding.AwayFromZero))
            {
                rise = Math.Max(rise, Math.Max(delta, MinRisePercent));
            }
            else
            {
                rise = Math.Max(rise, delta);
            }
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

    /// <summary>The interval before jitter for <paramref name="provider"/>.</summary>
    public static long BaseIntervalMs(ProviderId provider, ProviderCadence c, long nowMs) =>
        BaseIntervalMs(ProfileFor(provider), c, nowMs);

    public static long BaseIntervalMs(CadenceProfile profile, ProviderCadence c, long nowMs)
    {
        switch (ModeOf(c, nowMs))
        {
            case CadenceMode.Failing:
            {
                var start = c.RateLimited ? RateLimitBaseMs : FailureBaseMs;
                var shift = Math.Min(c.FailureStreak - 1, 6);
                return Math.Min(FailureMaxMs, start << shift);
            }
            case CadenceMode.Active:
            {
                if (c.PercentPerMin <= 0) return profile.WarmMs;
                var stepMs = (long)(StepPercent / c.PercentPerMin * 60_000.0);
                return Math.Clamp(stepMs, profile.FloorMs, profile.ActiveMaxMs);
            }
            case CadenceMode.Warm:
                return profile.WarmMs;
            default:
            {
                var lastSign = Math.Max(c.LastRiseMs, c.LastActivityMs);
                if (lastSign <= 0) return profile.IdleMaxMs;
                var quiet = nowMs - lastSign;
                return quiet < 30 * 60_000L ? profile.IdleMinMs : quiet < 60 * 60_000L ? profile.IdleMidMs : profile.IdleMaxMs;
            }
        }
    }

    /// <summary>
    /// <paramref name="baseMs"/> with ±<see cref="JitterFraction"/> and up to
    /// <c>min(JitterExtraMs, baseMs / 4)</c>; u1 and u2 in [0, 1).
    /// </summary>
    public static long Jittered(long baseMs, double u1, double u2, long minGapMs)
    {
        var extraMs = Math.Min(JitterExtraMs, Math.Max(0L, baseMs / 4));
        var scaled = baseMs * (1.0 + JitterFraction * (2.0 * u1 - 1.0)) + u2 * extraMs;
        return Math.Max(minGapMs, (long)scaled);
    }

    public static ProviderCadence Schedule(ProviderId provider, ProviderCadence c, long nowMs, Random random)
    {
        var profile = ProfileFor(provider);
        var baseMs = BaseIntervalMs(profile, c, nowMs);
        return c with { NextDueMs = nowMs + Jittered(baseMs, random.NextDouble(), random.NextDouble(), profile.MinGapMs) };
    }

    /// <summary>
    /// A coding agent for <paramref name="provider"/> was seen working at <paramref name="atMs"/>.
    /// Never overrides failure/429 backoff. If idle, the next check moves up to the provider's onset
    /// window (never sooner than <see cref="CadenceProfile.FloorMs"/> after the last fetch). If
    /// already Warm or slow-Active with <see cref="ProviderCadence.NextDueMs"/> farther out than
    /// <see cref="CadenceProfile.WarmMs"/>, pulls it in so fresh bursts are caught quickly.
    /// </summary>
    public static ProviderCadence OnActivity(ProviderId provider, ProviderCadence c, long atMs, long nowMs, Random random)
    {
        if (atMs <= c.LastActivityMs) return c;
        var profile = ProfileFor(provider);
        var mode = ModeOf(c, nowMs);
        var next = c with { LastActivityMs = atMs };
        if (mode == CadenceMode.Failing) return next;
        if (mode == CadenceMode.Idle)
        {
            var soon = Math.Max(c.LastFetchMs + profile.FloorMs,
                nowMs + profile.OnsetDelayMs + (long)(random.NextDouble() * profile.OnsetDelayMs));
            return next with { NextDueMs = c.NextDueMs <= 0 ? soon : Math.Min(c.NextDueMs, soon) };
        }
        var warmCap = Math.Max(c.LastFetchMs + profile.FloorMs,
            nowMs + Jittered(profile.WarmMs, random.NextDouble(), random.NextDouble(), profile.MinGapMs));
        if (c.NextDueMs <= 0 || c.NextDueMs > warmCap)
            return next with { NextDueMs = warmCap };
        return next;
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
            cadence[p] = Schedule(p, AfterFetch(c, rise, outcome, updated ? health.HttpStatus : null, nowMs), nowMs, random);
        }
    }

    /// <summary>The dashboard note, e.g. <c>Checking often: Codex ~30s, Claude ~1.5m</c>; null while all are idle.</summary>
    public static string? Describe(IReadOnlyDictionary<ProviderId, ProviderCadence> cadence, long nowMs)
    {
        var parts = cadence
            .Where(kv => ModeOf(kv.Value, nowMs) is CadenceMode.Active or CadenceMode.Warm)
            .OrderBy(kv => BaseIntervalMs(kv.Key, kv.Value, nowMs))
            .Select(kv => $"{SnapshotMerger.SectionsOf(kv.Key)[0].Title()} ~{FormatInterval(BaseIntervalMs(kv.Key, kv.Value, nowMs))}")
            .ToList();
        return parts.Count == 0 ? null : "Checking often: " + string.Join(", ", parts);
    }

    public static string FormatInterval(long ms) =>
        ms < 60_000L
            ? $"{Math.Max(1L, (long)Math.Round(ms / 1_000.0))}s"
            : FormatMinutes(ms);

    public static string FormatMinutes(long ms) =>
        (Math.Round(ms / 30_000.0) / 2.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "m";

    private static double? Used(UsageMeter m) =>
        m.UsedPercent ?? (m.RemainingPercent is { } r ? 100.0 - r : null);
}
