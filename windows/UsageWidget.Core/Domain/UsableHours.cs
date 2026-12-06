namespace UsageWidget;

/// <summary>
/// Daily hours treated as unusable for pacing: by default 01:00–10:00 in the PC's local time zone,
/// when the user is asleep. When <see cref="Enabled"/>, those hours are cut out of every quota window,
/// so even pace only advances during usable hours and slack only counts time that can be used.
/// Disabled, every hour counts and results match plain wall-clock math. Mirrors Android <c>UsableHours</c>.
/// Blocked hours are <c>[BlockStartHour, BlockEndHour)</c> local time, same day (no wrap past midnight).
/// </summary>
public sealed record UsableHours(
    bool Enabled = false,
    int BlockStartHour = UsableHours.DefaultBlockStartHour,
    int BlockEndHour = UsableHours.DefaultBlockEndHour,
    TimeZoneInfo? Zone = null)
{
    public const int DefaultBlockStartHour = 1;
    public const int DefaultBlockEndHour = 10;

    /// <summary>Every hour usable: plain wall-clock pacing.</summary>
    public static readonly UsableHours Always = new();

    /// <summary>Overnight hours follow the PC's current time zone (read on each call, so a zone change is picked up).</summary>
    public static UsableHours Of(bool excludeOvernight, TimeZoneInfo? zone = null) =>
        excludeOvernight ? new UsableHours(Enabled: true, Zone: zone ?? TimeZoneInfo.Local) : Always;

    private TimeZoneInfo TimeZone => Zone ?? TimeZoneInfo.Local;

    /// <summary>Usable milliseconds between <paramref name="fromMs"/> and <paramref name="toMs"/>; negative when reversed.</summary>
    public long UsableMs(long fromMs, long toMs)
    {
        if (toMs < fromMs) return -UsableMs(toMs, fromMs);
        var total = toMs - fromMs;
        if (!Enabled || total == 0) return total;
        var blocked = 0L;
        var date = LocalDate(fromMs).AddDays(-1);
        var last = LocalDate(toMs);
        while (date <= last)
        {
            var (start, end) = BlockedOn(date);
            blocked += Math.Max(0L, Math.Min(end, toMs) - Math.Max(start, fromMs));
            date = date.AddDays(1);
        }
        return total - blocked;
    }

    /// <summary>Latest time T ≤ <paramref name="endMs"/> with <c>UsableMs(T, endMs) == usableMs</c>.</summary>
    public long StartForUsable(long endMs, long usableMs)
    {
        if (!Enabled || usableMs <= 0) return endMs - usableMs;
        var cursor = endMs;
        var remaining = usableMs;
        while (true)
        {
            var (blockStart, blockEnd) = LatestBlockBefore(cursor);
            if (cursor < blockEnd)
            {
                cursor = blockStart; // inside a blocked interval: nothing usable until its start
                continue;
            }
            var segment = cursor - blockEnd;
            if (remaining <= segment) return cursor - remaining;
            remaining -= segment;
            cursor = blockStart;
        }
    }

    /// <summary>The latest blocked interval starting strictly before <paramref name="t"/>.</summary>
    private (long Start, long End) LatestBlockBefore(long t)
    {
        var today = BlockedOn(LocalDate(t));
        return today.Start < t ? today : BlockedOn(LocalDate(t).AddDays(-1));
    }

    private DateTime LocalDate(long epochMs) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeMilliseconds(epochMs).UtcDateTime, TimeZone).Date;

    private (long Start, long End) BlockedOn(DateTime date) =>
        (ToEpoch(date.AddHours(BlockStartHour)), ToEpoch(date.AddHours(BlockEndHour)));

    private long ToEpoch(DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // A clock time skipped by a DST jump resolves to the first valid time after it.
        while (TimeZone.IsInvalidTime(unspecified)) unspecified = unspecified.AddMinutes(30);
        // A repeated clock time (DST fall-back) resolves to its earlier instant, as on Android.
        if (TimeZone.IsAmbiguousTime(unspecified))
            return new DateTimeOffset(unspecified, TimeZone.GetAmbiguousTimeOffsets(unspecified).Max()).ToUnixTimeMilliseconds();
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, TimeZone)).ToUnixTimeMilliseconds();
    }
}
