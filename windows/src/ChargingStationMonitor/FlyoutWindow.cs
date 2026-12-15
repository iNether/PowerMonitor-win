// SPDX-License-Identifier: GPL-2.0-or-later
// The window that opens from the tray icon: battery, time until empty, power in
// and out, grid, and the outputs. Opens above the icon, closes when it loses
// focus, like the Mac app's menu bar popover. Built in code, no XAML.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ChargingStationMonitor;

sealed class FlyoutWindow : Window
{
    const int WidthDip = 340, HeightDip = 400, Margin = 12;

    readonly MonitorHost _host;
    // Windows' own type ramp (Body, BodyStrong, Caption, Subtitle) and theme brushes,
    // so sizes, weights and colours match the rest of Windows 11.
    readonly TextBlock _title = new() { Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _source = new() { Style = Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _percent = new()
    {
        Style = Style("SubtitleTextBlockStyle"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly TextBlock _eta = new() { Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _average = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    // The battery ring: a determinate ProgressRing, like the battery in Windows' quick settings.
    readonly ProgressRing _level = new() { IsIndeterminate = false, Minimum = 0, Maximum = 100, Width = 72, Height = 72 };
    readonly Grid _rows = new() { ColumnSpacing = 12, RowSpacing = 8 };
    readonly TextBlock _status = new()
    {
        Style = Style("CaptionTextBlockStyle"),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };
    DateTimeOffset _hiddenAt;

    public FlyoutWindow(MonitorHost host)
    {
        _host = host;
        Title = "Charging Station Monitor";
        SystemBackdrop = new DesktopAcrylicBackdrop();

        var secondary = Brush("TextFillColorSecondaryBrush");
        _source.Foreground = secondary;
        _average.Foreground = secondary;
        _status.Foreground = secondary;
        _level.Background = Brush("ControlStrongFillColorDefaultBrush"); // the ring's track
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Header: name and connection on the left, Settings in the top-right corner.
        var settings = IconButton("\uE713", "Settings");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_title);
        names.Children.Add(_source);
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(names);
        Grid.SetColumn(settings, 1);
        settings.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(settings);

        // Battery: the ring with the percentage inside, the time estimate beside it.
        var ring = new Grid { Width = 72, Height = 72 };
        ring.Children.Add(_level);
        ring.Children.Add(_percent);
        var times = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        times.Children.Add(_eta);
        times.Children.Add(_average);
        var battery = new Grid { ColumnSpacing = 16 };
        battery.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        battery.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        battery.Children.Add(ring);
        Grid.SetColumn(times, 1);
        battery.Children.Add(times);

        var refresh = IconButton("\uE72C", "Refresh");
        refresh.Click += (_, _) => _host.Refresh();
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_status);
        Grid.SetColumn(refresh, 1);
        footer.Children.Add(refresh);

        var root = new StackPanel { Padding = new Thickness(16, 12, 12, 12), Spacing = 16 };
        root.Children.Add(header);
        root.Children.Add(battery);
        root.Children.Add(_rows);
        root.Children.Add(footer);
        Content = root;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true; // Alt+F4 hides it; Quit is in the tray menu
            Hide();
        };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) Hide();
        };

        _host.Changed += Update;
        Update();
    }

    /// <summary>The gear button was pressed.</summary>
    public event Action? SettingsRequested;

    public bool IsOpen => AppWindow.IsVisible;

    /// <summary>Opens above the tray icon, or closes if it's open. The point is in physical pixels.</summary>
    public void Toggle(Native.POINT anchor)
    {
        if (IsOpen)
        {
            Hide();
            return;
        }
        // A click on the icon while open first takes focus away (which hides the
        // window), then arrives here: don't reopen straight away.
        if (DateTimeOffset.Now - _hiddenAt < TimeSpan.FromMilliseconds(300)) return;
        Show(anchor);
    }

    public void Show(Native.POINT anchor)
    {
        Update();
        var area = DisplayArea.GetFromPoint(new PointInt32(anchor.X, anchor.Y), DisplayAreaFallback.Nearest).WorkArea;
        var scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        int w = (int)(WidthDip * scale), h = (int)(HeightDip * scale), m = (int)(Margin * scale);
        // Next to the icon, inside the work area (which leaves out the taskbar,
        // wherever it is).
        var x = Math.Clamp(anchor.X - w / 2, area.X + m, area.X + area.Width - w - m);
        var y = anchor.Y > area.Y + area.Height / 2 ? area.Y + area.Height - h - m : area.Y + m;
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        AppWindow.Show(true);
        Activate();
    }

    public void Hide()
    {
        if (!AppWindow.IsVisible) return;
        AppWindow.Hide();
        _hiddenAt = DateTimeOffset.Now;
    }

    void Update()
    {
        var r = _host.Latest;
        _title.Text = _host.Station is { } s ? s.Name ?? s.Model : r?.Model ?? "Charging station";
        _source.Text = _host.Station?.Serial is { } serial ? $"{_host.SourceText} · {serial}" : _host.SourceText;
        _percent.Text = r?.Soc is { } soc ? $"{soc:0}%" : "—";
        _level.Value = r?.Soc ?? 0;
        var eta = Format.Eta(_host.Estimate);
        _eta.Text = eta is null ? "" : char.ToUpperInvariant(eta[0]) + eta[1..];
        _average.Text = _host.Average?.Net is { } net ? $"5-min average {net:+0;-0} W" : "";

        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        if (r is not null)
        {
            Row("Input", $"{Format.Power(r.TotalIn)}   (AC {Format.Power(r.AcIn)}, DC {Format.Power(r.DcIn)})");
            Row("Output", $"{Format.Power(r.TotalOut)}   (AC {Format.Power(r.AcOut)}, DC {Format.Power(r.DcOut)})");
            var level = r.GridVoltage is { } gv ? _host.Settings.GridRange.Level(gv) : VoltageLevel.Normal;
            Row("Grid", r.GridVoltage is { } v ? Format.Voltage(v) : "—", level switch
            {
                VoltageLevel.Warning => Brush("SystemFillColorCautionBrush"),
                VoltageLevel.Danger => Brush("SystemFillColorCriticalBrush"),
                _ => null,
            });
            Row("AC output", OnOff(r.AcOn) + (Format.AcMode(r.AcMode) is { } mode ? $", {mode}" : ""));
            Row("DC output", OnOff(r.DcOn));
        }

        _status.Text = _host.Problem is { } p ? p
            : _host.LastReading is { } t ? $"Updated {t:HH:mm:ss}"
            : "Connecting...";
    }

    static string OnOff(bool? on) => on switch { true => "On", false => "Off", null => "—" };

    void Row(string label, string value, Brush? color = null)
    {
        var row = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = label, Style = Style("BodyTextBlockStyle"), Foreground = Brush("TextFillColorSecondaryBrush") };
        var v = new TextBlock { Text = value, Style = Style("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
        if (color is not null) v.Foreground = color;
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _rows.Children.Add(l);
        _rows.Children.Add(v);
    }

    /// <summary>A borderless 32x32 icon button, like the ones in Windows' own flyouts.</summary>
    static Button IconButton(string glyph, string tip)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
}
