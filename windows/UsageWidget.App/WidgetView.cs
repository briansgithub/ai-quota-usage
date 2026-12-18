using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Draws <see cref="WidgetRows"/> the way the Android home-screen widget does: group headings
/// ("5hr Limits" / "Long Limits"), single-row bars with normalized full-color brand and status icons
/// to the left of each bar, weekly slack aligned beneath the bar, compact reset captions, and sign-in
/// rows. Used by the mini panel and the dashboard's widget preview, so the two always match.
/// </summary>
internal static class WidgetView
{
    private const double IconSize = 18;
    private const double IconGap = 6;
    private const double BarStart = IconSize + IconGap; // 24 DIP
    private const double Indent = 8;

    public static void Render(Panel target, IReadOnlyList<WidgetRow> rows, long nowMs, bool inlineSlack, Action<ProviderId> onSignIn)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var element = row switch
            {
                WidgetRow.Heading h => Heading(h, index),
                WidgetRow.Meter m => MeterRow(m, nowMs),
                WidgetRow.Reset r => ResetCaption(r, nowMs),
                WidgetRow.SignIn s => SignInRow(s, onSignIn),
                WidgetRow.Message m => Ui.T(m.Text, Theme.MutedBrush, 12),
                _ => null
            };
            if (element is null) continue;
            element.Margin = new Thickness(element.Margin.Left, element.Margin.Top, element.Margin.Right, row is WidgetRow.Meter ? 4 : 5);
            target.Children.Add(element);
        }
        if (target.Children.Count > 0 && target.Children[^1] is FrameworkElement last)
            last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
    }

    private static FrameworkElement Heading(WidgetRow.Heading h, int index)
    {
        var top = h.Software ? 2 : index > 0 ? 14 : 2;
        var label = h.AccessibilityLabel ?? h.Title;
        FrameworkElement element;
        if (h.Section is { } section)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, top, 0, 0)
            };
            if (ServiceLogos.BrandIcon(section, IconSize) is { } icon)
            {
                icon.VerticalAlignment = VerticalAlignment.Center;
                if (h.Title.Length > 0) icon.Margin = new Thickness(0, 0, IconGap, 0);
                row.Children.Add(icon);
            }
            if (h.Title.Length > 0)
            {
                var text = Ui.T(h.Title, Theme.BrightBrush, 12, FontWeights.Bold);
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
            }
            element = row;
        }
        else
        {
            var text = Ui.T(h.Title, Theme.BrightBrush, h.Software ? 12 : 14, FontWeights.Bold);
            text.Padding = new Thickness(0, top, 0, 0);
            element = text;
        }
        if (!string.IsNullOrEmpty(label))
        {
            element.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(element, label);
        }
        return element;
    }

    private static FrameworkElement MeterRow(WidgetRow.Meter row, long nowMs)
    {
        var meter = row.Value;
        var col = new StackPanel();
        var line = new DockPanel { LastChildFill = true };

        var pct = Ui.T((row.Stale ? "~" : "") + $"{meter.DisplayUsedPercent}%", row.Stale ? Theme.AmberBrush : Theme.TextBrush, 12, wrap: TextWrapping.NoWrap);
        pct.MinWidth = 32;
        pct.TextAlignment = TextAlignment.Right;
        pct.Margin = new Thickness(IconGap, 0, 0, 0);
        pct.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(pct, Dock.Right);
        line.Children.Add(pct);

        if (ServiceLogos.BrandIcon(row.Section, IconSize) is { } logo)
        {
            logo.Margin = new Thickness(0, 0, IconGap, 0);
            logo.VerticalAlignment = VerticalAlignment.Center;
            logo.ToolTip = row.Section.Title();
            DockPanel.SetDock(logo, Dock.Left);
            line.Children.Add(logo);
        }

        var hasStatus = row.StatusIcon != WidgetStatusIcon.None;
        if (hasStatus && ServiceLogos.StatusIcon(row.StatusIcon, IconSize) is { } status)
        {
            status.Margin = new Thickness(0, 0, IconGap, 0);
            status.VerticalAlignment = VerticalAlignment.Center;
            status.ToolTip = row.StatusIcon switch
            {
                WidgetStatusIcon.FiveHourActive => "5-hour session active",
                WidgetStatusIcon.FiveHourIdle => "5-hour session ready",
                WidgetStatusIcon.LongCalendar => "Long limit",
                _ => null
            };
            DockPanel.SetDock(status, Dock.Left);
            line.Children.Add(status);
        }

        if (!string.IsNullOrEmpty(row.Title))
        {
            var title = Ui.T(row.Title, Theme.TextBrush, 12, wrap: TextWrapping.NoWrap);
            title.MaxWidth = 68;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Margin = new Thickness(0, 0, IconGap, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);
            line.Children.Add(title);
        }

        var used = meter.UsedPercent ?? meter.DisplayUsedPercent ?? 0.0;
        var expected = row.ExpectedUsedPercent;
        var bar = Ui.UsageBar(used, height: 9, expectedUsedPercent: expected, capBar: meter.IsCapBar,
            shortWindow: !meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short);
        bar.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(bar);
        col.Children.Add(line);

        if (row.SlackMs is { } slackValue)
        {
            var slack = SlackLabel(slackValue, row.WindowsNeeded);
            slack.Margin = new Thickness(hasStatus ? BarStart * 2 : BarStart, 1, 0, 0);
            col.Children.Add(slack);
        }

        if (row.Indented) col.Margin = new Thickness(Indent, 0, 0, 0);
        return col;
    }

    /// <summary><c>2 windows · 12h slack</c>: orange when critical, amber when tight, muted otherwise.</summary>
    private static TextBlock SlackLabel(long slackMs, int? windowsNeeded)
    {
        var brush = slackMs <= PacingPolicy.CriticalSlackMs ? Theme.WidgetOrangeBrush
            : slackMs <= PacingPolicy.TightSlackMs ? Theme.AmberBrush
            : Theme.MutedBrush;
        return Ui.T(PacingPlanner.FormatSlackWithWindows(slackMs, windowsNeeded), brush, 11, wrap: TextWrapping.NoWrap);
    }

    /// <summary>
    /// One line, as the Android widget's reset caption: muted <c>Wed 1 PM</c>, a dim <c>·</c>, the live
    /// countdown (urgency color, bold unless more than two days out, larger when imminent, <c>due</c>
    /// once passed), then a dim <c>·</c> and any manual-reset credits, trimmed first if space is short.
    /// </summary>
    private static FrameworkElement ResetCaption(WidgetRow.Reset row, long nowMs)
    {
        var urgency = ResetEmphasis.Of(row.At, nowMs);
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = new FontFamily("Segoe UI"),
            Margin = new Thickness(row.Indented ? BarStart + Indent : BarStart, 0, 0, 0)
        };
        tb.Inlines.Add(new Run(row.Title) { Foreground = Theme.MutedBrush, FontSize = 11 });
        tb.Inlines.Add(Delimiter());
        tb.Inlines.Add(new Run(NyTime.FormatResetRelative(row.At, nowMs))
        {
            Foreground = Theme.WidgetResetBrush(urgency),
            FontSize = urgency == ResetUrgency.Imminent ? 12 : 11,
            FontWeight = urgency == ResetUrgency.Relaxed ? FontWeights.Normal : FontWeights.Bold
        });
        if (row.Credits is { } credits)
        {
            tb.Inlines.Add(Delimiter());
            tb.Inlines.Add(new Run(credits) { Foreground = Theme.MutedBrush, FontSize = 11 });
        }
        return tb;
    }

    private static Run Delimiter() =>
        new($" {WidgetRows.Delimiter} ") { Foreground = Theme.DelimiterBrush, FontSize = 11 };

    private static FrameworkElement SignInRow(WidgetRow.SignIn row, Action<ProviderId> onSignIn)
    {
        var border = new Border
        {
            Background = Theme.SurfaceBrush,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Cursor = Cursors.Hand,
            Child = Ui.T(row.Text, Theme.BarWarnBrush, 12),
            ToolTip = row.WithSuffix ? $"Sign in to {row.Title}" : "Sign in"
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onSignIn(row.Provider);
        };
        return border;
    }
}
