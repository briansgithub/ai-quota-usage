using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using UsageWidget;
using Forms = System.Windows.Forms;

namespace UsageWidget.App;

internal sealed class TrayGlanceWindow : Window
{
    private static readonly Brush RowHoverBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
    private const double IconSize = 16;
    private const double IconGap = 4;
    private const double RailStep = IconSize + IconGap;
    private readonly StackPanel _body = new();

    public TrayGlanceWindow()
    {
        Title = "Usage";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        var chrome = new Border
        {
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 8, 6)
        };
        chrome.Child = _body;
        Content = chrome;
        SizeChanged += (_, _) =>
        {
            if (IsVisible) PlaceIfNeeded(justShown: false);
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeWindow.EnableToolPopup(hwnd);
        };
    }

    public void Bind(GlanceModel model)
    {
        _body.Children.Clear();
        if (model.IsEmpty)
        {
            _body.Children.Add(Ui.T(model.EmptyMessage ?? "No usage data", Theme.MutedBrush, 11));
            return;
        }
        var hasAnyOther = model.Lines.Any(l => l.IsOtherPool);
        var grouped = model.Lines.Any(l => l.StatusFirst);
        var barStart = (grouped ? 10.0 : 30.0) + (hasAnyOther ? RailStep : 0);
        string? currentGroup = null;
        for (var i = 0; i < model.Lines.Count; i++)
        {
            var line = model.Lines[i];
            var newGroup = line.GroupTitle is not null && line.GroupTitle != currentGroup;
            if (newGroup)
            {
                var heading = Ui.T(line.GroupTitle!, Theme.BrightBrush, 11.5, FontWeights.SemiBold);
                heading.Margin = new Thickness(0, currentGroup is null ? 0 : 12, 0, 4);
                _body.Children.Add(heading);
                currentGroup = line.GroupTitle;
            }
            if (line.ShowBrandIcon)
            {
                var brandTop = !newGroup && i > 0 ? 3 : 0;
                var brandRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, brandTop, 0, 2)
                };
                if (ServiceLogos.BrandIcon(line.Section, IconSize) is { } brandIcon)
                {
                    brandIcon.VerticalAlignment = VerticalAlignment.Center;
                    WidgetView.AttachTooltip(brandIcon, WidgetRows.BrandTooltip(line.Section));
                    brandRow.Children.Add(brandIcon);
                }
                _body.Children.Add(brandRow);
            }

            var rootStart = 10.0;
            var metaStart = barStart - rootStart;
            var container = new StackPanel
            {
                Margin = new Thickness(rootStart, 0, 0, 4),
                MinWidth = 224 - rootStart,
                Background = Brushes.Transparent
            };
            container.MouseEnter += (_, _) => container.Background = RowHoverBrush;
            container.MouseLeave += (_, _) => container.Background = Brushes.Transparent;
            var barTip = !string.IsNullOrEmpty(line.BarTooltip)
                ? line.BarTooltip
                : line.ResetHint is { } hint ? $"{line.Label} · {hint}" : line.Label;
            WidgetView.AttachTooltip(container, barTip);

            var row = new DockPanel { LastChildFill = true };

            var pct = Ui.T($"{line.UsedPercent}%", Theme.TextBrush, 11, FontWeights.SemiBold, wrap: TextWrapping.NoWrap);
            pct.Width = 32;
            pct.TextAlignment = TextAlignment.Right;
            pct.Margin = new Thickness(5, 0, 0, 0);
            pct.VerticalAlignment = VerticalAlignment.Center;
            WidgetView.AttachTooltip(pct, barTip);
            DockPanel.SetDock(pct, Dock.Right);
            row.Children.Add(pct);

            if (!line.StatusFirst)
            {
                var statusIcon = line.ShowStatusIcon ? ServiceLogos.StatusIcon(line.StatusIcon, IconSize) : null;
                var statusSlot = MakeRailSlot(statusIcon, WidgetRows.StatusIconTooltip(line.StatusIcon));
                DockPanel.SetDock(statusSlot, Dock.Left);
                row.Children.Add(statusSlot);
            }

            if (hasAnyOther)
            {
                var otherIcon = line.IsOtherPool ? ServiceLogos.OtherModelsIcon(IconSize) : null;
                var otherSlot = MakeRailSlot(otherIcon, line.OtherTooltip);
                DockPanel.SetDock(otherSlot, Dock.Left);
                row.Children.Add(otherSlot);
            }

            var bar = Ui.UsageBar(
                line.UsedPercent,
                height: 6,
                expectedUsedPercent: line.IsCapBar ? null : line.ExpectedUsedPercent,
                capBar: line.IsCapBar,
                shortWindow: line.ShortWindow);
            bar.VerticalAlignment = VerticalAlignment.Center;
            var barHit = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(0, 4, 0, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = bar
            };
            WidgetView.AttachTooltip(barHit, barTip);
            row.Children.Add(barHit);
            container.Children.Add(row);

            var nextLine = i + 1 < model.Lines.Count ? model.Lines[i + 1] : null;
            var showReset = !string.IsNullOrEmpty(line.ResetHint)
                && !(nextLine is not null && nextLine.Section == line.Section && nextLine.GroupTitle == line.GroupTitle && nextLine.ResetHint == line.ResetHint);
            var hasTitle = !string.IsNullOrEmpty(line.DisplayTitle);
            if (hasTitle || showReset)
            {
                var metaRow = new DockPanel
                {
                    LastChildFill = true,
                    Margin = new Thickness(metaStart, 1, 0, 0)
                };
                if (showReset)
                {
                    var resetText = Ui.T(line.ResetHint!, Theme.MutedBrush, 10, wrap: TextWrapping.NoWrap);
                    resetText.TextAlignment = TextAlignment.Right;
                    resetText.Margin = new Thickness(hasTitle ? 6 : 0, 0, 0, 0);
                    WidgetView.AttachTooltip(resetText, barTip);
                    DockPanel.SetDock(resetText, Dock.Right);
                    metaRow.Children.Add(resetText);
                }
                if (hasTitle)
                {
                    var label = Ui.T(line.DisplayTitle!, Theme.MutedBrush, 10, wrap: TextWrapping.NoWrap);
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    WidgetView.AttachTooltip(label, barTip);
                    metaRow.Children.Add(label);
                }
                container.Children.Add(metaRow);
            }
            _body.Children.Add(container);
        }
        if (_body.Children.Count > 0 && _body.Children[^1] is FrameworkElement last)
            last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
    }

    private static FrameworkElement MakeRailSlot(Image? icon, string? tooltip)
    {
        if (icon is not null)
        {
            icon.Margin = new Thickness(0, 0, IconGap, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            WidgetView.AttachTooltip(icon, tooltip);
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

    private double _placedWidth;
    private double _placedHeight;
    private bool _placed;
    private bool _anchoredToIcon;
    private bool _placing;

    public MiniRect BoundsPx()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (NativeWindow.TryWindowRectPx(hwnd, out var rect)) return rect;
        return new MiniRect(Left, Top, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
    }

    /// <summary>
    /// Place on show, and again only when the measured size changes or the last
    /// placement had to fall back to the cursor because the icon rect was missing.
    /// </summary>
    public void PlaceIfNeeded(bool justShown)
    {
        if (_placing) return;
        _placing = true;
        try
        {
            UpdateLayout();
            var width = ActualWidth > 1 ? ActualWidth : 180;
            var height = ActualHeight > 1 ? ActualHeight : 48;
            var sizeChanged = !_placed
                || Math.Abs(width - _placedWidth) > 0.5
                || Math.Abs(height - _placedHeight) > 0.5;
            if (!justShown && _anchoredToIcon && !sizeChanged) return;
            if (!TryAnchor(width, height, out var placed, out var anchored)) return;
            Left = placed.Left;
            Top = placed.Top;
            _placedWidth = width;
            _placedHeight = height;
            _placed = true;
            _anchoredToIcon = anchored;
        }
        finally
        {
            _placing = false;
        }
    }

    private bool TryAnchor(double width, double height, out MiniRect placed, out bool anchored)
    {
        placed = default;
        anchored = false;
        if (TrayNotify.TryGetIconRect(out var iconPx) &&
            NativeWindow.TryMonitorFromDeviceRect(iconPx.Left, iconPx.Top, iconPx.Right, iconPx.Bottom, out var iconMon))
        {
            var icon = NativeWindow.DeviceRectToDip(iconPx.Left, iconPx.Top, iconPx.Right, iconPx.Bottom, iconMon.DpiX, iconMon.DpiY);
            var edge = TrayGlancePlacement.EdgeOfIcon(iconMon.Work, icon);
            var anchorX = icon.Left + icon.Width / 2;
            var anchorY = icon.Top + icon.Height / 2;
            if (TrayGlancePlacement.IsInsideWork(iconMon.Work, icon))
            {
                var avoid = TryOverflowFlyoutDip(iconPx, iconMon) ?? icon;
                placed = TrayGlancePlacement.PlaceOutside(width, height, iconMon.Work, avoid, anchorX, anchorY, edge);
            }
            else
            {
                var along = edge is TrayTaskbarEdge.Left or TrayTaskbarEdge.Right ? anchorY : anchorX;
                placed = TrayGlancePlacement.Place(width, height, iconMon.Work, edge, along);
            }
            anchored = true;
            return true;
        }

        var mouse = Forms.Control.MousePosition;
        if (!NativeWindow.TryMonitorFromDevicePoint(mouse.X, mouse.Y, out var cursorMon)) return false;
        var edgeFromWork = TrayGlancePlacement.EdgeFromInset(cursorMon.Bounds, cursorMon.Work);
        var scaleX = 96.0 / Math.Max(1, cursorMon.DpiX);
        var scaleY = 96.0 / Math.Max(1, cursorMon.DpiY);
        var alongCursor = edgeFromWork is TrayTaskbarEdge.Left or TrayTaskbarEdge.Right
            ? mouse.Y * scaleY
            : mouse.X * scaleX;
        placed = TrayGlancePlacement.Place(width, height, cursorMon.Work, edgeFromWork, alongCursor);
        return true;
    }

    private static MiniRect? TryOverflowFlyoutDip(TrayNotify.TrayIconRect iconPx, NativeWindow.MonitorDip mon)
    {
        var cx = iconPx.Left + (iconPx.Right - iconPx.Left) / 2;
        var cy = iconPx.Top + (iconPx.Bottom - iconPx.Top) / 2;
        if (!NativeWindow.TryRootWindowRectAtPointPx(cx, cy, out var hostPx)) return null;
        var host = NativeWindow.DeviceRectToDip(
            (int)hostPx.Left,
            (int)hostPx.Top,
            (int)(hostPx.Left + hostPx.Width),
            (int)(hostPx.Top + hostPx.Height),
            mon.DpiX,
            mon.DpiY);
        if (host.Width >= mon.Work.Width * 0.8 || host.Height >= mon.Work.Height * 0.8) return null;
        return host;
    }
}
