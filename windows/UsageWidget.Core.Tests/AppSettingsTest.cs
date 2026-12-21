using System.Text.Json;
using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class AppSettingsTest
{
    [Fact]
    public void AlwaysOnTopDefaultsOffAndMiniSizeHasDefaults()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.False(settings.AlwaysOnTop);
        Assert.False(settings.GroupByLimit);
        Assert.Equal(MiniChrome.DefaultWidth, settings.MiniWidth);
        Assert.Equal(MiniChrome.DefaultHeight, settings.MiniHeight);
    }

    [Fact]
    public void MissingJsonAlwaysOnTopIsOff()
    {
        var state = JsonSerializer.Deserialize<SettingsState>("{}");
        Assert.NotNull(state);
        Assert.False(state!.AlwaysOnTop);
        Assert.False(state.DebugLogging);
        Assert.Equal(MiniChrome.DefaultWidth, state.MiniWidth);
        Assert.Equal(MiniChrome.DefaultHeight, state.MiniHeight);
        Assert.True(state.QuotaAlertsEnabled);
        Assert.True(state.QuotaGrokWeeklyEnabled);
        Assert.True(state.QuotaCursorModelsEnabled);
        Assert.False(state.QuotaCodexFiveHourEnabled);
        Assert.False(state.QuotaCodexWeeklyEnabled);
        Assert.True(state.ShowCursorOnDemand);
        Assert.True(state.ShowGrokOnDemand);
        Assert.Null(state.WidgetSectionOrder);
        Assert.False(state.GroupByLimit);
    }

    [Fact]
    public void GroupByLimitDefaultsOffAndRoundTripsAndNotifies()
    {
        var store = new MemorySettingsStore();
        var settings = new AppSettings(store);
        Assert.False(settings.GroupByLimit);

        var changes = 0;
        settings.Changed += () => changes++;

        settings.GroupByLimit = false; // no-op when already false
        Assert.Equal(0, changes);

        settings.GroupByLimit = true;
        Assert.True(settings.GroupByLimit);
        Assert.Equal(1, changes);

        var reloaded = new AppSettings(store);
        Assert.True(reloaded.GroupByLimit);

        reloaded.GroupByLimit = false;
        Assert.False(new AppSettings(store).GroupByLimit);
    }

    [Fact]
    public void OnDemandVisibilityDefaultsOnAndRoundTrips()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        Assert.True(settings.ShowCursorOnDemand);
        Assert.True(settings.ShowGrokOnDemand);
        settings.ShowCursorOnDemand = false;
        settings.ShowGrokOnDemand = false;
        Assert.False(settings.ShowCursorOnDemand);
        Assert.False(settings.ShowGrokOnDemand);
    }

    [Fact]
    public void QuotaFiredStatesRoundTripInMemory()
    {
        var settings = new AppSettings(new MemorySettingsStore());
        settings.ReplaceQuotaFiredStates(new Dictionary<string, QuotaThresholdState>
        {
            ["grok.weekly"] = new("123", 22.0, new List<int> { 90, 80, 30 })
        });
        var loaded = settings.QuotaFiredStates();
        Assert.Equal(22.0, loaded["grok.weekly"].Remaining);
        Assert.Contains(30, loaded["grok.weekly"].FiredList);
        var prefs = settings.QuotaPreferences();
        Assert.True(prefs.MasterEnabled);
        Assert.Equal(QuotaThresholds.Default, prefs.ThresholdList);
        Assert.DoesNotContain(QuotaRuleId.CodexWeekly.Wire(), prefs.EnabledRuleSet);
    }

    [Fact]
    public void PerModelAlertTogglesDefaultOnAndRoundTrip()
    {
        var store = new MemorySettingsStore();
        var settings = new AppSettings(store);
        Assert.True(settings.IsSectionAlertsEnabled(SoftwareSectionId.Claude));
        Assert.Empty(settings.MutedAlertSections);

        settings.SetSectionAlertsEnabled(SoftwareSectionId.Claude, false);
        Assert.False(settings.IsSectionAlertsEnabled(SoftwareSectionId.Claude));
        Assert.Contains(SoftwareSectionId.Claude, settings.AlertPreferencesValue().MutedAlertSections!);
        Assert.Contains(SoftwareSectionId.Claude, settings.QuotaPreferences().MutedAlertSections!);

        var reloaded = new AppSettings(store);
        Assert.False(reloaded.IsSectionAlertsEnabled(SoftwareSectionId.Claude));
        Assert.True(reloaded.IsSectionAlertsEnabled(SoftwareSectionId.Codex));

        reloaded.SetSectionAlertsEnabled(SoftwareSectionId.Claude, true);
        Assert.True(new AppSettings(store).IsSectionAlertsEnabled(SoftwareSectionId.Claude));
    }
}
