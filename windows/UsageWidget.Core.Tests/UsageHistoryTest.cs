using System.IO;
using UsageWidget;
using Xunit;

namespace UsageWidget.Core.Tests;

public class UsageHistoryTest
{
    private const long T0 = 1_765_400_000_000L;
    private const long FiveHours = 5L * 3_600_000L;
    private const long SevenDays = 7L * 86_400_000L;

    private static UsageSnapshot SnapshotAt(
        long atMs,
        double claudeFive = 25.0,
        double claudeWeekly = 40.0,
        double? codexFive = 10.0,
        FetchOutcome codexOutcome = FetchOutcome.Success,
        long? codexLastSuccess = null)
    {
        var claudeMeters = new[]
        {
            new UsageMeter("claude.five_hour", "Session", UsedPercent: claudeFive, ResetsAtEpochMs: atMs + FiveHours, WindowLengthMs: FiveHours),
            new UsageMeter("claude.weekly", "Weekly", UsedPercent: claudeWeekly, ResetsAtEpochMs: atMs + SevenDays, WindowLengthMs: SevenDays)
        };
        var codexMeters = codexFive is { } cf
            ? new[] { new UsageMeter("openai.five_hour", "5-hour", UsedPercent: cf, ResetsAtEpochMs: atMs + FiveHours, WindowLengthMs: FiveHours) }
            : Array.Empty<UsageMeter>();
        return new UsageSnapshot(
            FetchedAtEpochMs: atMs,
            Providers: new[]
            {
                new ProviderSnapshot(ProviderId.Claude.Wire(), ProviderId.Claude.DisplayName(), "OK", Meters: claudeMeters),
                new ProviderSnapshot(ProviderId.OpenAi.Wire(), ProviderId.OpenAi.DisplayName(), codexOutcome == FetchOutcome.Success ? "OK" : "ERROR", Meters: codexMeters)
            },
            SectionHealth: new[]
            {
                new SectionHealth(SoftwareSectionId.Claude.Wire(), atMs, atMs, "SUCCESS"),
                new SectionHealth(SoftwareSectionId.Codex.Wire(), atMs, codexLastSuccess ?? atMs, codexOutcome.ToString().ToUpperInvariant())
            });
    }

    [Fact]
    public void ExtractSamples_RecordsOnlyFreshSuccesses()
    {
        var prev = SnapshotAt(T0, claudeFive: 20.0, codexFive: 10.0, codexLastSuccess: T0);
        var cur = SnapshotAt(T0 + 300_000L, claudeFive: 28.0, codexFive: 10.0, codexOutcome: FetchOutcome.Network, codexLastSuccess: T0);
        var samples = UsageHistory.ExtractSamples(prev, cur, T0 + 300_000L);
        Assert.Equal(2, samples.Count);
        Assert.All(samples, s => Assert.Equal("claude", s.SectionId));
        Assert.Equal(28.0, samples.First(s => s.MeterId == "claude.five_hour").UsedPercent, 3);
    }

    [Fact]
    public void MergePoints_CoalescesPlateausAndPreservesSleepGaps()
    {
        var reset = T0 + FiveHours;
        UsageHistoryPoint Pt(long minOffset, double used) => new(
            T0 + minOffset * 60_000L, "claude.five_hour", "claude", "Session", used, reset, FiveHours);

        IReadOnlyList<UsageHistoryPoint> pts = Array.Empty<UsageHistoryPoint>();
        pts = UsageHistory.MergePoints(pts, new[] { Pt(0, 20.0) }, T0);
        pts = UsageHistory.MergePoints(pts, new[] { Pt(15, 20.0) }, T0 + 15 * 60_000L);
        pts = UsageHistory.MergePoints(pts, new[] { Pt(30, 20.0) }, T0 + 30 * 60_000L);
        pts = UsageHistory.MergePoints(pts, new[] { Pt(45, 20.0) }, T0 + 45 * 60_000L);
        pts = UsageHistory.MergePoints(pts, new[] { Pt(60, 35.0) }, T0 + 60 * 60_000L);

        Assert.Equal(3, pts.Count);
        Assert.Equal(T0, pts[0].TimestampMs);
        Assert.Equal(T0 + 45 * 60_000L, pts[1].TimestampMs);
        Assert.Equal(T0 + 60 * 60_000L, pts[2].TimestampMs);

        pts = UsageHistory.MergePoints(pts, new[] { Pt(75, 35.0) }, T0 + 75 * 60_000L);
        pts = UsageHistory.MergePoints(pts, new[] { Pt(260, 35.0) }, T0 + 260 * 60_000L);
        Assert.Equal(5, pts.Count);
        Assert.Equal(T0 + 75 * 60_000L, pts[3].TimestampMs);
        Assert.Equal(T0 + 260 * 60_000L, pts[4].TimestampMs);
    }

    [Fact]
    public void BuildSeries_FiltersAndAnchorsLeftEdge()
    {
        var now = T0 + 6L * 3_600_000L;
        var start = now - UsageHistoryRange.Hours6.DurationMs();
        var points = new[]
        {
            new UsageHistoryPoint(start - 30 * 60_000L, "claude.five_hour", "claude", "Session", 10.0, WindowLengthMs: FiveHours),
            new UsageHistoryPoint(start + 30 * 60_000L, "claude.five_hour", "claude", "Session", 25.0, WindowLengthMs: FiveHours),
            new UsageHistoryPoint(start + 60 * 60_000L, "claude.weekly", "claude", "Weekly", 40.0, WindowLengthMs: SevenDays)
        };

        var shortOnly = UsageHistory.BuildSeries(points, UsageHistoryRange.Hours6, UsageHistoryWindowFilter.Short, now);
        Assert.Single(shortOnly);
        Assert.Equal("claude.five_hour", shortOnly[0].MeterId);
        Assert.Equal(2, shortOnly[0].Points.Count);
        Assert.Equal(start, shortOnly[0].Points[0].TimestampMs);

        var longOnly = UsageHistory.BuildSeries(points, UsageHistoryRange.Hours6, UsageHistoryWindowFilter.Long, now);
        Assert.Single(longOnly);
        Assert.Equal("claude.weekly", longOnly[0].MeterId);
    }

    [Fact]
    public void InspectAt_SnapsToNearestSample()
    {
        var now = T0 + 3_600_000L;
        var points = new[]
        {
            new UsageHistoryPoint(T0, "claude.five_hour", "claude", "Session", 15.0, WindowLengthMs: FiveHours),
            new UsageHistoryPoint(T0 + 1_800_000L, "claude.five_hour", "claude", "Session", 42.0, WindowLengthMs: FiveHours),
            new UsageHistoryPoint(T0 + 1_800_000L, "openai.five_hour", "codex", "5-hour", 65.0, WindowLengthMs: FiveHours)
        };
        var series = UsageHistory.BuildSeries(points, UsageHistoryRange.Hours6, UsageHistoryWindowFilter.All, now);
        var readout = UsageHistory.InspectAt(series, T0 + 1_750_000L, UsageHistoryRange.Hours6);
        Assert.NotNull(readout);
        Assert.Equal(T0 + 1_800_000L, readout!.TimestampMs);
        Assert.Equal(2, readout.Entries.Count);
        Assert.Equal(65.0, readout.Entries.First(e => e.MeterId == "openai.five_hour").UsedPercent, 3);
        Assert.Equal(42.0, readout.Entries.First(e => e.MeterId == "claude.five_hour").UsedPercent, 3);
    }

    [Fact]
    public void UsageHistoryFile_PersistsAndReloadsJsonLines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "usage-history-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "usage_history.jsonl");
            var file = new UsageHistoryFile(path);
            Assert.True(file.IsEmpty);
            file.Record(new[]
            {
                new UsageHistoryPoint(T0, "claude.five_hour", "claude", "Session", 18.5, T0 + FiveHours, FiveHours),
                new UsageHistoryPoint(T0 + 600_000L, "claude.five_hour", "claude", "Session", 31.0, T0 + FiveHours, FiveHours)
            }, T0 + 600_000L);
            Assert.Equal(2, file.Count);

            var reloaded = new UsageHistoryFile(path);
            var loaded = reloaded.PointsSince(T0 - 60_000L);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(31.0, loaded[^1].UsedPercent, 3);
            Assert.Equal("Gemini 5-hour", UsageHistory.DisplayLabel("gemini.gemini-5h", "gemini", "Gemini 5-hour"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
