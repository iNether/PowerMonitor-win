// SPDX-License-Identifier: GPL-2.0-or-later
// The tray app: a notification-area icon showing the battery, a flyout with the
// numbers, and a menu with Refresh and Quit. Reads the station chosen in
// settings.json (the probe's packs and watch commands write it too).

using Bluetti.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using Microsoft.Windows.System.Power;

namespace PowerMonitor;

sealed partial class App : Application, IXamlMetadataProvider
{
    // With no XAML files nothing generates the type information that WinUI needs to
    // load its control styles (XamlControlsResources), and it crashes at startup.
    // The app hands WinUI the provider for its own controls instead.
    readonly XamlControlsXamlMetaDataProvider _xamlTypes = new();
    public IXamlType GetXamlType(Type type) => _xamlTypes.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _xamlTypes.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _xamlTypes.GetXmlnsDefinitions();

    TrayIcon? _tray;
    MonitorHost? _host;
    FlyoutWindow? _flyout;
    SettingsWindow? _settingsWindow;
    HistoryWindow? _historyWindow;
    MenuWindow? _menu;
    TaskbarStrip? _strip;
    DispatcherQueue? _ui;
    MemoryTrim? _trim;
    Notifier? _notifier;
    OutageNotifier? _outageNotifier;
    AutoShutdown? _shutdown;
    ShutdownWindow? _shutdownWindow;
    DispatcherQueueTimer? _noticeTimer;
    // What the last notification was about: a click on the update's opens its page, any other the window.
    bool _lastWasUpdate;
    DateTimeOffset _flyoutHiddenAt;
    bool _quitting;

    public App()
    {
        // The app lives in the tray: closing its last window doesn't quit it, Quit does.
        // (The window is freed when it closes, so at times there is no window at all.)
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        // Errors thrown in UI callbacks land here, not in Program's try block.
        UnhandledException += (_, e) =>
        {
            CrashLog.Report("UI error", e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { Launch(); }
        catch (Exception e)
        {
            CrashLog.Report("Startup error", e);
            Exit();
        }
    }

    void Launch()
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        var ui = DispatcherQueue.GetForCurrentThread();
        Startup.MoveOldEntry();

        _ui = ui;
        _host = new MonitorHost(ui);
        // The language comes from Settings, or Windows' display language; changing it restarts the app.
        Loc.Use(_host.Settings.Language);
        _tray = new TrayIcon();

        _host.Changed += UpdateTray;
        _tray.AppearanceChanged += UpdateTray;
        _tray.Clicked += ToggleFlyout;
        _tray.MenuRequested += ShowMenu;
        _tray.NotificationClicked += () =>
        {
            if (_lastWasUpdate && _host?.Update is { } update) Channel.Open(update.Page);
            else if (_host is not null && Native.GetCursorPos(out var at)) Flyout().Show(at);
        };
        // Low battery, the grid, the connection: checked with each reading, and every
        // 30 seconds for when readings stop coming.
        _notifier = new Notifier(() => _host.Settings);
        _outageNotifier = new OutageNotifier(() => _host.Settings);
        _shutdown = new AutoShutdown(() => _host.Settings);
        _host.Changed += CheckNotices;
        _noticeTimer = ui.CreateTimer();
        _noticeTimer.Interval = TimeSpan.FromSeconds(30);
        _noticeTimer.Tick += (_, _) => CheckNotices();
        _noticeTimer.Start();
        _host.RemoteSwitched += (output, on, source) =>
        {
            if (_notifier.RemoteSwitch(source, output, on, _host.StationName) is { } notice) Notify(notice);
        };
        _strip = new TaskbarStrip(ui);
        _strip.Clicked += ToggleFlyout;
        _strip.MenuRequested += ShowMenu;
        // Save in Settings starts over, as a relaunch would: choose the strip's place again.
        _host.SettingsApplied += () => _strip?.Resnap();
        // The only other times the taskbar can move: Explorer restarted, or the screens changed.
        _tray.TaskbarCreatedAgain += () => _strip?.Resnap();
        _tray.DisplayChanged += () => _strip?.Resnap();
        // Signing out or shutting down: write the history, as Quit does.
        _tray.SessionEnding += () => _host?.SaveNow();

        // After sleep the Bluetooth link and the TCP socket are dead: reconnect at once.
        PowerManager.SystemSuspendStatusChanged += (_, _) =>
        {
            if (PowerManager.SystemSuspendStatus is SystemSuspendStatus.AutoResume or SystemSuspendStatus.ManualResume)
                ui.TryEnqueue(() => _host.Reconnect());
        };

        // The outage countdown moves on, and a reading goes stale, between readings.
        var tick = ui.CreateTimer();
        tick.Interval = TimeSpan.FromSeconds(30);
        tick.Tick += (_, _) => UpdateTray();
        tick.Start();

        _trim = new MemoryTrim(ui, () => _flyout is { IsOpen: true } || _settingsWindow is not null || _historyWindow is not null || _menu?.AppWindow.IsVisible == true);
        UpdateTray();
        _host.Start();
        // Once the first readings are in, give back what starting up took.
        ui.TryEnqueue(DispatcherQueuePriority.Low, () => _trim.Soon());
        // Once per launch, never again until the next one.
        if (_host.Settings.CheckUpdates) _ = CheckForUpdateAsync();
    }

    /// <summary>Asks GitHub whether a newer release of this build is out, and says so once per release.</summary>
    async Task CheckForUpdateAsync()
    {
        // A little after launch, so connecting to the station comes first.
        await Task.Delay(TimeSpan.FromSeconds(20));
        if (_quitting) return;
        var found = await UpdateCheck.CheckAsync(Channel.Suffix, Channel.Current, log: ConnectionLog.Write);
        if (found is null || _quitting || _host is null) return;
        _host.Update = found;
        if (_host.Settings.UpdateNotified == found.Text) return;
        _tray?.Notify(Loc.F("Power Monitor {0} is available", found.Text),
            Loc.T("Click to open its page on GitHub, where you can download it."));
        _lastWasUpdate = true;
        _host.Remember(s => s with { UpdateNotified = found.Text });
    }

    /// <summary>
    /// The window, built the first time it's needed and then kept: closing hides it. A WinUI
    /// window that is closed and built again each time doesn't give all of its memory back.
    /// </summary>
    FlyoutWindow Flyout()
    {
        if (_flyout is { } open) return open;
        var flyout = new FlyoutWindow(_host!);
        flyout.SettingsRequested += ShowSettings;
        flyout.ChartBands = ChartBands();
        flyout.FullHistoryRequested += ShowHistory;
        // A click on the icon while it slides away mustn't open it again straight away.
        flyout.HideStarted += () => _flyoutHiddenAt = DateTimeOffset.Now;
        flyout.Hidden += () =>
        {
            _flyoutHiddenAt = DateTimeOffset.Now;
            _trim?.Soon();
        };
        return _flyout = flyout;
    }

    /// <summary>Opens the window above the icon, or closes it if it's open. The point is in physical pixels.</summary>
    void ToggleFlyout(Native.POINT at)
    {
        if (_host is null) return;
        if (_flyout is { IsOpen: true } open)
        {
            open.Hide();
            return;
        }
        // A click on the icon while open first takes focus away (which hides the
        // window), then arrives here: don't reopen straight away.
        if (DateTimeOffset.Now - _flyoutHiddenAt < TimeSpan.FromMilliseconds(300)) return;
        Flyout().Show(at);
    }

    void CheckNotices()
    {
        if (_host is not { } host || _notifier is null || _quitting) return;
        // Outage-only mode reads no station: only the schedule's notifications.
        if (!host.Settings.OutageOnly)
        {
            var input = new NoticeInput(DateTimeOffset.Now, host.Connected ? host.Latest : null, host.Connected, host.ConnectingSince, host.StationName);
            foreach (var notice in _notifier.Check(input)) Notify(notice);
        }
        if (_outageNotifier is not null && host.OutageNow() is { } outages)
            foreach (var notice in _outageNotifier.Check(outages, host.StationName)) Notify(notice);
        if (!host.Settings.OutageOnly && _shutdown is { } shutdown && _shutdownWindow is null
            && shutdown.Check(host.Connected ? host.Latest : null, host.Connected) && host.Latest?.Soc is { } soc)
            StartShutdown(host, shutdown, soc);
    }

    /// <summary>The countdown, then Windows shuts down; each step goes in control.log.</summary>
    void StartShutdown(MonitorHost host, AutoShutdown shutdown, double soc)
    {
        Bluetti.Core.LocalApi.ControlLog.Note($"Shutdown: battery at {soc:0}%, at or below {host.Settings.ShutdownPercent}% with nothing charging it; counting down {AutoShutdown.Countdown.TotalSeconds:0} s.");
        var window = new ShutdownWindow(soc, () => shutdown.StillLow(host.Latest, host.Connected));
        _shutdownWindow = window;
        window.Finished += now =>
        {
            _shutdownWindow = null;
            if (!now)
            {
                Bluetti.Core.LocalApi.ControlLog.Note(shutdown.StillLow(host.Latest, host.Connected)
                    ? "Shutdown: cancelled."
                    : "Shutdown: stopped, the battery is charging or the option is off.");
                return;
            }
            Bluetti.Core.LocalApi.ControlLog.Note("Shutdown: shutting Windows down, closing open apps.");
            host.SaveNow();
            SystemShutdown.Force();
        };
        window.Start();
    }

    void Notify(Notice notice)
    {
        _lastWasUpdate = false;
        _tray?.Notify(notice.Title, notice.Text);
    }

    void UpdateTray()
    {
        if (_tray is null || _host is null) return;
        var outage = _host.OutageNow();
        if (outage is { StationOff: true })
        {
            UpdateOutageOnly(outage);
            return;
        }
        _strip?.SetBolt(null);
        _strip?.SetTimerOnly(false);
        var settings = _host.Settings;
        var state = TrayText.Icon(_host.Latest, _host.Connected);
        // During a planned outage, and in the hour before one, the battery takes the forecast's colour.
        var verdict = outage is null ? null : OutageCard.IconVerdict(OutageText.Forecast(outage), outage.Now);
        var icon = IconArt.Draw(state, _tray.IconSize, IconArt.LightTaskbar(), verdict);
        var name = _host.StationName;
        // During a planned outage: the countdown to its planned end. Orange when the grid is
        // back early (the schedule's colour for a possible outage), red when the end has passed and it's still off. Otherwise, and while
        // the station can't say how the grid is, the schedule's timer: to the planned end of
        // the outage that is on, or to the start of the next one, in the plain colour.
        var countdown = outage is null ? null : OutageText.Countdown(outage);
        var timer = outage is null ? null : OutageText.ScheduleTimer(outage);
        var timerText = countdown?.Text ?? timer?.Text;
        var line = OutageText.TooltipLine(countdown) ?? (timer is null ? null : OutageText.ScheduleLine(outage!, timer));
        _tray.Update(icon, TrayText.Tooltip(_host.Latest, _host.Estimate, _host.Problem, name, line));
        // The outage timer's bolt, as in outage-only mode: crossed out while counting to the
        // next outage, plain while the grid is off. The timer stays in the text colour unless
        // Settings gives it the bolt's (or there's no bolt); orange or red when the station
        // says the grid is back early or still off.
        var crossed = outage is not null && OutageText.BoltCrossed(outage) == true;
        var tint = !settings.OutageColours || timerText is null ? null
            : OutageColour.Parse(crossed ? settings.OutageSoonColour : settings.OutageBackColour);
        var bolt = settings.OutageIcon && timerText is not null ? new StripBolt(crossed, tint) : (StripBolt?)null;
        var timerTint = settings.OutageTimerColour || !settings.OutageIcon ? tint : null;
        var timerPart = timerText is null ? (StripPart?)null
            : countdown is { Overdue: true } ? new StripPart(timerText, StripTone.Critical)
            : countdown is { Early: true } ? new StripPart(timerText, StripTone.Custom, EarlyColour(settings))
            : timerTint is { } t ? new StripPart(timerText, StripTone.Custom, t)
            : new StripPart(timerText, StripTone.Normal);
        _strip?.SetInlineBolt(bolt);
        _strip?.SetBattery(settings.TaskbarBatteryIcon ? state : null,
            state.Level == ChargeLevel.Low && !state.Charging);
        var top = TrayText.Strip(_host.Latest, _host.Estimate);
        var grid = settings.TaskbarGridVoltage ? TrayText.StripGrid(_host.Latest) : null;
        var level = _host.Latest?.GridVoltage is { } v ? settings.GridRange.Level(v) : VoltageLevel.Normal;
        // The countdown goes beside the time left, on the first line; the grid voltage
        // ends the second. Each keeps its own colour.
        _strip?.Update(settings.TaskbarText,
            timerText is null ? top : TrayText.StripCountdown(top, bolt is null ? timerText : $"{TaskbarStrip.BoltGlyph} {timerText}"),
            TrayText.StripPower(_host.Latest, grid),
            timerPart,
            grid is null ? null : new StripPart(grid, level switch
            {
                VoltageLevel.Warning => StripTone.Caution,
                VoltageLevel.Danger => StripTone.Critical,
                _ => StripTone.Normal,
            }),
            IconArt.LightTaskbar());
    }

    /// <summary>
    /// Outage-only mode: the timer alone on the taskbar, with a bolt in place of the
    /// battery: crossed out while counting to the next outage, plain while counting to
    /// power back, each in its colour from Settings. With the icon hidden, the timer takes
    /// that colour; with colouring off, everything stays in the primary text colour.
    /// </summary>
    void UpdateOutageOnly(OutageInput outage)
    {
        if (_tray is null || _host is null) return;
        var s = _host.Settings;
        var light = IconArt.LightTaskbar();
        var timer = Outages.Timer(outage.Periods, outage.Now);
        var colour = !s.OutageColours || timer is null ? null
            : OutageColour.Parse(timer.GridOff ? s.OutageBackColour : s.OutageSoonColour);
        var crossed = OutageText.BoltCrossed(outage) == true;
        _tray.Update(IconArt.DrawBolt(_tray.IconSize, light, crossed, colour),
            "Power Monitor\n" + OutageText.OnlyTooltip(outage, timer));
        _strip?.SetBattery(null, false);
        _strip?.SetInlineBolt(null);
        _strip?.SetTimerOnly(true);
        _strip?.SetBolt(s.OutageIcon && timer is not null ? new StripBolt(crossed, colour) : null);
        var text = OutageText.OnlyStrip(outage, timer);
        _strip?.Update(s.TaskbarText, text, "",
            !s.OutageIcon && colour is { } c ? new StripPart(text, StripTone.Custom, c) : null, null, light);
    }

    /// <summary>
    /// The timer's colour while the grid is back before the planned end of the outage: the
    /// schedule's colour for a possible outage, orange unless Settings changes it.
    /// </summary>
    internal static (byte R, byte G, byte B) EarlyColour(AppSettings s) =>
        OutageColour.Parse(s.ScheduleMaybeColour) ?? ((byte)0xFF, (byte)0x95, (byte)0x00);

    void ShowMenu(Native.POINT at)
    {
        if (_host is null) return;
        _flyout?.Hide();
        var host = _host;
        var settings = host.Settings;
        var saved = AppSettings.Load();
        var wifiHost = saved.WifiHost ?? settings.WifiHost;
        var inverter = saved.Inverter ?? settings.Inverter;
        _menu ??= new MenuWindow();
        var update = host.Update;
        // Outage-only mode reads no station: nothing to refresh but the schedule, nothing to connect.
        if (settings.OutageOnly)
        {
            _menu.Show(at,
            [
                .. UpdateEntries(update),
                new(Loc.T("Open"), () => Flyout().Show(at), "\uE8A7"),
                new(Loc.T("Settings..."), ShowSettings, "\uE713"),
                new(Loc.T("Refresh now"), host.Refresh, "\uE72C"),
                MenuEntry.Separator,
                new(Loc.T("Quit Power Monitor"), () => _ = QuitAsync(), "\uE7E8"),
            ]);
            return;
        }
        _menu.Show(at,
        [
            .. UpdateEntries(update),
            new(Loc.T("Open"), () => Flyout().Show(at), "\uE8A7"),
            new(Loc.T("Settings..."), ShowSettings, "\uE713"),
            new(Loc.T("Refresh now"), host.Refresh, "\uE72C"),
            new(Loc.T("Reconnect"), host.Reconnect, "\uE895"),
            MenuEntry.Separator,
            new(Loc.T("Connect over Bluetooth"), () => _ = host.UseAsync(Connection.Bluetooth),
                Checked: settings.Connection == Connection.Bluetooth, Group: "connection"),
            new(wifiHost is null ? Loc.T("Connect over Wi-Fi (no address saved yet)") : Loc.F("Connect over Wi-Fi ({0})", wifiHost),
                () => _ = host.UseAsync(Connection.Wifi), Enabled: wifiHost is not null,
                Checked: settings.Connection == Connection.Wifi, Group: "connection"),
            // Only once one is set up in Settings: most people have none.
            .. saved.RemoteHost is not { } otherPc ? Array.Empty<MenuEntry>() :
            [
                new(Loc.F("Read Power Monitor at {0}", otherPc), () => _ = host.UseAsync(Connection.Remote),
                    Checked: settings.Connection == Connection.Remote, Group: "connection"),
            ],
            // Only once its keys are saved in Settings.
            .. saved.EcoFlowAccessKeyProtected is null || saved.EcoFlowSecretKeyProtected is null ? Array.Empty<MenuEntry>() :
            [
                new(Loc.T("Read EcoFlow over the internet"), () => _ = host.UseAsync(Connection.EcoFlowCloud),
                    Checked: settings.Connection == Connection.EcoFlowCloud, Group: "connection"),
            ],
            // Only once one is set up in Settings: most people have none.
            .. inverter is null ? Array.Empty<MenuEntry>() :
            [
                new(Loc.F("Read the inverter ({0})", inverter.Host), () => _ = host.UseAsync(Connection.Inverter),
                    Checked: settings.Connection == Connection.Inverter, Group: "connection"),
            ],
            MenuEntry.Separator,
            new(Loc.T("Quit Power Monitor"), () => _ = QuitAsync(), "\uE7E8"),
        ]);
    }

    /// <summary>A newer release, found at launch, at the top of the menu: it opens its page on GitHub.</summary>
    static MenuEntry[] UpdateEntries(UpdateInfo? update) => update is null ? [] :
    [
        new(Loc.F("Update available: {0}", update.Text), () => Channel.Open(update.Page), "\uE896"),
        MenuEntry.Separator,
    ];

    void ShowHistory()
    {
        if (_host is null) return;
        _flyout?.Hide();
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow(_host, ChartBands());
            _historyWindow.Closed += (_, _) =>
            {
                _historyWindow = null;
                _trim?.Soon();
            };
            _historyWindow.ShowCentered();
        }
        else _historyWindow.Activate();
    }

    /// <summary>
    /// Marked stretches for the history charts: the plan of the chosen queue, past days included, as a
    /// strip along the bottom, shaded in green or yellow under the mouse and an outage left clear, so the chart
    /// shows when power was planned off next to when it actually went.
    /// </summary>
    Func<double, double, IEnumerable<ChartBand>> ChartBands() => (from, to) =>
    {
        if (_host is not { Outages.On: true } host) return [];
        var colours = host.Settings.ScheduleColours;
        var on = Colour(colours.On) ?? ThemeColour("SystemFillColorSuccessBrush");
        // A planned outage is a see-through bar of the text colour over its time, darker under the mouse,
        // unless the schedule has its own colour for it; a possible one a fainter yellow bar; power on
        // gets no bar, only a green tint under the mouse, so the chart isn't covered in colour.
        var ink = ThemeColour("TextFillColorPrimaryBrush");
        var off = Colour(colours.Off) ?? Windows.UI.Color.FromArgb(254, ink.R, ink.G, ink.B);
        // Yellow for a possible outage on the chart, unless the schedule has a colour of its own for it.
        var maybe = Colour(colours.Maybe) ?? Windows.UI.Color.FromArgb(255, 0xFF, 0xD6, 0x0A);
        // The schedule bar shows a possible outage in orange unless Settings has a colour for it.
        var stripMaybe = Colour(colours.Maybe) ?? Windows.UI.Color.FromArgb(255, 0xFF, 0x95, 0x00);
        var plans = OutageSchedule.Spans(host.Outages.PlanDays, host.Outages.Queue,
            DateTimeOffset.FromUnixTimeMilliseconds((long)(from * 1000)), DateTimeOffset.FromUnixTimeMilliseconds((long)(to * 1000)));
        // Before the saved plans (kept as long as the minutes), the plan kept in the history's 15-minute steps.
        var firstPlan = host.Outages.PlanDays.Count > 0 ? host.Outages.PlanDays.Min(d => d.Day).ToUnixTimeMilliseconds() / 1000.0 : to;
        if (from < firstPlan)
            plans = [.. host.PlanFromHistory(from, Math.Min(to, firstPlan)).Where(s => s.From.ToUnixTimeMilliseconds() / 1000.0 < firstPlan), .. plans];
        return plans
            .Select(s => new ChartBand(s.From.ToUnixTimeMilliseconds() / 1000.0, s.To.ToUnixTimeMilliseconds() / 1000.0,
                s.Slot switch { Slot.Off => off, Slot.Maybe => maybe, _ => on },
                s.Slot switch
                {
                    Slot.Off => Loc.T("Planned: outage"),
                    Slot.Maybe => Loc.T("Planned: possible outage"),
                    _ => Loc.T("Planned: power on"),
                }, s.Slot == Slot.Off && colours.Off is null ? (byte)0x14 : (byte)0x30,
                s.Slot switch { Slot.Off => colours.Off is null ? (byte)0x1C : (byte)0x30, Slot.Maybe => (byte)0x1C, _ => (byte)0 },
                // Behind the time labels, the schedule bar's own colours, toned down so the labels stay readable.
                s.Slot switch
                {
                    Slot.Off => colours.Off is null ? Fade(ink, 0x40) : Fade(off, 0x60),
                    Slot.Maybe => Fade(stripMaybe, 0x60),
                    _ => Fade(on, 0x60),
                }));
    };

    static Windows.UI.Color Fade(Windows.UI.Color c, byte alpha) => Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B);

    static Windows.UI.Color? Colour(string? text) =>
        OutageColour.Parse(text) is { } c ? Windows.UI.Color.FromArgb(255, c.R, c.G, c.B) : null;

    static Windows.UI.Color ThemeColour(string key) =>
        ThemeBrushes.Brush(key) is Microsoft.UI.Xaml.Media.SolidColorBrush b ? b.Color : Microsoft.UI.Colors.Gray;

    void ShowSettings()
    {
        if (_host is null) return;
        _flyout?.Hide();
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_host);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                _trim?.Soon();
            };
            _settingsWindow.RestartRequested += () => _ = RestartAsync();
            _settingsWindow.ShowCentered();
        }
        else _settingsWindow.Activate();
    }

    /// <summary>Quits and starts again, for a new language: the new copy waits until this one has gone.</summary>
    async Task RestartAsync()
    {
        if (_quitting || Environment.ProcessPath is not { } exe) return;
        await QuitAsync();
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, Program.RestartArgument) { UseShellExecute = false }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { CrashLog.Write("Restarting", e); }
    }

    async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        _noticeTimer?.Stop();
        _tray?.Dispose();
        _tray = null;
        _strip?.Dispose();
        _strip = null;
        if (_host is not null) await _host.DisposeAsync();
        _settingsWindow?.Close();
        _flyout?.Release();
        _menu?.Close();
        Exit();
    }
}
