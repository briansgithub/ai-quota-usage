using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Draws <see cref="WidgetRows"/> the way the Android home-screen widget does: group and software
/// headings, one line per bar (title, optional weekly slack with its 5-hour window count, used %), a
/// thin pace bar, a one-line reset caption under a run of bars (<c>Wed 1 PM · 1d 15h · [1] 12/10</c>),
/// plan resets, and sign-in or notice rows. Used by the mini panel and the dashboard's widget
/// preview, so the two always match.
/// </summary>
internal static class WidgetView
{
    private const double Indent = 8;
    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji, Segoe UI");

    public static void Render(Panel target, IReadOnlyList<WidgetRow> rows, long nowMs, bool inlineSlack, Action<ProviderId> onSignIn)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var element = row switch
            {
                WidgetRow.Heading h => Heading(h, index),
                WidgetRow.Meter m => MeterRow(m, nowMs, inlineSlack),
                WidgetRow.Reset r => ResetCaption(r, nowMs),
                WidgetRow.SignIn s => SignInRow(s, onSignIn),
                WidgetRow.Message m => Ui.T(m.Text, Theme.MutedBrush, 12),
                _ => null
            };
            if (element is null) continue;
            element.Margin = new Thickness(element.Margin.Left, element.Margin.Top, element.Margin.Right, row is WidgetRow.Meter ? 3 : 5);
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
            if (ServiceLogos.BrandIcon(section, 14) is { } icon)
            {
                icon.VerticalAlignment = VerticalAlignment.Center;
                if (h.Title.Length > 0) icon.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(icon);
            }
            if (h.Title.Length > 0)
            {
                var text = Ui.T(h.Title, Theme.BrightBrush, 12, FontWeights.Bold);
                text.FontFamily = EmojiFont;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
            }
            element = row;
        }
        else
        {
            var text = Ui.T(h.Title, Theme.BrightBrush, h.Software ? 12 : 16, FontWeights.Bold);
            text.FontFamily = EmojiFont;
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

    private static FrameworkElement Indented(FrameworkElement element, bool indented)
    {
        if (indented) element.Margin = new Thickness(Indent, 0, 0, 0);
        return element;
    }

    private static FrameworkElement MeterRow(WidgetRow.Meter row, long nowMs, bool inlineSlack)
    {
        var meter = row.Value;
        var col = new StackPanel();
        var line = new DockPanel { LastChildFill = true };
        var pct = Ui.T((row.Stale ? "~" : "") + $"{meter.DisplayUsedPercent}%", row.Stale ? Theme.AmberBrush : Theme.TextBrush, 13, wrap: TextWrapping.NoWrap);
        DockPanel.SetDock(pct, Dock.Right);
        line.Children.Add(pct);
        if (row.SlackMs is { } inlineValue && inlineSlack)
        {
            var slack = SlackLabel(inlineValue, row.WindowsNeeded);
            slack.Margin = new Thickness(6, 0, 8, 0);
            slack.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(slack, Dock.Right);
            line.Children.Add(slack);
        }
        if (ServiceLogos.BrandIcon(row.Section, 15) is { } logo)
        {
            logo.Margin = new Thickness(0, 0, 6, 0);
            logo.VerticalAlignment = VerticalAlignment.Center;
            logo.ToolTip = row.Section.Title();
            DockPanel.SetDock(logo, Dock.Left);
            line.Children.Add(logo);
        }
        var title = Ui.T(row.Title, Theme.TextBrush, 13, wrap: TextWrapping.NoWrap);
        title.FontFamily = EmojiFont;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(title);
        col.Children.Add(line);

        var used = meter.UsedPercent ?? meter.DisplayUsedPercent ?? 0.0;
        var expected = row.ExpectedUsedPercent;
        var bar = Ui.UsageBar(used, height: 7, expectedUsedPercent: expected, capBar: meter.IsCapBar,
            shortWindow: !meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short);
        bar.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(bar);
        if (row.SlackMs is { } belowValue && !inlineSlack)
        {
            var slack = SlackLabel(belowValue, row.WindowsNeeded);
            slack.Margin = new Thickness(0, 2, 0, 0);
            col.Children.Add(slack);
        }
        return Indented(col, row.Indented);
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
            FontFamily = new FontFamily("Segoe UI")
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
        return Indented(tb, row.Indented);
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
