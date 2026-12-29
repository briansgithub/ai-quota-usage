using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class WidgetBarsTest
{
    private static UsageSnapshot Snapshot() => new(1L, Providers: new[]
    {
        new ProviderSnapshot("openai", "Codex", "OK", Meters: new[]
        {
            new UsageMeter("openai.five_hour", "5-hour", UsedPercent: 10, RemainingPercent: 90),
            new UsageMeter("openai.weekly", "Weekly", UsedPercent: 20, RemainingPercent: 80)
        }),
        new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
        {
            new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 30, RemainingPercent: 70),
            new UsageMeter(ClaudeMeterIds.Weekly, "Weekly", UsedPercent: 40, RemainingPercent: 60)
        })
    });

    [Fact]
    public void NothingHiddenReturnsSameSections()
    {
        var sections = UsageSections.From(Snapshot(), 1L);
        Assert.Same(sections, WidgetBars.Apply(sections, new HashSet<string>()));
    }

    [Fact]
    public void HidesOnlyTheChosenBar()
    {
        var shown = WidgetBars.Apply(UsageSections.From(Snapshot(), 1L), new HashSet<string> { "openai.five_hour" });
        var codex = shown.Single(s => s.Id == SoftwareSectionId.Codex);
        Assert.Equal(new[] { "openai.weekly" }, codex.MeterList.Select(m => m.Id).ToArray());
        Assert.Equal(2, shown.Single(s => s.Id == SoftwareSectionId.Claude).MeterList.Count);
    }

    [Fact]
    public void HidingEveryBarOfAServiceDropsItsCard()
    {
        var hidden = WidgetBars.Catalog.Where(o => o.Section == SoftwareSectionId.Claude).Select(o => o.MeterId).ToHashSet();
        var shown = WidgetBars.Apply(UsageSections.From(Snapshot(), 1L), hidden);
        Assert.DoesNotContain(shown, s => s.Id == SoftwareSectionId.Claude);
        Assert.Contains(shown, s => s.Id == SoftwareSectionId.Codex);
    }

    [Fact]
    public void HidingCursorBarsWithGlobalOnDemandOffDropsPlanResetCard()
    {
        var snap = new UsageSnapshot(1L, Providers: new[]
        {
            new ProviderSnapshot("cursor", "Cursor", "OK", Meters: new[]
            {
                new UsageMeter("cursor.models", "Models", UsedPercent: 50, RemainingPercent: 50, ResetsAtEpochMs: 5000),
                new UsageMeter("cursor.other", "Other models", UsedPercent: 10, RemainingPercent: 90, ResetsAtEpochMs: 5000),
                new UsageMeter("cursor.on_demand", "On-demand", UsedPercent: 0, RemainingPercent: 100),
                new UsageMeter("cursor.plan_reset", "Plan reset", ResetsAtEpochMs: 9000),
                new UsageMeter(MeterIds.Grok, "Weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: 6000)
            })
        });
        var display = new WidgetDisplay(
            ShowCursorOnDemand: false,
            ShowGrokOnDemand: false,
            HiddenWidgetBars: new HashSet<string> { "cursor.models", "cursor.other" });
        var rows = WidgetRows.For(snap, display, new PaceRates(), 1L);
        Assert.DoesNotContain(rows, r => r is WidgetRow.Heading { Section: SoftwareSectionId.Cursor });
        Assert.DoesNotContain(rows, r => r is WidgetRow.Reset { Label: "Plan" });
        Assert.Contains(rows, r => r is WidgetRow.Heading { Section: SoftwareSectionId.GrokBot });
    }

    [Fact]
    public void IsSectionHidden_TrueOnlyWhenAllCatalogBarsHidden()
    {
        var allCodex = WidgetBars.Catalog.Where(o => o.Section == SoftwareSectionId.Codex).Select(o => o.MeterId).ToHashSet();
        Assert.True(WidgetBars.IsSectionHidden(SoftwareSectionId.Codex, allCodex));
        Assert.False(WidgetBars.IsSectionHidden(SoftwareSectionId.Claude, allCodex));
        Assert.False(WidgetBars.IsSectionHidden(SoftwareSectionId.Codex, new HashSet<string> { allCodex.First() }));
        Assert.False(WidgetBars.IsSectionHidden(SoftwareSectionId.Codex, new HashSet<string>()));
        Assert.False(WidgetBars.IsSectionHidden(SoftwareSectionId.Codex, null));
    }

    [Fact]
    public void DisplayedProvidersAndOnDemandVisibility()
    {
        var allCodex = WidgetBars.Catalog.Where(o => o.Section == SoftwareSectionId.Codex).Select(o => o.MeterId).ToHashSet();
        Assert.DoesNotContain(ProviderId.OpenAi, WidgetBars.DisplayedProviders(allCodex));
        Assert.Contains(ProviderId.Claude, WidgetBars.DisplayedProviders(allCodex));

        var cursorWithoutOnDemand = new HashSet<string> { "cursor.models", "cursor.other" };
        Assert.True(WidgetBars.IsSectionHidden(SoftwareSectionId.Cursor, cursorWithoutOnDemand, showCursorOnDemand: false));
        Assert.False(WidgetBars.IsProviderHidden(ProviderId.Cursor, cursorWithoutOnDemand, showCursorOnDemand: false));

        var bothCursorAndGrok = new HashSet<string>(cursorWithoutOnDemand) { MeterIds.Grok };
        Assert.True(WidgetBars.IsProviderHidden(ProviderId.Cursor, bothCursorAndGrok, showCursorOnDemand: false, showGrokOnDemand: false));
        Assert.DoesNotContain(ProviderId.Cursor, WidgetBars.DisplayedProviders(bothCursorAndGrok, showCursorOnDemand: false, showGrokOnDemand: false));
    }

    [Fact]
    public void ShouldNotifyRespectsHiddenBarsButPreservesResetsOnDisplayedProviders()
    {
        var hidden = WidgetBars.Catalog.Where(o => o.Section == SoftwareSectionId.Codex).Select(o => o.MeterId).ToHashSet();
        hidden.Add(ClaudeMeterIds.Weekly);

        var codexRestored = new AlertToPost(AlertChannel.Restored, "Codex", "reset", "k1", 1, SoftwareSectionId.Codex, "openai.five_hour");
        var codexQuota = new AlertToPost(AlertChannel.Quota, "Codex", "quota", "k2", 2, SoftwareSectionId.Codex, "openai.five_hour");
        Assert.False(WidgetBars.ShouldNotify(codexRestored, hidden));
        Assert.False(WidgetBars.ShouldNotify(codexQuota, hidden));

        var claudeWeeklyReset = new AlertToPost(AlertChannel.Restored, "Claude", "reset", "k3", 3, SoftwareSectionId.Claude, ClaudeMeterIds.Weekly);
        var claudeWeeklyQuota = new AlertToPost(AlertChannel.Quota, "Claude", "quota", "k4", 4, SoftwareSectionId.Claude, ClaudeMeterIds.Weekly);
        var claudeWeeklyPace = new AlertToPost(AlertChannel.Pacing, "Claude", "pace", "k5", 5, SoftwareSectionId.Claude, ClaudeMeterIds.Weekly);
        var claudeFiveHourQuota = new AlertToPost(AlertChannel.Quota, "Claude", "quota", "k6", 6, SoftwareSectionId.Claude, ClaudeMeterIds.FiveHour);

        Assert.True(WidgetBars.ShouldNotify(claudeWeeklyReset, hidden));
        Assert.False(WidgetBars.ShouldNotify(claudeWeeklyQuota, hidden));
        Assert.False(WidgetBars.ShouldNotify(claudeWeeklyPace, hidden));
        Assert.True(WidgetBars.ShouldNotify(claudeFiveHourQuota, hidden));
    }

    [Fact]
    public void TrayCueIgnoresHiddenSections()
    {
        var allCodex = WidgetBars.Catalog.Where(o => o.Section == SoftwareSectionId.Codex).Select(o => o.MeterId).ToHashSet();
        var snap = new UsageSnapshot(
            1000L,
            Providers: new[]
            {
                new ProviderSnapshot("openai", "OpenAI", "NEEDS_SIGN_IN", "Sign-in expired"),
                new ProviderSnapshot("claude", "Claude", "OK", Meters: new[] { new UsageMeter(ClaudeMeterIds.FiveHour, "Session", UsedPercent: 10, RemainingPercent: 90) })
            },
            SectionHealth: new[]
            {
                new SectionHealth("codex", LastOutcome: nameof(FetchOutcome.AuthExpired), SignedIn: true),
                new SectionHealth("claude", LastAttemptEpochMs: 1000L, LastSuccessEpochMs: 1000L, LastOutcome: nameof(FetchOutcome.Success), SignedIn: true)
            });
        Assert.Equal(TrayCue.Error, TrayCues.Of(snap, 1000L));
        Assert.Equal(TrayCue.Ok, TrayCues.Of(snap, 1000L, allCodex));
    }

    [Fact]
    public void GlancePopupRespectsHiddenBars()
    {
        var model = GlanceUsage.From(Snapshot(), 1L, hiddenBars: new HashSet<string> { ClaudeMeterIds.Weekly });
        Assert.DoesNotContain(model.Lines, l => l.Label == "Claude Weekly");
        Assert.Contains(model.Lines, l => l.Label == "Claude Session");
    }

    [Fact]
    public void SettingsRoundTripVisibility()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.True(settings.IsWidgetBarVisible("openai.weekly"));
        settings.SetWidgetBarVisible("openai.weekly", false);
        Assert.False(settings.IsWidgetBarVisible("openai.weekly"));
        settings.SetWidgetBarVisible("openai.weekly", true);
        Assert.Empty(settings.HiddenWidgetBars);
    }

    [Fact]
    public void ReordersSectionsByCustomOrder()
    {
        var order = new[] { SoftwareSectionId.Gemini, SoftwareSectionId.Claude, SoftwareSectionId.Codex };
        var shown = WidgetBars.Apply(UsageSections.From(Snapshot(), 1L), new HashSet<string>(), order);
        Assert.Equal(
            new[]
            {
                SoftwareSectionId.Gemini,
                SoftwareSectionId.Claude,
                SoftwareSectionId.Codex,
                SoftwareSectionId.Cursor,
                SoftwareSectionId.GrokBot,
                SoftwareSectionId.GeminiWeb,
                SoftwareSectionId.Allmodels
            },
            shown.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void ParseSectionOrderDeduplicatesAndIgnoresUnknowns()
    {
        var parsed = WidgetBars.ParseSectionOrder(new[] { " claude ", "bogus", "gemini", "CLAUDE", "" });
        Assert.Equal(
            new[]
            {
                SoftwareSectionId.Claude,
                SoftwareSectionId.Gemini,
                SoftwareSectionId.Cursor,
                SoftwareSectionId.GrokBot,
                SoftwareSectionId.Codex,
                SoftwareSectionId.GeminiWeb,
                SoftwareSectionId.Allmodels
            },
            parsed);
    }

    [Fact]
    public void MoveSectionMovesAndClampsAtBounds()
    {
        var initial = WidgetBars.DefaultSectionOrder;
        Assert.Equal(initial, WidgetBars.MoveSection(initial, SoftwareSectionId.Cursor, -1));
        Assert.Equal(initial, WidgetBars.MoveSection(initial, SoftwareSectionId.Allmodels, 1));

        var movedUp = WidgetBars.MoveSection(initial, SoftwareSectionId.Gemini, -1);
        Assert.Equal(
            new[]
            {
                SoftwareSectionId.Cursor,
                SoftwareSectionId.GrokBot,
                SoftwareSectionId.Codex,
                SoftwareSectionId.Gemini,
                SoftwareSectionId.Claude,
                SoftwareSectionId.GeminiWeb,
                SoftwareSectionId.Allmodels
            },
            movedUp);
    }

    [Fact]
    public void GlancePopupRespectsSectionOrder()
    {
        var order = new[] { SoftwareSectionId.Claude, SoftwareSectionId.Codex };
        var model = GlanceUsage.From(Snapshot(), 1L, sectionOrder: order);
        Assert.Equal(
            new[] { "Claude Session", "Claude Weekly", "Codex 5-hour", "Codex Weekly" },
            model.Lines.Select(l => l.Label).ToArray());
    }

    [Fact]
    public void SettingsRoundTripSectionOrder()
    {
        var store = new MemorySettingsStore();
        var settings = new AppSettings(store);
        Assert.Equal(WidgetBars.DefaultSectionOrder, settings.WidgetSectionOrder);

        settings.MoveWidgetSection(SoftwareSectionId.Gemini, -1);
        Assert.Equal(SoftwareSectionId.Gemini, settings.WidgetSectionOrder[3]);
        Assert.Equal(SoftwareSectionId.Claude, settings.WidgetSectionOrder[4]);

        var reloaded = new AppSettings(store);
        Assert.Equal(settings.WidgetSectionOrder, reloaded.WidgetSectionOrder);
    }
}
