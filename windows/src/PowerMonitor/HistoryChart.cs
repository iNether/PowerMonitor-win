// SPDX-License-Identifier: GPL-2.0-or-later
// The history chart in the window, after the Mac app's HistoryChartView: power in
// (green), power out (orange) and the battery (blue, 100 % at the top) for the last 15
// minutes, hour or day, with the values under the mouse. Unlike the Mac app the watts
// use a square-root scale, so a 50 W load still shows beside a 3000 W charge. The grid
// is one set of faint lines, and only the data has colour. The same chart, larger, is
// the full history window: there it shows any stretch of the kept history, zoomed by
// dragging across it or with the mouse wheel (see ChartView).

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

/// <summary>
/// A stretch of time marked on the chart, such as a planned outage: colour behind the time labels,
/// and shading the chart's full height over its time while the mouse is over it.
/// </summary>
/// <param name="ShadeAlpha">How strong the shading under the mouse is, 0 to 255.</param>
/// <param name="Strip">The colour behind the time labels over its time, as on the schedule bar; none when null.</param>
/// <param name="Colour">A colour that isn't fully opaque has its hover text in the text colour;
/// a fully transparent one isn't shaded either.</param>
readonly record struct ChartBand(double From, double To, Color Colour, string Label, byte ShadeAlpha = 0x30, Color? Strip = null);

sealed class HistoryChart
{
    const double LeftAxis = 46, RightAxis = 8, TimeAxis = 16, LabelSize = 10;
    static readonly Color Blue = Color.FromArgb(255, 0x0A, 0x84, 0xFF);
    static readonly Color Orange = Color.FromArgb(255, 0xFF, 0x95, 0x00);

    readonly Func<double, List<HistoryPoint>> _source;
    readonly Func<double> _earliest;
    readonly Func<double> _kept;
    readonly double[] _spans;
    readonly bool _all;
    readonly Func<double>? _home;
    readonly Action<double>? _spanChosen;
    readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    readonly Rectangle _selection = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly Rectangle _bandShade = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly StackPanel _picker = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    readonly Line _hoverLine = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly Border _tip = new() { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly StackPanel _tipLines = new() { Spacing = 1 };
    ChartView _view;
    double? _dragFrom;
    /// <summary>Where a drag with the right button started and the view then: the chart moves along with the pointer.</summary>
    (double X, ChartView View)? _grab;
    bool _grabbed;
    double _height;
    List<ChartBand> _bands = [];
    List<HistoryPoint> _points = [], _drawn = [];
    double _from, _to, _top;
    double? _custom, _capacity;

    public StackPanel View { get; } = new() { Spacing = 6 };

    /// <summary>The window's chart: its button for the full history window was pressed.</summary>
    public event Action? FullHistoryRequested;

    /// <summary>Marked stretches for the times shown (the outages build's planned outages); none when null.</summary>
    public Func<double, double, IEnumerable<ChartBand>>? Bands { get; set; }

    /// <summary>The station a time's history came from, when it isn't the one connected: its battery line is faded and marked.</summary>
    public Func<double, string?>? OtherStation { get; set; }

    /// <param name="source">The points of the last so many seconds: every reading for the last hour, minute averages before.</param>
    /// <param name="earliest">The time of the oldest point kept.</param>
    /// <param name="kept">How many seconds Settings keeps.</param>
    /// <param name="spans">The buttons: seconds up to now.</param>
    /// <param name="all">Also an All button, for everything kept.</param>
    /// <param name="home">The span the chart opens on; everything kept when null.</param>
    /// <param name="spanChosen">A button was pressed, to remember the span.</param>
    /// <param name="fullButton">A button that opens the full history window.</param>
    /// <param name="doubleClick">The span a double-click shows, up to now; everything kept when null.</param>
    public HistoryChart(Func<double, List<HistoryPoint>> source, Func<double> earliest, Func<double> kept, double height,
        double[] spans, bool all, Func<double>? home = null, Action<double>? spanChosen = null, bool fullButton = false,
        double? doubleClick = null)
    {
        _source = source;
        _earliest = earliest;
        _kept = kept;
        _spans = spans;
        _all = all;
        _home = home;
        _spanChosen = spanChosen;
        _height = height;
        _canvas.Height = height;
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
        if (fullButton)
        {
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var full = new Button
            {
                Content = new FontIcon { Glyph = "\uE740", FontSize = 12 }, Padding = new Thickness(6, 3, 6, 4), MinWidth = 0, MinHeight = 0,
                Margin = new Thickness(4, 0, 0, 0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(full, Loc.T("Full history"));
            AutomationProperties.SetName(full, Loc.T("Full history"));
            full.Click += (_, _) => FullHistoryRequested?.Invoke();
            Grid.SetColumn(full, 2);
            head.Children.Add(full);
        }
        View.Children.Add(head);
        View.Children.Add(_canvas);
        _tip.Child = _tipLines;
        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.PointerMoved += (_, e) => Hover(e.GetCurrentPoint(_canvas).Position.X);
        _canvas.PointerExited += (_, _) => Leave();
        AutomationProperties.SetName(_canvas, Loc.T("History chart"));
        var now = Now;
        _view = HomeView(now);
        _canvas.PointerPressed += Pressed;
        _canvas.PointerReleased += Released;
        _canvas.PointerCaptureLost += (_, _) => { _dragFrom = null; _grab = null; _selection.Visibility = Visibility.Collapsed; };
        // A drag with the right button moves the chart, so it opens no menu when it lets go.
        _canvas.RightTapped += (_, e) => { if (_grabbed) { _grabbed = false; e.Handled = true; } };
        _canvas.PointerWheelChanged += Wheel;
        _canvas.DoubleTapped += (_, _) =>
        {
            var at = Now;
            SetView(ChartView.Last(doubleClick ?? at - Earliest(at), at, Earliest(at)));
        };
        Picker();
    }

    static double Now => DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;

    double Earliest(double now) => Math.Max(_earliest(), now - _kept());

    ChartView HomeView(double now) => ChartView.Last(_home?.Invoke() ?? now - Earliest(now), now, Earliest(now));

    /// <summary>The chart's height, to fill the full history window.</summary>
    public double Height
    {
        get => _height;
        set
        {
            var h = Math.Max(120, value);
            if (Math.Abs(h - _height) < 0.5) return;
            _height = h;
            _canvas.Height = h;
        }
    }

    /// <summary>Redraws the stretch shown, moving it along with new readings while it ends at now.</summary>
    /// <param name="custom">The top fixed in Settings, in watts; null for Automatic.</param>
    /// <param name="capacityWh">The station's capacity with the packs it has; null if unknown.</param>
    public void Refresh(double? custom, double? capacityWh)
    {
        _custom = custom;
        _capacity = capacityWh;
        var now = Now;
        // Following: the right edge was at the last redraw's now, so it moves on to this one.
        // Showing everything kept, it keeps showing everything.
        if (_view.Follows(_lastNow))
            _view = _all && _view.From <= Earliest(_lastNow) + 1 ? new ChartView(Earliest(now), now) : new ChartView(_view.From + (now - _lastNow), now);
        SetView(_view);
    }

    double _lastNow = Now;

    void SetView(ChartView view)
    {
        var now = Now;
        _view = view.Clamp(Earliest(now), now);
        _lastNow = now;
        (_from, _to) = (_view.From, _view.To);
        _points = _view.Inside(_source(now - _from));
        Picker();
        Draw();
    }

    void Pressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(_canvas);
        if (p.Position.X < LeftAxis) return;
        if (p.Properties.IsRightButtonPressed)
        {
            _grab = (p.Position.X, _view);
            _grabbed = false;
            _canvas.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        if (!p.Properties.IsLeftButtonPressed) return;
        _dragFrom = Math.Min(p.Position.X, LeftAxis + PlotWidth);
        _canvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    void Drag(double x)
    {
        if (_dragFrom is not { } start) return;
        x = Math.Clamp(x, LeftAxis, LeftAxis + PlotWidth);
        _selection.Width = Math.Abs(x - start);
        _selection.Height = PlotHeight;
        Canvas.SetLeft(_selection, Math.Min(x, start));
        Canvas.SetTop(_selection, 0);
        _selection.Visibility = Visibility.Visible;
    }

    /// <summary>Moves the chart along with a right-button drag: the time under the pointer stays under it.</summary>
    void Grab(double x)
    {
        if (_grab is not { } g) return;
        var dx = x - g.X;
        if (!_grabbed && Math.Abs(dx) < 3) return;
        _grabbed = true;
        var now = Now;
        SetView(g.View.Pan(-dx / PlotWidth, Earliest(now), now));
    }

    void Released(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_grab is not null)
        {
            _grab = null;
            _canvas.ReleasePointerCapture(e.Pointer);
            if (_grabbed) e.Handled = true;
            return;
        }
        if (_dragFrom is not { } start) return;
        _dragFrom = null;
        _selection.Visibility = Visibility.Collapsed;
        _canvas.ReleasePointerCapture(e.Pointer);
        var x = Math.Clamp(e.GetCurrentPoint(_canvas).Position.X, LeftAxis, LeftAxis + PlotWidth);
        // A click without a drag only reads the values.
        if (Math.Abs(x - start) < 6) return;
        var now = Now;
        SetView(ChartView.Between(TimeAt(start), TimeAt(x), Earliest(now), now));
        e.Handled = true;
    }

    void Wheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(_canvas);
        var notches = p.Properties.MouseWheelDelta / 120.0;
        if (notches == 0) return;
        var now = Now;
        var shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
        SetView(p.Properties.IsHorizontalMouseWheel || shift
            ? _view.Pan((p.Properties.IsHorizontalMouseWheel ? 1 : -1) * notches * 0.1, Earliest(now), now)
            : _view.Zoom(TimeAt(p.Position.X), Math.Pow(ChartView.WheelFactor, -notches), Earliest(now), now));
        // The window around the chart doesn't scroll as well.
        e.Handled = true;
    }

    double TimeAt(double x) => _from + (x - LeftAxis) / PlotWidth * (_to - _from);

    string _pickerShown = "";

    /// <summary>
    /// The span buttons, the one shown filled while the chart ends at now; none longer than the history kept.
    /// Built again only when that changes, so they don't flicker with each reading.
    /// </summary>
    void Picker()
    {
        var now = Now;
        var all = now - Earliest(now);
        var shown = $"{_view.Follows(now)}|{Math.Round(_view.Span)}|{Math.Round(_kept())}|{(_all ? Math.Round(all / 600) : 0)}";
        if (shown == _pickerShown && _picker.Children.Count > 0) return;
        _pickerShown = shown;
        _picker.Children.Clear();
        var choices = _spans.Where(s => _all ? s < all : s <= _kept())
            .Select(s => (Seconds: s, Label: ChartView.Label(s), All: false)).ToList();
        if (_all) choices.Add((all, Loc.T("All"), true));
        foreach (var (seconds, label, isAll) in choices)
        {
            var on = _view.Follows(now) && (isAll ? _view.From <= Earliest(now) + 1 : Math.Abs(_view.Span - seconds) < 1);
            var button = new ToggleButton
            {
                Content = label, IsChecked = on, FontSize = 12, Padding = new Thickness(8, 2, 8, 3), MinWidth = 0, MinHeight = 0,
            };
            AutomationProperties.SetName(button, isAll ? Loc.T("All") : Loc.F("Last {0}", label));
            button.Click += (_, _) =>
            {
                // A ToggleButton unchecks itself when the chosen span is pressed again.
                button.IsChecked = true;
                var at = Now;
                if (!isAll) _spanChosen?.Invoke(seconds);
                SetView(ChartView.Last(isAll ? at - Earliest(at) : seconds, at, Earliest(at)));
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
    double PlotHeight => _height - TimeAxis;

    double X(double t) => LeftAxis + (t - _from) / Math.Max(1, _to - _from) * PlotWidth;
    double Y(double height) => PlotHeight - height * PlotHeight;

    void Draw()
    {
        _canvas.Children.Clear();
        _drawn = [];
        if (_canvas.ActualWidth <= 0) return;
        var grid = Brush("DividerStrokeColorDefaultBrush");
        var labels = Brush("TextFillColorSecondaryBrush");
        _top = ChartScale.Top(_custom, _capacity, _points.Count == 0 ? 0 : _points.Max(p => Math.Max(p.Input, p.Output)));

        // Marked stretches under everything: colour behind the time labels for each, and shading
        // over the data for the one under the mouse only.
        _bands = Bands?.Invoke(_from, _to).Where(b => b.To > _from && b.From < _to).ToList() ?? [];
        _bandShade.Visibility = Visibility.Collapsed;
        _canvas.Children.Add(_bandShade);
        foreach (var b in _bands)
        {
            double x1 = X(Math.Max(b.From, _from)), x2 = X(Math.Min(b.To, _to));
            if (x2 - x1 < 0.5) continue;
            if (b.Strip is not { } s) continue;
            // The time labels' row behind the text, in the schedule bar's colours; the labels over it are
            // drawn in the full text colour so they stay readable.
            var strip = new Rectangle { Width = x2 - x1, Height = TimeAxis, IsHitTestVisible = false, Fill = new SolidColorBrush(s) };
            Canvas.SetLeft(strip, x1);
            Canvas.SetTop(strip, PlotHeight);
            _canvas.Children.Add(strip);
        }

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
        var tickFormat = ChartScale.TickFormat(_to - _from);
        foreach (var t in ChartScale.TimeTicks(_from, _to, offset))
        {
            var text = DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).ToLocalTime().ToString(tickFormat, Loc.Culture);
            // Over the plan's colours the times take the full text colour, so they read on green, grey or orange.
            var block = new TextBlock { Text = text, FontSize = LabelSize, Foreground = _bands.Any(b => b.Strip is not null) ? Brush("TextFillColorPrimaryBrush") : labels,
                Width = 60, TextAlignment = TextAlignment.Center };
            Canvas.SetLeft(block, X(t) - 30);
            Canvas.SetTop(block, PlotHeight + 2);
            _canvas.Children.Add(block);
        }

        // The stretch being dragged across, to zoom into.
        {
            _selection.Fill = new SolidColorBrush(Color.FromArgb(0x30, Blue.R, Blue.G, Blue.B));
            _selection.Stroke = new SolidColorBrush(Blue);
            _selection.StrokeThickness = 1;
            _canvas.Children.Add(_selection);
        }

        if (_points.Count == 0)
        {
            var empty = new TextBlock { Text = Loc.T("No data"), Style = Style("BodyTextBlockStyle"), Foreground = labels };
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
            // Another station's battery level is only history: faded and dashed.
            var other = thin.Select(p => OtherStation?.Invoke(p.T) is not null).ToList();
            for (var i = 0; i < thin.Count;)
            {
                var j = i;
                while (j + 1 < thin.Count && other[j + 1] == other[i]) j++;
                var part = thin.GetRange(i, Math.Min(j + 2, thin.Count) - i);
                Series(part, p => p.Soc / 100, new SolidColorBrush(other[i] ? Color.FromArgb(0x80, Blue.R, Blue.G, Blue.B) : Blue), dashed: other[i]);
                i = j + 1;
            }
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

    void Series(List<HistoryPoint> points, Func<HistoryPoint, double> height, Brush brush, bool dashed = false)
    {
        var line = new Polyline { Stroke = brush, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
        if (dashed) line.StrokeDashArray = new DoubleCollection { 3, 2 };
        foreach (var p in points) line.Points.Add(new Point(X(p.T), Y(height(p))));
        if (points.Count == 1) line.Points.Add(new Point(X(points[0].T) + 1, Y(height(points[0]))));
        _canvas.Children.Add(line);
    }

    /// <summary>A line at the point nearest the mouse, and its values in the top corner.</summary>
    void Leave()
    {
        _hoverLine.Visibility = Visibility.Collapsed;
        _tip.Visibility = Visibility.Collapsed;
        _bandShade.Visibility = Visibility.Collapsed;
    }

    /// <summary>Shades the marked stretch under the mouse, in its own colour.</summary>
    void ShadeBand(double t)
    {
        _bandShade.Visibility = Visibility.Collapsed;
        foreach (var b in _bands)
        {
            if (t < b.From || t >= b.To) continue;
            if (b.Colour.A == 0) return;
            double x1 = X(Math.Max(b.From, _from)), x2 = X(Math.Min(b.To, _to));
            _bandShade.Width = Math.Max(1, x2 - x1);
            _bandShade.Height = PlotHeight;
            _bandShade.Fill = new SolidColorBrush(Color.FromArgb(b.ShadeAlpha, b.Colour.R, b.Colour.G, b.Colour.B));
            Canvas.SetLeft(_bandShade, x1);
            Canvas.SetTop(_bandShade, 0);
            _bandShade.Visibility = Visibility.Visible;
            return;
        }
    }

    void Hover(double x)
    {
        Drag(x);
        Grab(x);
        if (x >= LeftAxis && x <= LeftAxis + PlotWidth) ShadeBand(TimeAt(x));
        if (_drawn.Count == 0) return;
        var t = _from + (x - LeftAxis) / PlotWidth * (_to - _from);
        var p = _drawn.MinBy(q => Math.Abs(q.T - t))!;
        // The line follows the mouse; the values are the nearest point's.
        x = Math.Clamp(x, LeftAxis, LeftAxis + PlotWidth);
        _hoverLine.X1 = _hoverLine.X2 = x;
        _hoverLine.Visibility = Visibility.Visible;
        _tipLines.Children.Clear();
        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)(Math.Clamp(t, _from, _to) * 1000)).ToLocalTime().ToString(ChartScale.HoverFormat(_to - _from), Loc.Culture);
        _tipLines.Children.Add(Tip(time, Brush("TextFillColorPrimaryBrush")));
        foreach (var b in _bands)
            if (t >= b.From && t < b.To && b.Label.Length > 0)
                _tipLines.Children.Add(Tip(b.Label, b.Colour.A < 255 ? Brush("TextFillColorPrimaryBrush") : new SolidColorBrush(b.Colour)));
        _tipLines.Children.Add(Tip(Loc.F("In {0}", Format.Power(p.Input)), Brush("SystemFillColorSuccessBrush")));
        _tipLines.Children.Add(Tip(Loc.F("Out {0}", Format.Power(p.Output)), new SolidColorBrush(Orange)));
        _tipLines.Children.Add(Tip(Loc.F("Battery {0}%", p.Soc.ToString("0")), new SolidColorBrush(Blue)));
        // The grid voltage only here, on hover, and only where the station sent one.
        if (double.IsFinite(p.Volts)) _tipLines.Children.Add(Tip(Loc.F("Grid {0}", Format.Voltage(p.Volts)), Brush("TextFillColorSecondaryBrush")));
        if (OtherStation?.Invoke(p.T) is { } station)
            _tipLines.Children.Add(Tip(Loc.F("From {0}, not this station", station), Brush("TextFillColorSecondaryBrush")));
        _tip.Visibility = Visibility.Visible;
        // In the corner away from the mouse, so it never covers the line being read.
        _tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var left = x > LeftAxis + PlotWidth / 2;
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
