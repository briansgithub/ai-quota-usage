using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageWidget;

public enum UsageHistoryRange
{
    Hours6,
    Hours24,
    Days7,
    Days30
}

public static class UsageHistoryRanges
{
    public static IReadOnlyList<UsageHistoryRange> All { get; } = new[]
    {
        UsageHistoryRange.Hours6,
        UsageHistoryRange.Hours24,
        UsageHistoryRange.Days7,
        UsageHistoryRange.Days30
    };

    public static string Label(this UsageHistoryRange range) => range switch
    {
        UsageHistoryRange.Hours6 => "6h",
        UsageHistoryRange.Hours24 => "24h",
        UsageHistoryRange.Days7 => "7d",
        UsageHistoryRange.Days30 => "30d",
        _ => "24h"
    };

    public static long DurationMs(this UsageHistoryRange range) => range switch
    {
        UsageHistoryRange.Hours6 => 6L * 3_600_000L,
        UsageHistoryRange.Hours24 => 24L * 3_600_000L,
        UsageHistoryRange.Days7 => 7L * 86_400_000L,
        UsageHistoryRange.Days30 => 30L * 86_400_000L,
        _ => 24L * 3_600_000L
    };

    public static long GapBreakMs(this UsageHistoryRange range) => range switch
    {
        UsageHistoryRange.Hours6 => 2L * 3_600_000L,
        UsageHistoryRange.Hours24 => 3L * 3_600_000L,
        UsageHistoryRange.Days7 => 8L * 3_600_000L,
        UsageHistoryRange.Days30 => 24L * 3_600_000L,
        _ => 3L * 3_600_000L
    };
}

public enum UsageHistoryWindowFilter
{
    All,
    Short,
    Long
}

public static class UsageHistoryWindowFilters
{
    public static IReadOnlyList<UsageHistoryWindowFilter> All { get; } = new[]
    {
        UsageHistoryWindowFilter.All,
        UsageHistoryWindowFilter.Short,
        UsageHistoryWindowFilter.Long
    };

    public static string Label(this UsageHistoryWindowFilter filter) => filter switch
    {
        UsageHistoryWindowFilter.All => "All",
        UsageHistoryWindowFilter.Short => "5-hour",
        UsageHistoryWindowFilter.Long => "Weekly+",
        _ => "All"
    };
}

public sealed record UsageHistoryPoint(
    long TimestampMs,
    string MeterId,
    string SectionId,
    string Title,
    double UsedPercent,
    long? ResetsAtEpochMs = null,
    long? WindowLengthMs = null,
    MeterBarKind BarKind = MeterBarKind.Pace);

public sealed record UsageHistorySeries(
    string MeterId,
    string SectionId,
    string Label,
    int ColorRgb,
    MeterBarKind BarKind,
    bool IsShortWindow,
    IReadOnlyList<UsageHistoryPoint> Points)
{
    public double LatestUsedPercent => Points[^1].UsedPercent;
    public long LatestTimestampMs => Points[^1].TimestampMs;
    public double MaxUsedPercent => Points.Max(p => p.UsedPercent);
}

public sealed record UsageHistoryReadoutEntry(
    string MeterId,
    string Label,
    int ColorRgb,
    double UsedPercent,
    long TimestampMs);

public sealed record UsageHistoryReadout(
    long TimestampMs,
    IReadOnlyList<UsageHistoryReadoutEntry> Entries);

/// <summary>
/// Pure domain logic for recording and plotting per-model quota usage over time.
/// Matches Android <c>UsageHistory</c>.
/// </summary>
public static class UsageHistory
{
    public const long MaxRetentionMs = 30L * 24 * 60 * 60 * 1000;
    public const long PlateauMaxGapMs = 45L * 60 * 1000;
    public const long SameResetToleranceMs = 10L * 60 * 1000;
    private const long ShortWindowMaxMs = 8L * 3_600_000L;

    private static readonly Dictionary<string, int> CatalogIndex = WidgetBars.Catalog
        .Select((o, i) => (o.MeterId, i))
        .ToDictionary(x => x.MeterId, x => x.i, StringComparer.Ordinal);

    private static readonly Dictionary<string, WidgetBarOption> CatalogOption = WidgetBars.Catalog
        .ToDictionary(o => o.MeterId, StringComparer.Ordinal);

    private static readonly Dictionary<string, int> FixedColors = new(StringComparer.Ordinal)
    {
        ["claude.five_hour"] = 0xE08A5B,
        ["claude.weekly"] = 0xF2B880,
        ["claude.weekly_sonnet"] = 0xD46A6A,
        ["claude.weekly_opus"] = 0xC77DFF,
        ["openai.five_hour"] = 0x3FB950,
        ["openai.weekly"] = 0x7EE787,
        ["openai.thirty_day"] = 0x2EA043,
        ["openai.code_review"] = 0x56D364,
        ["gemini.gemini-5h"] = 0x58A6FF,
        ["gemini.gemini-weekly"] = 0x79C0FF,
        ["gemini.3p-5h"] = 0x39C5CF,
        ["gemini.3p-weekly"] = 0x56D4DD,
        ["gemini.argon-weekly"] = 0xA371F7,
        ["gemini_web.five_hour"] = 0x8B94FF,
        ["gemini_web.weekly"] = 0xB3B9FF,
        ["allmodels.credits"] = 0x60A5FA,
        ["cursor.models"] = 0xE6B84C,
        ["cursor.other"] = 0xF0CE75,
        ["cursor.on_demand"] = 0xFF8A65,
        ["cursor.grok_bot"] = 0xF778BA,
        ["cursor.grok_on_demand"] = 0xFF9BCE
    };

    private static readonly int[] FallbackPalette =
    {
        0x58A6FF, 0x3FB950, 0xE6B84C, 0xE08A5B,
        0xF778BA, 0x39C5CF, 0xA371F7, 0x7EE787
    };

    public static int ColorRgb(string meterId)
    {
        if (FixedColors.TryGetValue(meterId, out var rgb)) return rgb;
        unchecked
        {
            var hash = 0;
            foreach (var ch in meterId) hash = hash * 31 + ch;
            var idx = ((hash % FallbackPalette.Length) + FallbackPalette.Length) % FallbackPalette.Length;
            return FallbackPalette[idx];
        }
    }

    public static string DisplayLabel(string meterId, string sectionId, string title)
    {
        string sectionTitle;
        string rawTitle;
        if (CatalogOption.TryGetValue(meterId, out var option))
        {
            sectionTitle = option.Section.Title();
            rawTitle = option.Label;
        }
        else
        {
            try { sectionTitle = SoftwareSectionIds.FromWire(sectionId).Title(); }
            catch { sectionTitle = sectionId; }
            rawTitle = title;
        }
        if (rawTitle.StartsWith(sectionTitle, StringComparison.OrdinalIgnoreCase) && rawTitle.Length > sectionTitle.Length)
            return rawTitle;
        return $"{sectionTitle} · {rawTitle}";
    }

    public static bool IsShortWindow(UsageHistoryPoint point)
    {
        if (point.BarKind == MeterBarKind.Cap) return false;
        if (point.WindowLengthMs is > 0) return point.WindowLengthMs.Value <= ShortWindowMaxMs;
        var id = point.MeterId.ToLowerInvariant();
        return id.EndsWith("five_hour", StringComparison.Ordinal)
            || id.EndsWith("-5h", StringComparison.Ordinal)
            || point.Title.Contains("5-hour", StringComparison.OrdinalIgnoreCase)
            || point.Title.Equals("Session", StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesFilter(UsageHistoryPoint point, UsageHistoryWindowFilter filter) => filter switch
    {
        UsageHistoryWindowFilter.All => true,
        UsageHistoryWindowFilter.Short => IsShortWindow(point),
        UsageHistoryWindowFilter.Long => point.BarKind == MeterBarKind.Pace && !IsShortWindow(point),
        _ => true
    };

    public static bool SameReset(long? a, long? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return Math.Abs(a.Value - b.Value) <= SameResetToleranceMs;
    }

    public static bool IsResetDrop(UsageHistoryPoint previous, UsageHistoryPoint current)
    {
        var drop = previous.UsedPercent - current.UsedPercent;
        if (drop < 10.0) return false;
        if (previous.ResetsAtEpochMs is { } pr && current.ResetsAtEpochMs is { } cr && !SameReset(pr, cr))
            return true;
        return drop >= 25.0;
    }

    /// <summary>
    /// Extracts fresh successful usage samples from <paramref name="current"/>.
    /// When <paramref name="previous"/> is supplied, only sections whose <see cref="SectionHealth.LastSuccessEpochMs"/>
    /// advanced are recorded, so partial refreshes and stale/failed sections never emit stale points.
    /// </summary>
    public static IReadOnlyList<UsageHistoryPoint> ExtractSamples(
        UsageSnapshot? previous,
        UsageSnapshot current,
        long? nowMs = null)
    {
        var at = nowMs ?? current.FetchedAtEpochMs;
        var sections = UsageSections.From(current, at);
        var result = new List<UsageHistoryPoint>();
        foreach (var section in sections)
        {
            if (section.Health is not { } health || health.OutcomeEnum != FetchOutcome.Success) continue;
            var sampleAt = health.LastSuccessEpochMs;
            if (sampleAt <= 0) continue;
            if (previous is not null && sampleAt <= previous.Health(section.Id).LastSuccessEpochMs) continue;
            foreach (var meter in section.MeterList)
            {
                var used = UsedAmount(meter);
                if (used is null || !double.IsFinite(used.Value)) continue;
                var rounded = Math.Round(Math.Max(0.0, used.Value), 2, MidpointRounding.AwayFromZero);
                result.Add(new UsageHistoryPoint(
                    TimestampMs: sampleAt,
                    MeterId: meter.Id,
                    SectionId: section.Id.Wire(),
                    Title: meter.Title,
                    UsedPercent: rounded,
                    ResetsAtEpochMs: meter.ResetsAtEpochMs,
                    WindowLengthMs: meter.WindowLengthMs,
                    BarKind: meter.BarKind));
            }
        }
        return result;
    }

    private static double? UsedAmount(UsageMeter meter)
    {
        if (meter.UsedPercent is { } u && double.IsFinite(u) && u >= 0.0) return u;
        if (meter.RemainingPercent is { } r && double.IsFinite(r) && r is >= 0.0 and <= 100.0) return 100.0 - r;
        if (meter.UsedPercent is { } rawU && double.IsFinite(rawU)) return Math.Max(0.0, rawU);
        if (meter.RemainingPercent is { } rawR && double.IsFinite(rawR)) return Math.Clamp(100.0 - rawR, 0.0, 100.0);
        return null;
    }

    public static bool ShouldCoalescePlateau(
        UsageHistoryPoint p0,
        UsageHistoryPoint p1,
        UsageHistoryPoint incoming)
    {
        if (incoming.TimestampMs <= p1.TimestampMs) return false;
        if (incoming.TimestampMs - p1.TimestampMs > PlateauMaxGapMs) return false;
        if (Math.Abs(p0.UsedPercent - p1.UsedPercent) >= 0.01) return false;
        if (Math.Abs(p1.UsedPercent - incoming.UsedPercent) >= 0.01) return false;
        if (!SameReset(p0.ResetsAtEpochMs, p1.ResetsAtEpochMs)) return false;
        if (!SameReset(p1.ResetsAtEpochMs, incoming.ResetsAtEpochMs)) return false;
        return p0.BarKind == p1.BarKind && p1.BarKind == incoming.BarKind;
    }

    public static IReadOnlyList<UsageHistoryPoint> MergePoints(
        IReadOnlyList<UsageHistoryPoint> existing,
        IReadOnlyList<UsageHistoryPoint> incoming,
        long nowMs)
    {
        var cutoff = nowMs - MaxRetentionMs;
        var byMeter = new Dictionary<string, List<UsageHistoryPoint>>(StringComparer.Ordinal);
        foreach (var p in existing)
        {
            if (p.TimestampMs < cutoff) continue;
            if (!byMeter.TryGetValue(p.MeterId, out var list))
            {
                list = new List<UsageHistoryPoint>();
                byMeter[p.MeterId] = list;
            }
            list.Add(p);
        }
        foreach (var list in byMeter.Values)
            list.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));

        foreach (var p in incoming.OrderBy(x => x.TimestampMs))
        {
            if (p.TimestampMs < cutoff) continue;
            if (!byMeter.TryGetValue(p.MeterId, out var list))
            {
                list = new List<UsageHistoryPoint>();
                byMeter[p.MeterId] = list;
            }
            var dupIdx = list.FindLastIndex(x => x.TimestampMs == p.TimestampMs);
            if (dupIdx >= 0)
            {
                list[dupIdx] = p;
                continue;
            }
            if (list.Count >= 2 && ShouldCoalescePlateau(list[^2], list[^1], p))
            {
                list[^1] = p;
            }
            else
            {
                list.Add(p);
                if (list.Count >= 2 && list[^2].TimestampMs > p.TimestampMs)
                    list.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));
            }
        }

        return byMeter.Values
            .SelectMany(x => x)
            .OrderBy(p => p.TimestampMs)
            .ThenBy(p => p.MeterId, StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlyList<UsageHistorySeries> BuildSeries(
        IReadOnlyList<UsageHistoryPoint> points,
        UsageHistoryRange range,
        UsageHistoryWindowFilter filter,
        long nowMs)
    {
        var startMs = nowMs - range.DurationMs();
        var gapBreak = range.GapBreakMs();
        var result = new List<UsageHistorySeries>();
        foreach (var group in points.GroupBy(p => p.MeterId, StringComparer.Ordinal))
        {
            var sorted = group.OrderBy(p => p.TimestampMs).ToList();
            if (sorted.Count == 0) continue;
            var latest = sorted[^1];
            if (!MatchesFilter(latest, filter)) continue;
            var inRange = sorted.Where(p => p.TimestampMs >= startMs && p.TimestampMs <= nowMs).ToList();
            if (inRange.Count == 0) continue;
            var before = sorted.LastOrDefault(p => p.TimestampMs < startMs);
            var seriesPoints = new List<UsageHistoryPoint>(inRange.Count + 1);
            if (before is not null && (inRange[0].TimestampMs - before.TimestampMs) <= gapBreak)
                seriesPoints.Add(before with { TimestampMs = startMs });
            seriesPoints.AddRange(inRange);
            result.Add(new UsageHistorySeries(
                MeterId: group.Key,
                SectionId: latest.SectionId,
                Label: DisplayLabel(group.Key, latest.SectionId, latest.Title),
                ColorRgb: ColorRgb(group.Key),
                BarKind: latest.BarKind,
                IsShortWindow: IsShortWindow(latest),
                Points: seriesPoints));
        }

        return result
            .OrderBy(s => CatalogIndex.TryGetValue(s.MeterId, out var i) ? i : int.MaxValue)
            .ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static UsageHistoryReadout? InspectAt(
        IReadOnlyList<UsageHistorySeries> series,
        long targetMs,
        UsageHistoryRange range)
    {
        if (series.Count == 0) return null;
        var snapTolerance = Math.Max(5L * 60_000L, range.DurationMs() / 24L);
        long? bestTimestamp = null;
        var bestDist = long.MaxValue;
        foreach (var s in series)
        {
            foreach (var p in s.Points)
            {
                var d = Math.Abs(p.TimestampMs - targetMs);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestTimestamp = p.TimestampMs;
                }
            }
        }
        var anchorMs = bestTimestamp is { } bt && bestDist <= snapTolerance ? bt : targetMs;
        var matchWindow = range.GapBreakMs();
        var entries = new List<UsageHistoryReadoutEntry>();
        foreach (var s in series)
        {
            UsageHistoryPoint? nearest = null;
            var dist = long.MaxValue;
            foreach (var p in s.Points)
            {
                var d = Math.Abs(p.TimestampMs - anchorMs);
                if (d < dist)
                {
                    dist = d;
                    nearest = p;
                }
            }
            if (nearest is null || dist > matchWindow) continue;
            entries.Add(new UsageHistoryReadoutEntry(s.MeterId, s.Label, s.ColorRgb, nearest.UsedPercent, nearest.TimestampMs));
        }
        return entries.Count == 0 ? null : new UsageHistoryReadout(anchorMs, entries);
    }

    public static double YAxisMax(IReadOnlyList<UsageHistorySeries> series)
    {
        if (series.Count == 0) return 100.0;
        var peak = series.Max(s => s.MaxUsedPercent);
        if (peak <= 100.0) return 100.0;
        return Math.Max(100.0, Math.Ceiling(peak / 25.0) * 25.0);
    }
}

/// <summary>
/// Persists per-model usage history as JSON Lines (oldest first) in the app data folder.
/// Matches Android <c>UsageHistoryStore</c>.
/// </summary>
public sealed class UsageHistoryFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _path;
    private readonly object _gate = new();
    private List<UsageHistoryPoint>? _points;
    private int _version;

    public UsageHistoryFile(string path)
    {
        _path = path;
    }

    public string FilePath => _path;
    public int Version { get { lock (_gate) return _version; } }
    public int Count { get { lock (_gate) return Load().Count; } }
    public bool IsEmpty { get { lock (_gate) return Load().Count == 0; } }

    public event Action? Changed;

    public int Record(IReadOnlyList<UsageHistoryPoint> incoming, long nowMs)
    {
        if (incoming.Count == 0) return 0;
        lock (_gate)
        {
            var merged = UsageHistory.MergePoints(Load(), incoming, nowMs).ToList();
            _points = merged;
            WriteFile(merged);
            _version++;
        }
        Changed?.Invoke();
        return incoming.Count;
    }

    public IReadOnlyList<UsageHistoryPoint> PointsSince(long sinceMs)
    {
        var queryStart = Math.Max(0L, sinceMs - 24L * 3_600_000L);
        lock (_gate)
        {
            return Load().Where(p => p.TimestampMs >= queryStart).ToList();
        }
    }

    private List<UsageHistoryPoint> Load()
    {
        if (_points is not null) return _points;
        var list = new List<UsageHistoryPoint>();
        if (File.Exists(_path))
        {
            try
            {
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var point = JsonSerializer.Deserialize<UsageHistoryPoint>(line, JsonOptions);
                        if (point is not null && !string.IsNullOrWhiteSpace(point.MeterId))
                            list.Add(point);
                    }
                    catch (JsonException) { /* skip corrupted line */ }
                }
            }
            catch (IOException) { /* start empty if unreadable */ }
        }
        list.Sort((a, b) =>
        {
            var c = a.TimestampMs.CompareTo(b.TimestampMs);
            return c != 0 ? c : string.CompareOrdinal(a.MeterId, b.MeterId);
        });
        _points = list;
        return list;
    }

    private void WriteFile(List<UsageHistoryPoint> points)
    {
        var sb = new StringBuilder();
        foreach (var p in points)
            sb.Append(JsonSerializer.Serialize(p, JsonOptions)).Append('\n');
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        File.Move(tmp, _path, overwrite: true);
    }
}
