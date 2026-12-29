using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// One page, like the Android app (1.7.17): an icon header (refresh, which spins while refreshing;
/// widget settings; alerts), a collapsible <b>Widget settings</b> card, status lines, a live preview of
/// the mini panel built from the same rows (<see cref="WidgetRows"/>), then the <b>Accounts</b> card.
/// Notifications and pacing settings live in <see cref="AlertsWindow"/>.
/// </summary>
internal sealed class DashboardWindow : Window
{
    private const string GlyphRefresh = "\uE72C";
    private const string GlyphGraph = "\uE9D2";
    private const string GlyphSettings = "\uE713";
    private const string GlyphAlerts = "\uEA8F";
    private const string GlyphChevronDown = "\uE70D";
    private const string GlyphChevronUp = "\uE70E";

    private readonly AppHost _host;
    private readonly DisplaySettingsPanel _display;
    private readonly TextBlock _settingsChevron;
    private readonly Button _settingsHeader;
    private readonly Button _refresh;
    private readonly FrameworkElement _spinner;
    private readonly StackPanel _accounts = new();
    private readonly StackPanel _status = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _preview = new();
    private readonly UsageHistoryPanel _history;
    private readonly PromptHistoryCard _prompts;
    private readonly ScrollViewer _scroll;
    private string? _accountsKey;
    private bool _settingsExpanded;

    public DashboardWindow(AppHost host)
    {
        _host = host;
        Title = "Usage Widget";
        Icon = AppBranding.ImageSource;
        Width = 440;
        Height = 820;
        Background = Theme.ChromeBrush;
        MinWidth = 360;
        MinHeight = 480;
        ShowInTaskbar = true;
        Closing += (_, e) =>
        {
            if (_host.IsExiting) return;
            e.Cancel = true;
            _host.HideDashboardToTray();
        };
        NativeWindow.InterceptMinimize(this, () =>
        {
            if (!_host.IsExiting) _host.HideDashboardToTray();
        });
        StateChanged += (_, _) =>
        {
            if (_host.IsExiting) return;
            if (WindowState == WindowState.Minimized)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_host.IsExiting) return;
                    _host.HideDashboardToTray();
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                });
            }
        };

        var root = new DockPanel { Margin = new Thickness(16, 16, 8, 8) };
        // Android app-bar order: refresh (a spinner while refreshing), usage graph, widget settings, alerts.
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 8, 8) };
        var alerts = HeaderButton(GlyphAlerts, "Alerts and diagnostics", () => AlertsWindow.Show(_host, this));
        var gear = HeaderButton(GlyphSettings, "Open widget settings", ExpandSettings);
        var graph = HeaderButton(GlyphGraph, "Usage over time graph", () => _host.OpenUsageHistory(this));
        _refresh = HeaderButton(GlyphRefresh, "Refresh", () => _ = _host.RefreshNow());
        var spinner = new Spinner(18, Theme.BarBrush, 2) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _spinner = new Border
        {
            Width = 40,
            Height = 36,
            Background = Brushes.Transparent,
            ToolTip = "Refreshing usage",
            Child = spinner,
            Visibility = Visibility.Collapsed
        };
        System.Windows.Automation.AutomationProperties.SetName(_spinner, "Refreshing usage");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_spinner, System.Windows.Automation.AutomationLiveSetting.Polite);
        foreach (var element in new FrameworkElement[] { alerts, gear, graph, _refresh, _spinner })
        {
            DockPanel.SetDock(element, Dock.Right);
            header.Children.Add(element);
        }
        var title = Ui.T("Usage", Theme.TextBrush, 22, FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Widget settings: collapsed by default; the header gear and the mini panel gear open it.
        _display = new DisplaySettingsPanel(host) { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        _settingsChevron = new TextBlock
        {
            Text = GlyphChevronDown,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            Foreground = Theme.TextBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        var settingsTitle = Ui.T("Widget settings", Theme.TextBrush, 20, FontWeights.SemiBold);
        settingsTitle.VerticalAlignment = VerticalAlignment.Center;
        var settingsRow = new DockPanel { LastChildFill = true, MinHeight = 40 };
        DockPanel.SetDock(_settingsChevron, Dock.Right);
        settingsRow.Children.Add(_settingsChevron);
        settingsRow.Children.Add(settingsTitle);
        _settingsHeader = PlainButton(settingsRow, () => SetSettingsExpanded(!_settingsExpanded));
        _settingsHeader.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        System.Windows.Automation.AutomationProperties.SetName(_settingsHeader, "Widget settings");
        var settingsCard = new StackPanel();
        settingsCard.Children.Add(_settingsHeader);
        settingsCard.Children.Add(_display);

        var accountsCard = new StackPanel();
        accountsCard.Children.Add(_accounts);
        var alertsLink = Ui.Ghost("Alerts and diagnostics", (_, _) => AlertsWindow.Show(_host, this));
        alertsLink.HorizontalAlignment = HorizontalAlignment.Left;
        alertsLink.Margin = new Thickness(0, 12, 0, 0);
        accountsCard.Children.Add(alertsLink);

        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 16) };
        page.Children.Add(Card(settingsCard));
        page.Children.Add(_status);
        var previewLabel = DisplaySettingsPanel.GroupTitle("WIDGET PREVIEW");
        previewLabel.Margin = new Thickness(0, 12, 0, 6);
        page.Children.Add(previewLabel);
        var previewBody = new StackPanel();
        previewBody.Children.Add(Ui.T("Quota used", Theme.MutedBrush, 12));
        _preview.Margin = new Thickness(0, 6, 0, 0);
        previewBody.Children.Add(_preview);
        page.Children.Add(new Border
        {
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(12),
            Child = previewBody
        });
        _history = new UsageHistoryPanel(host, chartHeight: 195, showSummaryTable: false, onExpand: () => _host.OpenUsageHistory(this));
        var historyCard = Card(_history);
        historyCard.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(historyCard);
        var accounts = Card(accountsCard);
        accounts.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(accounts);
        _prompts = new PromptHistoryCard(host);
        var prompts = Card(_prompts);
        prompts.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(prompts);
        var footer = Ui.T("Numbers come from each site’s own usage page using your sign-in cookie. Endpoints are undocumented and can break. All times America/New_York.", Theme.MutedBrush, 11);
        footer.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(footer);

        _scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(_scroll);
        Content = root;
        SetSettingsExpanded(false);
    }

    private static Border Card(UIElement child) => new()
    {
        Background = Theme.SurfaceBrush,
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(16),
        Child = child
    };

    private static Button HeaderButton(string glyph, string tip, Action click)
    {
        var button = Ui.GlyphButton(glyph, tip, click, 40);
        button.Height = 36;
        button.VerticalAlignment = VerticalAlignment.Center;
        if (button.Content is TextBlock icon)
        {
            icon.FontSize = 16;
            icon.Foreground = Theme.TextBrush;
        }
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    /// <summary>A flat, keyboard-focusable button around <paramref name="content"/>.</summary>
    private static Button PlainButton(UIElement content, Action click)
    {
        var button = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand
        };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        button.Click += (_, _) => click();
        return button;
    }

    private void SetSettingsExpanded(bool expanded)
    {
        _settingsExpanded = expanded;
        _display.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        _settingsChevron.Text = expanded ? GlyphChevronUp : GlyphChevronDown;
        _settingsHeader.ToolTip = expanded ? "Hide widget settings" : "Show widget settings";
        System.Windows.Automation.AutomationProperties.SetItemStatus(_settingsHeader, expanded ? "Expanded" : "Collapsed");
    }

    /// <summary>The header gear and the mini panel's gear: widget settings open, at the top of the page.</summary>
    public void ExpandSettings()
    {
        SetSettingsExpanded(true);
        _scroll.ScrollToTop();
    }

    public void ScrollToSettings() => ExpandSettings();

    public void Bind(UsageSnapshot snapshot, long nextRefreshAt, long nowMs, bool refreshing, string? cadence = null)
    {
        _refresh.Visibility = refreshing ? Visibility.Collapsed : Visibility.Visible;
        _spinner.Visibility = refreshing ? Visibility.Visible : Visibility.Collapsed;
        _display.RefreshIfChanged();
        var sections = UsageSections.From(snapshot, nowMs);
        BindAccounts(sections);
        BindStatus(snapshot, sections, nextRefreshAt, nowMs, cadence);
        _history.RefreshIfChanged(nowMs);
        _prompts.RefreshIfChanged();
        _preview.Children.Clear();
        var rows = WidgetRows.For(snapshot, _host.Settings.WidgetDisplayValue(), _host.Settings.PaceRatesValue(), nowMs);
        WidgetView.Render(_preview, rows, nowMs, inlineSlack: true, _host.OpenSignIn);
    }

    public void SyncAlwaysOnTop(bool value) => _display.RefreshIfChanged();

    private void BindStatus(UsageSnapshot snapshot, IReadOnlyList<SoftwareSection> sections, long nextRefreshAt, long nowMs, string? cadence)
    {
        _status.Children.Clear();
        var stale = sections.Where(s =>
            s.StaleValue.IsStale &&
            s.Health?.SignedIn == true &&
            s.Status is not ProviderStatus.Unsigned and not ProviderStatus.NeedsSignIn).ToList();
        if (stale.Count > 0)
        {
            var worst = stale.MaxBy(s => s.StaleValue.Severity == StaleSeverity.Red ? 1 : 0)!;
            _status.Children.Add(new Border
            {
                Background = Theme.StaleBg(worst.StaleValue.Severity),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                Child = Ui.T($"Stale data on {worst.Id.Title()}" + (worst.StaleValue.ShortReason is { } r ? $" · {r}" : ""), Theme.StaleBrush(worst.StaleValue.Severity), 13)
            });
        }
        var updated = snapshot.FetchedAtEpochMs <= 0 ? "Not updated yet"
            : $"Updated {NyTimeAgo.Format(snapshot.FetchedAtEpochMs, nowMs)} · {NyTime.FormatAbsolute(snapshot.FetchedAtEpochMs)}";
        _status.Children.Add(Ui.T(updated, Theme.MutedBrush, 12));
        if (RefreshSchedule.FormatNextRefresh(nextRefreshAt, nowMs) is { } next)
        {
            var countdown = Ui.T(cadence is null ? next : $"{next} {WidgetRows.Delimiter} {cadence}", Theme.MutedBrush, 12);
            countdown.Opacity = 0.45;
            countdown.Margin = new Thickness(0, 2, 0, 0);
            _status.Children.Add(countdown);
        }
    }

    /// <summary>One row per sign-in (Grok Bot shares Cursor's), with Re-auth / Sign in and Sign out.</summary>
    private void BindAccounts(IReadOnlyList<SoftwareSection> sections)
    {
        var accounts = sections.Where(s => s.Id != SoftwareSectionId.GrokBot)
            .GroupBy(s => s.SignInProvider)
            .Select(g => g.Last())
            .ToList();
        var key = string.Join("|", accounts.Select(a => $"{a.SignInProvider}:{a.Status}:{AccountStatus(a)}:{a.Notice}"));
        if (key == _accountsKey) return;
        _accountsKey = key;
        _accounts.Children.Clear();
        _accounts.Children.Add(DisplaySettingsPanel.GroupTitle("ACCOUNTS"));
        foreach (var section in accounts)
        {
            var provider = section.SignInProvider;
            var signedIn = section.Status is not ProviderStatus.Unsigned and not ProviderStatus.NeedsSignIn;
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 6, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var signIn = Ui.Ghost(signedIn ? "Re-auth" : "Sign in", (_, _) => _host.OpenSignIn(provider, section.Id, reauth: signedIn || section.Status == ProviderStatus.NeedsSignIn));
            buttons.Children.Add(signIn);
            if (signedIn)
            {
                var signOut = Ui.Ghost("Sign out", (_, _) => _host.SignOut(provider));
                signOut.Margin = new Thickness(6, 0, 0, 0);
                buttons.Children.Add(signOut);
            }
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            text.Children.Add(Ui.T(AccountName(provider), Theme.TextBrush, 13, FontWeights.SemiBold));
            // One line, as on Android: "Signed in · Pro · Sign in again for Gemini's own bars".
            var status = Ui.T(AccountStatus(section), section.Status == ProviderStatus.Ok ? Theme.MutedBrush : Theme.AmberBrush, 11.5, wrap: TextWrapping.NoWrap);
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.ToolTip = AccountStatus(section);
            text.Children.Add(status);
            row.Children.Add(text);
            _accounts.Children.Add(row);
        }
    }

    private static string AccountName(ProviderId provider) => provider switch
    {
        ProviderId.Cursor => "Cursor + Grok Bot",
        ProviderId.OpenAi => "Codex (ChatGPT)",
        ProviderId.Claude => "Claude",
        ProviderId.Gemini => "Gemini (Antigravity)",
        ProviderId.GeminiWeb => "Gemini (Web)",
        ProviderId.Allmodels => "Allmodels",
        _ => provider.DisplayName()
    };

    private static string AccountStatus(SoftwareSection section) => section.Status switch
    {
        ProviderStatus.Ok => string.Join(" · ", new[] { "Signed in", section.Subtitle, section.Notice }.Where(s => !string.IsNullOrWhiteSpace(s))),
        ProviderStatus.Unsigned => "Not signed in",
        ProviderStatus.NeedsSignIn => "Sign-in expired",
        ProviderStatus.Loading => "Loading…",
        _ => section.Error ?? "Could not load usage"
    };
}

/// <summary>
/// Widget display settings, same groups and copy as Android <c>DisplaySettings</c>: on-demand spend,
/// usage left, widget layout, and per-bar show/hide pills with software reordering.
/// </summary>
internal sealed class DisplaySettingsPanel : StackPanel
{
    private static readonly Brush PillOnBrush = Frozen(Color.FromRgb(0x1E, 0x3A, 0x52));
    private static readonly Brush PillOnHoverBrush = Frozen(Color.FromRgb(0x25, 0x47, 0x63));
    private static readonly Brush PillOffHoverBrush = Frozen(Color.FromRgb(0x22, 0x22, 0x22));
    private const string EyeGlyph = "";
    private const string CheckGlyph = "";
    private const string FilterGlyph = "";
    private const string ChevronUpGlyph = "";
    private const string ChevronDownGlyph = "";
    private const string BellGlyph = "\uEA8F";

    private readonly AppHost _host;
    private string? _key;

    public DisplaySettingsPanel(AppHost host)
    {
        _host = host;
        Rebuild();
    }

    private AppSettings Settings => _host.Settings;

    /// <summary>Rebuilds when a setting changed elsewhere (e.g. keep-on-top from the mini panel menu).</summary>
    public void RefreshIfChanged()
    {
        if (Key() != _key) Rebuild();
    }

    private string Key()
    {
        var d = Settings.WidgetDisplayValue();
        return string.Join("|", d.ShowCursorOnDemand, d.ShowGrokOnDemand, d.OnlyUsageRemaining, d.KeepResetTimes, d.GroupByLimit, d.ShortLimitsFirst,
            Settings.ExcludeOvernightHours, Settings.AlwaysOnTop,
            string.Join(",", (d.HiddenWidgetBars ?? new HashSet<string>()).OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(",", d.WidgetSectionOrder ?? Array.Empty<SoftwareSectionId>()),
            string.Join(",", Settings.MutedAlertSections.Select(x => x.Wire()).OrderBy(x => x, StringComparer.Ordinal)));
    }

    public static TextBlock GroupTitle(string title) => Ui.T(title, Theme.BarBrush, 11, FontWeights.SemiBold);

    private void Rebuild()
    {
        _key = Key();
        Children.Clear();
        Children.Add(SectionHeader("ON-DEMAND SPEND", "Show spending caps in the preview and on the mini panel."));
        var spend = PillRow();
        spend.Children.Add(Pill("Cursor", Settings.ShowCursorOnDemand, true, v => Settings.ShowCursorOnDemand = v));
        spend.Children.Add(Pill("Grok Bot", Settings.ShowGrokOnDemand, true, v => Settings.ShowGrokOnDemand = v));
        Children.Add(spend);

        Children.Add(SectionHeader(
            "USAGE LEFT",
            "Hide spent weekly or monthly quotas, their 5-hour bars, and used-up spending caps. Keep reset times shows when those quotas return.",
            top: 10));
        var left = PillRow();
        left.Children.Add(TogglePill("Only models with usage remaining", Settings.OnlyUsageRemaining, v => Settings.OnlyUsageRemaining = v, FilterGlyph));
        // Always listed, as on Android; usable once the filter is on.
        left.Children.Add(TogglePill("Keep reset times", Settings.OnlyUsageRemaining && Settings.KeepResetTimes,
            v => Settings.KeepResetTimes = v, enabled: Settings.OnlyUsageRemaining));
        Children.Add(left);

        Children.Add(SectionHeader(
            "WIDGET LAYOUT",
            "Group bars by limit length, each group ordered from furthest behind to furthest ahead of even pace. Long limits come first unless 5-hr limits first is on.",
            top: 10));
        var layout = PillRow();
        layout.Children.Add(TogglePill("Group by limit length", Settings.GroupByLimit, v => Settings.GroupByLimit = v));
        layout.Children.Add(TogglePill("5-hr limits first", Settings.GroupByLimit && Settings.ShortLimitsFirst,
            v => Settings.ShortLimitsFirst = v, enabled: Settings.GroupByLimit));
        layout.Children.Add(TogglePill("Keep mini panel on top", Settings.AlwaysOnTop, v => _host.SetAlwaysOnTop(v)));
        Children.Add(layout);

        Children.Add(SectionHeader(
            "PACING",
            "Treat 1 AM to 10 AM as unusable. Long-limit even-pace markers and slack count only the hours you can use, so slack is shorter and their pace markers hold still overnight; 5-hour windows stay on wall clock.",
            top: 10));
        var pacing = PillRow();
        pacing.Children.Add(TogglePill("Skip 1–10 AM", Settings.ExcludeOvernightHours, v => Settings.ExcludeOvernightHours = v));
        Children.Add(pacing);

        Children.Add(SectionHeader("WIDGET BARS", "Click a bar to show or hide it on the mini panel and tray popup. Use the bell to toggle alerts and arrows to reorder software.", top: 10));
        var hidden = Settings.HiddenWidgetBars;
        // On-demand hidden everywhere wins; its widget pill is shown off and disabled.
        var forcedOff = new HashSet<string>();
        if (!Settings.ShowCursorOnDemand) forcedOff.Add(OnDemandDisplay.CursorMeter);
        if (!Settings.ShowGrokOnDemand) forcedOff.Add(OnDemandDisplay.GrokMeter);
        var bySection = WidgetBars.Catalog.GroupBy(o => o.Section).ToDictionary(g => g.Key, g => g.ToList());
        var ordered = Settings.WidgetSectionOrder.Where(bySection.ContainsKey).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var section = ordered[i];
            var group = bySection[section];
            var allHidden = group.All(o => hidden.Contains(o.MeterId) || forcedOff.Contains(o.MeterId));
            Children.Add(ServiceHeader(section, allHidden, canMoveUp: i > 0, canMoveDown: i < ordered.Count - 1));
            var row = PillRow();
            foreach (var option in group)
            {
                var id = option.MeterId;
                var forced = forcedOff.Contains(id);
                row.Children.Add(Pill(option.Label, !forced && !hidden.Contains(id), !forced, v => Settings.SetWidgetBarVisible(id, v)));
            }
            Children.Add(row);
        }
    }

    private static FrameworkElement SectionHeader(string title, string hint, double top = 0)
    {
        var stack = new StackPanel { Margin = new Thickness(0, top, 0, 6) };
        stack.Children.Add(GroupTitle(title));
        var sub = Ui.T(hint, Theme.MutedBrush, 12);
        sub.Margin = new Thickness(0, 2, 0, 0);
        stack.Children.Add(sub);
        return stack;
    }

    private FrameworkElement ServiceHeader(SoftwareSectionId section, bool allHidden, bool canMoveUp, bool canMoveDown)
    {
        var brush = allHidden ? Theme.MutedBrush : Theme.TextBrush;
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 5), LastChildFill = true };
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var alertsOn = Settings.IsSectionAlertsEnabled(section);
        arrows.Children.Add(AlertToggleButton(section, alertsOn, () =>
        {
            Settings.SetSectionAlertsEnabled(section, !alertsOn);
            Dispatcher.BeginInvoke(Rebuild);
        }));
        arrows.Children.Add(OrderButton(ChevronUpGlyph, $"Move {section.Title()} up", canMoveUp, () =>
        {
            Settings.MoveWidgetSection(section, -1);
            Dispatcher.BeginInvoke(Rebuild);
        }));
        arrows.Children.Add(OrderButton(ChevronDownGlyph, $"Move {section.Title()} down", canMoveDown, () =>
        {
            Settings.MoveWidgetSection(section, 1);
            Dispatcher.BeginInvoke(Rebuild);
        }));
        DockPanel.SetDock(arrows, Dock.Right);
        row.Children.Add(arrows);
        if (allHidden)
        {
            var tag = Ui.T("Hidden", Theme.MutedBrush, 11);
            tag.VerticalAlignment = VerticalAlignment.Center;
            tag.Margin = new Thickness(0, 0, 6, 0);
            DockPanel.SetDock(tag, Dock.Right);
            row.Children.Add(tag);
        }
        if (ServiceLogos.BrandIcon(section, 18) is { } logo)
        {
            logo.Margin = new Thickness(0, 0, 8, 0);
            logo.VerticalAlignment = VerticalAlignment.Center;
            logo.Opacity = allHidden ? 0.45 : 1.0;
            DockPanel.SetDock(logo, Dock.Left);
            row.Children.Add(logo);
        }
        var name = Ui.T(section.Title(), brush, 13, FontWeights.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);
        return row;
    }

    private static Button AlertToggleButton(SoftwareSectionId section, bool alertsOn, Action onClick)
    {
        var glyph = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        glyph.Children.Add(new TextBlock
        {
            Text = BellGlyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = alertsOn ? Theme.BarBrush : Theme.MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!alertsOn)
        {
            glyph.Children.Add(new Line
            {
                X1 = 1.5, Y1 = 12.5, X2 = 12.5, Y2 = 1.5,
                Stroke = Theme.MutedBrush,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }
        var label = alertsOn
            ? $"Alerts on for {section.Title()}. Click to turn off."
            : $"Alerts off for {section.Title()}. Click to turn on.";
        var btn = new Button
        {
            Width = 26,
            Height = 22,
            Margin = new Thickness(0, 0, 2, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Opacity = alertsOn ? 1.0 : 0.55,
            Content = glyph
        };
        WidgetView.AttachTooltip(btn, label);
        System.Windows.Automation.AutomationProperties.SetName(btn, label);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        btn.MouseEnter += (_, _) => btn.Background = PillOffHoverBrush;
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button OrderButton(string glyph, string label, bool enabled, Action onClick)
    {
        var btn = new Button
        {
            IsEnabled = enabled,
            Width = 24,
            Height = 22,
            Margin = new Thickness(2, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            Opacity = enabled ? 1.0 : 0.3,
            ToolTip = label,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = Theme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(btn, label);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        btn.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        btn.MouseEnter += (_, _) => { if (btn.IsEnabled) btn.Background = PillOffHoverBrush; };
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static WrapPanel PillRow() => new() { Orientation = Orientation.Horizontal };

    /// <summary>On/off pill: check (or <paramref name="onGlyph"/>) when on, an empty ring when off.</summary>
    private ToggleButton TogglePill(string label, bool isOn, Action<bool> onChange, string? onGlyph = null, bool enabled = true)
    {
        var glyph = new Grid { Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) };
        if (isOn || onGlyph is not null)
        {
            glyph.Children.Add(new TextBlock
            {
                Text = onGlyph ?? CheckGlyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                Foreground = isOn ? Theme.BarBrush : Theme.MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (!isOn)
                glyph.Children.Add(new Line
                {
                    X1 = 1.5, Y1 = 11.5, X2 = 11.5, Y2 = 1.5,
                    Stroke = Theme.MutedBrush,
                    StrokeThickness = 1.3,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
        }
        else
        {
            glyph.Children.Add(new Ellipse
            {
                Width = 9,
                Height = 9,
                Stroke = Theme.MutedBrush,
                StrokeThickness = 1.2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        var tip = !enabled ? "Turn on Only models with usage remaining first"
            : isOn ? "On. Click to turn off." : "Off. Click to turn on.";
        return StyledPill(label, isOn, enabled, glyph, tip, onChange);
    }

    /// <summary>
    /// Show/hide pill: eye = shown, slashed eye = hidden; same width either way so the row
    /// does not reflow. A ToggleButton, so Tab/Space and screen readers work.
    /// </summary>
    private ToggleButton Pill(string label, bool shown, bool enabled, Action<bool> onChange)
    {
        // The slashed eye is a line drawn over the eye glyph: Segoe MDL2's "Hide" (ED1A) is
        // missing on older Windows 10 builds and renders as an empty box.
        var glyph = new Grid { Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) };
        glyph.Children.Add(new TextBlock
        {
            Text = EyeGlyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = shown ? Theme.BarBrush : Theme.MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!shown)
        {
            glyph.Children.Add(new Line
            {
                X1 = 1.5, Y1 = 11.5, X2 = 11.5, Y2 = 1.5,
                Stroke = Theme.MutedBrush,
                StrokeThickness = 1.3,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }
        var tip = enabled
            ? (shown ? $"Shown. Click to hide {label}." : $"Hidden. Click to show {label}.")
            : "Turned off under On-demand spend";
        return StyledPill(label, shown, enabled, glyph, tip, onChange);
    }

    private ToggleButton StyledPill(string label, bool isOn, bool enabled, FrameworkElement glyph, string tip, Action<bool> onChange)
    {
        var text = Ui.T(label, isOn ? Theme.TextBrush : Theme.MutedBrush, 12.5, FontWeights.Medium, TextWrapping.NoWrap);
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(glyph);
        content.Children.Add(text);
        var pill = new ToggleButton
        {
            IsChecked = isOn,
            IsEnabled = enabled,
            Content = content,
            Background = isOn ? PillOnBrush : Brushes.Transparent,
            BorderBrush = isOn ? Brushes.Transparent : Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 5, 11, 5),
            Margin = new Thickness(0, 0, 6, 6),
            Cursor = Cursors.Hand,
            Opacity = enabled ? 1 : 0.45,
            ToolTip = tip
        };
        System.Windows.Automation.AutomationProperties.SetName(pill, label);
        ToolTipService.SetShowOnDisabled(pill, true);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        pill.Template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = border };
        pill.MouseEnter += (_, _) => { if (pill.IsEnabled) pill.Background = isOn ? PillOnHoverBrush : PillOffHoverBrush; };
        pill.MouseLeave += (_, _) => pill.Background = isOn ? PillOnBrush : Brushes.Transparent;
        pill.Click += (_, _) =>
        {
            onChange(!isOn);
            // Rebuild after the click finishes so linked states (forced-off, "Hidden") update.
            Dispatcher.BeginInvoke(Rebuild);
        };
        return pill;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Alerts and diagnostics, like the Android screen of that name: notifications, quota remaining,
/// learned weekly % per 5-hour window, app options, and copy diagnostics.
/// </summary>
internal sealed class AlertsWindow : Window
{
    private static AlertsWindow? _open;

    private readonly AppHost _host;
    private readonly StackPanel _paceLines = new() { Margin = new Thickness(0, 2, 0, 4) };

    private AlertsWindow(AppHost host)
    {
        _host = host;
        Title = "Alerts and diagnostics";
        Icon = AppBranding.ImageSource;
        Width = 440;
        Height = 760;
        MinWidth = 360;
        Background = Theme.ChromeBrush;
        ShowInTaskbar = false;
        NativeWindow.InterceptMinimize(this, Close);
        var s = host.Settings;
        var stack = new StackPanel { Margin = new Thickness(16) };

        stack.Children.Add(Heading("Notifications"));
        stack.Children.Add(Ui.Check("Notify if a provider stays stale for over 2 hours", s.FailureNotificationsEnabled, v => s.FailureNotificationsEnabled = v));
        stack.Children.Add(Ui.Check("Notify when usage comes back", s.NotifyUsageRestored, v => s.NotifyUsageRestored = v));
        stack.Children.Add(Ui.Check("Notify on unexpected global resets", s.NotifyGlobalResets, v => s.NotifyGlobalResets = v));
        stack.Children.Add(Ui.Check("Notify when new manual resets are granted", s.NotifyNewManualResets, v => s.NotifyNewManualResets = v));
        stack.Children.Add(Ui.Check("Pacing reminders to start a 5-hour window", s.NotifyPacingReminders, v => s.NotifyPacingReminders = v));
        stack.Children.Add(Ui.Check("Missed-window and unused-usage alerts", s.NotifyPacingMissed, v => s.NotifyPacingMissed = v));
        stack.Children.Add(Ui.Check("Quiet hours (11 PM–8 AM New York)", s.QuietHoursEnabled, v => s.QuietHoursEnabled = v));

        stack.Children.Add(Heading("Alerts by model", 13));
        stack.Children.Add(Ui.T("Turn off all notifications (resets, pacing, quota, and stale alerts) for specific models.", Theme.MutedBrush, 11.5));
        foreach (var section in Enum.GetValues<SoftwareSectionId>())
        {
            var sec = section;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (ServiceLogos.BrandIcon(sec, 16) is { } icon)
            {
                icon.Margin = new Thickness(0, 0, 6, 0);
                icon.VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(icon);
            }
            var label = Ui.T(sec.Title(), Theme.TextBrush, 12.5);
            label.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(label);
            var cb = new CheckBox
            {
                Content = content,
                IsChecked = s.IsSectionAlertsEnabled(sec),
                Foreground = Theme.TextBrush,
                Margin = new Thickness(0, 4, 0, 2),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            cb.Checked += (_, _) => s.SetSectionAlertsEnabled(sec, true);
            cb.Unchecked += (_, _) => s.SetSectionAlertsEnabled(sec, false);
            stack.Children.Add(cb);
        }

        stack.Children.Add(Heading("Quota remaining", 13));
        stack.Children.Add(Ui.T("Notify when remaining quota crosses a step downward. One notice per step per billing window; several steps between refreshes send the lowest. Agents are never paused.", Theme.MutedBrush, 11.5));
        stack.Children.Add(Ui.Check("Quota remaining notifications", s.QuotaAlertsEnabled, v => s.QuotaAlertsEnabled = v));
        stack.Children.Add(Ui.Check("Grok Bot weekly quota", s.QuotaGrokWeeklyEnabled, v => s.QuotaGrokWeeklyEnabled = v));
        stack.Children.Add(Ui.Check("Cursor models quota", s.QuotaCursorModelsEnabled, v => s.QuotaCursorModelsEnabled = v));
        stack.Children.Add(Ui.Check("Codex 5-hour quota (off by default)", s.QuotaCodexFiveHourEnabled, v => s.QuotaCodexFiveHourEnabled = v));
        stack.Children.Add(Ui.Check("Codex weekly quota (off by default)", s.QuotaCodexWeeklyEnabled, v => s.QuotaCodexWeeklyEnabled = v));
        stack.Children.Add(Ui.Check("Claude session quota", s.QuotaClaudeFiveHourEnabled, v => s.QuotaClaudeFiveHourEnabled = v));
        stack.Children.Add(Ui.Check("Claude weekly quota", s.QuotaClaudeWeeklyEnabled, v => s.QuotaClaudeWeeklyEnabled = v));
        stack.Children.Add(Ui.Check("Gemini (Antigravity) quota", s.QuotaGeminiEnabled, v => s.QuotaGeminiEnabled = v));
        stack.Children.Add(Ui.Check("Gemini (Web) quota", s.QuotaGeminiWebEnabled, v => s.QuotaGeminiWebEnabled = v));
        stack.Children.Add(Ui.Check("Allmodels credit balance (off by default)", s.QuotaAllmodelsEnabled, v => s.QuotaAllmodelsEnabled = v));
        stack.Children.Add(Ui.T("Remaining % thresholds", Theme.TextBrush, 12));
        var thresholds = new TextBox
        {
            Text = s.QuotaThresholdsCsv,
            Margin = new Thickness(0, 4, 0, 2),
            Padding = new Thickness(6, 4, 6, 4),
            Background = Theme.SurfaceBrush,
            Foreground = Theme.TextBrush,
            BorderBrush = Theme.OutlineBrush,
            CaretBrush = Theme.TextBrush
        };
        thresholds.LostFocus += (_, _) => s.QuotaThresholdsCsv = thresholds.Text;
        stack.Children.Add(thresholds);
        stack.Children.Add(Ui.T("Comma-separated remaining percents. Default every 10% from 90 to 30, then every 5% to 0.", Theme.MutedBrush, 11));
        var test = Ui.Ghost("Send test notification", (_, _) => _host.ShowTestNotification());
        test.HorizontalAlignment = HorizontalAlignment.Left;
        test.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(test);

        stack.Children.Add(Heading("Weekly % per 5-hour window", 13));
        stack.Children.Add(Ui.Check("Learn from my usage", s.LearnPaceRate, v =>
        {
            s.LearnPaceRate = v;
            RenderPaceLines();
        }));
        stack.Children.Add(Ui.Check("Compare with last 3 windows (15 hours)", s.ShowRecentPaceRate, v =>
        {
            s.ShowRecentPaceRate = v;
            RenderPaceLines();
        }));
        stack.Children.Add(_paceLines);
        var paceLabel = Ui.T($"Starting guess: {s.PercentPerFiveHourWindow:0}%", Theme.MutedBrush, 12);
        stack.Children.Add(paceLabel);
        var slider = new Slider
        {
            Minimum = PacingPolicy.MinPercentPerWindow,
            Maximum = PacingPolicy.MaxPercentPerWindow,
            Value = s.PercentPerFiveHourWindow,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Margin = new Thickness(0, 4, 0, 2)
        };
        slider.ValueChanged += (_, e) =>
        {
            s.PercentPerFiveHourWindow = e.NewValue;
            paceLabel.Text = $"Starting guess: {s.PercentPerFiveHourWindow:0}%";
            s.RelearnPaceRates(_host.Snapshot, Now());
            RenderPaceLines();
        };
        stack.Children.Add(slider);
        stack.Children.Add(Ui.T("How much of the weekly limit one full 5-hour window uses. Learned per model from refreshes; the starting guess is used until there is data.", Theme.MutedBrush, 11));

        stack.Children.Add(Heading("App", 13));
        stack.Children.Add(Ui.Check("Start with Windows", s.StartWithWindows || StartupManager.IsEnabled(), v => { s.StartWithWindows = v; StartupManager.SetEnabled(v); }));
        stack.Children.Add(Ui.Check("Write debug log (log.txt)", s.DebugLogging, v =>
        {
            s.DebugLogging = v;
            WidgetLog.Configure(v);
            WidgetLog.Write($"debug logging {(v ? "enabled" : "disabled")}");
        }));
        var copy = Ui.Primary("Copy diagnostics", (_, _) => CopyDiagnostics());
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 8, 0, 4);
        stack.Children.Add(copy);
        stack.Children.Add(Ui.T($"Sign-in cookies are stored encrypted for this Windows user in {Paths.DataDir}. Diagnostics never include cookies or tokens.", Theme.MutedBrush, 11));

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        RenderPaceLines();
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static TextBlock Heading(string text, double size = 15)
    {
        var t = Ui.T(text, Theme.TextBrush, size, FontWeights.SemiBold);
        t.Margin = new Thickness(0, size >= 15 ? 0 : 14, 0, 4);
        return t;
    }

    /// <summary>One line per learned model, e.g. "Codex 17% · from 340% of 5-hour use".</summary>
    private void RenderPaceLines()
    {
        _paceLines.Children.Clear();
        var s = _host.Settings;
        if (!s.LearnPaceRate) return;
        foreach (var line in PaceLines(_host.Snapshot, s, Now()))
            _paceLines.Children.Add(Ui.T(line, Theme.MutedBrush, 11.5));
    }

    private static IEnumerable<string> PaceLines(UsageSnapshot snapshot, AppSettings s, long nowMs)
    {
        var present = RatioLearner.Pairs(snapshot)
            .Where(p => snapshot.Provider(p.Provider)?.MeterList.Any(m => m.Id == p.FiveId) == true)
            .Select(p => p.Key)
            .ToHashSet();
        return s.PaceEstimates(snapshot, nowMs)
            .Where(e => e.Samples > 0 || present.Contains(e.Pair))
            .Select(e => e.Samples == 0
                ? $"{e.Label}: learning (no data yet)"
                : $"{e.Label} {Percent.Round(e.Rate)}% · from {Percent.Round(e.ObservedFivePoints)}% of 5-hour use"
                    + (s.ShowRecentPaceRate ? RecentSuffix(e) : ""));
    }

    /// <summary>" · last 3 windows 15% (+2 vs blend)": the rolling 15-hour ratio beside the blended one.</summary>
    private static string RecentSuffix(PaceEstimate e)
    {
        if (e.RecentRate is not { } recent) return " · last 3 windows: no data";
        var delta = Math.Round(recent, MidpointRounding.AwayFromZero) - Math.Round(e.Rate, MidpointRounding.AwayFromZero);
        var sign = delta > 0 ? "+" : delta < 0 ? "−" : "±";
        var windows = e.RecentSamples < RatioLearner.RecentWindowCount ? $"last {e.RecentSamples} of 3 windows" : "last 3 windows";
        return $" · {windows} {Percent.Round(recent)}% ({sign}{Math.Abs(delta):0} vs blend)";
    }

    private void CopyDiagnostics()
    {
        var now = Now();
        var s = _host.Settings;
        var pace = s.PaceEstimates(_host.Snapshot, now)
            .Select(e => $"  {e.Pair}: {e.Rate:0.0}% from {e.ObservedFivePoints:0}% of 5-hour use ({e.Samples} samples)"
                + (e.RecentRate is { } r ? $"; last {e.RecentSamples} windows {r:0.0}%" : ""));
        var text = UsageDump.Format(_host.Snapshot, now)
            + $"\n\nPace: learn={s.LearnPaceRate} startingGuess={s.PercentPerFiveHourWindow:0}%\n"
            + string.Join("\n", pace) + "\n";
        try
        {
            System.Windows.Clipboard.SetText(text);
            System.Windows.MessageBox.Show(this, "Diagnostics copied", "Usage Widget");
        }
        catch (Exception e)
        {
            System.Windows.MessageBox.Show(this, $"Could not copy diagnostics: {e.Message}", "Usage Widget");
        }
    }

    public static void Show(AppHost host, Window? owner)
    {
        if (_open is { IsVisible: true })
        {
            _open.Activate();
            return;
        }
        var window = new AlertsWindow(host)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        window.Closed += (_, _) => { if (_open == window) _open = null; };
        _open = window;
        window.Show();
    }
}
