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
    TaskbarStrips? _strip;
    DispatcherQueue? _ui;
    MemoryTrim? _trim;
    Notifier? _notifier;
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
        _strip = new TaskbarStrips(ui, () => _host?.Settings.TaskbarScreen);
        _strip.Clicked += ToggleFlyout;
        _strip.MenuRequested += ShowMenu;
        // Save in Settings starts over, as a relaunch would: choose the strip's place again.
        _host.SettingsApplied += () => _strip?.Resnap();
        // The only other times the taskbar can move: Explorer restarted, or the screens changed.
        _tray.TaskbarCreatedAgain += () => _strip?.ScreensChanged();
        _tray.DisplayChanged += () => _strip?.ScreensChanged();
        // Signing out or shutting down: write the history, as Quit does.
        _tray.SessionEnding += () => _host?.SaveNow();

        // After sleep the Bluetooth link and the TCP socket are dead: reconnect at once.
        PowerManager.SystemSuspendStatusChanged += (_, _) =>
        {
            if (PowerManager.SystemSuspendStatus is SystemSuspendStatus.AutoResume or SystemSuspendStatus.ManualResume)
                ui.TryEnqueue(() => _host.Reconnect());
        };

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
        var input = new NoticeInput(DateTimeOffset.Now, host.Connected ? host.Latest : null, host.Connected, host.ConnectingSince, host.StationName);
        // The first seconds after a connection the station's values are still coming in: nothing it says is notified yet.
        if (!Notifier.Settling(host.Connected, host.ConnectedAt, input.Now))
            foreach (var notice in _notifier.Check(input)) Notify(notice);
        if (_shutdown is { } shutdown && _shutdownWindow is null && shutdown.Check(input.Reading, host.Connected) && input.Reading?.Soc is { } soc)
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
        var state = TrayText.Icon(_host.Latest, _host.Connected);
        var icon = IconArt.Draw(state, _tray.IconSize, IconArt.LightTaskbar());
        var name = _host.StationName;
        _tray.Update(icon, TrayText.Tooltip(_host.Latest, _host.Estimate, _host.Problem, name));
        var settings = _host.Settings;
        _strip?.SetBattery(settings.TaskbarBatteryIcon ? state : null,
            state.Level == ChargeLevel.Low && !state.Charging);
        var grid = settings.TaskbarGridVoltage ? TrayText.StripGrid(_host.Latest) : null;
        var level = _host.Latest?.GridVoltage is { } v ? settings.GridRange.Level(v) : VoltageLevel.Normal;
        _strip?.Update(settings.TaskbarText, TrayText.Strip(_host.Latest, _host.Estimate),
            TrayText.StripPower(_host.Latest, grid), grid, level, IconArt.LightTaskbar());
    }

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
        _menu.Show(at,
        [
            // A newer release, found at launch: its page on GitHub.
            .. update is null ? Array.Empty<MenuEntry>() :
            [
                new(Loc.F("Update available: {0}", update.Text), () => Channel.Open(update.Page), "\uE896"),
                MenuEntry.Separator,
            ],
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

    /// <summary>Coloured stretches for the history charts; none in this build.</summary>
    static Func<double, double, IEnumerable<ChartBand>>? ChartBands() => null;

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
