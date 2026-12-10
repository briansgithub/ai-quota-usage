namespace UsageWidget;

/// <summary>
/// "Only models with usage remaining" (port of the Android app's UsageRemaining): hides bars for
/// quota that is spent until its long window resets. Stacks with <see cref="WidgetBars"/> (a bar
/// shows only if its pill allows it AND it still has usage left).
/// <list type="bullet">
/// <item>A long-window bar (weekly, monthly, 30-day, or a monthly spend cap) at 100% or more used
/// is hidden, together with every bar of the same model group, so its 5-hour bar goes too: that
/// one resets, but there is nothing behind it to spend.</item>
/// <item>A short-window bar (one day or less, e.g. 5-hour) at 100% on its own loses its bar but
/// keeps its software and reset time (<see cref="UsageMeter.SpentShortWindow"/>): it frees up
/// within hours.</item>
/// </list>
/// Groups: Claude Session + Weekly (a spent Weekly hides every Claude bar; a spent Sonnet or Opus
/// weekly hides only that bar). Codex 5-hour + Weekly + 30-day; code review and each extra model
/// ("Name · 5-hour", "Name · Weekly") are their own groups. Gemini 5-hour + weekly, and the
/// Claude/GPT pool's 5-hour + weekly. Cursor pools and Grok Bot meters each stand alone; a spent
/// on-demand cap is hidden even when its on-demand pill is on.
/// With <c>keepResetTimes</c>, a hidden group still lists its blocking long-window meters (the
/// ones at 100%) as reset-only rows, so the widget shows when the model returns. Bars come back on
/// the first refresh after the quota resets below 100%.
/// </summary>
public static class UsageRemaining
{
    private const long ShortWindowMaxMs = 24L * 60 * 60 * 1000;
    private static readonly HashSet<string> CodexMain = new(StringComparer.Ordinal) { "openai.five_hour", "openai.weekly", "openai.thirty_day" };

    /// <summary>Account-wide windows: when spent, nothing else in the section is usable.</summary>
    private static readonly HashSet<string> AccountWide = new(StringComparer.Ordinal) { ClaudeMeterIds.Weekly };

    public static bool IsSpent(UsageMeter meter) => meter.HasUsageBar && (meter.DisplayUsedPercent ?? 0) >= 100;

    public static bool IsShortWindow(UsageMeter meter)
    {
        if (meter.IsCapBar) return false;
        var length = meter.WindowLengthMs ?? PaceWindows.KnownLengthMs(meter.Id);
        return length is { } l && l >= 1 && l <= ShortWindowMaxMs;
    }

    /// <summary>Meter ids in <paramref name="section"/> to hide because their long-window quota is used up.</summary>
    public static IReadOnlySet<string> SpentMeterIds(SoftwareSection section)
    {
        var bars = section.MeterList.Where(m => m.HasUsageBar).ToList();
        var blocking = bars.Where(m => IsSpent(m) && !IsShortWindow(m)).ToList();
        if (blocking.Count == 0) return new HashSet<string>();
        if (blocking.Any(m => AccountWide.Contains(m.Id))) return bars.Select(m => m.Id).ToHashSet();
        var spentGroups = blocking.Select(m => GroupKey(section.Id, m)).ToHashSet();
        return bars.Where(m => spentGroups.Contains(GroupKey(section.Id, m))).Select(m => m.Id).ToHashSet();
    }

    /// <summary>
    /// Drops spent bars when <paramref name="enabled"/>; a spent short window becomes a reset-only
    /// meter. With <paramref name="dropSpentCards"/>, a card left with no bar and no pending reset is
    /// dropped too, so the widget only lists services you can use or will soon. With
    /// <paramref name="keepResetTimes"/>, a spent long-window meter that has a reset time becomes a
    /// reset-only meter too, instead of vanishing, and keeps its card alive.
    /// </summary>
    public static IReadOnlyList<SoftwareSection> Apply(
        IReadOnlyList<SoftwareSection> sections, bool enabled, bool dropSpentCards, bool keepResetTimes = false)
    {
        if (!enabled) return sections;
        var result = new List<SoftwareSection>();
        foreach (var section in sections)
        {
            var spent = SpentMeterIds(section);
            var changed = spent.Count > 0;
            var kept = new List<UsageMeter>();
            foreach (var meter in section.MeterList)
            {
                if (spent.Contains(meter.Id))
                {
                    if (keepResetTimes && IsSpent(meter) && meter.ResetsAtEpochMs is not null)
                        kept.Add(ResetOnly(meter));
                }
                else if (IsSpent(meter) && IsShortWindow(meter))
                {
                    changed = true;
                    kept.Add(ResetOnly(meter));
                }
                else kept.Add(meter);
            }
            if (!changed) result.Add(section);
            else if (dropSpentCards && !kept.Any(m => m.HasUsageBar || m.SpentShortWindow)) continue;
            else result.Add(section with { Meters = kept });
        }
        return result;
    }

    private static UsageMeter ResetOnly(UsageMeter meter) =>
        meter with { UsedPercent = null, RemainingPercent = null, SpentShortWindow = true };

    private static string GroupKey(SoftwareSectionId section, UsageMeter meter) => section switch
    {
        SoftwareSectionId.Claude => meter.Id is ClaudeMeterIds.FiveHour or ClaudeMeterIds.Weekly ? "claude" : meter.Id,
        SoftwareSectionId.Codex => CodexMain.Contains(meter.Id) ? "codex"
            : meter.Title.Contains(" · ", StringComparison.Ordinal) ? "codex:" + meter.Title[..meter.Title.IndexOf(" · ", StringComparison.Ordinal)]
            : meter.Id,
        SoftwareSectionId.Gemini => meter.Id switch
        {
            "gemini.gemini-5h" or "gemini.gemini-weekly" => "gemini:main",
            "gemini.3p-5h" or "gemini.3p-weekly" => "gemini:3p",
            _ => meter.Id
        },
        SoftwareSectionId.GeminiWeb => meter.Id is GeminiWebMeterIds.FiveHour or GeminiWebMeterIds.Weekly ? "gemini_web" : meter.Id,
        _ => meter.Id
    };
}
