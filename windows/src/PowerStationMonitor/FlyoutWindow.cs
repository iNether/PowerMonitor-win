// SPDX-License-Identifier: GPL-2.0-or-later
// The window that opens from the tray icon: battery, time until empty, power in
// and out, grid, and the outputs; in the Ukrainian build, the planned outage
// schedule with the countdown to the end of the outage. Opens above the icon, closes when it loses
// focus, like the Mac app's menu bar popover. Built in code, no XAML.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerStationMonitor;

sealed class FlyoutWindow : Window
{
    const int WidthDip = 340, HeightDip = 400, OutageHeightDip = 250, Margin = 12;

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
    // The planned outage card (Ukrainian build).
    readonly Border _outage = new() { Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    readonly TextBlock _outTitle = new() { Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _outCountdown = new() { Style = Style("SubtitleTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _outText = new() { Style = Style("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _outDetail = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly Grid _outToday = SlotRow(), _outTomorrow = SlotRow();
    readonly TextBlock _outTomorrowLabel = new() { Text = "Tomorrow", Style = Style("CaptionTextBlockStyle") };
    readonly TextBlock _outEmergency = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _outStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    DateTimeOffset _hiddenAt;
    // Ticks once a second while the window is open, for "Updated 12 s ago" and the
    // connecting countdown.
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clock;

    public FlyoutWindow(MonitorHost host)
    {
        _host = host;
        Title = "Power Station Monitor";
        SystemBackdrop = new DesktopAcrylicBackdrop();

        var secondary = Brush("TextFillColorSecondaryBrush");
        _source.Foreground = secondary;
        _average.Foreground = secondary;
        _status.Foreground = secondary;
        _outDetail.Foreground = secondary;
        _outStatus.Foreground = secondary;
        _outTomorrowLabel.Foreground = secondary;
        _outEmergency.Foreground = Brush("SystemFillColorCautionBrush");
        BuildOutageCard();
        _level.Background = Brush("ControlStrongFillColorDefaultBrush"); // the ring's track
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Header: name and connection on the left, Close in the top-right corner. Close
        // only hides the window: the app stays in the tray (and on the taskbar).
        var close = IconButton("\uE8BB", "Close", 12);
        close.Click += (_, _) => Hide();
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_title);
        names.Children.Add(_source);
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(names);
        Grid.SetColumn(close, 1);
        close.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(close);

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

        // Footer: Settings in the bottom-left corner, the status, Refresh on the right.
        var settings = IconButton("\uE713", "Settings");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var refresh = IconButton("\uE72C", "Refresh");
        refresh.Click += (_, _) => _host.Refresh();
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(settings);
        Grid.SetColumn(_status, 1);
        footer.Children.Add(_status);
        Grid.SetColumn(refresh, 2);
        footer.Children.Add(refresh);

        var root = new StackPanel { Padding = new Thickness(16, 12, 12, 12), Spacing = 16 };
        root.Children.Add(header);
        root.Children.Add(battery);
        root.Children.Add(_rows);
        root.Children.Add(_outage);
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

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => UpdateStatus();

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
        var height = HeightDip + (_host.Outages.On ? OutageHeightDip : 0);
        int w = (int)(WidthDip * scale), h = (int)(height * scale), m = (int)(Margin * scale);
        // Next to the icon, inside the work area (which leaves out the taskbar,
        // wherever it is).
        var x = Math.Clamp(anchor.X - w / 2, area.X + m, area.X + area.Width - w - m);
        var y = anchor.Y > area.Y + area.Height / 2 ? area.Y + area.Height - h - m : area.Y + m;
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        AppWindow.Show(true);
        Activate();
        _clock.Start();
    }

    public void Hide()
    {
        _clock.Stop();
        if (!AppWindow.IsVisible) return;
        AppWindow.Hide();
        _hiddenAt = DateTimeOffset.Now;
    }

    void Update()
    {
        var r = _host.Latest;
        _title.Text = _host.Station is { } s ? s.Name ?? s.Model : r?.Model ?? "Power station";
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
            // Over Wi-Fi the AC300/AC500 register map has no DC output power and no grid
            // voltage, so say so rather than show a dash that looks like a fault.
            var wifi = _host.Settings.Connection == Connection.Wifi;
            Row("Input", $"{Format.Power(r.TotalIn)}   (AC {Format.Power(r.AcIn)}, DC {Format.Power(r.DcIn)})");
            Row("Output", r.DcOut is null && wifi
                ? $"{Format.Power(r.TotalOut)}   (AC only: DC output isn't sent over Wi-Fi)"
                : $"{Format.Power(r.TotalOut)}   (AC {Format.Power(r.AcOut)}, DC {Format.Power(r.DcOut)})");
            var level = r.GridVoltage is { } gv ? _host.Settings.GridRange.Level(gv) : VoltageLevel.Normal;
            Row("Grid", r.GridVoltage is { } v ? Format.Voltage(v) : wifi ? "Voltage isn't sent over Wi-Fi" : "—", level switch
            {
                VoltageLevel.Warning => Brush("SystemFillColorCautionBrush"),
                VoltageLevel.Danger => Brush("SystemFillColorCriticalBrush"),
                _ => null,
            });
            Row("AC output", OnOff(r.AcOn) + (Format.AcMode(r.AcMode) is { } mode ? $", {mode}" : ""));
            Row("DC output", OnOff(r.DcOn));
        }

        UpdateOutage();
        UpdateStatus();
    }

    void BuildOutageCard()
    {
        _outage.Background = Brush("CardBackgroundFillColorDefaultBrush");
        _outage.BorderBrush = Brush("CardStrokeColorDefaultBrush");
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_outTitle);
        Grid.SetColumn(_outCountdown, 1);
        head.Children.Add(_outCountdown);
        ToolTipService.SetToolTip(_outCountdown,
            "Time to the planned end of the outage. Red: the planned end has passed and the grid is still off.");

        // Today's and tomorrow's half hours, with the hours under them.
        var hours = new Grid();
        for (var i = 0; i < 4; i++) hours.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (text, col, align) in new[] { ("00", 0, HorizontalAlignment.Left), ("06", 1, HorizontalAlignment.Left),
                     ("12", 2, HorizontalAlignment.Left), ("18", 3, HorizontalAlignment.Left), ("24", 3, HorizontalAlignment.Right) })
        {
            var t = new TextBlock { Text = text, Style = Style("CaptionTextBlockStyle"), HorizontalAlignment = align,
                Foreground = Brush("TextFillColorTertiaryBrush") };
            Grid.SetColumn(t, col);
            hours.Children.Add(t);
        }
        var today = new TextBlock { Text = "Today", Style = Style("CaptionTextBlockStyle"), Foreground = Brush("TextFillColorSecondaryBrush") };
        var timeline = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 3; i++) timeline.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(FrameworkElement e, int row, int col) { Grid.SetRow(e, row); Grid.SetColumn(e, col); timeline.Children.Add(e); }
        Put(today, 0, 0);
        Put(_outToday, 0, 1);
        Put(_outTomorrowLabel, 1, 0);
        Put(_outTomorrow, 1, 1);
        Put(hours, 2, 1);
        AutomationProperties.SetName(timeline, "Outage schedule for today and tomorrow");

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(head);
        stack.Children.Add(_outText);
        stack.Children.Add(_outDetail);
        stack.Children.Add(timeline);
        stack.Children.Add(_outEmergency);
        stack.Children.Add(_outStatus);
        _outage.Child = stack;
    }

    /// <summary>48 half-hour cells in a row.</summary>
    static Grid SlotRow()
    {
        var g = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 48; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cell = new Microsoft.UI.Xaml.Shapes.Rectangle { Margin = new Thickness(0.5, 0, 0.5, 0), RadiusX = 1, RadiusY = 1 };
            Grid.SetColumn(cell, i);
            g.Children.Add(cell);
        }
        return g;
    }

    void ShowSlots(Grid row, Slot[]? slots, int pastBefore)
    {
        var on = Brush("ControlStrongFillColorDisabledBrush");
        var off = Brush("SystemFillColorCriticalBrush");
        var maybe = Brush("SystemFillColorCautionBrush");
        for (var i = 0; i < 48 && i < row.Children.Count; i++)
        {
            var cell = (Microsoft.UI.Xaml.Shapes.Rectangle)row.Children[i];
            cell.Fill = slots?[i] switch { Slot.Off => off, Slot.Maybe => maybe, _ => on };
            // The half hours already gone are faded.
            cell.Opacity = i < pastBefore ? 0.35 : 1;
        }
    }

    void UpdateOutage()
    {
        var input = _host.OutageNow();
        _outage.Visibility = input is null ? Visibility.Collapsed : Visibility.Visible;
        if (input is null) return;
        var info = OutageText.Info(input);
        _outTitle.Text = $"Planned outages · {info.Title}";
        _outText.Text = info.Text;
        _outDetail.Text = info.Detail ?? "";
        _outDetail.Visibility = info.Detail is null ? Visibility.Collapsed : Visibility.Visible;
        _outDetail.Foreground = info.Verdict switch
        {
            OutageVerdict.Short => Brush("SystemFillColorCriticalBrush"),
            OutageVerdict.Tight => Brush("SystemFillColorCautionBrush"),
            _ => Brush("TextFillColorSecondaryBrush"),
        };
        if (info.Countdown is { } c)
        {
            _outCountdown.Text = c.Text;
            _outCountdown.Foreground = Brush(c.Overdue ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush");
            AutomationProperties.SetName(_outCountdown, c.Overdue
                ? $"{c.Text[1..]} past the planned end of the outage" : $"{c.Text[1..]} until the planned end of the outage");
            _outCountdown.Visibility = Visibility.Visible;
        }
        else _outCountdown.Visibility = Visibility.Collapsed;
        var past = (int)((info.Now - info.DayStart).TotalMinutes / 30);
        ShowSlots(_outToday, info.Today, info.Today is null ? 48 : past);
        ShowSlots(_outTomorrow, info.Tomorrow, 0);
        _outTomorrow.Visibility = _outTomorrowLabel.Visibility = info.Tomorrow is null ? Visibility.Collapsed : Visibility.Visible;
        _outEmergency.Text = info.Emergency ?? "";
        _outEmergency.Visibility = info.Emergency is null ? Visibility.Collapsed : Visibility.Visible;
        var status = _host.Outages.Status;
        if (_host.Outages.Region.Attribution is { } credit) status += $"\n{credit.Text}";
        _outStatus.Text = status;
    }

    void UpdateStatus()
    {
        var now = DateTimeOffset.Now;
        _status.Text = _host.Problem is { } p ? p
            : _host.LastReading is { } t ? Format.Updated(now - t)
            : Format.Connecting(now - (_host.ConnectingSince ?? now));
        ToolTipService.SetToolTip(_status, _host.LastReading is { } at ? $"Last reading at {at:HH:mm:ss}" : null);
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
    static Button IconButton(string glyph, string tip, double size = 16)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = size },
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
