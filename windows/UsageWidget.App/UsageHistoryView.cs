using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Interactive per-model usage-vs-time panel for Windows (embedded card in <see cref="DashboardWindow"/>
/// and expanded view in <see cref="UsageHistoryWindow"/>). Mirrors Android <c>UsageHistoryPanel</c>.
/// </summary>
internal sealed class UsageHistoryPanel : StackPanel
{
    private static readonly Brush PillOnBrush = Freeze(Color.FromRgb(0x1E, 0x3A, 0x52));
    private static readonly Brush ChipBgBrush = Freeze(Color.FromRgb(0x22, 0x22, 0x22));
    private static readonly Typeface UiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly AppHost _host;
    private readonly bool _showSummaryTable;
    private readonly double _chartHeight;
    private readonly Action? _onExpand;

    private readonly WrapPanel _rangeRow = new();
    private readonly WrapPanel _filterRow = new();
    private readonly Border _readoutBox;
    private readonly StackPanel _readoutStack = new();
    private readonly TextBlock _statusLine = Ui.T("", Theme.MutedBrush, 11.5);
    private readonly UsageLineChart _chart;
    private readonly Border _emptyBox;
    private readonly TextBlock _trackingHint = Ui.T("", Theme.MutedBrush, 11.5);
    private readonly DockPanel _legendHeader = new() { LastChildFill = true };
    private readonly TextBlock _showAllLink;
    private readonly WrapPanel _legendRow = new();
    private readonly Border _summaryBox;
    private readonly StackPanel _summaryRows = new();

    private UsageHistoryRange _range = UsageHistoryRange.Hours24;
    private UsageHistoryWindowFilter _filter = UsageHistoryWindowFilter.All;
    private readonly HashSet<string> _hiddenMeters = new(StringComparer.Ordinal);
    private IReadOnlyList<UsageHistorySeries> _allSeries = Array.Empty<UsageHistorySeries>();
    private IReadOnlyList<UsageHistorySeries> _visibleSeries = Array.Empty<UsageHistorySeries>();
    private UsageHistoryReadout? _readout;
    private int _shownVersion = -1;
    private long _shownBucket = -1;
    private long _lastNowMs;

    public UsageHistoryPanel(AppHost host, double chartHeight = 200, bool showSummaryTable = false, Action? onExpand = null)
    {
        _host = host;
        _chartHeight = chartHeight;
        _showSummaryTable = showSummaryTable;
        _onExpand = onExpand;

        if (_onExpand is not null)
        {
            var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
            var expand = Ui.GlyphButton("\uE740", "Open in larger window", () => _onExpand(), width: 28);
            expand.Height = 24;
            DockPanel.SetDock(expand, Dock.Right);
            header.Children.Add(expand);
            var title = DisplaySettingsPanel.GroupTitle("USAGE OVER TIME");
            title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(title);
            Children.Add(header);
        }

        // Range & window-type selector row
        var controls = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_rangeRow, Dock.Left);
        DockPanel.SetDock(_filterRow, Dock.Right);
        controls.Children.Add(_rangeRow);
        controls.Children.Add(_filterRow);
        Children.Add(controls);

        // Readout / status strip
        _statusLine.Margin = new Thickness(0, 0, 0, 6);
        Children.Add(_statusLine);

        _readoutBox = new Border
        {
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed,
            Child = _readoutStack
        };
        Children.Add(_readoutBox);

        // Chart canvas & empty placeholder
        _chart = new UsageLineChart { Height = _chartHeight, Margin = new Thickness(0, 0, 0, 6) };
        _chart.HoverChanged += OnHoverChanged;
        Children.Add(_chart);

        _emptyBox = new Border
        {
            Height = _chartHeight,
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "No usage history in this range yet.\nSamples are recorded automatically on each refresh.",
                Foreground = Theme.MutedBrush,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            }
        };
        Children.Add(_emptyBox);

        _trackingHint.Margin = new Thickness(0, 0, 0, 6);
        _trackingHint.Visibility = Visibility.Collapsed;
        Children.Add(_trackingHint);

        // Interactive legend header + chips
        _showAllLink = Ui.T("Show all", Theme.BarBrush, 11.5, FontWeights.SemiBold);
        _showAllLink.Cursor = Cursors.Hand;
        _showAllLink.Visibility = Visibility.Collapsed;
        _showAllLink.MouseLeftButtonUp += (_, _) =>
        {
            _hiddenMeters.Clear();
            ApplyVisibility();
        };
        DockPanel.SetDock(_showAllLink, Dock.Right);
        _legendHeader.Children.Add(_showAllLink);
        _legendHeader.Children.Add(Ui.T("Click a model to show/hide · right-click to solo", Theme.MutedBrush, 11));
        _legendHeader.Margin = new Thickness(0, 2, 0, 6);
        Children.Add(_legendHeader);
        Children.Add(_legendRow);

        // Per-model summary table (expanded window)
        _summaryBox = new Border
        {
            Background = Theme.ChromeBrush,
            BorderBrush = Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _summaryRows
        };
        Children.Add(_summaryBox);

        RebuildPills();
        Reload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public void RefreshIfChanged(long nowMs)
    {
        var version = _host.UsageHistory.Version;
        var bucket = nowMs / 30_000L;
        if (version == _shownVersion && bucket == _shownBucket) return;
        Reload(nowMs);
    }

    public void ReloadNow() => Reload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private void Reload(long nowMs)
    {
        _lastNowMs = nowMs;
        _shownVersion = _host.UsageHistory.Version;
        _shownBucket = nowMs / 30_000L;
        var raw = _host.UsageHistory.PointsSince(nowMs - _range.DurationMs());
        _allSeries = UsageHistory.BuildSeries(raw, _range, _filter, nowMs);
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        _visibleSeries = _allSeries.Where(s => !_hiddenMeters.Contains(s.MeterId)).ToList();
        var startMs = _lastNowMs - _range.DurationMs();
        var hasAny = _allSeries.Count > 0;
        _chart.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        _emptyBox.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
        _legendHeader.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        _legendRow.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
        _showAllLink.Visibility = _hiddenMeters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _chart.SetData(_visibleSeries, startMs, _lastNowMs, _range, _readout);

        if (hasAny && _visibleSeries.Count > 0 && _visibleSeries.All(s => s.Points.Count <= 1))
        {
            var pts = _visibleSeries.Sum(s => s.Points.Count);
            _trackingHint.Text = $"Tracking started ({pts} sample{(pts == 1 ? "" : "s")}) · lines will grow as usage refreshes.";
            _trackingHint.Visibility = Visibility.Visible;
        }
        else
        {
            _trackingHint.Visibility = Visibility.Collapsed;
        }

        UpdateReadoutView();
        RebuildLegend();
        RebuildSummary();
    }

    private void OnHoverChanged(long? targetMs)
    {
        _readout = targetMs is { } ms ? UsageHistory.InspectAt(_visibleSeries, ms, _range) : null;
        _chart.SetReadout(_readout);
        UpdateReadoutView();
    }

    private void UpdateReadoutView()
    {
        if (_readout is null)
        {
            _readoutBox.Visibility = Visibility.Collapsed;
            _statusLine.Visibility = Visibility.Visible;
            _statusLine.Text = _allSeries.Count == 0
                ? "Waiting for refresh samples"
                : _visibleSeries.Count == 0
                    ? "All models hidden — click a chip below to show"
                    : $"Hover chart to inspect · {_visibleSeries.Count} of {_allSeries.Count} models shown";
            return;
        }

        _statusLine.Visibility = Visibility.Collapsed;
        _readoutBox.Visibility = Visibility.Visible;
        _readoutStack.Children.Clear();
        var stamp = NyTime.AtZone(_readout.TimestampMs).ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);
        _readoutStack.Children.Add(Ui.T(stamp, Theme.TextBrush, 11.5, FontWeights.SemiBold));
        var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var e in _readout.Entries)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 2) };
            item.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = RgbBrush(e.ColorRgb),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
            var text = Ui.T($"{e.Label}: {Percent.Round(e.UsedPercent)}%", Theme.TextBrush, 11, wrap: TextWrapping.NoWrap);
            text.FontFamily = new FontFamily("Consolas");
            item.Children.Add(text);
            wrap.Children.Add(item);
        }
        _readoutStack.Children.Add(wrap);
    }

    private void RebuildPills()
    {
        _rangeRow.Children.Clear();
        foreach (var opt in UsageHistoryRanges.All)
        {
            var captured = opt;
            _rangeRow.Children.Add(MakePill(opt.Label(), _range == opt, () =>
            {
                _range = captured;
                _readout = null;
                RebuildPills();
                Reload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }));
        }
        _filterRow.Children.Clear();
        foreach (var opt in UsageHistoryWindowFilters.All)
        {
            var captured = opt;
            _filterRow.Children.Add(MakePill(opt.Label(), _filter == opt, () =>
            {
                _filter = captured;
                _readout = null;
                RebuildPills();
                Reload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }));
        }
    }

    private static Border MakePill(string label, bool selected, Action onClick)
    {
        var border = new Border
        {
            Background = selected ? PillOnBrush : Brushes.Transparent,
            BorderBrush = selected ? Brushes.Transparent : Theme.OutlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 4, 4),
            Cursor = Cursors.Hand,
            Child = Ui.T(label, selected ? Theme.TextBrush : Theme.MutedBrush, 11.5, selected ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping.NoWrap)
        };
        border.MouseLeftButtonUp += (_, _) => onClick();
        return border;
    }

    private void RebuildLegend()
    {
        _legendRow.Children.Clear();
        foreach (var s in _allSeries)
        {
            var meterId = s.MeterId;
            var enabled = !_hiddenMeters.Contains(meterId);
            var dotColor = RgbColor(s.ColorRgb);
            var dotBrush = RgbBrush(s.ColorRgb);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = enabled ? dotBrush : Theme.MutedBrush,
                Opacity = enabled ? 1.0 : 0.4,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            var name = Ui.T(s.Label, enabled ? Theme.TextBrush : Theme.MutedBrush, 11.5, wrap: TextWrapping.NoWrap);
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            var pct = Ui.T($" {Percent.Round(s.LatestUsedPercent)}%", enabled ? dotBrush : Theme.MutedBrush, 11.5, FontWeights.SemiBold, TextWrapping.NoWrap);
            pct.FontFamily = new FontFamily("Consolas");
            pct.Opacity = enabled ? 1.0 : 0.6;
            pct.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(pct);

            var chip = new Border
            {
                Background = enabled ? ChipBgBrush : Brushes.Transparent,
                BorderBrush = enabled ? Freeze(Color.FromArgb(0x8C, dotColor.R, dotColor.G, dotColor.B)) : Theme.OutlineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                ToolTip = "Click to show/hide · right-click to solo",
                Child = row
            };
            chip.MouseLeftButtonUp += (_, _) =>
            {
                if (_hiddenMeters.Contains(meterId)) _hiddenMeters.Remove(meterId);
                else _hiddenMeters.Add(meterId);
                _readout = null;
                ApplyVisibility();
            };
            chip.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var others = _allSeries.Select(x => x.MeterId).Where(id => id != meterId).ToHashSet(StringComparer.Ordinal);
                if (_hiddenMeters.SetEquals(others))
                    _hiddenMeters.Clear();
                else
                {
                    _hiddenMeters.Clear();
                    foreach (var id in others) _hiddenMeters.Add(id);
                }
                _readout = null;
                ApplyVisibility();
            };
            _legendRow.Children.Add(chip);
        }
    }

    private void RebuildSummary()
    {
        if (!_showSummaryTable || _visibleSeries.Count == 0)
        {
            _summaryBox.Visibility = Visibility.Collapsed;
            return;
        }
        _summaryBox.Visibility = Visibility.Visible;
        _summaryRows.Children.Clear();
        _summaryRows.Children.Add(SummaryGridRow("MODEL", "NOW", "PEAK", "PTS", Theme.MutedBrush, Theme.MutedBrush, null, isHeader: true));
        foreach (var s in _visibleSeries)
        {
            _summaryRows.Children.Add(SummaryGridRow(
                s.Label,
                $"{Percent.Round(s.LatestUsedPercent)}%",
                $"{Percent.Round(s.MaxUsedPercent)}%",
                s.Points.Count.ToString(CultureInfo.InvariantCulture),
                Theme.TextBrush,
                RgbBrush(s.ColorRgb),
                RgbBrush(s.ColorRgb),
                isHeader: false));
        }
    }

    private static Grid SummaryGridRow(string model, string now, string peak, string pts, Brush textBrush, Brush peakBrush, Brush? dotBrush, bool isHeader)
    {
        var g = new Grid { Margin = new Thickness(0, isHeader ? 0 : 5, 0, isHeader ? 2 : 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        if (dotBrush is not null)
        {
            left.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = dotBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
        }
        var label = Ui.T(model, textBrush, isHeader ? 10 : 12, isHeader ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping.NoWrap);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        left.Children.Add(label);
        Grid.SetColumn(left, 0);
        g.Children.Add(left);

        TextBlock MonoCell(string value, Brush brush, int col)
        {
            var tb = Ui.T(value, brush, isHeader ? 10 : 12, isHeader ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping.NoWrap);
            tb.FontFamily = new FontFamily("Consolas");
            tb.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(tb, col);
            return tb;
        }

        g.Children.Add(MonoCell(now, textBrush, 1));
        g.Children.Add(MonoCell(peak, peakBrush, 2));
        g.Children.Add(MonoCell(pts, Theme.MutedBrush, 3));
        return g;
    }

    private static Color RgbColor(int rgb) =>
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static SolidColorBrush RgbBrush(int rgb) => Freeze(RgbColor(rgb));

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    /// <summary>Hardware-accelerated WPF vector line chart with hover crosshair and quota-reset markers.</summary>
    private sealed class UsageLineChart : FrameworkElement
    {
        private const double PadLeft = 40;
        private const double PadRight = 12;
        private const double PadTop = 12;
        private const double PadBottom = 24;

        private static readonly Pen BorderPen = FreezePen(Theme.OutlineBrush, 1.0);
        private static readonly Pen HGridPen = FreezePen(Freeze(Color.FromArgb(0xB0, 0x2C, 0x2C, 0x2C)), 1.0);
        private static readonly Pen VGridPen = FreezePen(Freeze(Color.FromArgb(0x66, 0x2C, 0x2C, 0x2C)), 1.0);
        private static readonly Pen CrosshairPen = FreezePen(Freeze(Color.FromArgb(0x99, 0xE8, 0xE8, 0xE8)), 1.0, new DashStyle(new[] { 4.0, 3.0 }, 0));

        private IReadOnlyList<UsageHistorySeries> _series = Array.Empty<UsageHistorySeries>();
        private long _startMs;
        private long _endMs;
        private UsageHistoryRange _range = UsageHistoryRange.Hours24;
        private UsageHistoryReadout? _readout;

        public event Action<long?>? HoverChanged;

        public UsageLineChart()
        {
            SnapsToDevicePixels = true;
            MouseMove += OnMouseMove;
            MouseLeave += (_, _) => HoverChanged?.Invoke(null);
        }

        public void SetData(IReadOnlyList<UsageHistorySeries> series, long startMs, long endMs, UsageHistoryRange range, UsageHistoryReadout? readout)
        {
            _series = series;
            _startMs = startMs;
            _endMs = endMs;
            _range = range;
            _readout = readout;
            InvalidateVisual();
        }

        public void SetReadout(UsageHistoryReadout? readout)
        {
            _readout = readout;
            InvalidateVisual();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            var plotW = ActualWidth - PadLeft - PadRight;
            if (plotW <= 4 || _endMs <= _startMs || _series.Count == 0)
            {
                HoverChanged?.Invoke(null);
                return;
            }
            var pt = e.GetPosition(this);
            if (pt.X < PadLeft - 4 || pt.X > ActualWidth - PadRight + 4 || pt.Y < PadTop - 4 || pt.Y > ActualHeight - PadBottom + 4)
            {
                HoverChanged?.Invoke(null);
                return;
            }
            var frac = Math.Clamp((pt.X - PadLeft) / plotW, 0.0, 1.0);
            var targetMs = _startMs + (long)((_endMs - _startMs) * frac);
            HoverChanged?.Invoke(targetMs);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var w = ActualWidth;
            var h = ActualHeight;
            if (w <= 4 || h <= 4) return;

            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            dc.DrawRoundedRectangle(Theme.ChromeBrush, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1), 12, 12);

            var plotW = Math.Max(1, w - PadLeft - PadRight);
            var plotH = Math.Max(1, h - PadTop - PadBottom);
            var spanMs = Math.Max(1L, _endMs - _startMs);
            var yMax = UsageHistory.YAxisMax(_series);

            double XFor(long ts) => PadLeft + Math.Clamp((ts - _startMs) / (double)spanMs, 0.0, 1.0) * plotW;
            double YFor(double used) => PadTop + plotH - Math.Clamp(used / yMax, 0.0, 1.0) * plotH;

            // Horizontal gridlines & Y-axis labels
            for (var i = 0; i <= 4; i++)
            {
                var frac = i / 4.0;
                var y = PadTop + plotH * (1.0 - frac);
                dc.DrawLine(HGridPen, new Point(PadLeft, y), new Point(PadLeft + plotW, y));
                var label = new FormattedText(
                    $"{Percent.Round(yMax * frac)}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    MonoTypeface,
                    9.5,
                    Theme.MutedBrush,
                    dpi);
                dc.DrawText(label, new Point(Math.Max(2, PadLeft - label.Width - 6), y - label.Height / 2));
            }

            // Vertical gridlines & X-axis labels
            for (var i = 0; i <= 4; i++)
            {
                var frac = i / 4.0;
                var x = PadLeft + plotW * frac;
                if (i is > 0 and < 4)
                    dc.DrawLine(VGridPen, new Point(x, PadTop), new Point(x, PadTop + plotH));
                var ts = _startMs + (long)(spanMs * frac);
                var label = new FormattedText(
                    FormatAxisTime(ts, _range),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    MonoTypeface,
                    9.5,
                    Theme.MutedBrush,
                    dpi);
                var lx = i == 0 ? x : i == 4 ? x - label.Width : x - label.Width / 2;
                lx = Math.Clamp(lx, PadLeft, w - label.Width - 4);
                dc.DrawText(label, new Point(lx, PadTop + plotH + 5));
            }

            // Series polylines
            var gapBreak = _range.GapBreakMs();
            foreach (var s in _series)
            {
                var pts = s.Points;
                if (pts.Count == 0) continue;
                var color = RgbColor(s.ColorRgb);
                var brush = Freeze(color);
                var pen = FreezePen(brush, 2.0);
                var resetPen = FreezePen(Freeze(Color.FromArgb(0x73, color.R, color.G, color.B)), 1.3, new DashStyle(new[] { 3.0, 3.0 }, 0));

                if (pts.Count == 1)
                {
                    dc.DrawEllipse(brush, null, new Point(XFor(pts[0].TimestampMs), YFor(pts[0].UsedPercent)), 3.2, 3.2);
                    continue;
                }

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    UsageHistoryPoint? prev = null;
                    foreach (var p in pts)
                    {
                        var pt = new Point(XFor(p.TimestampMs), YFor(p.UsedPercent));
                        if (prev is null)
                        {
                            ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                        }
                        else
                        {
                            var dt = p.TimestampMs - prev.TimestampMs;
                            if (dt > gapBreak)
                            {
                                ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                            }
                            else if (UsageHistory.IsResetDrop(prev, p))
                            {
                                dc.DrawLine(resetPen, new Point(XFor(prev.TimestampMs), YFor(prev.UsedPercent)), pt);
                                ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                            }
                            else
                            {
                                ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                            }
                        }
                        prev = p;
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);

                var last = pts[^1];
                dc.DrawEllipse(brush, null, new Point(XFor(last.TimestampMs), YFor(last.UsedPercent)), 3.2, 3.2);
            }

            // Crosshair & matched points
            if (_readout is not null)
            {
                var cx = XFor(_readout.TimestampMs);
                dc.DrawLine(CrosshairPen, new Point(cx, PadTop), new Point(cx, PadTop + plotH));
                foreach (var e in _readout.Entries)
                {
                    var center = new Point(XFor(e.TimestampMs), YFor(e.UsedPercent));
                    dc.DrawEllipse(Theme.ChromeBrush, null, center, 5.0, 5.0);
                    dc.DrawEllipse(RgbBrush(e.ColorRgb), null, center, 3.8, 3.8);
                }
            }
        }

        private static string FormatAxisTime(long epochMs, UsageHistoryRange range)
        {
            var zoned = NyTime.AtZone(epochMs);
            return range switch
            {
                UsageHistoryRange.Hours6 => zoned.Minute == 0
                    ? zoned.ToString("h tt", CultureInfo.InvariantCulture)
                    : zoned.ToString("h:mm tt", CultureInfo.InvariantCulture),
                UsageHistoryRange.Hours24 => zoned.ToString("h tt", CultureInfo.InvariantCulture),
                _ => zoned.ToString("M/d", CultureInfo.InvariantCulture)
            };
        }

        private static Pen FreezePen(Brush brush, double thickness, DashStyle? dash = null)
        {
            var pen = new Pen(brush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            if (dash is not null) pen.DashStyle = dash;
            pen.Freeze();
            return pen;
        }
    }
}

/// <summary>
/// Resizable full-size Usage Over Time window (opened from the Dashboard header, card expand button,
/// mini panel context menu, or system tray menu). Mirrors Android <c>UsageHistoryScreen</c>.
/// </summary>
internal sealed class UsageHistoryWindow : Window
{
    private static UsageHistoryWindow? _open;

    private readonly AppHost _host;
    private readonly UsageHistoryPanel _panel;

    private UsageHistoryWindow(AppHost host)
    {
        _host = host;
        Title = "Usage Over Time";
        Icon = AppBranding.ImageSource;
        Width = 760;
        Height = 600;
        MinWidth = 480;
        MinHeight = 420;
        Background = Theme.ChromeBrush;
        ShowInTaskbar = true;

        var root = new DockPanel { Margin = new Thickness(16) };
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var refresh = Ui.Ghost("Refresh", (_, _) => _ = _host.RefreshNow());
        var openFolder = Ui.Ghost("Open file", (_, _) => OpenHistoryFolder());
        openFolder.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(refresh);
        buttons.Children.Add(openFolder);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        var title = Ui.T("Usage Over Time", Theme.TextBrush, 20, FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        _panel = new UsageHistoryPanel(host, chartHeight: 300, showSummaryTable: true);
        var card = new Border
        {
            Background = Theme.SurfaceBrush,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16),
            Child = _panel
        };
        root.Children.Add(new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        host.UsageHistory.Changed += OnHistoryChanged;
        Closed += (_, _) =>
        {
            host.UsageHistory.Changed -= OnHistoryChanged;
            if (ReferenceEquals(_open, this)) _open = null;
        };
    }

    private void OnHistoryChanged() => Dispatcher.BeginInvoke(() => _panel.ReloadNow());

    private void OpenHistoryFolder()
    {
        var path = _host.UsageHistory.FilePath;
        var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{System.IO.Path.GetDirectoryName(path)}\"";
        try { Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true }); }
        catch { /* ignore */ }
    }

    public static void Show(AppHost host, Window? owner = null)
    {
        if (_open is not null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            _open._panel.ReloadNow();
            return;
        }
        _open = new UsageHistoryWindow(host);
        if (owner is { IsVisible: true }) _open.Owner = owner;
        _open.Show();
    }
}
