// SPDX-License-Identifier: GPL-2.0-or-later
// The window that opens from the tray icon: battery, time until empty, power in
// and out, grid, and the outputs; in the Ukrainian build, the planned outage
// schedule with the countdown to the end of the outage. Opens above the icon, closes
// when it loses focus, like the Mac app's menu bar popover. Detached, it is an
// ordinary window that stays open where it was put. Built in code, no XAML.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerMonitor;

sealed class FlyoutWindow : Window
{
    const int WidthDip = 340, HeightDip = 580, OutageHeightDip = 440, ChartDip = 180, Margin = 12;

    readonly MonitorHost _host;
    // Windows' own type ramp (Body, BodyStrong, Caption, Subtitle) and theme brushes,
    // so sizes, weights and colours match the rest of Windows 11.
    readonly TextBlock _title = new() { Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _source = new() { Style = Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    // The charge in the ring: the number, with a smaller % sign, centred on the glyphs
    // themselves (no room for descenders below, no side bearings) so it sits in the middle.
    readonly TextBlock _percent = new()
    {
        Style = Style("SubtitleTextBlockStyle"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextLineBounds = TextLineBounds.Tight,
        OpticalMarginAlignment = OpticalMarginAlignment.TrimSideBearings,
    };
    readonly TextBlock _eta = new() { Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _average = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    // The battery ring: a determinate ProgressRing, like the battery in Windows' quick settings.
    readonly ProgressRing _level = new() { IsIndeterminate = false, Minimum = 0, Maximum = 100, Width = 72, Height = 72 };
    readonly Grid _rows = new() { ColumnSpacing = 12, RowSpacing = 8 };
    // The ring and the times beside it; hidden in outage-only mode with the rows.
    readonly Grid _battery = new() { ColumnSpacing = 16 };
    readonly HistoryChart _chart;
    double? _capacity;
    readonly ToggleSwitch _acSwitch = OutputSwitch(Loc.T("AC output"));
    readonly ToggleSwitch _dcSwitch = OutputSwitch(Loc.T("DC output"));
    // Set while Update moves the switches to the station's state, so that isn't taken for a flip.
    bool _showing;
    bool _asking;
    readonly TextBlock _status = new()
    {
        Style = Style("CaptionTextBlockStyle"),
        TextWrapping = TextWrapping.Wrap,
        // A long error wraps to a second line rather than being cut.
        MaxLines = 2,
        TextAlignment = TextAlignment.Right,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
    };
    // The planned outage card (Ukrainian build), after the Mac app's.
    readonly ScheduleCard _outage;
    readonly Button _detach = IconButton("\uE8A7", Loc.T("Detach"), 12);
    readonly Button _appIcon;
    bool _releasing;
    // Opening and closing slide like the taskbar's own flyouts (the hidden icons, the
    // input language): from the taskbar edge with a fade, the reverse on close.
    // _shown runs from 0 (at the edge, faded out) to 1 (in place); _target is where
    // it's heading. Attached only: detached, it's an ordinary window.
    PointInt32 _rest;
    int _slidePx; // towards the taskbar: positive below, negative above
    double _shown = 1, _from = 1, _target = 1;
    readonly System.Diagnostics.Stopwatch _motion = new();
    bool _moving;
    readonly ThemeBrushes _theme = new();
    bool _detached;
    bool _fromBottom; // shown above a bottom taskbar: grows upward
    Grid? _root;
    // Detached, the header (left of the buttons) is the window's title bar: Windows
    // itself moves the window when it's pressed and dragged, as with any title bar.
    FrameworkElement _names = null!;
    RectInt32? _caption;
    // Saves where the window was moved to once it has stopped moving.
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _moved;
    // Ticks once a second while the window is open, for "12s ago" beside Refresh and the
    // connecting countdown.
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clock;

    public FlyoutWindow(MonitorHost host)
    {
        _host = host;
        Title = "Power Monitor";
        AppIcon.Apply(AppWindow);
        SystemBackdrop = new DesktopAcrylicBackdrop();

        foreach (var t in new[] { _source, _average, _status })
            _theme.Set(t, TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _outage = new ScheduleCard(() => _host.Settings.ScheduleStyle,
            style => _host.Remember(x => x with { ScheduleStyle = style }),
            () => _host.Settings.ScheduleCollapsed,
            collapsed => _host.Remember(x => x with { ScheduleCollapsed = collapsed }),
            () => _host.Settings.ScheduleColours);
        _outage.HeightChanged += FitLater;
        _theme.Set(_level, Control.BackgroundProperty, "ControlStrongFillColorDefaultBrush"); // the ring's track
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _acSwitch.Toggled += (_, _) => _ = FlipAsync(Output.Ac, _acSwitch);
        _dcSwitch.Toggled += (_, _) => _ = FlipAsync(Output.Dc, _dcSwitch);

        // Header: name and connection on the left; Detach and Close in the top-right
        // corner. Close only hides the window: the app stays in the tray (and on the
        // taskbar). Detached, dragging the header moves the window.
        var close = IconButton("\uE8BB", Loc.T("Close"), 12);
        close.Click += (_, _) => Hide();
        _detach.Click += (_, _) => SetDetached(!_detached);
        var names = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent), // so the whole area takes the drag
        };
        names.Children.Add(_title);
        names.Children.Add(_source);
        _names = names;
        // The app's icon in the top-left corner opens the project's page on GitHub.
        _appIcon = AppIconButton();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_appIcon);
        Grid.SetColumn(names, 1);
        header.Children.Add(names);
        Grid.SetColumn(_detach, 2);
        _detach.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(_detach);
        Grid.SetColumn(close, 3);
        close.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(close);

        // Battery: the ring with the percentage inside, the time estimate beside it.
        var ring = new Grid { Width = 72, Height = 72 };
        ring.Children.Add(_level);
        ring.Children.Add(_percent);
        var times = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        times.Children.Add(_eta);
        times.Children.Add(_average);
        var battery = _battery;
        battery.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        battery.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        battery.Children.Add(ring);
        Grid.SetColumn(times, 1);
        battery.Children.Add(times);

        // Footer on the window's own bottom edge: Settings in the bottom-left corner,
        // Refresh in the bottom-right corner with the status hugging it on its left.
        var settings = IconButton("\uE713", Loc.T("Settings"));
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var refresh = IconButton("\uE72C", Loc.T("Refresh"));
        refresh.Click += (_, _) => _host.Refresh();
        var footer = new Grid { ColumnSpacing = 4 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(settings);
        Grid.SetColumn(_status, 1);
        footer.Children.Add(_status);
        Grid.SetColumn(refresh, 2);
        footer.Children.Add(refresh);

        // The header stays at the top (it's the title bar when detached) and the footer at
        // the bottom; what's between them scrolls when the outage card makes it too tall.
        header.Margin = new Thickness(16, 12, 12, 0);
        var body = new StackPanel { Padding = new Thickness(16, 16, 12, 0), Spacing = 16 };
        body.Children.Add(battery);
        body.Children.Add(_rows);
        // Zooms like the full history window; its buttons go back to the last 15 minutes, hour or day,
        // and a double-click to the last 15 minutes.
        _chart = new HistoryChart(_host.HistoryPoints, _host.HistoryEarliest, () => _host.Settings.HistoryKeepMinutes * 60.0, 130,
            [900, 3600, 86400], all: false, home: () => _host.Settings.ChartRangeKept,
            spanChosen: range => _host.Remember(x => x with { ChartRange = range }), fullButton: true, doubleClick: 900);
        _chart.OtherStation = _host.OtherStationAt;
        _chart.FullHistoryRequested += () => FullHistoryRequested?.Invoke();
        body.Children.Add(_chart.View);
        body.Children.Add(_outage.View);
        footer.Margin = new Thickness(4);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(header);
        var scroll = new ScrollViewer { Content = body };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        _root = root;
        // Light or dark mode switched: look the brushes up again and redraw the rest.
        _theme.Watch(root);
        _theme.Changed += Update;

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
            if (_releasing) return;
            e.Cancel = true; // Alt+F4 hides it; Quit is in the tray menu
            Hide();
        };
        Activated += (_, e) =>
        {
            // Attached to the taskbar it closes when it loses focus; detached it stays open.
            if (e.WindowActivationState == WindowActivationState.Deactivated && !_detached) Hide();
        };
        _moved = DispatcherQueue.CreateTimer();
        _moved.Interval = TimeSpan.FromSeconds(1);
        _moved.IsRepeating = false;
        _moved.Tick += (_, _) => RememberPlace();
        AppWindow.Changed += (_, e) =>
        {
            if (_detached && e.DidPositionChange) _moved.Start(); // restarts while it moves
        };
        // Not LayoutUpdated: that fires for every layout on this thread, any window's, so it
        // kept a closed window alive and ran on it after it closed (opening Settings crashed).
        root.SizeChanged += (_, _) => UpdateCaption();
        _names.SizeChanged += (_, _) => UpdateCaption();
        _detached = host.Settings.WindowDetached;
        ShowDetached();

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => UpdateStatus();

        // Hidden, it waits: Show brings it up to date first.
        _host.Changed += UpdateIfOpen;
        Update();
    }

    void UpdateIfOpen()
    {
        if (!_releasing && AppWindow.IsVisible) Update();
    }

    /// <summary>The gear button was pressed.</summary>
    public event Action? SettingsRequested;
    public event Action? FullHistoryRequested;

    /// <summary>Coloured stretches on the chart: the outages build's planned outages.</summary>
    public Func<double, double, IEnumerable<ChartBand>>? ChartBands { set => _chart.Bands = value; }

    /// <summary>Open, and not on its way out.</summary>
    public bool IsOpen => AppWindow.IsVisible && _target > 0;

    /// <summary>Detached: an ordinary window that stays open where it's put. Attached: it closes, and opens above the tray icon next time.</summary>
    void SetDetached(bool detached)
    {
        _detached = detached;
        ShowDetached();
        _host.Remember(s => s with { WindowDetached = detached });
        // Attaching closes the window; the next click on the tray icon opens it there.
        if (detached) RememberPlace();
        else Hide();
    }

    void ShowDetached()
    {
        if (_detach.Content is FontIcon icon) icon.Glyph = _detached ? "\uE73F" : "\uE8A7";
        var tip = _detached ? Loc.T("Attach to the taskbar") : Loc.T("Detach: keep the window open where you put it");
        ToolTipService.SetToolTip(_detach, tip);
        AutomationProperties.SetName(_detach, _detached ? Loc.T("Attach to the taskbar") : Loc.T("Detach"));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = !_detached;
        // Detached, it's an ordinary window, so it's in Alt+Tab and on the taskbar.
        AppWindow.IsShownInSwitchers = _detached;
        UpdateCaption();
    }

    /// <summary>Makes the header the title bar while detached, and nothing while attached.</summary>
    void UpdateCaption()
    {
        if (_releasing) return; // closed: there's no AppWindow any more
        RectInt32? caption = null;
        if (_detached && _names.XamlRoot is { } xamlRoot && _names.ActualWidth > 0)
        {
            var scale = xamlRoot.RasterizationScale;
            var b = _names.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, _names.ActualWidth, _names.ActualHeight));
            // From the icon to the end of the names, with the padding above; the icon stays a button.
            var left = _appIcon.ActualWidth > 0
                ? _appIcon.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, _appIcon.ActualWidth, 0)).Right
                : 0;
            caption = new RectInt32((int)Math.Round(left * scale), 0, (int)Math.Round((b.Right - left) * scale),
                (int)Math.Round(b.Bottom * scale));
        }
        if (caption.Equals(_caption)) return;
        _caption = caption;
        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (caption is { } rect) source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Caption, [rect]);
        else source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.Caption);
    }

    /// <summary>Keeps where the detached window is, for the next time it opens.</summary>
    void RememberPlace()
    {
        if (!_detached || !AppWindow.IsVisible) return;
        var at = AppWindow.Position;
        if (_host.Settings.WindowX == at.X && _host.Settings.WindowY == at.Y) return;
        _host.Remember(s => s with { WindowX = at.X, WindowY = at.Y });
    }

    public void Show(Native.POINT anchor)
    {
        Update();
        var area = DisplayArea.GetFromPoint(new PointInt32(anchor.X, anchor.Y), DisplayAreaFallback.Nearest).WorkArea;
        var scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        // As tall as the content (so a collapsed schedule opens collapsed, with no frame
        // at full height first), or a guess if it can't be measured yet.
        var height = ContentHeight() ?? HeightDip - (_host.Settings.ChartShown ? 0 : ChartDip) + (_host.Outages.On ? OutageHeightDip : 0);
        int w = (int)(WidthDip * scale), m = (int)(Margin * scale);
        // On a small screen the window is as tall as fits; the rest scrolls.
        var h = Math.Min((int)Math.Ceiling(height * scale) + Chrome(), area.Height - 2 * m);
        // Next to the icon, inside the work area (which leaves out the taskbar,
        // wherever it is). Detached, where it was put, if that's still on a screen.
        var x = Math.Clamp(anchor.X - w / 2, area.X + m, area.X + area.Width - w - m);
        _fromBottom = anchor.Y > area.Y + area.Height / 2;
        var y = _fromBottom ? area.Y + area.Height - h - m : area.Y + m;
        if (_detached && _host.Settings is { WindowX: { } sx, WindowY: { } sy }
            && DisplayArea.GetFromPoint(new PointInt32(sx + w / 2, sy + h / 2), DisplayAreaFallback.None) is { } there)
        {
            var a = there.WorkArea;
            x = Math.Clamp(sx, a.X, Math.Max(a.X, a.X + a.Width - w));
            y = Math.Clamp(sy, a.Y, Math.Max(a.Y, a.Y + a.Height - h));
        }
        var slide = !_detached && Native.AnimationsOn();
        _slidePx = (int)Math.Round(Motion.SlideDip * scale) * (_fromBottom ? 1 : -1);
        // Opening again while it closes carries on from where it is.
        if (!AppWindow.IsVisible) _shown = slide ? 0 : 1;
        _rest = new PointInt32(x, y);
        AppWindow.MoveAndResize(new RectInt32(x, y + Offset(), w, h));
        Fade(_shown);
        // Windows' own fade and zoom for a window that appears would run on top of the slide.
        Native.SetTransitions(WinRT.Interop.WindowNative.GetWindowHandle(this), !slide);
        AppWindow.Show(true);
        Activate();
        _clock.Start();
        if (slide) Animate(1);
        else Settle(1);
        FitLater();
    }

    /// <summary>Fits the height to the content once layout has run.</summary>
    void FitLater() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Fit);

    /// <summary>
    /// Makes the window as tall as its content, so a collapsed schedule leaves no gap.
    /// Above a bottom taskbar the bottom edge stays put; otherwise the top does. On a
    /// small screen it stops at the work area and the middle scrolls.
    /// </summary>
    /// <summary>How tall the content wants to be, in DIPs, at the window's width; null if it can't be measured yet.</summary>
    double? ContentHeight()
    {
        if (_root is null) return null;
        var width = _root.ActualWidth > 0 ? _root.ActualWidth : WidthDip;
        // With unlimited height the scrolling middle asks for all of its content.
        _root.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        return _root.DesiredSize.Height is var h && h > 0 ? h : null;
    }

    /// <summary>The thin border around the content, in pixels.</summary>
    int Chrome() => Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);

    void Fit()
    {
        if (!AppWindow.IsVisible || _root is null || ContentHeight() is not { } content) return;
        var scale = _root.XamlRoot?.RasterizationScale ?? 1;
        var chrome = Chrome();
        // Attached, where it rests: it may be part-way through its slide.
        var pos = _detached ? AppWindow.Position : _rest;
        var area = DisplayArea.GetFromPoint(new PointInt32(pos.X + AppWindow.Size.Width / 2, pos.Y), DisplayAreaFallback.Nearest).WorkArea;
        var m = _detached ? 0 : (int)(Margin * scale);
        var h = Math.Min((int)Math.Ceiling(content * scale) + chrome, area.Height - 2 * m);
        if (Math.Abs(h - AppWindow.Size.Height) <= 2) return;
        var y = !_detached && _fromBottom ? pos.Y + AppWindow.Size.Height - h : pos.Y;
        y = Math.Clamp(y, area.Y + m, Math.Max(area.Y + m, area.Y + area.Height - h - m));
        if (!_detached) _rest = new PointInt32(pos.X, y);
        AppWindow.MoveAndResize(new RectInt32(pos.X, y + (_detached ? 0 : Offset()), AppWindow.Size.Width, h));
    }

    public void Hide()
    {
        _clock.Stop();
        if (_releasing || !AppWindow.IsVisible || _target == 0) return;
        RememberPlace(); // in case it was moved some other way, like Win+arrow
        HideStarted?.Invoke();
        if (!_detached && Native.AnimationsOn()) Animate(0);
        else Settle(0);
    }

    /// <summary>Moves the window to where it rests, plus the part of the slide still to go.</summary>
    int Offset() => (int)Math.Round(_slidePx * (1 - _shown));

    void Fade(double shown)
    {
        if (Content is UIElement root) root.Opacity = shown;
    }

    /// <summary>Slides towards shown (1) or hidden (0), from wherever it is now.</summary>
    void Animate(double target)
    {
        _from = _shown;
        _target = target;
        _motion.Restart();
        if (_moving) return;
        _moving = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, object e)
    {
        var opening = _target > _from;
        // A part-way start takes the matching part of the time.
        var ms = (opening ? Motion.OpenMs : Motion.CloseMs) * Math.Abs(_target - _from);
        var t = ms <= 0 ? 1 : Math.Min(1, _motion.Elapsed.TotalMilliseconds / ms);
        if (t >= 1)
        {
            Settle(_target);
            return;
        }
        var eased = opening ? Motion.Decelerate(t) : Motion.Accelerate(t);
        _shown = _from + (_target - _from) * eased;
        AppWindow.Move(new PointInt32(_rest.X, _rest.Y + Offset()));
        Fade(_shown);
    }

    /// <summary>Ends the slide in place (1) or hidden (0).</summary>
    void Settle(double target)
    {
        if (_moving)
        {
            CompositionTarget.Rendering -= OnFrame;
            _moving = false;
        }
        _target = target;
        _shown = 1; // hidden, it's put back in place for next time
        Fade(1);
        if (_releasing) return;
        if (AppWindow.IsVisible && !_detached) AppWindow.Move(_rest);
        if (target > 0) return;
        AppWindow.Hide();
        Hidden?.Invoke();
    }

    /// <summary>The window started to close (it slides away first).</summary>
    public event Action? HideStarted;

    /// <summary>The window was hidden (closed, or lost focus while attached).</summary>
    public event Action? Hidden;

    /// <summary>Closes the window for good and lets go of the host, so its memory can be freed.</summary>
    public void Release()
    {
        _releasing = true;
        if (_moving) CompositionTarget.Rendering -= OnFrame;
        _moving = false;
        _clock.Stop();
        _moved.Stop();
        _host.Changed -= UpdateIfOpen;
        Close();
    }

    void Update()
    {
        // Outage-only mode: no station, so just the schedule.
        var only = _host.Settings.OutageOnly;
        _battery.Visibility = _rows.Visibility = only ? Visibility.Collapsed : Visibility.Visible;
        _chart.View.Visibility = only || !_host.Settings.ChartShown ? Visibility.Collapsed : Visibility.Visible;
        var r = only ? null : _host.Latest;
        _title.Text = only ? Loc.T("Planned outages") : _host.StationName ?? r?.Model ?? Loc.T("Power station");
        // No serial number on the window: it would be in every screenshot (it's in Settings).
        _source.Text = _host.SourceText;
        _percent.Inlines.Clear();
        if (r?.Soc is { } soc)
        {
            _percent.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{soc:0}" });
            _percent.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "%", FontSize = 13 });
        }
        else _percent.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "—" });
        AutomationProperties.SetName(_percent, r?.Soc is { } charge ? Loc.F("Battery {0} percent", charge.ToString("0")) : Loc.T("Battery level unknown"));
        _level.Value = r?.Soc ?? 0;
        var eta = Format.Eta(_host.Estimate);
        // The outage countdown stays by the queue in the schedule card, not here.
        _eta.Text = eta is null ? "" : char.ToUpper(eta[0], Loc.Culture) + eta[1..];
        _average.Text = _host.Average?.Net is { } net ? Loc.F("5-min average {0} W", net.ToString("+0;-0")) : "";

        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        if (r is not null)
        {
            if (r.IsInverter) InverterRows(r);
            else if (r.IsBattery) BatteryRows(r);
            else StationRows(r);
        }

        // The station's history; outage-only mode reads no station, so it has none. The chart's
        // top follows the station's capacity with the packs it has; the last one known stays
        // while the station is away, so the chart doesn't jump.
        if (_host.Latest?.CapacityWhNow is { } capacity) _capacity = capacity;
        if (!_host.Settings.OutageOnly && _host.Settings.ChartShown)
            _chart.Refresh(_host.Settings.ChartTopWatts, _capacity);
        UpdateOutage();
        UpdateStatus();
        FitLater();
    }

    void UpdateOutage()
    {
        var input = _host.OutageNow();
        _outage.View.Visibility = input is null ? Visibility.Collapsed : Visibility.Visible;
        if (input is null) return;
        var status = _host.Outages.Status;
        if (_host.Outages.Region.Attribution is { } credit) status += "\n" + Loc.T(credit.Text);
        _outage.Countdown = OutageText.Countdown(input);
        // When nothing counts down an outage the station is in: the schedule's timer, as on the taskbar.
        var timer = _outage.Countdown is null ? Outages.Timer(input.Periods, input.Now) : null;
        _outage.Timer = timer;
        _outage.TimerLine = timer is null ? null : OutageText.ScheduleLine(input, timer);
        var s = _host.Settings;
        var crossed = OutageText.BoltCrossed(input) == true;
        var tint = s.OutageColours ? (crossed ? s.OutageSoonColour : s.OutageBackColour) : null;
        _outage.BoltLook = (s.OutageIcon, tint, s.OutageTimerColour || !s.OutageIcon ? tint : null);
        _outage.IfGridOffNow = _host.IfGridOffNow(input);
        _outage.IfGridOffByHistory = _outage.IfGridOffNow is null ? null : _host.IfGridOffByHistory(input);
        var info = OutageText.Info(input);
        // Tomorrow not published yet: a guess from the kept plans, drawn faded.
        _outage.Guess = info.Tomorrow is null ? Guess(info) : null;
        _outage.Show(info, status);
    }

    // The guess is worked out at the start and again only for new plans, another queue or another day.
    (DateTimeOffset Tomorrow, string Queue)? _guessKey;
    object? _guessPlans;
    OutageGuess? _guess;

    OutageGuess? Guess(OutageInfo info)
    {
        var tomorrow = Outages.KyivDay(info.DayStart.AddHours(36));
        // The kept plans are a new list only when a download changed them.
        var plans = _host.Outages.PlanDays;
        var key = (tomorrow, _host.Outages.Queue);
        if (_guessKey == key && ReferenceEquals(_guessPlans, plans)) return _guess;
        _guessKey = key;
        _guessPlans = plans;
        if (OutageGuess.For(plans, _host.Outages.Queue, tomorrow, _host.PlanSteps()) is { Any: true } g)
        {
            var (minutes, steps, pastYears) = _host.GuessHistory((OutageGuess.LookBack + 1) * 86400.0, tomorrow);
            _guess = g.WithActual(minutes, tomorrow, steps).WithPastYears(pastYears);
        }
        else _guess = null;
        return _guess;
    }

    void StationRows(Reading r)
    {
        // "--" means the station sent no value. Whatever it does send is shown, so a
        // newer firmware or another model that sends more fills these in by itself.
        Row(Loc.T("Input"), $"{Watts(r.TotalIn)}   ({Loc.F("AC {0}, DC {1}", Watts(r.AcIn), Watts(r.DcIn))})");
        Row(Loc.T("Output"), $"{Watts(r.TotalOut)}   ({Loc.F("AC {0}, DC {1}", Watts(r.AcOut), Watts(r.DcOut))})");
        // No row at all when the station is on the grid but reports 0 V (an AC500 over Wi-Fi).
        if (!r.GridVoltageHidden)
            Row(Loc.T("Grid"), r.GridVoltage is { } v ? Format.Voltage(v) : NoData, GridBrush(r));
        SwitchRow(Loc.T("AC output"), Format.AcMode(r.AcMode), _acSwitch, r.AcOn, r.CanSwitch.Contains(Output.Ac));
        SwitchRow(Loc.T("DC output"), null, _dcSwitch, r.DcOn, r.CanSwitch.Contains(Output.Dc));
    }

    /// <summary>
    /// A home inverter: where the power comes from and goes, as its own app shows it. It has
    /// no outputs to switch, and the app only reads it.
    /// </summary>
    void InverterRows(Reading r)
    {
        Row(Loc.T("Solar"), Watts(r.DcIn));
        var flow = r.GridWatts switch
        {
            > PowerAverage.IdleWatts and var w => Loc.F("buying {0}", Format.Power(w)),
            < -PowerAverage.IdleWatts and var w => Loc.F("selling {0}", Format.Power(-w)),
            null => null,
            _ => Loc.T("idle"),
        };
        var volts = r.GridVoltage is { } v ? Format.Voltage(v) : null;
        Row(Loc.T("Grid"), volts is null && flow is null ? NoData : string.Join(", ", new[] { volts, flow }.Where(x => x is not null)), GridBrush(r));
        Row(Loc.T("Home"), Watts(r.AcOut));
        Row(Loc.T("Battery"), BatteryFlow(r));
    }

    /// <summary>A battery's own BMS: which way the power flows, and the pack's voltage and current.</summary>
    void BatteryRows(Reading r)
    {
        Row(Loc.T("Battery"), BatteryFlow(r));
        Row(Loc.T("Voltage"), r.BatteryVolts is { } v ? Format.PackVoltage(v) : NoData);
        Row(Loc.T("Current"), r.BatteryAmps is { } a ? Format.Current(a) : NoData);
    }

    static string BatteryFlow(Reading r) => r.BatteryWatts switch
    {
        > PowerAverage.IdleWatts and var w => Loc.F("charging {0}", Format.Power(w)),
        < -PowerAverage.IdleWatts and var w => Loc.F("discharging {0}", Format.Power(-w)),
        null => NoData,
        _ => Loc.T("idle"),
    };

    Brush? GridBrush(Reading r) =>
        (r.GridVoltage is { } gv ? _host.Settings.GridRange.Level(gv) : VoltageLevel.Normal) switch
        {
            VoltageLevel.Warning => Brush("SystemFillColorCautionBrush"),
            VoltageLevel.Danger => Brush("SystemFillColorCriticalBrush"),
            _ => null,
        };

    string? _statusTip;

    void UpdateStatus()
    {
        var now = DateTimeOffset.Now;
        if (_host.Settings.OutageOnly)
        {
            // The schedule card says when the schedule was downloaded.
            _status.Text = "";
            ToolTipService.SetToolTip(_status, null);
            _statusTip = null;
            return;
        }
        // A few words beside Refresh; the whole error is in the tooltip, a sentence a line.
        _status.Text = _host.Problem is { } p ? Format.Problem(p)
            : _host.LastReading is { } t ? Format.Ago(now - t) ?? ""
            : Format.Connecting(now - (_host.ConnectingSince ?? now));
        var tip = _host.Problem is { } full ? Format.ProblemLines(full)
            : _host.LastReading is { } at ? Loc.F("Last reading at {0}", at.ToString("HH:mm:ss")) : null;
        if (tip == _statusTip) return;
        _statusTip = tip;
        ToolTipService.SetToolTip(_status, tip is null ? null
            : new ToolTip { Content = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 } });
    }

    const string NoData = "--";

    static string Watts(double? w) => w is null ? NoData : Format.Power(w);

    static string OnOff(bool? on) => on switch { true => Loc.T("On"), false => Loc.T("Off"), null => NoData };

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

    /// <summary>
    /// An output's row: its state in words, and a switch on the right edge when the
    /// station reports the state and the model can switch it, as in the Mac app.
    /// </summary>
    void SwitchRow(string label, string? detail, ToggleSwitch toggle, bool? on, bool canSwitch)
    {
        var text = OnOff(on) + (detail is { } d ? $", {d}" : "");
        if (on is not { } isOn || !canSwitch)
        {
            Row(label, text);
            return;
        }
        var row = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock
        {
            Text = label,
            Style = Style("BodyTextBlockStyle"),
            Foreground = Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var cell = new Grid();
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cell.Children.Add(new TextBlock
        {
            Text = text,
            Style = Style("BodyTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        // The switches are kept between updates, so take each out of the row it was in.
        // Parent alone isn't enough: once that row has left the window it reads null
        // while the row still holds the switch, and adding it again throws.
        if (toggle.Tag is Panel previous) previous.Children.Remove(toggle);
        if (toggle.Parent is Panel old) old.Children.Remove(toggle);
        toggle.Tag = cell;
        _showing = true;
        toggle.IsOn = isOn;
        _showing = false;
        toggle.IsEnabled = _host.Connected && !_host.Switching && !_asking;
        Grid.SetColumn(toggle, 1);
        cell.Children.Add(toggle);
        Grid.SetRow(l, row);
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, 1);
        _rows.Children.Add(l);
        _rows.Children.Add(cell);
    }

    static ToggleSwitch OutputSwitch(string name)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            Margin = new Thickness(8, -6, -4, -6), // the switch alone, without the label space
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    /// <summary>
    /// The user flipped an output's switch. Turning one off cuts power to whatever is
    /// plugged in (maybe this PC, or the Wi-Fi router), so that asks first.
    /// </summary>
    async Task FlipAsync(Output output, ToggleSwitch toggle)
    {
        if (_showing || _asking) return;
        var on = toggle.IsOn;
        var name = output == Output.Ac ? "AC" : "DC";
        _asking = true;
        try
        {
            // Turning an output off while it powers something asks first, here in the window.
            // With nothing drawing from it, it switches right away.
            if (!on && InUse(output) && !await ConfirmOffAsync(output))
                return;
            _asking = false;
            if (!await _host.SetOutputAsync(output, on))
                await TellAsync(on ? Loc.F("The station didn't confirm switching {0} on.", name) : Loc.F("The station didn't confirm switching {0} off.", name));
        }
        catch (Exception e)
        {
            _asking = false;
            await TellAsync(Loc.F("Could not switch the {0} output: {1}", name, StationMonitor.ShortMessage(e)));
        }
        finally
        {
            _asking = false;
            Update();
        }
    }

    /// <summary>The output powers something, or the station doesn't say how much it gives.</summary>
    bool InUse(Output output) =>
        (output == Output.Ac ? _host.Latest?.AcOut : _host.Latest?.DcOut) is not { } watts || watts >= 1;

    async Task<bool> ConfirmOffAsync(Output output)
    {
        var r = _host.Latest;
        var now = Watts(output == Output.Ac ? r?.AcOut : r?.DcOut);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = output == Output.Ac ? Loc.T("Turn off AC output?") : Loc.T("Turn off DC output?"),
            Content = output == Output.Ac
                ? Loc.F("Everything plugged into the AC sockets loses power (now {0}).", now)
                : Loc.F("Everything plugged into the 12 V and USB ports loses power (now {0}).", now),
            PrimaryButtonText = Loc.T("Turn off"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    async Task TellAsync(string message)
    {
        if (Content.XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Power Monitor",
            Content = message,
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }

    /// <summary>A borderless 32x32 icon button, like the ones in Windows' own flyouts.</summary>
    public const string ProjectPage = "https://github.com/iNether/PowerMonitor-win";

    static Button AppIconButton()
    {
        var button = new Button
        {
            Content = new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
                    new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "PowerMonitor-64.png"))),
                Width = 22, Height = 22,
            },
            Width = 36, Height = 36, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        var tip = Loc.T("Power Monitor on GitHub");
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProjectPage) { UseShellExecute = true });
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        return button;
    }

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

    static Brush Brush(string key) => ThemeBrushes.Brush(key);
}
