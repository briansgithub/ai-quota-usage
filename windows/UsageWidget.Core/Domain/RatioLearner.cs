namespace UsageWidget;

/// <summary>
/// One 5-hour window's worth of observed usage for one model: how much 5-hour quota (points
/// of %) and how much of the same model's longer quota (weekly) went up while both windows
/// stayed the same. Matches Android <c>PaceSample</c>.
/// </summary>
public sealed record PaceSample(
    string Pair,
    long FiveResetMs,
    long LongResetMs,
    double FiveDelta,
    double LongDelta,
    long UpdatedAtMs);

/// <summary>A model with a 5-hour limit and a longer limit whose ratio is learned.</summary>
public sealed record PacePair(
    string Key,
    string Label,
    ProviderId Provider,
    SoftwareSectionId Section,
    string FiveId,
    string LongId);

/// <param name="RecentRate">
/// Plain ratio over the model's last <see cref="RatioLearner.RecentWindowCount"/> usable 5-hour
/// windows (up to 15 hours of use; no decay, boost or prior), for comparison with the blended
/// <paramref name="Rate"/>. Null until there is at least one usable window.
/// </param>
public sealed record PaceEstimate(
    string Pair,
    string Label,
    double Rate,
    double ObservedFivePoints,
    int Samples,
    double? RecentRate = null,
    int RecentSamples = 0);

/// <summary>Per-model "weekly % per full 5-hour window", falling back to the manual value.</summary>
public sealed record PaceRates(
    double Manual = PacingPolicy.DefaultPercentPerWindow,
    IReadOnlyDictionary<string, double>? Learned = null,
    UsableHours? Hours = null)
{
    /// <summary>Hours that count toward pacing time (see <see cref="UsableHours"/>); all hours by default.</summary>
    public UsableHours Usable => Hours ?? UsableHours.Always;

    public double RateFor(string pairKey) =>
        Learned is not null && Learned.TryGetValue(pairKey, out var rate) ? rate : Manual;

    public static PaceRates Fixed(double percent) => new(percent);
}

/// <summary>
/// Learns, per model, how much of the longer limit one full 5-hour window uses.
///
/// Each refresh compares the previous and current snapshot. While neither the 5-hour nor the
/// longer window rolled over (no reset, no manual reset), the increases of both bars are added
/// to one sample per 5-hour window. The estimate is a ratio of sums, <c>100 · Σw·Δlong / Σw·Δ5h</c>,
/// so windows with more 5-hour use dominate (rounding noise of whole-% bars averages out), with
/// <c>w</c> halving every 7 days and doubled for the current long window. A prior of
/// <see cref="PriorFivePoints"/> pseudo-points at the manual rate keeps early estimates near it.
/// Kept identical to Android <c>RatioLearner</c>.
/// </summary>
public static class RatioLearner
{
    public const double PriorFivePoints = 50.0;
    public const long HalfLifeMs = 7L * 24 * 60 * 60 * 1000;
    public const long MaxAgeMs = 28L * 24 * 60 * 60 * 1000;
    public const double MinFiveDelta = 3.0;
    public const int MaxSamplesPerPair = 60;
    public const double CurrentLongBoost = 2.0;
    public const double LearnedMin = 2.0;
    public const double LearnedMax = 60.0;
    public const long SameWindowToleranceMs = 10L * 60 * 1000;
    /// <summary>5-hour windows in the rolling comparison ratio (3 × 5 h = 15 hours of use).</summary>
    public const int RecentWindowCount = 3;

    private const string CodexExtraFive = " · 5-hour";
    private const string CodexExtraLong = " · Weekly";

    private static readonly IReadOnlyList<PacePair> FixedPairs = new[]
    {
        new PacePair("codex", "Codex", ProviderId.OpenAi, SoftwareSectionId.Codex, "openai.five_hour", "openai.weekly"),
        new PacePair("claude", "Claude", ProviderId.Claude, SoftwareSectionId.Claude, "claude.five_hour", "claude.weekly"),
        new PacePair("gemini:main", "Gemini", ProviderId.Gemini, SoftwareSectionId.Gemini, "gemini.gemini-5h", "gemini.gemini-weekly"),
        new PacePair("gemini:3p", "Gemini 3rd-party", ProviderId.Gemini, SoftwareSectionId.Gemini, "gemini.3p-5h", "gemini.3p-weekly"),
        new PacePair("gemini_web", "Gemini Web", ProviderId.GeminiWeb, SoftwareSectionId.GeminiWeb, GeminiWebMeterIds.FiveHour, GeminiWebMeterIds.Weekly)
    };

    /// <summary>Fixed pairs plus Codex extra models ("Name · 5-hour" with "Name · Weekly").</summary>
    public static IReadOnlyList<PacePair> Pairs(UsageSnapshot snapshot)
    {
        var codex = snapshot.Provider(ProviderId.OpenAi)?.MeterList ?? Array.Empty<UsageMeter>();
        var extras = new List<PacePair>();
        foreach (var five in codex.Where(m => m.Title.EndsWith(CodexExtraFive, StringComparison.Ordinal)))
        {
            var name = five.Title[..^CodexExtraFive.Length];
            var longMeter = codex.FirstOrDefault(m => m.Title == name + CodexExtraLong);
            if (longMeter is null) continue;
            extras.Add(new PacePair($"codex:{name}", $"Codex {name}", ProviderId.OpenAi, SoftwareSectionId.Codex, five.Id, longMeter.Id));
        }
        return FixedPairs.Concat(extras).ToList();
    }

    /// <summary>Adds this refresh's usage to <paramref name="samples"/>, then prunes. Returns the new list.</summary>
    public static IReadOnlyList<PaceSample> Observe(IReadOnlyList<PaceSample> samples, UsageSnapshot previous, UsageSnapshot current, long nowMs)
    {
        var result = samples.ToList();
        foreach (var pair in Pairs(current))
        {
            if (current.Health(pair.Section).LastSuccessEpochMs <= previous.Health(pair.Section).LastSuccessEpochMs) continue;
            var prevFive = MeterOf(previous, pair.Provider, pair.FiveId);
            var prevLong = MeterOf(previous, pair.Provider, pair.LongId);
            var curFive = MeterOf(current, pair.Provider, pair.FiveId);
            var curLong = MeterOf(current, pair.Provider, pair.LongId);
            if (prevFive is null || prevLong is null || curFive is null || curLong is null) continue;
            if (curFive.ResetsAtEpochMs is not { } fiveReset || curLong.ResetsAtEpochMs is not { } longReset) continue;
            if (!SameWindow(prevFive, curFive) || !SameWindow(prevLong, curLong)) continue;
            if (Used(curFive) is not { } cf || Used(prevFive) is not { } pf || Used(curLong) is not { } cl || Used(prevLong) is not { } pl) continue;
            var dFive = cf - pf;
            var dLong = cl - pl;
            // A drop means a reset the window identity didn't show (e.g. a manual reset): skip.
            if (dFive < -1.0 || dLong < -1.0) continue;
            if (dFive <= 0.0 && dLong <= 0.0) continue;
            var addFive = Math.Max(0.0, dFive);
            var addLong = Math.Max(0.0, dLong);
            var index = result.FindIndex(s => s.Pair == pair.Key && Math.Abs(s.FiveResetMs - fiveReset) <= SameWindowToleranceMs);
            if (index >= 0)
            {
                var s = result[index];
                result[index] = s with
                {
                    FiveResetMs = fiveReset,
                    LongResetMs = longReset,
                    FiveDelta = s.FiveDelta + addFive,
                    LongDelta = s.LongDelta + addLong,
                    UpdatedAtMs = nowMs
                };
            }
            else
            {
                result.Add(new PaceSample(pair.Key, fiveReset, longReset, addFive, addLong, nowMs));
            }
        }
        return Prune(result, nowMs);
    }

    public static IReadOnlyList<PaceSample> Prune(IEnumerable<PaceSample> samples, long nowMs) =>
        samples.Where(s => nowMs - s.UpdatedAtMs <= MaxAgeMs)
            .GroupBy(s => s.Pair)
            .SelectMany(g => g.OrderByDescending(s => s.UpdatedAtMs).Take(MaxSamplesPerPair))
            .ToList();

    public static PaceEstimate Estimate(
        IReadOnlyList<PaceSample> samples,
        PacePair pair,
        double manual,
        long? currentLongResetMs,
        long nowMs)
    {
        var weightedFive = 0.0;
        var weightedLong = 0.0;
        var observed = 0.0;
        var count = 0;
        foreach (var s in samples)
        {
            if (s.Pair != pair.Key || s.FiveDelta < MinFiveDelta) continue;
            var age = Math.Max(0L, nowMs - s.UpdatedAtMs);
            var w = Math.Pow(0.5, age / (double)HalfLifeMs);
            if (currentLongResetMs is { } cur && Math.Abs(s.LongResetMs - cur) <= SameWindowToleranceMs) w *= CurrentLongBoost;
            weightedFive += w * s.FiveDelta;
            weightedLong += w * s.LongDelta;
            observed += s.FiveDelta;
            count++;
        }
        var prior = manual / 100.0 * PriorFivePoints;
        var rate = 100.0 * (weightedLong + prior) / (weightedFive + PriorFivePoints);
        var (recentRate, recentCount) = Recent(samples, pair.Key);
        return new PaceEstimate(pair.Key, pair.Label, Math.Clamp(rate, LearnedMin, LearnedMax), observed, count, recentRate, recentCount);
    }

    /// <summary>
    /// Rolling comparison ratio: <c>100 · ΣΔlong / ΣΔ5h</c> over the pair's most recent
    /// <see cref="RecentWindowCount"/> usable windows (by 5-hour reset), unweighted and without the prior.
    /// It only informs; the blended rate stays what the planner uses.
    /// </summary>
    public static (double? Rate, int Samples) Recent(IReadOnlyList<PaceSample> samples, string pairKey)
    {
        var recent = samples
            .Where(s => s.Pair == pairKey && s.FiveDelta >= MinFiveDelta)
            .OrderByDescending(s => s.FiveResetMs)
            .Take(RecentWindowCount)
            .ToList();
        var five = recent.Sum(s => s.FiveDelta);
        if (recent.Count == 0 || five <= 0.0) return (null, 0);
        return (100.0 * recent.Sum(s => s.LongDelta) / five, recent.Count);
    }

    /// <summary>Estimates for every known pair (also ones with no samples yet).</summary>
    public static IReadOnlyList<PaceEstimate> Estimates(IReadOnlyList<PaceSample> samples, UsageSnapshot snapshot, double manual, long nowMs) =>
        Pairs(snapshot).Select(pair =>
            Estimate(samples, pair, manual, MeterOf(snapshot, pair.Provider, pair.LongId)?.ResetsAtEpochMs, nowMs)).ToList();

    /// <summary>Learned rates for pairs that have at least one usable sample.</summary>
    public static IReadOnlyDictionary<string, double> LearnedRates(IReadOnlyList<PaceSample> samples, UsageSnapshot snapshot, double manual, long nowMs) =>
        Estimates(samples, snapshot, manual, nowMs).Where(e => e.Samples > 0).ToDictionary(e => e.Pair, e => e.Rate);

    private static UsageMeter? MeterOf(UsageSnapshot snapshot, ProviderId provider, string id) =>
        snapshot.Provider(provider)?.MeterList.FirstOrDefault(m => m.Id == id);

    private static double? Used(UsageMeter meter) =>
        meter.UsedPercent ?? (meter.RemainingPercent is { } r ? 100.0 - r : null);

    /// <summary>
    /// Same window when both resets agree (within <see cref="SameWindowToleranceMs"/>), or the earlier
    /// reading was an idle window (no reset yet, nothing used) that this reading started.
    /// </summary>
    private static bool SameWindow(UsageMeter previous, UsageMeter current)
    {
        if (current.ResetsAtEpochMs is not { } curReset) return false;
        if (previous.ResetsAtEpochMs is not { } prevReset) return (Used(previous) ?? 0.0) <= 0.0;
        return Math.Abs(prevReset - curReset) <= SameWindowToleranceMs;
    }
}
