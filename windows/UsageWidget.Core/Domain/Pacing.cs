namespace UsageWidget;

public static class PacingPolicy
{
    public const long WindowMs = 5L * 60 * 60 * 1000;
    public const double DefaultPercentPerWindow = 12.0;
    public const double MinPercentPerWindow = 5.0;
    public const double MaxPercentPerWindow = 25.0;
    public const long ComfortableLeadMs = 80L * 60 * 1000;
    public const long FeasibleLeadMs = 15L * 60 * 1000;
    public const double ActiveMinRemaining = 1.0;
    public const double AvailableMinRemaining = 99.0;
    public const double WeeklyWasteBuffer = 10.0;
    public const long GrokPeriodMs = 7L * 24 * 60 * 60 * 1000;
    public const long CursorPeriodMs = 30L * 24 * 60 * 60 * 1000;
    public const double ManualFullResetPercent = 100.0;
    public const long TightSlackMs = 8L * 60 * 60 * 1000;
    public const long CriticalSlackMs = 2L * 60 * 60 * 1000;
    public const double RemainingEps = 0.5;

    /// <summary>Manual setting (starting guess) range.</summary>
    public static double ClampPercentPerWindow(double value) =>
        Math.Clamp(value, MinPercentPerWindow, MaxPercentPerWindow);

    /// <summary>Range for any rate the planner uses, manual or learned (<see cref="RatioLearner"/>).</summary>
    public static double ClampRate(double value) =>
        Math.Clamp(value, RatioLearner.LearnedMin, RatioLearner.LearnedMax);
}

public enum PaceKind { FiveAndWeekly, WeeklyOnly }
public enum PaceUrgency { Ok, Tight, Critical, Impossible }
public enum FiveHourWindowState { Available, Active, Exhausted, Unknown }

public sealed record ManualResetPace(
    long? ExpiresAtEpochMs,
    int WindowsNeeded,
    long TimeNeededMs,
    bool WillExpireUnused,
    double UnusedPercent,
    string? Warning);

public sealed record PacingResult(
    PaceKind Kind,
    string SectionId,
    double WeeklyRemaining,
    long WeeklyResetEpochMs,
    double PercentPerWindow,
    int WindowsNeeded,
    int ExtraWindowsNeeded,
    double CurrentWindowDeliverable,
    FiveHourWindowState FiveHourState,
    long SlackMs,
    IReadOnlyList<long> LatestStarts,
    long? NextLatestStartEpochMs,
    long? ComfortableStartEpochMs,
    long? FeasibleStartEpochMs,
    bool MissedWindow,
    double WeeklyLostPercent,
    string Line,
    PaceUrgency Urgency,
    IReadOnlyList<ManualResetPace>? Manuals = null,
    double WasteGap = 0,
    bool ShouldWarnUnused = false,
    string? WeeklyMeterId = null)
{
    public IReadOnlyList<ManualResetPace> ManualList => Manuals ?? Array.Empty<ManualResetPace>();
}

public static class PacingPlanner
{
    public static int WindowsNeeded(double remaining, double percentPerWindow)
    {
        var p = PacingPolicy.ClampRate(percentPerWindow);
        if (remaining <= PacingPolicy.RemainingEps || p <= 0) return 0;
        return (int)Math.Ceiling(remaining / p);
    }

    public static IReadOnlyList<long> LatestStarts(long weeklyResetEpochMs, int extraWindows, UsableHours? hours = null)
    {
        if (extraWindows <= 0) return Array.Empty<long>();
        var clock = hours ?? UsableHours.Always;
        var list = new List<long>(extraWindows);
        for (var k = extraWindows; k >= 1; k--)
            list.Add(clock.StartForUsable(weeklyResetEpochMs, k * PacingPolicy.WindowMs));
        return list;
    }

    public static FiveHourWindowState FiveHourStateOf(double? remaining)
    {
        if (remaining is null) return FiveHourWindowState.Unknown;
        if (remaining >= PacingPolicy.AvailableMinRemaining) return FiveHourWindowState.Available;
        if (remaining >= PacingPolicy.ActiveMinRemaining) return FiveHourWindowState.Active;
        return FiveHourWindowState.Exhausted;
    }

    public static PacingResult PlanFiveAndWeekly(
        double weeklyRemaining,
        long weeklyResetEpochMs,
        double? fiveHourRemaining,
        long? fiveHourResetEpochMs,
        long nowMs,
        double percentPerWindow = PacingPolicy.DefaultPercentPerWindow,
        IReadOnlyList<ManualResetCredit>? manuals = null,
        string sectionId = "codex",
        UsableHours? hours = null)
    {
        var clock = hours ?? UsableHours.Always;
        var p = PacingPolicy.ClampRate(percentPerWindow);
        var state = FiveHourStateOf(fiveHourRemaining);
        var currentDeliverable = state == FiveHourWindowState.Active
            ? Math.Min(weeklyRemaining, (fiveHourRemaining ?? 0) / 100.0 * p)
            : 0.0;
        var remainingAfterCurrent = Math.Max(0.0, weeklyRemaining - currentDeliverable);
        var extraWindows = WindowsNeeded(remainingAfterCurrent, p);
        var waitMs = state is FiveHourWindowState.Active or FiveHourWindowState.Exhausted
            ? Math.Max(0L, (fiveHourResetEpochMs ?? nowMs) - nowMs)
            : 0L;
        // With usable hours on, every duration counts usable time only (blocked hours cut out).
        var earliestStart = nowMs + waitMs;
        var usableUntilWeekly = clock.UsableMs(earliestStart, weeklyResetEpochMs);
        var slackMs = usableUntilWeekly - extraWindows * PacingPolicy.WindowMs;
        var starts = LatestStarts(weeklyResetEpochMs, extraWindows, clock);
        var nextLatest = starts.Count > 0 ? starts[0] : (long?)null;
        var missed = extraWindows > 0 && nextLatest is { } nl && nowMs > nl && state == FiveHourWindowState.Available;
        var maxFit = (int)Math.Floor(Math.Max(0, usableUntilWeekly) / (double)PacingPolicy.WindowMs);
        var lost = Math.Max(0.0, remainingAfterCurrent - maxFit * p);
        var urgency = UrgencyOf(slackMs, lost);
        var manualsPace = PlanManuals(manuals ?? Array.Empty<ManualResetCredit>(), nowMs, p, clock);
        var line = FormatFiveLine(state, extraWindows, slackMs, lost);
        return new PacingResult(
            Kind: PaceKind.FiveAndWeekly,
            SectionId: sectionId,
            WeeklyRemaining: weeklyRemaining,
            WeeklyResetEpochMs: weeklyResetEpochMs,
            PercentPerWindow: p,
            WindowsNeeded: extraWindows + (state == FiveHourWindowState.Active ? 1 : 0),
            ExtraWindowsNeeded: extraWindows,
            CurrentWindowDeliverable: currentDeliverable,
            FiveHourState: state,
            SlackMs: slackMs,
            LatestStarts: starts,
            NextLatestStartEpochMs: nextLatest,
            ComfortableStartEpochMs: nextLatest is { } n1 ? clock.StartForUsable(n1, PacingPolicy.ComfortableLeadMs) : null,
            FeasibleStartEpochMs: nextLatest is { } n2 ? clock.StartForUsable(n2, PacingPolicy.FeasibleLeadMs) : null,
            MissedWindow: missed,
            WeeklyLostPercent: lost,
            Line: line,
            Urgency: urgency,
            Manuals: manualsPace);
    }

    public static PacingResult PlanWeeklyOnly(
        double remaining, long resetAtEpochMs, long nowMs, long periodMs, string sectionId, UsableHours? hours = null)
    {
        var clock = hours ?? UsableHours.Always;
        var timeLeft = resetAtEpochMs - nowMs;
        var period = Math.Max(Math.Max(periodMs, timeLeft), 1L);
        var usableLeft = clock.UsableMs(nowMs, resetAtEpochMs);
        var usablePeriod = clock.UsableMs(resetAtEpochMs - period, resetAtEpochMs);
        var even = usablePeriod > 0
            ? 100.0 * Math.Clamp(usableLeft / (double)usablePeriod, 0.0, 1.0)
            : 100.0 * Math.Clamp(timeLeft / (double)period, 0.0, 1.0);
        var wasteGap = remaining - even;
        var shouldWarn = wasteGap >= PacingPolicy.WeeklyWasteBuffer;
        var urgency = wasteGap >= 25.0 ? PaceUrgency.Critical : shouldWarn ? PaceUrgency.Tight : PaceUrgency.Ok;
        var used = RoundPct(Math.Max(0.0, 100.0 - remaining));
        var line = shouldWarn
            ? $"Pace: {used}% used · {RoundPct(wasteGap)}% above even pace"
            : $"Pace: {used}% used, {NyTime.FormatDuration(timeLeft)}";
        return new PacingResult(
            Kind: PaceKind.WeeklyOnly,
            SectionId: sectionId,
            WeeklyRemaining: remaining,
            WeeklyResetEpochMs: resetAtEpochMs,
            PercentPerWindow: PacingPolicy.DefaultPercentPerWindow,
            WindowsNeeded: 0,
            ExtraWindowsNeeded: 0,
            CurrentWindowDeliverable: 0,
            FiveHourState: FiveHourWindowState.Unknown,
            SlackMs: usableLeft,
            LatestStarts: Array.Empty<long>(),
            NextLatestStartEpochMs: null,
            ComfortableStartEpochMs: null,
            FeasibleStartEpochMs: null,
            MissedWindow: false,
            WeeklyLostPercent: shouldWarn ? wasteGap : 0,
            Line: line,
            Urgency: urgency,
            WasteGap: wasteGap,
            ShouldWarnUnused: shouldWarn);
    }

    public static IReadOnlyList<ManualResetPace> PlanManuals(
        IReadOnlyList<ManualResetCredit> credits,
        long nowMs,
        double percentPerWindow = PacingPolicy.DefaultPercentPerWindow,
        UsableHours? hours = null)
    {
        var clock = hours ?? UsableHours.Always;
        var p = PacingPolicy.ClampRate(percentPerWindow);
        var windows = WindowsNeeded(PacingPolicy.ManualFullResetPercent, p);
        var timeNeeded = windows * PacingPolicy.WindowMs;
        return credits.Where(c => c.IsAvailable).Select(credit =>
        {
            var expires = credit.ExpiresAtEpochMs;
            if (expires is null)
            {
                return new ManualResetPace(null, windows, timeNeeded, false, 0, null);
            }
            var timeLeft = clock.UsableMs(nowMs, expires.Value);
            var maxFit = (int)Math.Floor(Math.Max(0, timeLeft) / (double)PacingPolicy.WindowMs);
            var unused = Math.Max(0.0, 100.0 - maxFit * p);
            var willExpire = timeLeft < timeNeeded && unused > PacingPolicy.RemainingEps;
            return new ManualResetPace(
                expires,
                windows,
                timeNeeded,
                willExpire,
                unused,
                willExpire ? $"Manual reset expires before it can be used (~{RoundPct(unused)}% weekly unused)" : null);
        }).ToList();
    }

    private sealed record FiveAndWeeklySpec(SoftwareSectionId SectionId, string FiveId, string LongId, string RateKey, string Label);

    private static readonly IReadOnlyList<FiveAndWeeklySpec> FiveAndWeeklySpecs = new[]
    {
        new FiveAndWeeklySpec(SoftwareSectionId.Codex, "openai.five_hour", "openai.weekly", "codex", "Codex"),
        new FiveAndWeeklySpec(SoftwareSectionId.Claude, ClaudeMeterIds.FiveHour, ClaudeMeterIds.Weekly, "claude", "Claude"),
        new FiveAndWeeklySpec(SoftwareSectionId.Gemini, "gemini.gemini-5h", "gemini.gemini-weekly", "gemini:main", "Google"),
        new FiveAndWeeklySpec(SoftwareSectionId.Gemini, "gemini.3p-5h", "gemini.3p-weekly", "gemini:3p", "3rd-party"),
        new FiveAndWeeklySpec(SoftwareSectionId.GeminiWeb, GeminiWebMeterIds.FiveHour, GeminiWebMeterIds.Weekly, "gemini_web", "Gemini Web")
    };

    private static PacingResult? PlanSpec(SoftwareSection section, FiveAndWeeklySpec spec, long nowMs, PaceRates rates)
    {
        var five = section.MeterList.FirstOrDefault(m => m.Id == spec.FiveId);
        var weekly = section.MeterList.FirstOrDefault(m => m.Id == spec.LongId);
        var remaining = weekly?.RemainingAmount();
        if (remaining is null || weekly?.ResetsAtEpochMs is null) return null;
        return PlanFiveAndWeekly(
            remaining.Value,
            weekly.ResetsAtEpochMs.Value,
            five?.RemainingAmount(),
            five?.ResetsAtEpochMs,
            nowMs,
            rates.RateFor(spec.RateKey),
            section.ManualResets?.CreditList,
            section.Id.Wire(),
            rates.Usable) with { WeeklyMeterId = spec.LongId };
    }

    /// <summary>
    /// Pacing for one weekly bar that has a 5-hour partner (Codex, Claude, Gemini Google weekly,
    /// Gemini 3rd-party weekly), at that model's learned rate. Null for any other meter.
    /// Mirrors Android <c>PacingPlanner.forWeeklyMeter</c>.
    /// </summary>
    public static PacingResult? ForWeeklyMeter(SoftwareSection section, string weeklyMeterId, long nowMs, PaceRates rates)
    {
        var spec = FiveAndWeeklySpecs.FirstOrDefault(s => s.SectionId == section.Id && s.LongId == weeklyMeterId);
        return spec is null ? null : PlanSpec(section, spec, nowMs, rates);
    }

    /// <summary>Weekly bar ids that <see cref="ForWeeklyMeter"/> can plan for <paramref name="section"/>.</summary>
    public static IReadOnlyList<string> WeeklyMeterIds(SoftwareSectionId section) =>
        FiveAndWeeklySpecs.Where(s => s.SectionId == section).Select(s => s.LongId).ToList();

    /// <summary><c>12h slack</c>, or <c>2 windows · 12h slack</c> with a 5-hour window count (Android 1.7.16 wording).</summary>
    public static string FormatSlackWithWindows(long slackMs, int? windowsNeeded)
    {
        var slack = $"{NyTime.FormatDuration(slackMs)} {(slackMs < 0 ? "short" : "slack")}";
        if (windowsNeeded is not { } n) return slack;
        return $"{n} {(n == 1 ? "window" : "windows")} {WidgetRows.Delimiter} {slack}";
    }

    public static PacingResult? ForSection(SoftwareSection section, long nowMs, double percentPerWindow = PacingPolicy.DefaultPercentPerWindow) =>
        ForSection(section, nowMs, PaceRates.Fixed(percentPerWindow));

    /// <summary><paramref name="rates"/> gives each model's learned weekly % per 5-hour window (<see cref="RatioLearner"/>).</summary>
    public static PacingResult? ForSection(SoftwareSection section, long nowMs, PaceRates rates)
    {
        switch (section.Id)
        {
            case SoftwareSectionId.Codex:
            case SoftwareSectionId.Claude:
            case SoftwareSectionId.Gemini:
            case SoftwareSectionId.GeminiWeb:
                foreach (var spec in FiveAndWeeklySpecs.Where(s => s.SectionId == section.Id))
                {
                    if (PlanSpec(section, spec, nowMs, rates) is { } result) return result;
                }
                return null;
            case SoftwareSectionId.GrokBot:
            {
                var meter = section.MeterList.FirstOrDefault(m => m.Id == "cursor.grok_bot") ?? section.MeterList.FirstOrDefault();
                var remaining = meter?.RemainingAmount();
                if (remaining is null || meter?.ResetsAtEpochMs is null) return null;
                return PlanWeeklyOnly(remaining.Value, meter.ResetsAtEpochMs.Value, nowMs, PacingPolicy.GrokPeriodMs, section.Id.Wire(), rates.Usable)
                    with { WeeklyMeterId = "cursor.grok_bot" };
            }
            case SoftwareSectionId.Cursor:
            {
                var models = section.MeterList.FirstOrDefault(m => m.Id == "cursor.models");
                var plan = section.MeterList.FirstOrDefault(m => m.Id == "cursor.plan_reset");
                var remaining = models?.RemainingAmount();
                var resetAt = plan?.ResetsAtEpochMs ?? models?.ResetsAtEpochMs;
                if (remaining is null || resetAt is null) return null;
                return PlanWeeklyOnly(remaining.Value, resetAt.Value, nowMs, PacingPolicy.CursorPeriodMs, section.Id.Wire(), rates.Usable)
                    with { WeeklyMeterId = "cursor.models" };
            }
            default:
                return null;
        }
    }

    public static IReadOnlyList<(string WeeklyMeterId, string Label, PacingResult Result)> ForSectionAll(
        SoftwareSection section,
        long nowMs,
        PaceRates rates)
    {
        if (section.Id is SoftwareSectionId.Codex or SoftwareSectionId.Claude or SoftwareSectionId.Gemini)
        {
            var list = new List<(string, string, PacingResult)>();
            foreach (var spec in FiveAndWeeklySpecs.Where(s => s.SectionId == section.Id))
            {
                if (PlanSpec(section, spec, nowMs, rates) is { } result)
                    list.Add((spec.LongId, spec.Label, result));
            }
            return list;
        }
        return ForSection(section, nowMs, rates) is { } single
            ? new[] { ("", section.Id.Title(), single) }
            : Array.Empty<(string, string, PacingResult)>();
    }

    private static string FormatFiveLine(FiveHourWindowState state, int extraWindows, long slackMs, double lost)
    {
        var slackPart = slackMs >= 0 ? $"{NyTime.FormatDuration(slackMs)} slack" : $"{NyTime.FormatDuration(-slackMs)} short";
        if (lost > PacingPolicy.RemainingEps)
        {
            var n = extraWindows + (state == FiveHourWindowState.Active ? 1 : 0);
            var label = n == 1 ? "window" : "windows";
            return $"Pace: need {n} {label}, ~{RoundPct(lost)}% likely lost";
        }
        if (extraWindows == 0 && state != FiveHourWindowState.Active) return "Pace: on track";
        if (extraWindows == 0 && state == FiveHourWindowState.Active) return $"Pace: finish this window, {slackPart}";
        var winLabel = extraWindows == 1 ? "window" : "windows";
        return state == FiveHourWindowState.Active
            ? $"Pace: need {extraWindows} more, {slackPart}"
            : $"Pace: need {extraWindows} {winLabel}, {slackPart}";
    }

    private static PaceUrgency UrgencyOf(long slackMs, double lost) =>
        lost > PacingPolicy.RemainingEps || slackMs < 0 ? PaceUrgency.Impossible
        : slackMs <= PacingPolicy.CriticalSlackMs ? PaceUrgency.Critical
        : slackMs <= PacingPolicy.TightSlackMs ? PaceUrgency.Tight
        : PaceUrgency.Ok;

    private static int RoundPct(double value) => Math.Max(0, (int)Math.Round(value, MidpointRounding.AwayFromZero));
}
