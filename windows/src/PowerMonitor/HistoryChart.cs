// SPDX-License-Identifier: GPL-2.0-or-later
// The history chart in the window, after the Mac app's HistoryChartView: power in
// (green), power out (orange) and the battery (blue, 100 % at the top) for the last 15
// minutes, hour or day, with the values under the mouse. Unlike the Mac app the watts
// use a square-root scale, so a 50 W load still shows beside a 3000 W charge. The grid
// is one set of faint lines, and only the data has colour.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace PowerMonitor;

sealed class HistoryChart
{
    const double ChartHeight = 130, LeftAxis = 46, RightAxis = 8, TimeAxis = 16, LabelSize = 10;
    static readonly Color Blue = Color.FromArgb(255, 0x0A, 0x84, 0xFF);
    static readonly Color Orange = Color.FromArgb(255, 0xFF, 0x95, 0x00);

    readonly Func<double> _range;
    readonly Func<double> _kept;
    readonly Action<double> _setRange;
    readonly Canvas _canvas = new() { Height = ChartHeight, Background = new SolidColorBrush(Colors.Transparent) };
    readonly StackPanel _picker = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    readonly Line _hoverLine = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly Border _tip = new() { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly StackPanel _tipLines = new() { Spacing = 1 };
    List<HistoryPoint> _points = [], _drawn = [];
    double _from, _to, _top;
    double? _custom, _capacity;

    public StackPanel View { get; } = new() { Spacing = 6 };

    public HistoryChart(Func<double> range, Func<double> kept, Action<double> setRange)
    {
        _range = range;
        _kept = kept;
        _setRange = setRange;
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(Key(Loc.T("In"), null));
        legend.Children.Add(Key(Loc.T("Out"), Orange));
        legend.Children.Add(Key(Loc.T("Battery"), Blue));
        head.Children.Add(legend);
        Grid.SetColumn(_picker, 1);
        head.Children.Add(_picker);
        View.Children.Add(head);
        View.Children.Add(_canvas);
        _tip.Child = _tipLines;
        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.PointerMoved += (_, e) => Hover(e.GetCurrentPoint(_canvas).Position.X);
        _canvas.PointerExited += (_, _) => { _hoverLine.Visibility = Visibility.Collapsed; _tip.Visibility = Visibility.Collapsed; };
        AutomationProperties.SetName(_canvas, Loc.T("History chart"));
        Picker();
    }

    /// <summary>Redraws with the history's points for the chosen span, ending now.</summary>
    /// <param name="custom">The top fixed in Settings, in watts; null for Automatic.</param>
    /// <param name="capacityWh">The station's capacity with the packs it has; null if unknown.</param>
    public void Show(List<HistoryPoint> points, double? custom, double? capacityWh)
    {
        _points = points;
        _custom = custom;
        _capacity = capacityWh;
        _to = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        _from = _to - _range();
        Picker();
        Draw();
    }

    string _pickerShown = "";

    /// <summary>
    /// The span buttons: 15 min, 1 h, 24 h, the chosen one filled; none longer than the history kept.
    /// Built again only when the choice or the spans on offer change, so they don't flicker with each reading.
    /// </summary>
    void Picker()
    {
        var shown = $"{_range()}|{_kept()}";
        if (shown == _pickerShown && _picker.Children.Count > 0) return;
        _pickerShown = shown;
        _picker.Children.Clear();
        foreach (var (seconds, label) in new[] { (900.0, Loc.F("{0} min", 15)), (3600.0, Loc.F("{0} h", 1)), (86400.0, Loc.F("{0} h", 24)) })
        {
            if (seconds > _kept()) continue;
            var on = _range() == seconds;
            var button = new ToggleButton
            {
                Content = label, IsChecked = on, FontSize = 12, Padding = new Thickness(8, 2, 8, 3), MinWidth = 0, MinHeight = 0,
            };
            AutomationProperties.SetName(button, Loc.F("Last {0}", label));
            button.Click += (_, _) =>
            {
                // A ToggleButton unchecks itself when the chosen span is pressed again.
                button.IsChecked = true;
                _setRange(seconds);
            };
            _picker.Children.Add(button);
        }
    }

    static StackPanel Key(string text, Color? colour)
    {
        var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        key.Children.Add(new Ellipse
        {
            Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center,
            Fill = colour is { } c ? new SolidColorBrush(c) : Brush("SystemFillColorSuccessBrush"),
        });
        key.Children.Add(new TextBlock { Text = text, Style = Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        return key;
    }

    double PlotWidth => Math.Max(1, _canvas.ActualWidth - LeftAxis - RightAxis);
    const double PlotHeight = ChartHeight - TimeAxis;

    double X(double t) => LeftAxis + (t - _from) / Math.Max(1, _to - _from) * PlotWidth;
    static double Y(double height) => PlotHeight - height * PlotHeight;

    void Draw()
    {
        _canvas.Children.Clear();
        _drawn = [];
        if (_canvas.ActualWidth <= 0) return;
        var grid = Brush("DividerStrokeColorDefaultBrush");
        var labels = Brush("TextFillColorSecondaryBrush");
        _top = ChartScale.Top(_custom, _capacity, _points.Count == 0 ? 0 : _points.Max(p => Math.Max(p.Input, p.Output)));

        // One set of faint lines, labelled in watts on the left; the top is the station's capacity
        // (or the value from Settings), so readings keep the same height from one update to the next.
        Rule(0, grid, solid: true);
        foreach (var w in ChartScale.GridWatts(_top))
        {
            var h = ChartScale.WattHeight(w, _top);
            Rule(h, grid, solid: false);
            Label(ChartScale.Label(w), 0, Y(h), LeftAxis - 6, TextAlignment.Right, labels);
        }
        var offset = TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds((long)_to)).TotalSeconds;
        foreach (var t in ChartScale.TimeTicks(_from, _to, offset))
        {
            var text = DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).ToLocalTime().ToString("HH:mm");
            var block = new TextBlock { Text = text, FontSize = LabelSize, Foreground = labels, Width = 40, TextAlignment = TextAlignment.Center };
            Canvas.SetLeft(block, X(t) - 20);
            Canvas.SetTop(block, PlotHeight + 2);
            _canvas.Children.Add(block);
        }

        if (_points.Count == 0)
        {
            var empty = new TextBlock { Text = "Collecting data...", Style = Style("BodyTextBlockStyle"), Foreground = labels };
            empty.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(empty, LeftAxis + (PlotWidth - empty.DesiredSize.Width) / 2);
            Canvas.SetTop(empty, (PlotHeight - empty.DesiredSize.Height) / 2);
            _canvas.Children.Add(empty);
            return;
        }

        // Gaps (the station off or out of reach) break the lines; each run is thinned to the width.
        var green = Brush("SystemFillColorSuccessBrush");
        _drawn = [];
        foreach (var run in HistoryMath.Runs(_points))
        {
            var thin = HistoryMath.Downsample(run, Math.Max(2, (int)(PlotWidth * run.Count / _points.Count)));
            _drawn.AddRange(thin);
            Series(thin, p => ChartScale.WattHeight(p.Output, _top), new SolidColorBrush(Orange));
            Series(thin, p => ChartScale.WattHeight(p.Input, _top), green);
            Series(thin, p => p.Soc / 100, new SolidColorBrush(Blue));
        }
        _hoverLine.Stroke = labels;
        _hoverLine.Y1 = 0;
        _hoverLine.Y2 = PlotHeight;
        _tip.Background = ThemeBrush("ToolTipBackground", "SolidBackgroundFillColorQuarternaryBrush");
        _tip.BorderBrush = ThemeBrush("ToolTipBorderBrush", "SurfaceStrokeColorFlyoutBrush");
        _canvas.Children.Add(_hoverLine);
        _canvas.Children.Add(_tip);
    }

    void Rule(double height, Brush brush, bool solid)
    {
        var line = new Line { X1 = LeftAxis, X2 = LeftAxis + PlotWidth, Y1 = Y(height), Y2 = Y(height), Stroke = brush, StrokeThickness = 1 };
        if (!solid) line.StrokeDashArray = new DoubleCollection { 2, 3 };
        _canvas.Children.Add(line);
    }

    void Label(string text, double x, double y, double width, TextAlignment alignment, Brush brush)
    {
        var block = new TextBlock { Text = text, FontSize = LabelSize, Foreground = brush, Width = width, TextAlignment = alignment };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y - LabelSize * 0.7);
        _canvas.Children.Add(block);
    }

    void Series(List<HistoryPoint> points, Func<HistoryPoint, double> height, Brush brush)
    {
        var line = new Polyline { Stroke = brush, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
        foreach (var p in points) line.Points.Add(new Point(X(p.T), Y(height(p))));
        if (points.Count == 1) line.Points.Add(new Point(X(points[0].T) + 1, Y(height(points[0]))));
        _canvas.Children.Add(line);
    }

    /// <summary>A line at the point nearest the mouse, and its values in the top corner.</summary>
    void Hover(double x)
    {
        if (_drawn.Count == 0) return;
        var t = _from + (x - LeftAxis) / PlotWidth * (_to - _from);
        var p = _drawn.MinBy(q => Math.Abs(q.T - t))!;
        _hoverLine.X1 = _hoverLine.X2 = X(p.T);
        _hoverLine.Visibility = Visibility.Visible;
        _tipLines.Children.Clear();
        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)(p.T * 1000)).ToLocalTime().ToString("HH:mm");
        _tipLines.Children.Add(Tip(time, Brush("TextFillColorPrimaryBrush")));
        _tipLines.Children.Add(Tip(Loc.F("In {0}", Format.Power(p.Input)), Brush("SystemFillColorSuccessBrush")));
        _tipLines.Children.Add(Tip(Loc.F("Out {0}", Format.Power(p.Output)), new SolidColorBrush(Orange)));
        _tipLines.Children.Add(Tip(Loc.F("Battery {0}%", p.Soc.ToString("0")), new SolidColorBrush(Blue)));
        _tip.Visibility = Visibility.Visible;
        // In the corner away from the mouse, so it never covers the line being read.
        _tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var left = X(p.T) > LeftAxis + PlotWidth / 2;
        Canvas.SetLeft(_tip, left ? LeftAxis + 4 : LeftAxis + PlotWidth - _tip.DesiredSize.Width - 4);
        Canvas.SetTop(_tip, 2);
    }

    static TextBlock Tip(string text, Brush brush) =>
        new() { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush };

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    static Brush Brush(string key) => ThemeBrushes.Brush(key);

    static Brush ThemeBrush(string key, string fallback) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : Brush(fallback);
}
