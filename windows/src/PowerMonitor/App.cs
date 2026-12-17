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
    MenuWindow? _menu;
    TaskbarStrip? _strip;
    DispatcherQueue? _ui;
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
        _tray = new TrayIcon();

        _host.Changed += UpdateTray;
        _tray.AppearanceChanged += UpdateTray;
        _tray.Clicked += ToggleFlyout;
        _tray.MenuRequested += ShowMenu;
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

        UpdateTray();
        _host.Start();
    }

    /// <summary>The window, built when it's needed (it's freed again when it closes).</summary>
    FlyoutWindow Flyout()
    {
        if (_flyout is { } open) return open;
        var flyout = new FlyoutWindow(_host!);
        flyout.SettingsRequested += ShowSettings;
        // A click on the icon while it slides away mustn't open it again straight away.
        flyout.HideStarted += () => _flyoutHiddenAt = DateTimeOffset.Now;
        flyout.Hidden += () =>
        {
            _flyoutHiddenAt = DateTimeOffset.Now;
            // Once the hide has finished: let go of the window and its controls.
            _ui?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_flyout != flyout || flyout.IsOpen) return;
                _flyout = null;
                flyout.Release();
            });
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
        var wifiHost = AppSettings.Load().WifiHost ?? settings.WifiHost;
        _menu ??= new MenuWindow();
        _menu.Show(at,
        [
            new("Open", () => Flyout().Show(at), "\uE8A7"),
            new("Settings...", ShowSettings, "\uE713"),
            new("Refresh now", host.Refresh, "\uE72C"),
            new("Reconnect", host.Reconnect, "\uE895"),
            MenuEntry.Separator,
            new("Connect over Bluetooth", () => _ = host.UseAsync(Connection.Bluetooth),
                Checked: settings.Connection == Connection.Bluetooth, Group: "connection"),
            new(wifiHost is null ? "Connect over Wi-Fi (no address saved yet)" : $"Connect over Wi-Fi ({wifiHost})",
                () => _ = host.UseAsync(Connection.Wifi), Enabled: wifiHost is not null,
                Checked: settings.Connection == Connection.Wifi, Group: "connection"),
            MenuEntry.Separator,
            new("Quit Power Monitor", () => _ = QuitAsync(), "\uE7E8"),
        ]);
    }

    void ShowSettings()
    {
        if (_host is null) return;
        _flyout?.Hide();
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_host);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.ShowCentered();
        }
        else _settingsWindow.Activate();
    }

    async Task QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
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
