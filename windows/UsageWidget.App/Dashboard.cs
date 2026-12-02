using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// One page, like the Android app since 1.7.5: widget settings and accounts first, then a live
/// preview of the mini panel built from the same rows (<see cref="WidgetRows"/>), so every
/// visibility, order, usage-left and group-by-limit setting shows here exactly as on the panel.
/// Notifications and pacing settings live in <see cref="AlertsWindow"/>.
/// </summary>
internal sealed class DashboardWindow : Window
{
    private readonly AppHost _host;
    private readonly DisplaySettingsPanel _display;
    private readonly StackPanel _accounts = new();
    private readonly StackPanel _status = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _preview = new();
    private readonly ScrollViewer _scroll;
    private string? _accountsKey;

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
            _host.ExitApp();
        };
        StateChanged += (_, _) =>
        {
            if (_host.IsExiting) return;
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
                _host.HideDashboardToTray();
            }
        };

        var root = new DockPanel { Margin = new Thickness(16, 16, 8, 8) };
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 8, 8) };
        // Refresh, then Alerts and diagnostics at the far right (same order as the Android app bar).
        var alerts = Ui.GlyphButton("", "Alerts and diagnostics", () => AlertsWindow.Show(_host, this), 36);
        alerts.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(alerts, Dock.Right);
        header.Children.Add(alerts);
        var refresh = Ui.Primary("Refresh", (_, _) => _ = _host.RefreshNow());
        refresh.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        header.Children.Add(Ui.T("Usage", Theme.TextBrush, 22, FontWeights.SemiBold));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        _display = new DisplaySettingsPanel(host);
        var card = new StackPanel();
        card.Children.Add(Ui.T("Widget settings", Theme.TextBrush, 20, FontWeights.SemiBold));
        _display.Margin = new Thickness(0, 12, 0, 0);
        card.Children.Add(_display);
        _accounts.Margin = new Thickness(0, 16, 0, 0);
        card.Children.Add(_accounts);
        var alertsLink = Ui.Ghost("Alerts and diagnostics", (_, _) => AlertsWindow.Show(_host, this));
        alertsLink.HorizontalAlignment = HorizontalAlignment.Left;
        alertsLink.Margin = new Thickness(0, 12, 0, 0);
        card.Children.Add(alertsLink);

        var page = new StackPanel { Margin = new Thickness(0, 0, 8, 16) };
        page.Children.Add(new Border
        {
            Background = Theme.SurfaceBrush,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16),
            Child = card
        });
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
        var footer = Ui.T("Numbers come from each site’s own usage page using your sign-in cookie. Endpoints are undocumented and can break. All times America/New_York.", Theme.MutedBrush, 11);
        footer.Margin = new Thickness(0, 12, 0, 0);
        page.Children.Add(footer);

        _scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(_scroll);
        Content = root;
    }

    /// <summary>The mini panel's gear opens this page with the settings at the top.</summary>
    public void ScrollToSettings() => _scroll.ScrollToTop();

    public void Bind(UsageSnapshot snapshot, long nextRefreshAt, long nowMs, bool refreshing)
    {
        _display.RefreshIfChanged();
        var sections = UsageSections.From(snapshot, nowMs);
        BindAccounts(sections);
        BindStatus(snapshot, sections, nextRefreshAt, nowMs, refreshing);
        _preview.Children.Clear();
        var rows = WidgetRows.For(snapshot, _host.Settings.WidgetDisplayValue(), _host.Settings.PaceRatesValue(), nowMs);
        WidgetView.Render(_preview, rows, nowMs, inlineSlack: true, _host.OpenSignIn);
    }

    public void SyncAlwaysOnTop(bool value) => _display.RefreshIfChanged();

    private void BindStatus(UsageSnapshot snapshot, IReadOnlyList<SoftwareSection> sections, long nextRefreshAt, long nowMs, bool refreshing)
    {
        _status.Children.Clear();
        var stale = sections.Where(s => s.StaleValue.IsStale).ToList();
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
        var updated = refreshing ? "Refreshing…"
            : snapshot.FetchedAtEpochMs <= 0 ? "Not updated yet"
            : $"Updated {NyTimeAgo.Format(snapshot.FetchedAtEpochMs, nowMs)} · {NyTime.FormatAbsolute(snapshot.FetchedAtEpochMs)}";
        _status.Children.Add(Ui.T(updated, Theme.MutedBrush, 12));
        if (nextRefreshAt > 0)
        {
            var countdown = Ui.T(RefreshSchedule.FormatCountdown(RefreshSchedule.RemainingMs(nextRefreshAt, nowMs)), Theme.MutedBrush, 12);
            countdown.Opacity = 0.55;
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
            var status = Ui.T(AccountStatus(section), section.Status == ProviderStatus.Ok ? Theme.MutedBrush : Theme.AmberBrush, 11.5, wrap: TextWrapping.NoWrap);
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(status);
            // e.g. Gemini asking to sign in again so its own 5-hour pool can load.
            if (section.Status == ProviderStatus.Ok && !string.IsNullOrWhiteSpace(section.Notice))
                text.Children.Add(Ui.T(section.Notice!, Theme.AmberBrush, 11.5));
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
        _ => provider.DisplayName()
    };

    private static string AccountStatus(SoftwareSection section) => section.Status switch
    {
        ProviderStatus.Ok => string.Join(" · ", new[] { "Signed in", section.Subtitle }.Where(s => !string.IsNullOrWhiteSpace(s))),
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
        return string.Join("|", d.ShowCursorOnDemand, d.ShowGrokOnDemand, d.OnlyUsageRemaining, d.KeepResetTimes, d.GroupByLimit, Settings.AlwaysOnTop,
            string.Join(",", (d.HiddenWidgetBars ?? new HashSet<string>()).OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(",", d.WidgetSectionOrder ?? Array.Empty<SoftwareSectionId>()));
    }

    public static TextBlock GroupTitle(string title) => Ui.T(title, Theme.BarBrush, 11, FontWeights.SemiBold);

    private void Rebuild()
    {
        _key = Key();
        Children.Clear();
        Children.Add(SectionHeader("ON-DEMAND SPEND", "Dollar-cap bars, in the app and on the mini panel."));
        var spend = PillRow();
        spend.Children.Add(Pill("Cursor", Settings.ShowCursorOnDemand, true, v => Settings.ShowCursorOnDemand = v));
        spend.Children.Add(Pill("Grok Bot", Settings.ShowGrokOnDemand, true, v => Settings.ShowGrokOnDemand = v));
        Children.Add(spend);

        Children.Add(SectionHeader(
            "USAGE LEFT",
            "Hide bars with weekly or monthly quota used up, and that model's 5-hour bar. On-demand bars follow their own toggle.",
            top: 10));
        var left = PillRow();
        left.Children.Add(TogglePill("Only models with usage remaining", Settings.OnlyUsageRemaining, v => Settings.OnlyUsageRemaining = v, FilterGlyph));
        if (Settings.OnlyUsageRemaining)
            left.Children.Add(TogglePill("Keep reset times", Settings.KeepResetTimes, v => Settings.KeepResetTimes = v));
        Children.Add(left);

        Children.Add(SectionHeader(
            "WIDGET LAYOUT",
            "Show long limits first, then short limits ordered from furthest behind to furthest ahead of even pace.",
            top: 10));
        var layout = PillRow();
        layout.Children.Add(TogglePill("Group by limit length", Settings.GroupByLimit, v => Settings.GroupByLimit = v));
        layout.Children.Add(TogglePill("Keep mini panel on top", Settings.AlwaysOnTop, v => _host.SetAlwaysOnTop(v)));
        Children.Add(layout);

        Children.Add(SectionHeader("WIDGET BARS", "Click a bar to show or hide it on the mini panel and tray popup. Use the arrows to reorder software.", top: 10));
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
        if (ServiceLogos.Icon(section, brush) is { } logo)
        {
            logo.Margin = new Thickness(0, 0, 8, 0);
            logo.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(logo, Dock.Left);
            row.Children.Add(logo);
        }
        var name = Ui.T(section.Title(), brush, 13, FontWeights.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);
        return row;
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
    private ToggleButton TogglePill(string label, bool isOn, Action<bool> onChange, string? onGlyph = null)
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
        return StyledPill(label, isOn, true, glyph, isOn ? "On. Click to turn off." : "Off. Click to turn on.", onChange);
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
