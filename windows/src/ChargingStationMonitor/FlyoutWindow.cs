// SPDX-License-Identifier: GPL-2.0-or-later
// The window that opens from the tray icon: battery, time until empty, power in
// and out, grid, and the outputs. Opens above the icon, closes when it loses
// focus, like the Mac app's menu bar popover. Built in code, no XAML.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ChargingStationMonitor;

sealed class FlyoutWindow : Window
{
    const int WidthDip = 340, HeightDip = 400, Margin = 12;

    readonly MonitorHost _host;
    readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _source = new() { FontSize = 12 };
    readonly TextBlock _percent = new() { FontSize = 40, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _eta = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    readonly ProgressBar _level = new() { Minimum = 0, Maximum = 100, Height = 6 };
    readonly Grid _rows = new() { ColumnSpacing = 12, RowSpacing = 6 };
    readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    DateTimeOffset _hiddenAt;

    public FlyoutWindow(MonitorHost host)
    {
        _host = host;
        Title = "Charging Station Monitor";
        SystemBackdrop = new DesktopAcrylicBackdrop();

        var secondary = Brush("TextFillColorSecondaryBrush");
        _source.Foreground = secondary;
        _status.Foreground = secondary;
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var refresh = new Button { Content = "Refresh" };
        refresh.Click += (_, _) => _host.Refresh();
        var settings = new Button { Content = new FontIcon { Glyph = "\uE713", FontSize = 14 } };
        ToolTipService.SetToolTip(settings, "Settings");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(settings);
        buttons.Children.Add(refresh);

        var header = new StackPanel { Spacing = 0 };
        header.Children.Add(_title);
        header.Children.Add(_source);

        var battery = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        battery.Children.Add(_percent);
        battery.Children.Add(_eta);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_status);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new StackPanel { Padding = new Thickness(20, 16, 20, 16), Spacing = 12 };
        root.Children.Add(header);
        root.Children.Add(battery);
        root.Children.Add(_level);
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

        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        if (r is not null)
        {
            Row("Input", $"{Format.Power(r.TotalIn)}   (AC {Format.Power(r.AcIn)}, DC {Format.Power(r.DcIn)})");
            Row("Output", $"{Format.Power(r.TotalOut)}   (AC {Format.Power(r.AcOut)}, DC {Format.Power(r.DcOut)})");
            if (_host.Average?.Net is { } net) Row("5-min average", $"{net:+0;-0} W");
            Row("Grid", r.GridVoltage is { } v ? Format.Voltage(v) : "—");
            Row("AC output", OnOff(r.AcOn) + (Format.AcMode(r.AcMode) is { } mode ? $", {mode}" : ""));
            Row("DC output", OnOff(r.DcOn));
        }

        _status.Text = _host.Problem is { } p ? p
            : _host.LastReading is { } t ? $"Updated {t:HH:mm:ss}"
            : "Connecting...";
    }

    static string OnOff(bool? on) => on switch { true => "On", false => "Off", null => "—" };

    void Row(string label, string value)
    {
        var row = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = label, Foreground = Brush("TextFillColorSecondaryBrush") };
        var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _rows.Children.Add(l);
        _rows.Children.Add(v);
    }

    static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
}
