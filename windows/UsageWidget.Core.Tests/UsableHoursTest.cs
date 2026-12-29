using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class UsableHoursTest
{
    private const long Hour = 3_600_000L;
    private static readonly TimeZoneInfo Ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly UsableHours Overnight = UsableHours.Of(true, Ny);

    private static long At(int month, int day, int h, int min = 0, int year = 2026) =>
        new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, h, min, 0, DateTimeKind.Unspecified), Ny))
            .ToUnixTimeMilliseconds();

    [Fact]
    public void DisabledIsPlainWallClock()
    {
        Assert.Equal(24 * Hour, UsableHours.Always.UsableMs(At(12, 7, 0), At(12, 8, 0)));
        Assert.Equal(At(12, 8, 0) - 5 * Hour, UsableHours.Always.StartForUsable(At(12, 8, 0), 5 * Hour));
        Assert.Same(UsableHours.Always, UsableHours.Of(false));
        Assert.Equal(TimeZoneInfo.Local, UsableHours.Of(true).Zone);
    }

    [Fact]
    public void CutsOneToTenAmOutOfEveryDay()
    {
        Assert.Equal(15 * Hour, Overnight.UsableMs(At(12, 7, 0), At(12, 8, 0)));
        Assert.Equal(0L, Overnight.UsableMs(At(12, 7, 2), At(12, 7, 9)));
        Assert.Equal(90 * 60_000L, Overnight.UsableMs(At(12, 7, 0, 30), At(12, 7, 11)));
        Assert.Equal(-90 * 60_000L, Overnight.UsableMs(At(12, 7, 11), At(12, 7, 0, 30)));
        Assert.Equal(7 * 15 * Hour, Overnight.UsableMs(At(12, 7, 10), At(12, 14, 10)));
    }

    [Fact]
    public void DstDaysStillHaveFifteenUsableHours()
    {
        Assert.Equal(15 * Hour, Overnight.UsableMs(At(3, 8, 0), At(3, 9, 0)));
        Assert.Equal(15 * Hour, Overnight.UsableMs(At(11, 1, 0), At(11, 2, 0)));
    }

    [Fact]
    public void StartForUsableSkipsBlockedHoursBackwards()
    {
        Assert.Equal(At(12, 6, 22), Overnight.StartForUsable(At(12, 7, 12), 5 * Hour));
        Assert.Equal(At(12, 7, 0), Overnight.StartForUsable(At(12, 7, 5), Hour));
        Assert.Equal(At(12, 7, 0), Overnight.StartForUsable(At(12, 7, 1), Hour));
        Assert.Equal(At(12, 6, 20), Overnight.StartForUsable(At(12, 7, 10), 5 * Hour));
    }

    [Fact]
    public void StartForUsableInvertsUsableMs()
    {
        var random = new Random(7);
        for (var i = 0; i < 500; i++)
        {
            var end = At(12, 1, 0) + random.NextInt64(30 * 24 * Hour);
            var usable = random.NextInt64(1, 100 * Hour);
            Assert.Equal(usable, Overnight.UsableMs(Overnight.StartForUsable(end, usable), end));
        }
    }

    [Fact]
    public void BlockedHoursFollowTheGivenZone()
    {
        var tokyoZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var tokyo = UsableHours.Of(true, tokyoZone);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 12, 7, 0, 0, 0), tokyoZone)).ToUnixTimeMilliseconds();
        Assert.Equal(Hour, tokyo.UsableMs(start, start + 3 * Hour));
    }

    [Fact]
    public void EvenPaceAdvancesOnlyDuringUsableHours()
    {
        var weekly = new UsageMeter(Id: ClaudeMeterIds.Weekly, Title: "Weekly", UsedPercent: 10, RemainingPercent: 90,
            ResetsAtEpochMs: At(12, 14, 10), WindowStartEpochMs: At(12, 7, 10));
        Assert.Equal(1200.0 / 105, PaceWindows.ExpectedUsedPercent(weekly, At(12, 7, 22), Overnight)!.Value, 6);
        Assert.Equal(1200.0 / 168, PaceWindows.ExpectedUsedPercent(weekly, At(12, 7, 22))!.Value, 6);
        var atOne = PaceWindows.ExpectedUsedPercent(weekly, At(12, 8, 1), Overnight)!.Value;
        Assert.Equal(atOne, PaceWindows.ExpectedUsedPercent(weekly, At(12, 8, 9, 59), Overnight)!.Value, 9);
        Assert.Equal(1500.0 / 105, atOne, 6);
    }

    [Fact]
    public void ShortWindowsAlwaysUseWallClockEvenWhenStraddlingBlockedHours()
    {
        // Wholly inside 1-10 AM (3-8 AM) -> wall clock.
        var inside = new UsageMeter(Id: ClaudeMeterIds.FiveHour, Title: "5-hour", UsedPercent: 10, RemainingPercent: 90,
            ResetsAtEpochMs: At(12, 7, 8), WindowStartEpochMs: At(12, 7, 3));
        Assert.Equal(50.0, PaceWindows.ExpectedUsedPercent(inside, At(12, 7, 5, 30), Overnight)!.Value, 6);

        // Starting inside 1-10 AM and ending after (9 AM-2 PM) -> still wall clock, not frozen at 0% until 10 AM.
        var morning = new UsageMeter(Id: "gemini.gemini-5h", Title: "Gemini 5-hour", UsedPercent: 30, RemainingPercent: 70,
            ResetsAtEpochMs: At(12, 29, 14), WindowStartEpochMs: At(12, 29, 9));
        Assert.Equal(10.0, PaceWindows.ExpectedUsedPercent(morning, At(12, 29, 9, 30), Overnight)!.Value, 6);
        Assert.Equal(20.0, PaceWindows.ExpectedUsedPercent(morning, At(12, 29, 10, 0), Overnight)!.Value, 6);
        Assert.Equal(25.0, PaceWindows.ExpectedUsedPercent(morning, At(12, 29, 10, 15), Overnight)!.Value, 6);

        // Starting before 1 AM and ending after (11 PM-4 AM) -> still wall clock, not frozen at 100% after 1 AM.
        var lateNight = new UsageMeter(Id: "gemini.gemini-5h", Title: "Gemini 5-hour", UsedPercent: 30, RemainingPercent: 70,
            ResetsAtEpochMs: At(12, 29, 4), WindowStartEpochMs: At(12, 28, 23));
        Assert.Equal(60.0, PaceWindows.ExpectedUsedPercent(lateNight, At(12, 29, 2, 0), Overnight)!.Value, 6);
    }

    [Fact]
    public void SlackAndLatestStartsCountOnlyUsableHours()
    {
        PacingResult Plan(UsableHours? hours) => PacingPlanner.PlanFiveAndWeekly(
            24.0, At(12, 14, 10), 100.0, null, At(12, 13, 10), 12.0, hours: hours);
        var wall = Plan(null);
        Assert.Equal(14 * Hour, wall.SlackMs);
        Assert.Equal(new[] { At(12, 14, 0), At(12, 14, 5) }, wall.LatestStarts);

        var usable = Plan(Overnight);
        Assert.Equal(2, usable.ExtraWindowsNeeded);
        Assert.Equal(5 * Hour, usable.SlackMs);
        Assert.Equal(new[] { At(12, 13, 15), At(12, 13, 20) }, usable.LatestStarts);
        Assert.Equal(At(12, 13, 15) - PacingPolicy.ComfortableLeadMs, usable.ComfortableStartEpochMs);
    }

    [Fact]
    public void WeeklyOnlyEvenPaceAndSlackUseUsableHours()
    {
        var result = PacingPlanner.PlanWeeklyOnly(50.0, At(12, 14, 10), At(12, 10, 22), PacingPolicy.GrokPeriodMs, "grok_bot", Overnight);
        Assert.Equal(48 * Hour, result.SlackMs);
        Assert.Equal(50.0 - 4800.0 / 105, result.WasteGap, 6);
    }

    [Fact]
    public void SettingsCarryBothOptions()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.False(settings.ShortLimitsFirst);
        Assert.False(settings.ExcludeOvernightHours);
        Assert.Same(UsableHours.Always, settings.PaceRatesValue().Usable);
        settings.ShortLimitsFirst = true;
        settings.ExcludeOvernightHours = true;
        Assert.True(settings.WidgetDisplayValue().ShortLimitsFirst);
        Assert.True(settings.PaceRatesValue().Usable.Enabled);
        Assert.True(settings.AlertPreferencesValue().Rates.Usable.Enabled);
    }
}
