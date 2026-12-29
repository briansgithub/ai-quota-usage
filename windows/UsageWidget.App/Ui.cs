using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using UsageWidget;
using Forms = System.Windows.Forms;

namespace UsageWidget.App;

internal static class Ui
{
    public static TextBlock T(string text, Brush? brush = null, double size = 12, FontWeight? weight = null, TextWrapping wrap = TextWrapping.Wrap) =>
        new()
        {
            Text = text,
            Foreground = brush ?? Theme.TextBrush,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap,
            FontFamily = new FontFamily("Segoe UI")
        };

    public static Button Primary(string label, RoutedEventHandler click)
    {
        var b = new Button
        {
            Content = label,
            Background = Theme.BarBrush,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 6, 12, 6),
            Cursor = Cursors.Hand
        };
        b.Click += click;
        return b;
    }

    public static Button Ghost(string label, RoutedEventHandler click)
    {
        var b = new Button
        {
            Content = label,
            Background = Brushes.Transparent,
            Foreground = Theme.TextBrush,
            BorderBrush = Theme.OutlineBrush,
            Padding = new Thickness(10, 4, 10, 4),
            Cursor = Cursors.Hand
        };
        b.Click += click;
        return b;
    }

    public static Button GlyphButton(string glyph, string tip, Action click, double width = 32)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = Theme.MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = "glyph"
        };
        var button = new Button
        {
            Width = width,
            Height = MiniChrome.CaptionHeight,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Content = icon,
            Focusable = false
        };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        button.MouseEnter += (_, _) => button.Background = Theme.CaptionHoverBrush;
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    public static CheckBox Check(string label, bool isChecked, Action<bool> onChange)
    {
        var box = new CheckBox { Content = label, IsChecked = isChecked, Foreground = Theme.TextBrush, Margin = new Thickness(0, 4, 0, 4) };
        box.Checked += (_, _) => onChange(true);
        box.Unchecked += (_, _) => onChange(false);
        return box;
    }

    /// <param name="shortWindow">5-hour style window: pace colors reversed (<see cref="UsedGradient.ShortFill"/>).</param>
    public static FrameworkElement UsageBar(double usedPercent, double height = 8, double? expectedUsedPercent = null, bool capBar = false, bool shortWindow = false)
    {
        var clamped = Math.Clamp(usedPercent, 0.0, 100.0);
        var rgb = capBar ? UsedGradient.CapFill(clamped)
            : shortWindow ? UsedGradient.ShortFill(clamped, expectedUsedPercent)
            : UsedGradient.Fill(clamped, expectedUsedPercent);
        var fill = new Rectangle
        {
            Fill = Theme.Rgb(rgb),
            Stroke = Theme.Rgb(UsedGradient.OutlineOf(rgb)),
            StrokeThickness = height >= 6 ? 1 : 0.6,
            Height = height,
            RadiusX = Math.Max(1, height / 2),
            RadiusY = Math.Max(1, height / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 0,
            Visibility = clamped > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        var track = new Grid { Height = height };
        track.Children.Add(new Border { Background = Theme.TrackBrush, CornerRadius = new CornerRadius(Math.Max(1, height / 2)) });
        track.Children.Add(fill);
        Rectangle? tick = null;
        if (!capBar && expectedUsedPercent is { } exp)
        {
            tick = new Rectangle
            {
                Fill = Theme.BrightBrush,
                Stroke = Theme.ChromeBrush,
                StrokeThickness = 0.6,
                Width = 2,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            track.Children.Add(tick);
        }
        track.SizeChanged += (_, _) =>
        {
            var w = track.ActualWidth;
            fill.Width = clamped > 0 ? Math.Max(0, w * clamped / 100.0) : 0;
            if (tick is not null && expectedUsedPercent is { } expected)
            {
                var x = w * Math.Clamp(expected, 0, 100) / 100.0;
                tick.Margin = new Thickness(Math.Clamp(x - 1, 0, Math.Max(0, w - 2)), 0, 0, 0);
            }
        };
        return track;
    }

    public static MenuItem Menu(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    public static string LastUpdated(long fetchedAt) =>
        fetchedAt <= 0 ? "Last updated —" : $"Last updated {NyTimeAgo.Format(fetchedAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())}";
}

/// <summary>
/// Small indeterminate ring that spins on its own (the WPF counterpart of the Android widget's
/// <c>CircularProgressIndicator</c>). The animation only runs while the control is visible.
/// </summary>
internal sealed class Spinner : Grid
{
    private readonly RotateTransform _rotate = new();
    private bool _spinning;

    public Spinner(double size = 14, Brush? brush = null, double thickness = 1.6)
    {
        Width = size;
        Height = size;
        IsHitTestVisible = false;
        var r = (size - thickness) / 2;
        var c = size / 2;
        // A 270° arc: open ring, so the rotation reads as motion.
        var figure = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
        figure.Segments.Add(new ArcSegment(new Point(c - r, c), new Size(r, r), 0, true, SweepDirection.Clockwise, true));
        Children.Add(new Path
        {
            Data = new PathGeometry(new[] { figure }),
            Stroke = brush ?? Theme.MutedBrush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _rotate
        });
        IsVisibleChanged += (_, _) => Sync();
        Loaded += (_, _) => Sync();
    }

    private void Sync()
    {
        var spin = IsVisible;
        if (spin == _spinning) return;
        _spinning = spin;
        _rotate.BeginAnimation(RotateTransform.AngleProperty, spin
            ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }
}

/// <summary>Windows 11-style caption buttons (min / max-restore / close) using Segoe MDL2 glyphs.</summary>
internal sealed class CaptionBar : StackPanel
{
    private const string GlyphMin = "\uE921";
    private const string GlyphMax = "\uE922";
    private const string GlyphRestore = "\uE923";
    private const string GlyphClose = "\uE8BB";
    private readonly Button _max;

    public event Action? Minimize;
    public event Action? Maximize;
    public event Action? CloseApp;

    public CaptionBar()
    {
        Orientation = Orientation.Horizontal;
        Height = 32;
        Background = Brushes.Transparent;
        IsHitTestVisible = true;
        Children.Add(CaptionButton(GlyphMin, "Minimize", Theme.CaptionHoverBrush, Theme.TextBrush, () => Minimize?.Invoke()));
        _max = CaptionButton(GlyphMax, "Maximize", Theme.CaptionHoverBrush, Theme.TextBrush, () => Maximize?.Invoke());
        Children.Add(_max);
        Children.Add(CaptionButton(GlyphClose, "Close to tray", Theme.CloseHoverBrush, Brushes.White, () => CloseApp?.Invoke()));
    }

    public void SetRestorable(bool restorable)
    {
        if (_max.Content is TextBlock glyph)
            glyph.Text = restorable ? GlyphRestore : GlyphMax;
        _max.ToolTip = restorable ? "Restore" : "Maximize";
    }

    private static Button CaptionButton(string glyph, string tip, Brush hoverBg, Brush hoverFg, Action click)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Foreground = Theme.TextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var button = new Button
        {
            Width = MiniChrome.CaptionButtonWidth,
            Height = MiniChrome.CaptionHeight,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Arrow,
            ToolTip = tip,
            Content = icon,
            Focusable = false
        };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        button.MouseEnter += (_, _) =>
        {
            button.Background = hoverBg;
            icon.Foreground = hoverFg;
        };
        button.MouseLeave += (_, _) =>
        {
            button.Background = Brushes.Transparent;
            icon.Foreground = Theme.TextBrush;
        };
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }
}

internal sealed class MiniPanelWindow : Window
{
    private static readonly Brush GroupOnBgBrush = CreateFrozenBrush(Color.FromRgb(0x1E, 0x3A, 0x52));
    private static readonly Brush GroupOnBorderBrush = CreateFrozenBrush(Color.FromArgb(0x4D, 0x6E, 0xA8, 0xD8));
    private static readonly Geometry GroupByLimitGeometry = CreateFrozenGeometry(
        "M 5,5.5 H 12.5 V 7.5 H 5 Z M 5,8.5 H 12.5 V 10.5 H 5 Z M 5,13.5 H 19 V 15.5 H 5 Z M 5,16.5 H 19 V 18.5 H 5 Z");

    private readonly AppHost _host;
    private readonly StackPanel _body;
    private readonly TextBlock _title;
    private readonly Button _groupByLimit;
    private readonly Border _groupByLimitBadge;
    private readonly System.Windows.Shapes.Path _groupByLimitPath;
    private readonly Button _refresh;
    private readonly FrameworkElement _spinner;
    private readonly CaptionBar _caption = new();
    private readonly MenuItem _keepOnTop;
    private readonly Grid _titleStrip;
    private readonly Grid _inner;
    private readonly ScaleTransform _scaleTx = new(1, 1);
    private readonly CaptionGestureTracker _gestures = new();
    private readonly Button _pinButton;
    private readonly TextBlock _feedback;
    private readonly DispatcherTimer _feedbackHide = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private bool _applyingPlacement;
    private bool _captionLive;
    private bool _relayouting;
    private double _currentScale = 1;
    private IReadOnlyList<WidgetRow>? _boundRows;
    private double _baseContentHeight;
    private int _logoCount;
    private long _boundNowMs;

    public MiniPanelWindow(AppHost host)
    {
        _host = host;
        Title = "Usage";
        Icon = AppBranding.ImageSource;
        MinWidth = MiniChrome.MinWidth;
        MinHeight = MiniChrome.MinHeight;
        Width = host.Settings.MiniWidth > 0 ? host.Settings.MiniWidth : MiniChrome.DefaultWidth;
        Height = host.Settings.MiniHeight > 0 ? host.Settings.MiniHeight : MiniChrome.DefaultHeight;
        SizeToContent = SizeToContent.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        Topmost = host.Settings.AlwaysOnTop;
        Left = host.Settings.MiniLeft;
        Top = host.Settings.MiniTop;

        var chrome = new Border
        {
            Background = Theme.ChromeBrush,
            CornerRadius = new CornerRadius(12),
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
        _inner = new Grid
        {
            Background = Brushes.Transparent,
            LayoutTransform = _scaleTx,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        _inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MiniChrome.CaptionHeight) });
        _inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _titleStrip = new Grid { Background = Theme.SurfaceBrush };
        _pinButton = Ui.GlyphButton("\uE840", "Always on top", () => ToggleAlwaysOnTop("pin-button"), MiniChrome.PinWidth);
        _pinButton.HorizontalAlignment = HorizontalAlignment.Left;
        _pinButton.VerticalAlignment = VerticalAlignment.Center;
        // "Quota used", or "Refreshing…" while a refresh runs (Android 1.7.16 widget header).
        var titleLabel = _title = Ui.T("Quota used", Theme.TextBrush, 13, FontWeights.SemiBold, wrap: TextWrapping.NoWrap);
        titleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        titleLabel.VerticalAlignment = VerticalAlignment.Center;
        titleLabel.Margin = new Thickness(MiniChrome.PinWidth, 0, MiniChrome.CaptionButtonsWidth + MiniChrome.HeaderActionsWidth, 0);
        titleLabel.IsHitTestVisible = false;
        _feedback = Ui.T("", Theme.BrightBrush, 11, FontWeights.SemiBold);
        _feedback.HorizontalAlignment = HorizontalAlignment.Center;
        _feedback.VerticalAlignment = VerticalAlignment.Center;
        _feedback.IsHitTestVisible = false;
        _feedback.Opacity = 0;

        _groupByLimitPath = new System.Windows.Shapes.Path
        {
            Data = GroupByLimitGeometry,
            Fill = Theme.MutedBrush
        };
        var groupCanvas = new Canvas { Width = 24, Height = 24 };
        groupCanvas.Children.Add(_groupByLimitPath);
        _groupByLimitBadge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Viewbox
            {
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                Child = groupCanvas
            }
        };
        _groupByLimit = CreateHeaderIconButton(_groupByLimitBadge, "Group by limit length: Off", ToggleGroupByLimit, MiniChrome.HeaderActionWidth);

        _refresh = Ui.GlyphButton("\uE72C", "Refresh now", () => _ = _host.RefreshNow(), MiniChrome.HeaderActionWidth);
        var spinner = new Spinner(13);
        _spinner = new Border
        {
            Width = MiniChrome.HeaderActionWidth,
            Height = MiniChrome.CaptionHeight,
            Background = Brushes.Transparent,
            ToolTip = "Refreshing usage",
            Child = spinner,
            Visibility = Visibility.Collapsed
        };
        spinner.HorizontalAlignment = HorizontalAlignment.Center;
        spinner.VerticalAlignment = VerticalAlignment.Center;
        var gear = Ui.GlyphButton("\uE713", "Widget settings", () => _host.OpenWidgetSettings(), MiniChrome.HeaderActionWidth);
        _refresh.Height = MiniChrome.CaptionHeight;
        gear.Height = MiniChrome.CaptionHeight;
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, MiniChrome.CaptionButtonsWidth, 0)
        };
        actions.Children.Add(_groupByLimit);
        actions.Children.Add(_refresh);
        actions.Children.Add(_spinner);
        actions.Children.Add(gear);

        _caption.Opacity = 0;
        _caption.IsHitTestVisible = false;
        _caption.HorizontalAlignment = HorizontalAlignment.Right;
        _caption.VerticalAlignment = VerticalAlignment.Center;
        _caption.Minimize += () => _host.HideMiniToTray();
        _caption.Maximize += () => _host.ToggleExpandedFromMini();
        _caption.CloseApp += () => _host.HideMiniToTray();
        _titleStrip.Children.Add(titleLabel);
        _titleStrip.Children.Add(_pinButton);
        _titleStrip.Children.Add(_feedback);
        _titleStrip.Children.Add(actions);
        _titleStrip.Children.Add(_caption);
        _keepOnTop = new MenuItem { Header = "Keep on top", IsCheckable = true, IsChecked = host.Settings.AlwaysOnTop };
        _keepOnTop.Click += (_, _) => _host.SetAlwaysOnTop(_keepOnTop.IsChecked == true);
        var widgetSettings = new MenuItem { Header = "Widget settings" };
        widgetSettings.Click += (_, _) => _host.OpenWidgetSettings();
        var usageGraph = new MenuItem { Header = "Usage graph" };
        usageGraph.Click += (_, _) => _host.OpenUsageHistory();
        var panelMenu = new ContextMenu { Items = { _keepOnTop, usageGraph, widgetSettings } };
        _titleStrip.ContextMenu = panelMenu;
        chrome.ContextMenu = panelMenu;
        PreviewMouseLeftButtonDown += StripDown;
        PreviewMouseMove += StripMove;
        PreviewMouseLeftButtonUp += StripUp;

        _body = new StackPanel { Margin = new Thickness(10, 6, 10, 8) };

        Grid.SetRow(_titleStrip, 0);
        Grid.SetRow(_body, 1);
        _inner.Children.Add(_titleStrip);
        _inner.Children.Add(_body);
        chrome.Child = _inner;
        chrome.MouseEnter += (_, _) => FadeCaption(true);
        chrome.MouseLeave += (_, _) => FadeCaption(false);
        Content = chrome;
        _feedbackHide.Tick += (_, _) =>
        {
            _feedbackHide.Stop();
            _feedback.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
            _titleStrip.Background = Theme.SurfaceBrush;
        };
        SyncKeepOnTop(host.Settings.AlwaysOnTop);
        SyncGroupByLimit(host.Settings.GroupByLimit);

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeWindow.EnableThickFrame(hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            ApplyClampedPlacement();
            Relayout();
        };
        LocationChanged += (_, _) => PersistPlacement();
        SizeChanged += (_, _) =>
        {
            Relayout();
            PersistPlacement();
        };
        Closing += (_, e) =>
        {
            if (_host.IsExiting) return;
            e.Cancel = true;
            _host.HideMiniToTray();
        };
        StateChanged += (_, _) =>
        {
            if (_host.IsExiting) return;
            if (WindowState == WindowState.Minimized)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_host.IsExiting) return;
                    _host.HideMiniToTray();
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                });
            }
        };
    }

    public void SetExpanded(bool expanded) => _caption.SetRestorable(expanded);

    public void SyncKeepOnTop(bool value)
    {
        Topmost = value;
        if (_keepOnTop.IsChecked != value) _keepOnTop.IsChecked = value;
        if (_pinButton.Content is TextBlock glyph)
        {
            glyph.Foreground = value ? Theme.BrightBrush : Theme.MutedBrush;
            glyph.Opacity = value ? 1 : 0.55;
        }
        _pinButton.ToolTip = value ? "Always on top: On" : "Always on top: Off";
        WidgetLog.Write($"sync keep-on-top value={value} window.Topmost={Topmost}");
    }

    private void FadeCaption(bool show)
    {
        _captionLive = show;
        _caption.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(150)));
        _caption.IsHitTestVisible = show;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeWindow.WmNcLButtonDown)
            WidgetLog.Write($"WM_NCLBUTTONDOWN ht={wParam.ToInt32()} (click landed in non-client)");
        if (msg == NativeWindow.WmLButtonDown)
            WidgetLog.Write("WM_LBUTTONDOWN (click landed in client)");
        if (msg == NativeWindow.WmNcCalcSize && wParam != IntPtr.Zero)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == NativeWindow.WmNcHitTest)
        {
            var local = PointFromScreen(NativeWindow.ScreenPoint(lParam));
            handled = true;
            return (IntPtr)NativeWindow.ToHt(MiniChrome.Hit(local.X, local.Y, ActualWidth, ActualHeight, _captionLive, _currentScale));
        }
        if (msg == NativeWindow.WmGetMinMaxInfo)
        {
            NativeWindow.ApplyMinMax(lParam, this, NativeWindow.WorkAreaDip(this));
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == NativeWindow.WmSysCommand && (wParam.ToInt64() & 0xFFF0) == NativeWindow.ScMinimize)
        {
            handled = true;
            if (!_host.IsExiting) _host.HideMiniToTray();
            return IntPtr.Zero;
        }
        if (msg == NativeWindow.WmExitSizeMove)
            ApplyClampedPlacement();
        return IntPtr.Zero;
    }

    private void ShowTitleMenu()
    {
        _keepOnTop.IsChecked = _host.Settings.AlwaysOnTop;
        var menu = _titleStrip.ContextMenu;
        if (menu is null) return;
        menu.PlacementTarget = _titleStrip;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ApplyClampedPlacement()
    {
        if (_applyingPlacement) return;
        _applyingPlacement = true;
        try
        {
            var clamped = MiniChrome.Clamp(new MiniRect(Left, Top, Width, Height), NativeWindow.WorkAreaDip(this));
            Width = clamped.Width;
            Height = clamped.Height;
            Left = clamped.Left;
            Top = clamped.Top;
        }
        finally { _applyingPlacement = false; }
        PersistPlacement();
    }

    private void PersistPlacement()
    {
        if (_applyingPlacement) return;
        _host.Settings.SaveMiniPlacement(new MiniRect(Left, Top, Width, Height));
    }

    /// <summary>
    /// Re-draw the quota rows so elements only shrink to prevent overflow, and grow (primarily
    /// square brand logos) to fill available whitespace.
    /// </summary>
    private void Relayout()
    {
        if (_relayouting) return;
        _relayouting = true;
        try
        {
            var width = ActualWidth > 0 ? ActualWidth : Width;
            var height = ActualHeight > 0 ? ActualHeight : Height;
            if (width <= 0 || height <= 0) return;

            if (_boundRows is null || _baseContentHeight <= 0)
            {
                _currentScale = 1;
                var emptyLayout = MiniChrome.LayoutSize(width, height, _currentScale);
                _scaleTx.ScaleX = 1;
                _scaleTx.ScaleY = 1;
                _inner.Width = emptyLayout.Width;
                _inner.Height = emptyLayout.Height;
                return;
            }

            var fit = MiniChrome.ComputeFit(width, height, _baseContentHeight, _logoCount);
            RenderBody(_boundRows, fit.BrandIconSize);
            var targetLayoutWidth = width / Math.Max(fit.Scale, 1e-6);
            var actualContentHeight = MiniChrome.ContentHeight(MeasureBodyAndFooter(targetLayoutWidth));
            var scale = fit.Scale;
            if (actualContentHeight > 0 && actualContentHeight * scale > height)
                scale = height / actualContentHeight;
            _currentScale = scale;
            var layout = MiniChrome.LayoutSize(width, height, _currentScale);
            _scaleTx.ScaleX = _currentScale;
            _scaleTx.ScaleY = _currentScale;
            _inner.Width = layout.Width;
            _inner.Height = layout.Height;
        }
        finally { _relayouting = false; }
    }

    private void RenderBody(IReadOnlyList<WidgetRow> rows, double brandIconSize)
    {
        _body.Children.Clear();
        WidgetView.Render(_body, rows, _boundNowMs, inlineSlack: Width >= 250, _host.OpenSignIn, brandIconSize);
    }

    /// <summary>
    /// Natural height of the card stack + footer actions at <paramref name="innerWidth"/>,
    /// excluding the caption (added by <see cref="MiniChrome.ContentHeight"/>).
    /// Always measured at the design width so scale cannot oscillate.
    /// </summary>
    private double MeasureBodyAndFooter(double innerWidth)
    {
        var bodyAvail = Math.Max(1, innerWidth - _body.Margin.Left - _body.Margin.Right);
        _body.Measure(new Size(bodyAvail, double.PositiveInfinity));
        return _body.DesiredSize.Height + _body.Margin.Top + _body.Margin.Bottom;
    }

    private (double ThX, double ThY, int DoubleMs, double DoubleX, double DoubleY) GestureParams()
    {
        var thX = SystemParameters.MinimumHorizontalDragDistance;
        var thY = SystemParameters.MinimumVerticalDragDistance;
        var doubleMs = Forms.SystemInformation.DoubleClickTime;
        var slop = Forms.SystemInformation.DoubleClickSize;
        var src = PresentationSource.FromVisual(this);
        var toDip = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var dip = toDip.Transform(new Point(slop.Width, slop.Height));
        return (thX, thY, doubleMs, Math.Max(1, dip.X), Math.Max(1, dip.Y));
    }

    private MiniHit HitAt(Point windowPoint) =>
        MiniChrome.Hit(windowPoint.X, windowPoint.Y, ActualWidth, ActualHeight, _captionLive, _currentScale);

    private bool OnCaption(Point windowPoint) => HitAt(windowPoint) == MiniHit.Caption;

    private static bool IsChromeButton(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Button) return true;
        }
        return false;
    }

    private void StripDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var p = e.GetPosition(this);
        var hit = HitAt(p);
        var onButton = IsChromeButton(e.OriginalSource);
        WidgetLog.Write($"strip down pos={p.X:0.0},{p.Y:0.0} hit={hit} scale={_currentScale:0.00} captionLive={_captionLive} button={onButton} clickCount={e.ClickCount} src={e.OriginalSource?.GetType().Name}");
        if (onButton)
        {
            _gestures.Cancel();
            return;
        }
        var gp = GestureParams();
        _gestures.Down(p.X, p.Y, Environment.TickCount64, hit == MiniHit.Caption, e.ClickCount, gp.DoubleMs, gp.DoubleX, gp.DoubleY);
        if (_gestures.IsArmed)
            CaptureMouse();
    }

    private void StripMove(object sender, MouseEventArgs e)
    {
        if (!_gestures.IsArmed || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        var gp = GestureParams();
        var gesture = _gestures.Move(p.X, p.Y, gp.ThX, gp.ThY);
        if (gesture != CaptionGesture.DragStart) return;
        WidgetLog.Write($"strip drag-start pos={p.X:0.0},{p.Y:0.0} threshold={gp.ThX:0.0},{gp.ThY:0.0}");
        if (IsMouseCaptured) ReleaseMouseCapture();
        try { DragMove(); }
        catch (InvalidOperationException) { /* mouse not down */ }
        _gestures.Up(p.X, p.Y, Environment.TickCount64, gp.ThX, gp.ThY);
    }

    private void StripUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var p = e.GetPosition(this);
        var gp = GestureParams();
        var armed = _gestures.IsArmed;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var gesture = armed ? _gestures.Up(p.X, p.Y, Environment.TickCount64, gp.ThX, gp.ThY) : CaptionGesture.None;
        WidgetLog.Write($"strip up pos={p.X:0.0},{p.Y:0.0} armed={armed} gesture={gesture} topmost={Topmost}");
        if (gesture == CaptionGesture.Click)
            ToggleAlwaysOnTop("title-click");
    }

    private void ToggleAlwaysOnTop(string reason)
    {
        var next = !_host.Settings.AlwaysOnTop;
        WidgetLog.Write($"toggle always-on-top reason={reason} {_host.Settings.AlwaysOnTop} -> {next}");
        _host.SetAlwaysOnTop(next);
        ShowOnTopFeedback();
    }

    private void ShowOnTopFeedback()
    {
        var on = _host.Settings.AlwaysOnTop;
        SyncKeepOnTop(on);
        _feedback.Text = on ? "Always on top: On" : "Always on top: Off";
        _feedback.BeginAnimation(OpacityProperty, null);
        _feedback.Opacity = 1;
        _titleStrip.Background = on ? Theme.CaptionHoverBrush : Theme.SurfaceBrush;
        _feedbackHide.Stop();
        _feedbackHide.Start();
        WidgetLog.Write($"feedback shown alwaysOnTop={on} window.Topmost={Topmost}");
    }

    private void ToggleGroupByLimit()
    {
        var next = !_host.Settings.GroupByLimit;
        WidgetLog.Write($"toggle group-by-limit {_host.Settings.GroupByLimit} -> {next}");
        _host.Settings.GroupByLimit = next;
    }

    private void SyncGroupByLimit(bool on)
    {
        _groupByLimitBadge.Background = on ? GroupOnBgBrush : Brushes.Transparent;
        _groupByLimitBadge.BorderBrush = on ? GroupOnBorderBrush : Brushes.Transparent;
        _groupByLimitPath.Fill = on ? Theme.BarBrush : Theme.MutedBrush;
        var tip = on ? "Group by limit length: On" : "Group by limit length: Off";
        _groupByLimit.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(_groupByLimit, tip);
    }

    private static Button CreateHeaderIconButton(UIElement content, string tip, Action click, double width)
    {
        var button = new Button
        {
            Width = width,
            Height = MiniChrome.CaptionHeight,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Content = content,
            Focusable = false
        };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        button.MouseEnter += (_, _) => button.Background = Theme.CaptionHoverBrush;
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }

    public void Bind(UsageSnapshot snapshot, long nowMs, bool refreshing)
    {
        if (Topmost != _host.Settings.AlwaysOnTop)
            Topmost = _host.Settings.AlwaysOnTop;
        SyncGroupByLimit(_host.Settings.GroupByLimit);
        _title.Text = refreshing ? "Refreshing…" : "Quota used";
        _refresh.Visibility = refreshing ? Visibility.Collapsed : Visibility.Visible;
        _spinner.Visibility = refreshing ? Visibility.Visible : Visibility.Collapsed;
        // Same rows as the Android widget: quota bars, compact resets with credits, weekly slack. Stale
        // sections show "~NN%" in amber instead of a banner.
        _boundNowMs = nowMs;
        _boundRows = WidgetRows.For(snapshot, _host.Settings.WidgetDisplayValue(), _host.Settings.PaceRatesValue(), nowMs);
        _logoCount = _boundRows.Count(r => r is WidgetRow.Heading { Section: not null });
        RenderBody(_boundRows, MiniChrome.DesignIconSize);
        _baseContentHeight = MiniChrome.ContentHeight(MeasureBodyAndFooter(MiniChrome.DefaultWidth));
        Relayout();
    }
}
