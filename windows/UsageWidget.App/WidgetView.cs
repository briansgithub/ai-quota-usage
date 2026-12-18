using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Draws <see cref="WidgetRows"/> with a symmetric two-rail icon layout (outer primary grouping rail,
/// inner secondary rail) so consecutive brand logos and status icons never repeat, full-color normalized
/// icons, 🧩 for 3rd-party/other pools, and dark contextual hover tooltips on every icon and bar.
/// Used by the mini panel and the dashboard's widget preview, so the two always match.
/// </summary>
internal static class WidgetView
{
    private const double IconSize = 18;
    private const double IconGap = 5;
    private const double RailStep = IconSize + IconGap; // 23 DIP
    private const double BarStart = RailStep * 2;       // 46 DIP
    private const double Indent = 8;

    internal static void AttachTooltip(FrameworkElement target, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        target.ToolTip = new ToolTip
        {
            Content = text,
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            Foreground = Theme.TextBrush,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            Padding = new Thickness(6, 3, 6, 3),
            IsHitTestVisible = false
        };
        ToolTipService.SetInitialShowDelay(target, 150);
        ToolTipService.SetBetweenShowDelay(target, 0);
        ToolTipService.SetShowDuration(target, 30_000);
    }

    public static void Render(Panel target, IReadOnlyList<WidgetRow> rows, long nowMs, bool inlineSlack, Action<ProviderId> onSignIn)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var prev = index > 0 ? rows[index - 1] : null;
            var element = row switch
            {
                WidgetRow.Heading h => Heading(h, index),
                WidgetRow.Meter m => MeterRow(m, prev),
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
                AttachTooltip(icon, WidgetRows.BrandTooltip(section));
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
            AttachTooltip(element, label);
            System.Windows.Automation.AutomationProperties.SetName(element, label);
        }
        return element;
    }

    private static FrameworkElement MakeRailSlot(Image? icon, string? tooltip)
    {
        if (icon is not null)
        {
            icon.Margin = new Thickness(0, 0, IconGap, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            AttachTooltip(icon, tooltip);
            return icon;
        }
        return new Border
        {
            Width = RailStep,
            Height = IconSize,
            Background = Brushes.Transparent,
            IsHitTestVisible = false
        };
    }

    private static FrameworkElement MeterRow(WidgetRow.Meter row, WidgetRow? prev)
    {
        var meter = row.Value;
        var col = new StackPanel();
        var extraTop = prev is not null and not WidgetRow.Heading && row.StatusFirst && row.ShowStatusIcon ? 4 : 0;
        if (row.Indented || extraTop > 0)
            col.Margin = new Thickness(row.Indented ? Indent : 0, extraTop, 0, 0);

        var line = new DockPanel { LastChildFill = true };

        var pct = Ui.T((row.Stale ? "~" : "") + $"{meter.DisplayUsedPercent}%", row.Stale ? Theme.AmberBrush : Theme.TextBrush, 12, wrap: TextWrapping.NoWrap);
        pct.MinWidth = 32;
        pct.TextAlignment = TextAlignment.Right;
        pct.Margin = new Thickness(IconGap, 0, 0, 0);
        pct.VerticalAlignment = VerticalAlignment.Center;
        AttachTooltip(pct, row.BarTooltip);
        DockPanel.SetDock(pct, Dock.Right);
        line.Children.Add(pct);

        var brandIcon = row.ShowBrandIcon ? ServiceLogos.BrandIcon(row.Section, IconSize) : null;
        var statusIcon = row.ShowStatusIcon ? ServiceLogos.StatusIcon(row.StatusIcon, IconSize) : null;
        var brandTip = WidgetRows.BrandTooltip(row.Section);
        var statusTip = WidgetRows.StatusIconTooltip(row.StatusIcon);

        var outerSlot = row.StatusFirst
            ? MakeRailSlot(statusIcon, statusTip)
            : MakeRailSlot(brandIcon, brandTip);
        DockPanel.SetDock(outerSlot, Dock.Left);
        line.Children.Add(outerSlot);

        var innerSlot = row.StatusFirst
            ? MakeRailSlot(brandIcon, brandTip)
            : MakeRailSlot(statusIcon, statusTip);
        DockPanel.SetDock(innerSlot, Dock.Left);
        line.Children.Add(innerSlot);

        if (row.IsOtherPool && ServiceLogos.OtherModelsIcon(IconSize) is { } otherIcon)
        {
            otherIcon.Margin = new Thickness(0, 0, IconGap, 0);
            otherIcon.VerticalAlignment = VerticalAlignment.Center;
            AttachTooltip(otherIcon, row.OtherTooltip);
            DockPanel.SetDock(otherIcon, Dock.Left);
            line.Children.Add(otherIcon);
        }

        if (!string.IsNullOrEmpty(row.Title))
        {
            var title = Ui.T(row.Title, Theme.TextBrush, 12, wrap: TextWrapping.NoWrap);
            title.MaxWidth = 64;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Margin = new Thickness(0, 0, IconGap, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            AttachTooltip(title, row.BarTooltip);
            DockPanel.SetDock(title, Dock.Left);
            line.Children.Add(title);
        }

        var used = meter.UsedPercent ?? meter.DisplayUsedPercent ?? 0.0;
        var expected = row.ExpectedUsedPercent;
        var bar = Ui.UsageBar(used, height: 9, expectedUsedPercent: expected, capBar: meter.IsCapBar,
            shortWindow: !meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short);
        bar.VerticalAlignment = VerticalAlignment.Center;
        var barHitBox = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(0, 4, 0, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = bar
        };
        AttachTooltip(barHitBox, row.BarTooltip);
        line.Children.Add(barHitBox);
        col.Children.Add(line);

        if (row.SlackMs is { } slackValue)
        {
            var slack = SlackLabel(slackValue, row.WindowsNeeded);
            slack.Margin = new Thickness(BarStart, 1, 0, 0);
            col.Children.Add(slack);
        }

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
            Child = Ui.T(row.Text, Theme.BarWarnBrush, 12)
        };
        AttachTooltip(border, row.WithSuffix ? $"Sign in to {row.Title}" : "Sign in");
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onSignIn(row.Provider);
        };
        return border;
    }
}
