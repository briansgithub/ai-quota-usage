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
    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji, Segoe UI");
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
        string? currentGroup = null;
        foreach (var line in model.Lines)
        {
            if (line.GroupTitle is not null && line.GroupTitle != currentGroup)
            {
                var heading = Ui.T(line.GroupTitle, Theme.BrightBrush, 13, FontWeights.SemiBold);
                heading.FontFamily = EmojiFont;
                heading.Margin = new Thickness(0, currentGroup is null ? 0 : 12, 0, 3);
                _body.Children.Add(heading);
                currentGroup = line.GroupTitle;
            }
            var row = new DockPanel
            {
                LastChildFill = true,
                Margin = new Thickness(0, 0, 0, 3),
                MinWidth = 168,
                Background = Brushes.Transparent
            };
            row.MouseEnter += (_, _) => row.Background = RowHoverBrush;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            var tipText = line.ResetHint is { } hint ? $"{line.Label} · {hint}" : line.Label;
            row.ToolTip = new ToolTip
            {
                Content = tipText,
                Background = Theme.ChromeBrush,
                BorderBrush = Theme.OutlineBrush,
                BorderThickness = new Thickness(1),
                Foreground = Theme.TextBrush,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                Padding = new Thickness(6, 3, 6, 3),
                IsHitTestVisible = false
            };
            ToolTipService.SetInitialShowDelay(row, 100);
            ToolTipService.SetBetweenShowDelay(row, 0);
            ToolTipService.SetShowDuration(row, 30_000);
            var pct = Ui.T(line.UsedLabel, Theme.TextBrush, 11, FontWeights.SemiBold);
            DockPanel.SetDock(pct, Dock.Right);
            pct.Margin = new Thickness(8, 0, 0, 0);
            pct.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(pct);
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 2)
            };
            if (ServiceLogos.BrandIcon(line.Section, 13) is { } logo)
            {
                logo.VerticalAlignment = VerticalAlignment.Center;
                if (!string.IsNullOrEmpty(line.DisplayTitle)) logo.Margin = new Thickness(0, 0, 5, 0);
                header.Children.Add(logo);
            }
            var displayTitle = line.DisplayTitle ?? line.Label;
            if (!string.IsNullOrEmpty(displayTitle))
            {
                var label = Ui.T(displayTitle, Theme.MutedBrush, 11, wrap: TextWrapping.NoWrap);
                label.FontFamily = EmojiFont;
                label.VerticalAlignment = VerticalAlignment.Center;
                header.Children.Add(label);
            }
            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(Ui.UsageBar(
                line.UsedPercent,
                height: 4,
                expectedUsedPercent: line.IsCapBar ? null : line.ExpectedUsedPercent,
                capBar: line.IsCapBar,
                shortWindow: line.ShortWindow));
            row.Children.Add(stack);
            _body.Children.Add(row);
        }
        if (_body.Children.Count > 0 && _body.Children[^1] is FrameworkElement last)
            last.Margin = new Thickness(0);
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
