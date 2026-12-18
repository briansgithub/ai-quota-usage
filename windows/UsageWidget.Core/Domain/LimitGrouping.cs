namespace UsageWidget;

/// <summary>Rate-limit window length class used by the widget's "group by limit" mode.</summary>
public enum LimitKind
{
    /// <summary>Windows of 24 hours or less (5-hour sessions, daily caps).</summary>
    Short,

    /// <summary>Everything longer: weekly, 30-day, monthly billing cycles, and spend caps.</summary>
    Long,

    /// <summary>Software with no bars at all (sign-in prompt, error, loading): kept visible at the end.</summary>
    NoData
}

public static class LimitKinds
{
    public static string Title(this LimitKind kind) => kind switch
    {
        LimitKind.Short => "Short limits",
        LimitKind.Long => "Long limits",
        LimitKind.NoData => "Needs attention",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

/// <summary>
/// One software's slice of a <see cref="LimitGroup"/>: the meters of that group's window class.
/// <see cref="Section"/> is the full original card; <see cref="Primary"/> marks the one entry
/// per software that also carries the card-level lines (stale notice, manual resets, pacing,
/// sign-in prompt) so they are shown once, not once per group.
/// </summary>
public sealed record LimitGroupEntry(
    SoftwareSection Section,
    IReadOnlyList<UsageMeter> Meters,
    bool Primary);

public sealed record LimitGroup(LimitKind Kind, IReadOnlyList<LimitGroupEntry> Entries);

/// <summary>
/// Regroups software cards by rate-limit window length: long windows first, then short, then a
/// trailing group for software with nothing to show. Order inside groups: see <see cref="Group(IReadOnlyList{SoftwareSection}, long)"/>.
/// </summary>
public static class LimitGrouping
{
    /// <summary>24-hour cutoff between short and long rate-limit windows.</summary>
    public const long ShortWindowMaxMs = 24L * 60 * 60 * 1000;

    /// <summary>
    /// Window length from the data model, best source first: the meter's own length, the span
    /// between its window start and reset, then the known length for its id. Null when the
    /// window can't be determined.
    /// </summary>
    public static long? WindowLengthMs(UsageMeter meter)
    {
        if (meter.WindowLengthMs is { } length && length > 0) return length;
        if (meter.WindowStartEpochMs is { } start && meter.ResetsAtEpochMs is { } end && end > start)
            return end - start;
        return PaceWindows.KnownLengthMs(meter.Id);
    }

    /// <summary>
    /// <see cref="LimitKind.Short"/> for windows up to 24 h. Everything else is <see cref="LimitKind.Long"/>,
    /// including odd cases: spend caps (monthly billing cycle) and meters whose window can't be determined,
    /// since an unknown window is far more likely a billing-cycle quota than a rolling short one.
    /// </summary>
    public static LimitKind Classify(UsageMeter meter)
    {
        if (meter.IsCapBar) return LimitKind.Long;
        var length = WindowLengthMs(meter);
        if (length is null) return LimitKind.Long;
        return length.Value <= ShortWindowMaxMs ? LimitKind.Short : LimitKind.Long;
    }

    /// <summary>
    /// True when a 5-hour/short session window has started and has not yet expired.
    /// Expired resets are idle; positive usage in a live window is active; at 0% used,
    /// Claude/Antigravity/Gemini Web omit reset times until a session starts, whereas
    /// Codex WHAM always returns a sliding future reset_at even when untouched.
    /// </summary>
    public static bool IsShortWindowActive(UsageMeter meter, long nowMs)
    {
        var reset = meter.ResetsAtEpochMs;
        if (reset is { } r && r <= nowMs) return false;
        if (meter.SpentShortWindow) return true;
        var used = meter.UsedPercent ?? (meter.DisplayUsedPercent is { } d ? (double)d : 0.0);
        if (used > 0.0) return true;
        if (meter.Id.StartsWith("openai.", StringComparison.Ordinal)) return false;
        return reset is { } future && future > nowMs;
    }

    /// <summary>
    /// Used-% minus the even-pace expected-%. A negative delta means less quota has been used
    /// than the elapsed share of the window. Null when there is no pace marker.
    /// </summary>
    public static double? PaceDelta(UsageMeter meter, long nowMs, UsableHours? hours = null)
    {
        if (meter.IsCapBar) return null;
        var used = meter.UsedPercent ?? (meter.DisplayUsedPercent is { } d ? (double)d : null);
        if (used is null) return null;
        var expected = PaceWindows.ExpectedUsedPercent(meter, nowMs, hours);
        if (expected is null) return null;
        return used.Value - expected.Value;
    }

    /// <summary>0 = behind even pace, 1 = on pace or ahead, 2 = no pace data.</summary>
    private static int PaceRank(UsageMeter meter, long nowMs, UsableHours? hours)
    {
        var delta = PaceDelta(meter, nowMs, hours);
        if (delta is null) return 2;
        return delta.Value < 0.0 ? 0 : 1;
    }

    public static IReadOnlyList<LimitGroup> Group(IReadOnlyList<SoftwareSection> sections) =>
        Group(sections, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    /// <summary>
    /// Groups are ordered Long, Short, then NoData (<paramref name="shortFirst"/> swaps Long and Short). Long windows keep software together and
    /// order software by its lowest <see cref="PaceDelta"/>. Short windows order individual
    /// bars by pace across all software, combining adjacent bars from the same software.
    /// Ties keep the incoming order, and bars without pace data sort last. <paramref name="hours"/> decides
    /// which hours count toward even pace.
    /// </summary>
    public static IReadOnlyList<LimitGroup> Group(
        IReadOnlyList<SoftwareSection> sections, long nowMs, bool shortFirst = false, UsableHours? hours = null)
    {
        var shortEntries = new List<LimitGroupEntry>();
        var longEntries = new List<LimitGroupEntry>();
        var noData = new List<LimitGroupEntry>();

        foreach (var section in sections)
        {
            if (section.MeterList.Count == 0)
            {
                noData.Add(new LimitGroupEntry(section, Array.Empty<UsageMeter>(), Primary: true));
                continue;
            }
            var longMeters = new List<UsageMeter>();
            foreach (var meter in section.MeterList)
            {
                if (Classify(meter) == LimitKind.Short)
                    shortEntries.Add(new LimitGroupEntry(section, new[] { meter }, Primary: false));
                else
                    longMeters.Add(meter);
            }
            if (longMeters.Count > 0)
                longEntries.Add(new LimitGroupEntry(section, ByPace(longMeters, nowMs, hours), Primary: false));
        }

        var seen = new HashSet<SoftwareSectionId>();
        List<LimitGroupEntry> Ordered(List<LimitGroupEntry> entries) =>
            entries
                .OrderBy(entry =>
                {
                    var min = double.PositiveInfinity;
                    foreach (var meter in entry.Meters)
                    {
                        if (PaceDelta(meter, nowMs, hours) is { } delta && delta < min)
                            min = delta;
                    }
                    return min;
                })
                .ToList();

        var orderedLong = new LimitGroup(LimitKind.Long, Ordered(longEntries));
        var orderedShortList = shortEntries
            .OrderBy(entry => entry.Meters.Any(m => IsShortWindowActive(m, nowMs)) ? 0 : 1)
            .ThenBy(entry =>
            {
                var min = double.PositiveInfinity;
                foreach (var meter in entry.Meters)
                {
                    if (PaceDelta(meter, nowMs, hours) is { } delta && delta < min)
                        min = delta;
                }
                return min;
            })
            .ToList();
        var orderedShort = new LimitGroup(LimitKind.Short, MergeAdjacentSoftware(orderedShortList));

        // Card-level lines (primary) land under each software's first displayed entry.
        var groups = new List<LimitGroup>(3);
        foreach (var group in shortFirst ? new[] { orderedShort, orderedLong } : new[] { orderedLong, orderedShort })
        {
            if (group.Entries.Count == 0) continue;
            groups.Add(group with { Entries = group.Entries.Select(e => e with { Primary = seen.Add(e.Section.Id) }).ToList() });
        }
        if (noData.Count > 0) groups.Add(new LimitGroup(LimitKind.NoData, noData));
        return groups;
    }

    private static IReadOnlyList<LimitGroupEntry> MergeAdjacentSoftware(IReadOnlyList<LimitGroupEntry> entries)
    {
        var merged = new List<LimitGroupEntry>();
        foreach (var entry in entries)
        {
            if (merged.LastOrDefault() is { } previous && previous.Section.Id == entry.Section.Id)
                merged[^1] = previous with { Meters = previous.Meters.Concat(entry.Meters).ToArray() };
            else
                merged.Add(entry);
        }
        return merged;
    }

    private static IReadOnlyList<UsageMeter> ByPace(List<UsageMeter> meters, long nowMs, UsableHours? hours) =>
        meters.OrderBy(m => PaceRank(m, nowMs, hours)).ToList();
}
