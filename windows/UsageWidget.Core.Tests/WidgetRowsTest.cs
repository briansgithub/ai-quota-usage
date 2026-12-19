using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class WidgetRowsTest
{
    private const long Hour = 3_600_000L;

    private static UsageMeter M(string id, string title, long reset) =>
        new(id, title, UsedPercent: 40.0, RemainingPercent: 60.0, ResetsAtEpochMs: reset);

    private static SoftwareSection Section(SoftwareSectionId id, ProviderId provider, IReadOnlyList<UsageMeter> meters, ManualResets? manual = null) =>
        new(id, provider, ProviderStatus.Ok, Meters: meters, ManualResets: manual);

    [Fact]
    public void GroupedWindowAppearsOnce()
    {
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { M("openai.weekly", "Weekly", 1000) });
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true);
        Assert.Equal(new[] { WidgetRows.HeadingLongLimits }, rows.OfType<WidgetRow.Heading>().Where(h => !h.Software).Select(h => h.Title));
        var brandHeading = rows.OfType<WidgetRow.Heading>().Single(h => h.Software);
        Assert.Equal(SoftwareSectionId.Codex, brandHeading.Section);
        Assert.Equal(WidgetStatusIcon.None, brandHeading.StatusIcon);
        Assert.False(brandHeading.ShowStatusIcon);
        var bar = rows.OfType<WidgetRow.Meter>().Single();
        Assert.Equal(SoftwareSectionId.Codex, bar.Section);
        Assert.Equal("", bar.Title);
        Assert.Equal(WidgetStatusIcon.None, bar.StatusIcon);
        Assert.True(bar.StatusFirst);
        Assert.False(bar.ShowStatusIcon);
        Assert.False(bar.ShowBrandIcon);
        Assert.Equal(1000L, rows.OfType<WidgetRow.Reset>().Single().At);
    }

    [Fact]
    public void SpentFiveHourShowsSoftwareAndResetWithoutBar()
    {
        var spent = new UsageMeter("openai.five_hour", "5-hour", ResetsAtEpochMs: 1000, WindowLengthMs: 5 * Hour) { SpentShortWindow = true };
        var weekly = M("openai.weekly", "Weekly", 5000) with { WindowLengthMs = 7 * 24 * Hour };
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { spent, weekly });
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true).ToList();
        var five = rows.FindIndex(r => r is WidgetRow.Heading { Software: false, Title: WidgetRows.HeadingFiveHourLimits });
        Assert.True(five >= 0);
        Assert.Equal(new WidgetRow.Heading("", Software: true, Section: SoftwareSectionId.Codex, AccessibilityLabel: "Codex", StatusFirst: true), rows[five + 1]);
        Assert.Equal(new WidgetRow.Reset(1000, Indented: true), rows[five + 2]);
        var weeklyBar = rows.OfType<WidgetRow.Meter>().Single();
        Assert.Equal(SoftwareSectionId.Codex, weeklyBar.Section);
        Assert.Equal("", weeklyBar.Title);
    }

    [Fact]
    public void IdenticalResetsShareOneCaptionWithinGemini()
    {
        var section = Section(SoftwareSectionId.Gemini, ProviderId.Gemini, new[]
        {
            M("gemini.gemini-5h", "Gemini 5-hour", 1000),
            M("gemini.3p-5h", "Third-party 5-hour", 1000),
            M("gemini.gemini-weekly", "Gemini weekly", 2000)
        });
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true).ToList();
        var thirdParty = rows.OfType<WidgetRow.Meter>().Single(m => m.Value.Id == "gemini.3p-5h");
        Assert.True(thirdParty.Indented);
        Assert.Equal(SoftwareSectionId.Gemini, thirdParty.Section);
        Assert.Equal("", thirdParty.Title);
        Assert.True(thirdParty.IsOtherPool);
        Assert.Equal("3rd-party models (Claude / GPT)", thirdParty.OtherTooltip);
        Assert.Equal(WidgetStatusIcon.None, thirdParty.StatusIcon);
        Assert.False(thirdParty.ShowStatusIcon);
        Assert.False(thirdParty.ShowBrandIcon);
        var shortHeading = rows.FindIndex(r => r is WidgetRow.Heading { Title: WidgetRows.HeadingFiveHourLimits });
        var brandHeading = (WidgetRow.Heading)rows[shortHeading + 1];
        Assert.True(brandHeading.Software);
        Assert.Equal(SoftwareSectionId.Gemini, brandHeading.Section);
        Assert.False(brandHeading.ShowStatusIcon);
        var googleBar = (WidgetRow.Meter)rows[shortHeading + 2];
        Assert.Equal("", googleBar.Title);
        Assert.Equal(WidgetStatusIcon.None, googleBar.StatusIcon);
        Assert.False(googleBar.ShowStatusIcon);
        Assert.False(googleBar.ShowBrandIcon);
        Assert.Equal(thirdParty, rows[shortHeading + 3]);
        Assert.Equal(new[] { 2000L, 1000L }, rows.OfType<WidgetRow.Reset>().Select(r => r.At));

        var single = WidgetRows.Build(new[] { section with { Meters = new[] { thirdParty.Value } } }, 0, groupByLimit: true);
        Assert.Equal(WidgetRows.HeadingFiveHourLimits, ((WidgetRow.Heading)single[0]).Title);
        var singleBrand = (WidgetRow.Heading)single[1];
        Assert.True(singleBrand.Software);
        Assert.Equal(SoftwareSectionId.Gemini, singleBrand.Section);
        var singleBar = (WidgetRow.Meter)single[2];
        Assert.Equal(SoftwareSectionId.Gemini, singleBar.Section);
        Assert.Equal("", singleBar.Title);
        Assert.True(singleBar.IsOtherPool);
        Assert.False(singleBar.ShowBrandIcon);
        Assert.False(singleBar.ShowStatusIcon);
        Assert.Equal(WidgetStatusIcon.None, singleBar.StatusIcon);
    }

    [Fact]
    public void ThirdPartyStaysTaggedWithGeminiWhenPaceSeparatesTheBars()
    {
        var now = 100 * Hour;
        var reset = now + 2 * Hour;
        var snapshot = new UsageSnapshot(now, Providers: new[]
        {
            new ProviderSnapshot("gemini", "Gemini", "OK", Meters: new[]
            {
                M("gemini.gemini-5h", "Gemini 5-hour", reset) with { UsedPercent = 90 },
                M("gemini.3p-5h", "Third-party 5-hour", reset) with { UsedPercent = 15 }
            }),
            new ProviderSnapshot("openai", "Codex", "OK", Meters: new[]
            {
                M("openai.five_hour", "5-hour", reset)
            })
        });
        var display = new WidgetDisplay(GroupByLimit: true);
        var rows = WidgetRows.For(snapshot, display, new PaceRates(), now).ToList();
        var bars = rows.OfType<WidgetRow.Meter>().ToArray();

        Assert.Equal(new[] { "gemini.3p-5h", "openai.five_hour", "gemini.gemini-5h" }, bars.Select(bar => bar.Value.Id));
        Assert.Equal(new[] { WidgetRows.HeadingFiveHourLimits }, rows.OfType<WidgetRow.Heading>().Where(h => !h.Software).Select(h => h.Title));
        Assert.Equal(
            new SoftwareSectionId?[] { SoftwareSectionId.Gemini, SoftwareSectionId.Codex, SoftwareSectionId.Gemini },
            rows.OfType<WidgetRow.Heading>().Where(h => h.Software).Select(h => h.Section));
        Assert.Equal(SoftwareSectionId.Gemini, bars[0].Section);
        Assert.Equal("", bars[0].Title);
        Assert.True(bars[0].IsOtherPool);
        Assert.Equal(new[] { false, false, false }, bars.Select(b => b.ShowStatusIcon));
        Assert.Equal(new[] { false, false, false }, bars.Select(b => b.ShowBrandIcon));
        Assert.Equal(WidgetStatusIcon.None, bars[0].StatusIcon);
        Assert.Equal(new[] { 15, 40, 90 }, GlanceUsage.From(snapshot, now, display).Lines.Select(line => line.UsedPercent));
    }

    [Fact]
    public void ManualResetCreditsAppearOnWeeklyCaptionInBothLayouts()
    {
        var expiry = DateTimeOffset.Parse("2026-11-12T02:00:00Z").ToUnixTimeMilliseconds();
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi,
            new[] { M("openai.weekly", "Weekly", 1000), M("openai.five_hour", "5-hour", 2000) },
            new ManualResets(2, new[] { new ManualResetCredit(expiry), new ManualResetCredit(expiry) }));
        foreach (var grouped in new[] { false, true })
        {
            var captions = WidgetRows.Build(new[] { section }, 0, groupByLimit: grouped).OfType<WidgetRow.Reset>().ToList();
            Assert.Equal(new[] { 1000L, 2000L }, captions.Select(r => r.At));
            Assert.Equal(new[] { "[2] 11/11, 11/11", null }, captions.Select(r => r.Credits));
        }
    }

    [Fact]
    public void CreditsFollowTheSharedCaptionEvenIfAnotherMeterEndsTheRun()
    {
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[]
        {
            M("openai.weekly", "Weekly", 1000),
            M("openai.code_review", "Review", 1000),
            M("openai.five_hour", "5-hour", 2000)
        }, new ManualResets(2));
        var rows = WidgetRows.Build(new[] { section }, 0).ToList();
        var captions = rows.OfType<WidgetRow.Reset>().ToList();
        Assert.Equal(new[] { 1000L, 2000L }, captions.Select(r => r.At));
        Assert.Equal(new[] { "[2]", null }, captions.Select(r => r.Credits));
        var reviewBar = (WidgetRow.Meter)rows[rows.IndexOf(captions[0]) - 1];
        Assert.Equal("Review", reviewBar.Title);
        Assert.Equal(WidgetStatusIcon.LongCalendar, reviewBar.StatusIcon);
    }

    [Fact]
    public void CreditsUseVisibleSessionWhenWeeklyResetIsUnavailable()
    {
        var weekly = M("openai.weekly", "Weekly", 1000) with { ResetsAtEpochMs = null };
        var session = new UsageMeter("openai.five_hour", "5-hour", ResetsAtEpochMs: 2000) { SpentShortWindow = true };
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { weekly, session }, new ManualResets(1));
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true);
        Assert.Equal(new WidgetRow.Reset(2000, Indented: true, Credits: "[1]"), rows.OfType<WidgetRow.Reset>().Single());
        var noReset = WidgetRows.Build(new[] { section with { Meters = new[] { weekly } } }, 0);
        Assert.Equal(new WidgetRow.Heading("[1]", Software: true, Section: SoftwareSectionId.Codex, AccessibilityLabel: "Codex · [1]"), noReset[0]);
    }

    [Fact]
    public void PlanCaptionCarriesCreditsWhenThereIsNoWeeklyCaption()
    {
        var section = Section(SoftwareSectionId.Cursor, ProviderId.Cursor,
            new[] { new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 3000) }, new ManualResets(1));
        var rows = WidgetRows.Build(new[] { section }, 0);
        Assert.Equal(new WidgetRow[]
        {
            new WidgetRow.Heading("", Software: true, Section: SoftwareSectionId.Cursor, AccessibilityLabel: "Cursor"),
            new WidgetRow.Reset(3000, "Plan", Indented: true, Credits: "[1]")
        }, rows);
    }

    [Fact]
    public void ResetCaptionTitleIsLabelAndClock()
    {
        var at = DateTimeOffset.Parse("2026-12-02T18:00:00Z").ToUnixTimeMilliseconds(); // Wed 1 PM New York
        Assert.Equal("Wed 1 PM", new WidgetRow.Reset(at).Title);
        Assert.Equal("Plan Wed 1 PM", new WidgetRow.Reset(at, "Plan").Title);
    }

    [Fact]
    public void SlackAppliesToWeeklyBarAndUsesTheHiddenSession()
    {
        var weekly = M("openai.weekly", "Weekly", 40 * Hour);
        var session = M("openai.five_hour", "5-hour", 3 * Hour);
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { weekly, session });
        var all = WidgetRows.Build(new[] { section }, 0, groupByLimit: true);
        Assert.Equal(new long?[] { 12 * Hour, null }, all.OfType<WidgetRow.Meter>().Select(m => m.SlackMs));
        var filtered = section with { Meters = new[] { weekly } };
        var rows = WidgetRows.Build(new[] { filtered }, 0, pacingSections: new[] { section });
        var weeklyRow = rows.OfType<WidgetRow.Meter>().Single();
        Assert.Equal(12 * Hour, weeklyRow.SlackMs);
        Assert.Equal(6, weeklyRow.WindowsNeeded);
        Assert.Equal("6 windows · 12h slack", PacingPlanner.FormatSlackWithWindows(weeklyRow.SlackMs!.Value, weeklyRow.WindowsNeeded));
    }

    [Fact]
    public void SlackLabelWording()
    {
        Assert.Equal("1 window · 3h slack", PacingPlanner.FormatSlackWithWindows(3 * Hour, 1));
        Assert.Equal("4 windows · 2h short", PacingPlanner.FormatSlackWithWindows(-2 * Hour, 4));
        Assert.Equal("12h slack", PacingPlanner.FormatSlackWithWindows(12 * Hour, null));
    }

    [Fact]
    public void GeminiWeeklyBarsShowLearnedFiveHourWindowsAndSlack()
    {
        var section = Section(SoftwareSectionId.Gemini, ProviderId.Gemini, new[]
        {
            new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: 5 * Hour),
            new UsageMeter("gemini.gemini-weekly", "Gemini weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: 40 * Hour),
            new UsageMeter("gemini.3p-5h", "Third-party 5-hour", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: 5 * Hour),
            new UsageMeter("gemini.3p-weekly", "Third-party weekly", UsedPercent: 60, RemainingPercent: 40, ResetsAtEpochMs: 40 * Hour)
        });
        var rates = new PaceRates(12.0, new Dictionary<string, double> { ["gemini:main"] = 20.0, ["gemini:3p"] = 10.0 });
        var rows = WidgetRows.Build(new[] { section }, 0, rates: rates).OfType<WidgetRow.Meter>().ToList();
        var google = rows.Single(m => m.Value.Id == "gemini.gemini-weekly");
        var thirdParty = rows.Single(m => m.Value.Id == "gemini.3p-weekly");
        // 60% / 20% = 3 windows -> 40h - 15h = 25h slack
        Assert.Equal(3, google.WindowsNeeded);
        Assert.Equal(25 * Hour, google.SlackMs);
        // 40% / 10% = 4 windows -> 40h - 20h = 20h slack
        Assert.Equal(4, thirdParty.WindowsNeeded);
        Assert.Equal(20 * Hour, thirdParty.SlackMs);
        Assert.All(rows.Where(m => m.Value.Id.EndsWith("-5h", StringComparison.Ordinal)), m => Assert.Null(m.SlackMs));
    }

    [Fact]
    public void GeminiReauthNoticeBecomesATappableSignInRowOnlyWhileItApplies()
    {
        SoftwareSection Gemini(string? notice) =>
            new(SoftwareSectionId.Gemini, ProviderId.Gemini, ProviderStatus.Ok,
                Meters: new[] { M("gemini.3p-weekly", "Third-party weekly", 1000) }, Notice: notice);
        var row = WidgetRows.Build(new[] { Gemini("Sign in again for Gemini's own bars") }, 0).OfType<WidgetRow.SignIn>().Single();
        Assert.Equal("Sign in again for Gemini's own bars", row.Text);
        Assert.Equal(ProviderId.Gemini, row.Provider);
        Assert.False(row.WithSuffix);
        Assert.DoesNotContain(WidgetRows.Build(new[] { Gemini(null) }, 0), r => r is WidgetRow.SignIn);
    }

    [Fact]
    public void SlackUsesTheLearnedRate()
    {
        var weekly = M("openai.weekly", "Weekly", 40 * Hour);
        var session = M("openai.five_hour", "5-hour", 3 * Hour);
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { weekly, session });
        var rates = new PaceRates(12.0, new Dictionary<string, double> { ["codex"] = 24.0 });
        var rows = WidgetRows.Build(new[] { section }, 0, rates: rates);
        // 60% left at 24%/window: 14.4% in this window, then 2 more (10h) after the 3h wait: 27h slack.
        Assert.Equal(27 * Hour, rows.OfType<WidgetRow.Meter>().First().SlackMs);
    }

    [Fact]
    public void DistinctPlanResetIsVisibleEvenWithoutBars()
    {
        var section = Section(SoftwareSectionId.Cursor, ProviderId.Cursor,
            new[] { new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 3000) });
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true);
        Assert.Equal(new WidgetRow[]
        {
            new WidgetRow.Heading("", Software: true, Section: SoftwareSectionId.Cursor, AccessibilityLabel: "Cursor", StatusFirst: true),
            new WidgetRow.Reset(3000, "Plan", Indented: true)
        }, rows);
    }

    [Fact]
    public void SignInRowsAndEmptyMessage()
    {
        var cursor = new SoftwareSection(SoftwareSectionId.Cursor, ProviderId.Cursor, ProviderStatus.Unsigned);
        var grok = new SoftwareSection(SoftwareSectionId.GrokBot, ProviderId.Cursor, ProviderStatus.Unsigned);
        var claude = new SoftwareSection(SoftwareSectionId.Claude, ProviderId.Claude, ProviderStatus.NeedsSignIn);
        var rows = WidgetRows.Build(new[] { cursor, grok, claude }, 0);
        Assert.Equal(new WidgetRow[] { new WidgetRow.SignIn("Cursor", ProviderId.Cursor), new WidgetRow.SignIn("Claude", ProviderId.Claude) }, rows);
        Assert.Equal("Cursor · Sign in", ((WidgetRow.SignIn)rows[0]).Text);
        Assert.Equal(new WidgetRow[] { new WidgetRow.Message("No visible limits") }, WidgetRows.Build(Array.Empty<SoftwareSection>(), 0));
    }

    [Fact]
    public void ForAppliesTheUsageLeftSetting()
    {
        var snapshot = new UsageSnapshot(1, Providers: new[]
        {
            new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
            {
                new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 10, RemainingPercent: 90, ResetsAtEpochMs: 5 * Hour),
                new UsageMeter(ClaudeMeterIds.Weekly, "Weekly", UsedPercent: 100, RemainingPercent: 0, ResetsAtEpochMs: 50 * Hour)
            })
        });
        var shown = WidgetRows.For(snapshot, new WidgetDisplay(), PaceRates.Fixed(12), 1);
        Assert.Equal(2, shown.OfType<WidgetRow.Meter>().Count());
        var hidden = WidgetRows.For(snapshot, new WidgetDisplay(OnlyUsageRemaining: true), PaceRates.Fixed(12), 1);
        Assert.Empty(hidden.OfType<WidgetRow.Meter>());
    }

    [Fact]
    public void ActiveFiveHourShowsResetAndGroupedModeOmitsStatusIcons()
    {
        var now = 100 * Hour;
        var activeClaude = Section(SoftwareSectionId.Claude, ProviderId.Claude, new[]
        {
            new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 15, RemainingPercent: 85, ResetsAtEpochMs: now + 2 * Hour)
        });
        var idleAntigravity = Section(SoftwareSectionId.Gemini, ProviderId.Gemini, new[]
        {
            new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: null)
        });
        var idleCodex = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[]
        {
            new UsageMeter("openai.five_hour", "5-hour", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: now + 5 * Hour)
        });
        var expiredGeminiWeb = Section(SoftwareSectionId.GeminiWeb, ProviderId.GeminiWeb, new[]
        {
            new UsageMeter(GeminiWebMeterIds.FiveHour, "5-hour", UsedPercent: 25, RemainingPercent: 75, ResetsAtEpochMs: now - 1000)
        });

        var allIdle = WidgetRows.Build(new[] { idleAntigravity, idleCodex, expiredGeminiWeb }, now, groupByLimit: true);
        Assert.Equal(new[] { WidgetRows.HeadingFiveHourLimits }, allIdle.OfType<WidgetRow.Heading>().Where(h => !h.Software).Select(h => h.Title));
        Assert.All(allIdle.OfType<WidgetRow.Meter>(), m =>
        {
            Assert.Equal(WidgetStatusIcon.None, m.StatusIcon);
            Assert.False(m.ShowStatusIcon);
            Assert.Equal("", m.Title);
        });
        Assert.Empty(allIdle.OfType<WidgetRow.Reset>());

        var mixed = WidgetRows.Build(new[] { activeClaude, idleAntigravity, idleCodex }, now, groupByLimit: true);
        Assert.Equal(new[] { WidgetRows.HeadingFiveHourLimits }, mixed.OfType<WidgetRow.Heading>().Where(h => !h.Software).Select(h => h.Title));
        var mixedBars = mixed.OfType<WidgetRow.Meter>().ToList();
        Assert.Equal(SoftwareSectionId.Claude, mixedBars[0].Section);
        Assert.All(mixedBars, m =>
        {
            Assert.Equal(WidgetStatusIcon.None, m.StatusIcon);
            Assert.False(m.ShowStatusIcon);
        });
        Assert.Equal(new[] { now + 2 * Hour }, mixed.OfType<WidgetRow.Reset>().Select(r => r.At));
    }

    [Fact]
    public void MixedLongLimitsUseBrandHeadingsAndOtherIconWithoutStatusIcons()
    {
        var now = 1_000L;
        var cursor = Section(SoftwareSectionId.Cursor, ProviderId.Cursor, new[]
        {
            new UsageMeter("cursor.models", "Models", UsedPercent: 17, RemainingPercent: 83, ResetsAtEpochMs: now + 10_000),
            new UsageMeter("cursor.other", "Other models", UsedPercent: 50, RemainingPercent: 50, ResetsAtEpochMs: now + 10_000)
        });
        var codex = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[]
        {
            new UsageMeter("openai.weekly", "Weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: now + 20_000)
        });
        var rows = WidgetRows.Build(new[] { cursor, codex }, now, groupByLimit: true);
        Assert.Equal(new[] { WidgetRows.HeadingLongLimits }, rows.OfType<WidgetRow.Heading>().Where(h => !h.Software).Select(h => h.Title));
        Assert.Equal(
            new SoftwareSectionId?[] { SoftwareSectionId.Cursor, SoftwareSectionId.Codex },
            rows.OfType<WidgetRow.Heading>().Where(h => h.Software).Select(h => h.Section));
        var bars = rows.OfType<WidgetRow.Meter>().ToList();
        Assert.Equal(new[] { "", "", "" }, bars.Select(b => b.Title));
        Assert.Equal(new[] { false, true, false }, bars.Select(b => b.IsOtherPool));
        Assert.Equal("Other models (non-Cursor)", bars[1].OtherTooltip);
        Assert.Contains("Cursor Models", bars[0].BarTooltip);
        Assert.Contains("Cursor Other models", bars[1].BarTooltip);
        Assert.Equal(new[] { false, false, false }, bars.Select(b => b.ShowStatusIcon));
        Assert.Equal(new[] { false, false, false }, bars.Select(b => b.ShowBrandIcon));
        Assert.All(bars, m => Assert.Equal(WidgetStatusIcon.None, m.StatusIcon));
    }

    [Fact]
    public void UngroupedModeShowsBrandHeadingAndStatusIconOnEveryBar()
    {
        var now = 100 * Hour;
        var gemini = Section(SoftwareSectionId.Gemini, ProviderId.Gemini, new[]
        {
            new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 30, RemainingPercent: 70, ResetsAtEpochMs: now + Hour),
            new UsageMeter("gemini.3p-5h", "Third-party 5-hour", UsedPercent: 15, RemainingPercent: 85, ResetsAtEpochMs: now + Hour),
            new UsageMeter("gemini.gemini-weekly", "Gemini weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: now + 50 * Hour),
            new UsageMeter("gemini.3p-weekly", "Third-party weekly", UsedPercent: 60, RemainingPercent: 40, ResetsAtEpochMs: now + 50 * Hour)
        });
        var rows = WidgetRows.Build(new[] { gemini }, now, groupByLimit: false);
        Assert.Equal(
            new SoftwareSectionId?[] { SoftwareSectionId.Gemini },
            rows.OfType<WidgetRow.Heading>().Where(h => h.Software).Select(h => h.Section));
        var bars = rows.OfType<WidgetRow.Meter>().ToList();
        Assert.All(bars, m => Assert.False(m.StatusFirst));
        Assert.Equal(new[] { false, false, false, false }, bars.Select(m => m.ShowBrandIcon));
        Assert.Equal(new[] { true, true, true, true }, bars.Select(m => m.ShowStatusIcon));
        Assert.Equal(
            new[] { WidgetStatusIcon.FiveHour, WidgetStatusIcon.FiveHour, WidgetStatusIcon.LongCalendar, WidgetStatusIcon.LongCalendar },
            bars.Select(m => m.StatusIcon));
        Assert.Equal(new[] { false, true, false, true }, bars.Select(m => m.IsOtherPool));
    }
}
