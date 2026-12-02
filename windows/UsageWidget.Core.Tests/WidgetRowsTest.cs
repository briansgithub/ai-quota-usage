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
        Assert.Equal(new[] { "Weekly" }, rows.OfType<WidgetRow.Heading>().Select(h => h.Title));
        Assert.Equal("Codex", rows.OfType<WidgetRow.Meter>().Single().Title);
        Assert.Equal(1000L, rows.OfType<WidgetRow.Reset>().Single().At);
    }

    [Fact]
    public void SpentFiveHourShowsSoftwareAndResetWithoutBar()
    {
        var spent = new UsageMeter("openai.five_hour", "5-hour", ResetsAtEpochMs: 1000, WindowLengthMs: 5 * Hour) { SpentShortWindow = true };
        var weekly = M("openai.weekly", "Weekly", 5000) with { WindowLengthMs = 7 * 24 * Hour };
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi, new[] { spent, weekly });
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true).ToList();
        var five = rows.IndexOf(new WidgetRow.Heading("5hr"));
        Assert.Equal(new WidgetRow.Heading("Codex", Software: true), rows[five + 1]);
        Assert.Equal(new WidgetRow.Reset(1000, Indented: true), rows[five + 2]);
        Assert.Equal(new[] { "Codex" }, rows.OfType<WidgetRow.Meter>().Select(m => m.Title));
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
        var thirdParty = rows.OfType<WidgetRow.Meter>().Single(m => m.Title == "3rd-party");
        Assert.True(thirdParty.Indented);
        var gemini = rows.IndexOf(new WidgetRow.Heading("Gemini", Software: true));
        Assert.Equal("Google", ((WidgetRow.Meter)rows[gemini + 1]).Title);
        Assert.Equal(thirdParty, rows[gemini + 2]);
        Assert.Equal(new[] { 2000L, 1000L }, rows.OfType<WidgetRow.Reset>().Select(r => r.At));

        var single = WidgetRows.Build(new[] { section with { Meters = new[] { thirdParty.Value } } }, 0, groupByLimit: true);
        Assert.Equal(new WidgetRow.Heading("Gemini", Software: true), single[1]);
        Assert.Equal("3rd-party", ((WidgetRow.Meter)single[2]).Title);
    }

    [Fact]
    public void ThirdPartyStaysUnderGeminiWhenPaceSeparatesTheBars()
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
        Assert.Equal(new WidgetRow.Heading("Gemini", Software: true), rows[rows.IndexOf(bars[0]) - 1]);
        Assert.Equal("3rd-party", bars[0].Title);
        Assert.Equal(new[] { 15, 40, 90 }, GlanceUsage.From(snapshot, now, display).Lines.Select(line => line.UsedPercent));
    }

    [Fact]
    public void ManualResetCountAndExpiryAppearOnceAcrossGroups()
    {
        var expiry = DateTimeOffset.Parse("2026-11-12T02:00:00Z").ToUnixTimeMilliseconds();
        var section = Section(SoftwareSectionId.Codex, ProviderId.OpenAi,
            new[] { M("openai.weekly", "Weekly", 1000), M("openai.five_hour", "5-hour", 2000) },
            new ManualResets(2, new[] { new ManualResetCredit(expiry), new ManualResetCredit(expiry) }));
        var rows = WidgetRows.Build(new[] { section }, 0, groupByLimit: true);
        Assert.Equal("Manual [2]  11/11, 11/11", rows.OfType<WidgetRow.Manual>().Single().Text);
        Assert.Equal(new[] { 1000L, 2000L }, rows.OfType<WidgetRow.Reset>().Select(r => r.At));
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
        Assert.Equal(12 * Hour, rows.OfType<WidgetRow.Meter>().Single().SlackMs);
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
        Assert.Equal(new WidgetRow[] { new WidgetRow.Heading("Cursor", Software: true), new WidgetRow.Reset(3000, "Plan", Indented: true) }, rows);
    }

    [Fact]
    public void SignInRowsAndEmptyMessage()
    {
        var cursor = new SoftwareSection(SoftwareSectionId.Cursor, ProviderId.Cursor, ProviderStatus.Unsigned);
        var grok = new SoftwareSection(SoftwareSectionId.GrokBot, ProviderId.Cursor, ProviderStatus.Unsigned);
        var claude = new SoftwareSection(SoftwareSectionId.Claude, ProviderId.Claude, ProviderStatus.NeedsSignIn);
        var rows = WidgetRows.Build(new[] { cursor, grok, claude }, 0);
        Assert.Equal(new WidgetRow[] { new WidgetRow.SignIn("Cursor", ProviderId.Cursor), new WidgetRow.SignIn("Claude", ProviderId.Claude) }, rows);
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
}
