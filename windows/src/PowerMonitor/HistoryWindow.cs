// SPDX-License-Identifier: GPL-2.0-or-later
// The full history window: all the history kept (three years, older than Settings' "Keep every minute for" in 15-minute steps,
// 7 days by default) on one large chart. Drag across it to zoom into that stretch, as in
// a profiler; the mouse wheel zooms in and out around the pointer, Shift with the wheel
// moves along, and a double-click or All shows everything again. Opened from the button
// beside the window's chart.

using Bluetti.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerMonitor;

sealed class HistoryWindow : Window
{
    const double WidthDip = 980, HeightDip = 480;
    readonly MonitorHost _host;
    readonly HistoryChart _chart;
    readonly Grid _root = new() { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 8 };
    double? _capacity;

    public HistoryWindow(MonitorHost host, Func<double, double, IEnumerable<ChartBand>>? bands = null)
    {
        _host = host;
        Title = Loc.T("Power Monitor history");
        AppIcon.Apply(AppWindow);
        SystemBackdrop = new MicaBackdrop();
        _chart = new HistoryChart(host.HistoryPoints, host.HistoryEarliest, () => History.MaxKeep, 320,
            ChartView.Spans, all: true) { Bands = bands, OtherStation = host.OtherStationAt };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var hint = new TextBlock
        {
            Text = Loc.T("Drag across the chart to zoom in, or use the mouse wheel. Drag with the right button, or Shift and the wheel, to move along; double-click shows it all."),
            Style = Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var s) ? s as Style : null,
            TextWrapping = TextWrapping.Wrap,
        };
        hint.Foreground = ThemeBrushes.Brush("TextFillColorSecondaryBrush");
        _root.Children.Add(hint);
        Grid.SetRow(_chart.View, 1);
        _root.Children.Add(_chart.View);
        // The chart takes the window's height, less the hint and its own buttons.
        _root.SizeChanged += (_, e) => _chart.Height = e.NewSize.Height - 24 - hint.ActualHeight - 8 - 40;
        Content = _root;
        host.Changed += Update;
        Closed += (_, _) => host.Changed -= Update;
        Update();
    }

    void Update()
    {
        if (_host.Latest?.CapacityWhNow is { } capacity) _capacity = capacity;
        _chart.Refresh(_host.Settings.ChartTopWatts, _capacity);
    }

    public void ShowCentered()
    {
        var area = DisplayArea.Primary.WorkArea;
        var scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        int w = Math.Min((int)(WidthDip * scale), area.Width), h = Math.Min((int)(HeightDip * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        Activate();
    }
}
