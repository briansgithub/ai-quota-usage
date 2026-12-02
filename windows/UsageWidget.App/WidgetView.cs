using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Draws <see cref="WidgetRows"/> the way the Android home-screen widget does: group and software
/// headings, one line per bar (title, optional weekly slack, used %), a thin pace bar, a compact
/// reset caption under a run of bars, manual / plan resets, and sign-in rows. Used by the mini
/// panel and the dashboard's widget preview, so the two always match.
/// </summary>
internal static class WidgetView
{
    private const double Indent = 8;

    public static void Render(Panel target, IReadOnlyList<WidgetRow> rows, long nowMs, bool inlineSlack, Action<ProviderId> onSignIn)
    {
        foreach (var row in rows)
        {
            var element = row switch
            {
                WidgetRow.Heading h => Heading(h),
                WidgetRow.Meter m => MeterRow(m, nowMs, inlineSlack),
                WidgetRow.Reset r => ResetCaption(r, nowMs),
                WidgetRow.Manual m => Indented(Ui.T(m.Text, Theme.MutedBrush, 11), m.Indented),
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

    private static FrameworkElement Heading(WidgetRow.Heading h)
    {
        var text = Ui.T(h.Title, Theme.BrightBrush, h.Software ? 12 : 15, FontWeights.Bold);
        text.Padding = new Thickness(0, h.Software ? 1 : 4, 0, 0);
        return text;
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
            var slack = SlackLabel(inlineValue);
            slack.Margin = new Thickness(6, 0, 8, 0);
            slack.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(slack, Dock.Right);
            line.Children.Add(slack);
        }
        var title = Ui.T(row.Title, Theme.TextBrush, 13, wrap: TextWrapping.NoWrap);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(title);
        col.Children.Add(line);

        var used = meter.UsedPercent ?? meter.DisplayUsedPercent ?? 0.0;
        var expected = meter.IsCapBar ? null : PaceWindows.ExpectedUsedPercent(meter, nowMs);
        var bar = Ui.UsageBar(used, height: 7, expectedUsedPercent: expected, capBar: meter.IsCapBar,
            shortWindow: !meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short);
        bar.Margin = new Thickness(0, 2, 0, 0);
        col.Children.Add(bar);
        if (row.SlackMs is { } belowValue && !inlineSlack)
        {
            var slack = SlackLabel(belowValue);
            slack.Margin = new Thickness(0, 2, 0, 0);
            col.Children.Add(slack);
        }
        return Indented(col, row.Indented);
    }

    private static TextBlock SlackLabel(long slackMs)
    {
        var label = slackMs < 0 ? "short" : "slack";
        var brush = slackMs <= PacingPolicy.CriticalSlackMs ? Theme.ImminentBrush
            : slackMs <= PacingPolicy.TightSlackMs ? Theme.AmberBrush
            : Theme.MutedBrush;
        return Ui.T($"{NyTime.FormatDuration(slackMs)} {label}", brush, 11, wrap: TextWrapping.NoWrap);
    }

    private static FrameworkElement ResetCaption(WidgetRow.Reset row, long nowMs)
    {
        var urgency = ResetEmphasis.Of(row.At, nowMs);
        var time = NyTime.FormatResetTime(row.At);
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Segoe UI") };
        tb.Inlines.Add(new Run(row.Label is { } label ? $"{label} {time}" : time) { Foreground = Theme.MutedBrush, FontSize = 11 });
        tb.Inlines.Add(new Run($"  {NyTime.FormatResetRelative(row.At, nowMs)}")
        {
            Foreground = Theme.ResetBrush(urgency),
            FontSize = urgency == ResetUrgency.Imminent ? 12 : 11,
            FontWeight = urgency == ResetUrgency.Relaxed ? FontWeights.Normal : FontWeights.Bold
        });
        return Indented(tb, row.Indented);
    }

    private static FrameworkElement SignInRow(WidgetRow.SignIn row, Action<ProviderId> onSignIn)
    {
        var border = new Border
        {
            Background = Theme.SurfaceBrush,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Cursor = Cursors.Hand,
            Child = Ui.T($"{row.Title} · Sign in", Theme.BarWarnBrush, 12),
            ToolTip = $"Sign in to {row.Title}"
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onSignIn(row.Provider);
        };
        return border;
    }
}
