// SPDX-License-Identifier: GPL-2.0-or-later
// Settings: how to reach the station (Bluetooth from a scan, Wi-Fi by address
// with a Test button, or another brand's inverter on the network or a cable), how
// often to read, whether to stay connected, the battery pack count, start with
// Windows, and (Ukrainian build) the planned outage schedule's region and queue.
// Saving restarts the monitor.
// Nothing here writes to the station. Built in code, no XAML.

using System.Globalization;
using Bluetti.Ble;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Bluetti.Core.Inverters;
using Bluetti.Core.LocalApi;
using Bluetti.Core.Mqtt;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerMonitor;

sealed class SettingsWindow : Window
{
    const int WidthDip = 520, HeightDip = 720;

    readonly MonitorHost _host;
    readonly ThemeBrushes _theme = new();
    readonly DispatcherQueue _ui;

    readonly RadioButtons _connection = new() { MaxColumns = 2 };
    readonly StackPanel _bluetoothPanel = new() { Spacing = 8 };
    readonly StackPanel _wifiPanel = new() { Spacing = 8 };
    readonly StackPanel _otherPanel = new() { Spacing = 8 };
    readonly TextBox _otherHost = new() { Header = Loc.T("Other PC's address"), PlaceholderText = "192.168.1.20", Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    readonly NumberBox _otherPort = new() { Header = Loc.T("Port"), Minimum = LocalApiServer.MinPort, Maximum = 65535, Width = 120,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
    readonly PasswordBox _otherToken = new() { Header = Loc.T("Token"), Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _otherNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _inverterPanel = new() { Spacing = 8 };
    readonly StackPanel _cloudPanel = new() { Spacing = 8 };
    readonly ComboBox _cloudRegion = new() { Header = Loc.T("Region"), MinWidth = 200 };
    readonly TextBox _cloudSerial = new() { Header = Loc.T("Serial number (optional)"), Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    readonly PasswordBox _cloudAccess = new() { Header = Loc.T("Access key"), Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    readonly PasswordBox _cloudSecret = new() { Header = Loc.T("Secret key"), Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _cloudNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };

    readonly TextBlock _station = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBox _name = new() { Header = Loc.T("Name"), Width = 320, MaxLength = 60, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _nameNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ListView _found = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 180 };
    readonly Button _scan = new() { Content = Loc.T("Scan") };
    readonly Button _forget = new() { Content = Loc.T("Forget") };
    readonly TextBlock _scanStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    // Another brand's secret (EcoFlow user ID, DJI pair key, Jackery key), and EcoFlow's one-time sign-in.
    readonly TextBox _secret = new() { Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button _ecoflowSignIn = new() { Content = Loc.T("Sign in to EcoFlow...") };
    readonly StackPanel _ecoflowRow = new() { Spacing = 4 };
    SecretKind? _secretKind;

    readonly TextBox _wifiHost = new() { Header = Loc.T("Station IP address"), PlaceholderText = "192.168.1.20", Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    readonly NumberBox _port = new() { Header = Loc.T("Port"), Minimum = 1, Maximum = 65535, Width = 120, HorizontalAlignment = HorizontalAlignment.Left,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
    readonly Button _test = new() { Content = Loc.T("Test") };
    readonly TextBlock _testStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };

    // Another brand's inverter on the network (through its Wi-Fi logger or its own) or on a cable.
    readonly ComboBox _inverterKind = new() { Header = Loc.T("Inverter"), Width = 320 };
    readonly TextBox _inverterHost = new() { Header = Loc.T("Logger IP address"), PlaceholderText = "192.168.1.20", Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBox _loggerSerial = new() { Header = Loc.T("Logger serial number"), PlaceholderText = "2700000001", Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
        InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } } };
    readonly Button _inverterTest = new() { Content = Loc.T("Test") };
    readonly TextBlock _inverterNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    // What has to be set up on the inverter's side, for the kind picked.
    readonly TextBlock _inverterHelp = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Left };

    readonly NumberBox _interval = new() { Header = Loc.T("Update every (seconds)"), Minimum = 2, Maximum = 600, SmallChange = 1, Width = 200,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly TextBlock _intervalNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ToggleSwitch _keepConnected = new();
    readonly ToggleSwitch _gather = new();

    // The local API, for other apps and scripts.
    readonly ToggleSwitch _api = new();
    readonly NumberBox _apiPort = new() { Header = Loc.T("Port"), Minimum = LocalApiServer.MinPort, Maximum = 65535, Width = 120,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
    readonly ToggleSwitch _apiLan = new();
    readonly ToggleSwitch _apiWeb = new();
    readonly TextBlock _webLink = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    readonly Button _webCopy = new() { Content = Loc.T("Copy link") };
    string _webAddress = "";
    readonly TextBox _apiToken = new() { Header = Loc.T("Token"), IsReadOnly = true, Width = 380, HorizontalAlignment = HorizontalAlignment.Left,
        FontFamily = new FontFamily("Consolas") };
    readonly Button _apiCopy = new() { Content = Loc.T("Copy"), VerticalAlignment = VerticalAlignment.Bottom };
    readonly Button _apiNewToken = new() { Content = Loc.T("New token"), VerticalAlignment = VerticalAlignment.Bottom };
    readonly TextBlock _apiNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel _apiPanel = new() { Spacing = 16 };

    // Home Assistant over MQTT.
    readonly ToggleSwitch _mqtt = new();
    readonly TextBox _mqttHost = new() { Header = Loc.T("Broker"), PlaceholderText = "homeassistant.local", Width = 260,
        HorizontalAlignment = HorizontalAlignment.Left };
    readonly NumberBox _mqttPort = new() { Header = Loc.T("Port"), Minimum = 1, Maximum = 65535, Width = 120,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
    readonly ToggleSwitch _mqttTls = new();
    readonly TextBox _mqttUser = new() { Header = Loc.T("User name"), Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    readonly PasswordBox _mqttPassword = new() { Header = Loc.T("Password"), Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _mqttNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Left };
    readonly StackPanel _mqttPanel = new() { Spacing = 16 };
    readonly ToggleSwitch _remote = new();
    readonly ToggleSwitch _showChart = new();
    readonly ToggleSwitch _debugLog = new();
    readonly ToggleSwitch _checkUpdates = new();
    // Notifications, each on its own.
    readonly ToggleSwitch _shutdownOnLow = new();
    readonly NumberBox _shutdownPercent = new() { Header = Loc.T("At or below (%)"), Minimum = AppSettings.MinNoticePercent, Maximum = AppSettings.MaxNoticePercent - 1,
        SmallChange = 5, LargeChange = 10, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ToggleSwitch _notifyLow = new();
    readonly NumberBox _lowPercent = new() { Header = Loc.T("At or below (%)"), Minimum = AppSettings.MinNoticePercent, Maximum = AppSettings.MaxNoticePercent - 1,
        SmallChange = 5, LargeChange = 10, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ToggleSwitch _notifyCharged = new();
    readonly NumberBox _chargedPercent = new() { Header = Loc.T("At or above (%)"), Minimum = AppSettings.MinNoticePercent + 1, Maximum = AppSettings.MaxNoticePercent,
        SmallChange = 5, LargeChange = 10, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ToggleSwitch _notifyRange = new();
    readonly ToggleSwitch _notifyGrid = new();
    readonly ToggleSwitch _notifyDisconnected = new();
    readonly ToggleSwitch _notifyRemote = new();
    // The station's notifications, hidden in outage-only mode; the outage ones stay.
    readonly StackPanel _stationNotices = new() { Spacing = 16 };
    readonly ToggleSwitch _notifyOutageSoon = new();
    readonly NumberBox _outageSoonMinutes = new() { Header = Loc.T("Minutes before"), Minimum = AppSettings.MinOutageSoon, Maximum = AppSettings.MaxOutageSoon,
        SmallChange = 5, LargeChange = 15, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ToggleSwitch _notifyWontLast = new();
    readonly ToggleSwitch _usualMedian = new();
    readonly ToggleSwitch _outageGuess = new();
    readonly HyperlinkButton _updateLink = new() { Padding = new Thickness(0) };
    readonly ComboBox _saveEvery = new() { Header = Loc.T("Save the history every"), Width = 260 };
    readonly NumberBox _keep = new() { Header = Loc.T("Keep every minute for (days)"), Minimum = 1, Maximum = AppSettings.MaxKeepDays,
        SmallChange = 1, LargeChange = 30, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ComboBox _fit = new() { Header = Loc.T("Fit graph"), Width = 260 };
    readonly NumberBox _fitTop = new() { Header = Loc.T("Top of the chart (W)"), Minimum = ChartScale.MinTop, Maximum = ChartScale.MaxTop,
        SmallChange = 100, LargeChange = 1000, Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ComboBox _efficiencyMode = new() { Header = Loc.T("Inverter efficiency"), Width = 260 };
    readonly TextBlock _efficiencyNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly NumberBox _efficiency = new() { Header = Loc.T("Inverter efficiency (%)"), Minimum = AppSettings.MinEfficiency,
        Maximum = AppSettings.MaxEfficiency, SmallChange = 1, LargeChange = 5, Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly NumberBox _packs = new() { Header = Loc.T("Battery packs"), Minimum = 1, Maximum = 6, SmallChange = 1, Width = 200,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly TextBlock _packsNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ComboBox _model = new() { Header = Loc.T("Model"), Width = 260 };
    // What each of _model's items stands for: null (as detected), a model, or Custom.
    readonly List<string?> _modelChoices = [];
    readonly TextBlock _capacityNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly NumberBox _capacity = new() { Header = Loc.T("Battery capacity (Wh)"), Minimum = AppSettings.MinCapacityWh, Maximum = AppSettings.MaxCapacityWh,
        SmallChange = 100, LargeChange = 1000, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly ToggleSwitch _startup = new() { Header = Loc.T("Start with Windows") };
    readonly ComboBox _strip = new() { Header = Loc.T("Battery text on the taskbar"), Width = 260 };
    // Search: each card's rows sit in hosts that show while the row is shown and matches what's typed.
    readonly AutoSuggestBox _search = new() { PlaceholderText = Loc.T("Search settings"), QueryIcon = new SymbolIcon(Symbol.Find), Width = 240, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _noMatch = new() { Text = Loc.T("No settings found"), Visibility = Visibility.Collapsed };
    readonly List<(StackPanel Group, string Title, List<(Border Host, UIElement Row)> Rows)> _groups = [];
    string _query = "";
    readonly ComboBox _language = new() { Header = Loc.T("Language"), Width = 260 };
    readonly ToggleSwitch _gridOnStrip = new();
    readonly ToggleSwitch _batteryOnStrip = new();
    // The screen whose taskbar shows the strip; each item's Tag is Settings' value (null: the main screen).
    readonly ComboBox _stripScreen = new() { Header = Loc.T("Taskbar text on"), Width = 260 };
    readonly VoltageLimitsSlider _limits = new();
    readonly Button _gridDefaults = new() { Content = Loc.T("Use the defaults") };
    readonly TextBlock _gridWifiNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ToggleSwitch _outagesOn = new();
    readonly ComboBox _region = new() { Header = Loc.T("Region"), Width = 300 };
    readonly ComboBox _queue = new() { Header = Loc.T("Your queue"), Width = 140 };
    readonly Button _findAddress = new() { Content = Loc.T("Find by address...") };
    readonly ToggleSwitch _keepAddress = new();
    readonly Button _updateQueue = new() { Content = Loc.T("Update queue now") };
    readonly TextBlock _addressNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    // The address last found with Find by address; saved only while Keep my address is on.
    SavedAddress? _address;
    // The saved address shows as dots until the eye button beside it is pressed, each time Settings opens.
    readonly Button _showAddress = new() { Padding = new Thickness(6, 3, 6, 3), VerticalAlignment = VerticalAlignment.Top };
    bool _addressShown;
    readonly HyperlinkButton _lookup = new() { Content = Loc.T("Operator's site") };
    readonly TextBlock _queueStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    readonly HyperlinkButton _outageCredit = new() { Padding = new Thickness(0) };
    readonly StackPanel _outagePanel = new() { Spacing = 8 };
    readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    // Outage-only mode: the station side switched off, and the bolt that stands in for the battery.
    readonly ToggleSwitch _stationOn = new();
    readonly StackPanel _stationPanel = new() { Spacing = 16 };
    readonly List<UIElement> _stationOnly = [];
    readonly ToggleSwitch _boltIcon = new();
    readonly ToggleSwitch _timerColour = new();
    readonly ToggleSwitch _boltColours = new();
    readonly StackPanel _onlyPanel = new() { Spacing = 16 };
    readonly StackPanel _colourRow = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    string _soonColour = OutageColour.SoonDefault, _backColour = OutageColour.BackDefault;
    string? _onColour, _offColour, _maybeColour, _guessColour;
    readonly List<(Border Swatch, Func<Windows.UI.Color> Shown)> _swatches = [];
    readonly StackPanel _scheduleColours = new() { Spacing = 8 };

    AppSettings _draft;
    CancellationTokenSource? _scanCts;
    CancellationTokenSource? _testCts;

    public SettingsWindow(MonitorHost host)
    {
        _host = host;
        _ui = DispatcherQueue.GetForCurrentThread();
        _draft = host.Settings;
        Title = Loc.T("Power Monitor settings");
        AppIcon.Apply(AppWindow);
        SystemBackdrop = new MicaBackdrop();

        foreach (var t in new[] { _scanStatus, _testStatus, _intervalNote, _packsNote, _capacityNote, _efficiencyNote, _gridWifiNote, _queueStatus, _nameNote, _addressNote, _inverterNote, _inverterHelp, _apiNote, _mqttNote })
            _theme.Set(t, TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _theme.Set(_error, TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");

        // A line stays under a setting only when it changes what someone does;
        // the rest is in a tooltip on the setting itself.
        Describe(_keepConnected, Loc.T("Stay connected"), Loc.T("Other Bluetooth apps, such as the station's phone app, can't connect while this is on."),
            Loc.T("Faster and lighter than connecting for each reading."));
        Describe(_gather, Loc.T("Gather Data (Local)"), null,
            Loc.T("Keeps power and battery readings on this PC for the history chart in the window. Off: no chart, and nothing is recorded or written."));
        foreach (var m in AppSettings.SaveChoices) _saveEvery.Items.Add(m < 60 ? Loc.F("{0} min", m) : Loc.F("{0} h", m / 60));
        Tip(_saveEvery, Loc.T("Fewer saves mean fewer disk writes. It's also saved when the app quits or Windows shuts down; a crash or power cut loses the readings since the last save."));
        Tip(_keep, Loc.T("How many days of history are kept minute by minute, up to 14 (about 0.2 MB a day). Older history is compacted into 15-minute steps, one small file a month in the History folder, and kept for three years, so Full history and the guesses can look back that far."));
        Tip(_efficiency, Loc.T("For the time until empty: the battery gives out more than the outlets draw. Makers usually give about 90%."));
        Tip(_model, Loc.T("Autodetected: the model the app recognised, with the battery size the station reports or the model's usual size (3072 Wh for each AC300 or AC500 pack). Pick another model if it was recognised wrongly, or Custom to enter the battery's size yourself. It changes the battery size used for the time until empty or full, the inverter efficiency and the chart, not how the app reads the station."));
        Tip(_capacity, Loc.T("The battery's usable size in watt-hours."));
        _model.SelectionChanged += (_, _) => ShowCapacity();
        _efficiencyMode.Items.Add(Loc.T("Automatic"));
        _efficiencyMode.Items.Add(Loc.T("Custom"));
        Tip(_efficiencyMode, Loc.T("Automatic: worked out from the times the battery ran down with nothing charging it, comparing what went out with what the battery lost. Custom: a figure you choose."));
        _efficiencyMode.SelectionChanged += (_, _) => ShowEfficiency();
        _efficiency.ValueChanged += (_, _) => ShowEfficiency();
        _fit.Items.Add(Loc.T("Automatic"));
        _fit.Items.Add(Loc.T("Custom"));
        Tip(_fit, Loc.T("Automatic: the chart's top is the station's capacity with the packs it has, so 3072 Wh tops it at 3072 W. Custom: a top you choose, in watts."));
        _fit.SelectionChanged += (_, _) => _fitTop.Visibility = _fit.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        Describe(_showChart, Loc.T("Show chart"), null,
            Loc.T("Off: the window has no chart, and the readings are still kept on this PC."));
        _gather.Toggled += (_, _) =>
        {
            _saveEvery.IsEnabled = _keep.IsEnabled = _fit.IsEnabled = _fitTop.IsEnabled = _gather.IsOn;
            // Showing or hiding the chart is a choice only while there's data for it.
            _showChart.Visibility = _gather.IsOn ? Visibility.Visible : Visibility.Collapsed;
            ShowEfficiency();
        };
        Describe(_api, Loc.T("Local API"), null,
            Loc.T("Lets other apps and scripts read what Power Monitor reads, as JSON over HTTP. The README lists what it serves."));
        Describe(_apiLan, Loc.T("Answer on the home network"),
            Loc.T("Other devices need the token. Windows may ask to let Power Monitor through the firewall."),
            Loc.T("Off: only apps on this PC can reach it."));
        Describe(_apiWeb, Loc.T("Web page"),
            Loc.T("The readings, the outputs and the chart in a browser, on your phone or another computer. Open the link below once; the browser keeps the token."),
            Loc.T("Off: only the API answers."));
        _apiWeb.Toggled += (_, _) => ShowApi();
        _webCopy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(_webAddress);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        };
        Tip(_apiToken, Loc.T("Send it as \"Authorization: Bearer\" and the token. Other devices on the network need it."));
        Tip(_apiNewToken, Loc.T("Apps that use the old token need the new one."));
        _api.Toggled += (_, _) =>
        {
            if (_api.IsOn && string.IsNullOrEmpty(_draft.LocalApiToken)) _draft = _draft with { LocalApiToken = LocalApiServer.NewToken() };
            ShowApi();
        };
        _apiLan.Toggled += (_, _) => ShowApi();
        _apiPort.ValueChanged += (_, _) => ShowApi();
        _apiNewToken.Click += (_, _) =>
        {
            _draft = _draft with { LocalApiToken = LocalApiServer.NewToken() };
            ShowApi();
        };
        _apiCopy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(_apiToken.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        };
        var tokenRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tokenRow.Children.Add(_apiToken);
        tokenRow.Children.Add(_apiCopy);
        tokenRow.Children.Add(_apiNewToken);
        _apiPanel.Children.Add(_apiPort);
        _apiPanel.Children.Add(_apiLan);
        _apiPanel.Children.Add(tokenRow);
        _apiPanel.Children.Add(_apiNote);
        _apiPanel.Children.Add(_apiWeb);
        var webRow = new StackPanel { Spacing = 6 };
        webRow.Children.Add(_webLink);
        webRow.Children.Add(_webCopy);
        _apiPanel.Children.Add(webRow);
        Describe(_mqtt, Loc.T("Home Assistant over MQTT"), null,
            Loc.T("Sends what Power Monitor reads to an MQTT broker, where Home Assistant finds the station by itself. Only reads."));
        Describe(_mqttTls, Loc.T("Encrypt with TLS"), null, Loc.T("The broker needs a certificate Windows trusts."));
        Describe(_remote, Loc.T("Allow remote control"),
            Loc.T("Apps with the token and Home Assistant can switch the AC and DC outputs. Turning one off cuts power to what's plugged in, without asking."),
            Loc.T("Every switch is written to control.log in the settings folder, with who asked and when."));
        _mqtt.Toggled += (_, _) => ShowMqtt();
        _mqttTls.Toggled += (_, _) =>
        {
            // Follow the usual ports unless another one was typed.
            if (_mqttTls.IsOn && _mqttPort.Value == MqttBridge.DefaultPort) _mqttPort.Value = MqttBridge.DefaultTlsPort;
            else if (!_mqttTls.IsOn && _mqttPort.Value == MqttBridge.DefaultTlsPort) _mqttPort.Value = MqttBridge.DefaultPort;
        };
        var brokerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        brokerRow.Children.Add(_mqttHost);
        brokerRow.Children.Add(_mqttPort);
        var userRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        userRow.Children.Add(_mqttUser);
        userRow.Children.Add(_mqttPassword);
        _mqttPanel.Children.Add(brokerRow);
        _mqttPanel.Children.Add(userRow);
        _mqttPanel.Children.Add(_mqttTls);
        _mqttPanel.Children.Add(_mqttNote);
        Describe(_batteryOnStrip, Loc.T("Battery icon on the taskbar"), null,
            Loc.T("Left of the text, like the weather's icon. Red below 20 % unless charging."));
        Describe(_gridOnStrip, Loc.T("Show grid voltage while charging"), null,
            Loc.T("e.g. 229 V, in place of power out on the taskbar. Not every model reports it."));

        _connection.Header = Loc.T("Connect over");
        _connection.Items.Add("Bluetooth");
        _connection.Items.Add("Wi-Fi");
        _connection.Items.Add(Loc.T("Inverter on the network or a cable (experimental)"));
        _connection.Items.Add(Loc.T("Another Power Monitor on the home network"));
        _connection.Items.Add(Loc.T("EcoFlow over the internet (experimental)"));
        _connection.SelectionChanged += (_, _) => ShowConnection();

        _strip.Items.Add(Loc.T("Off"));
        _strip.Items.Add(Loc.T("Left side of the taskbar"));
        _strip.Items.Add(Loc.T("Next to the tray icons"));
        Tip(_strip, Loc.T("Battery, time left and power, e.g. 62%   3:20, beside the weather. With left-aligned taskbar icons it goes next to the tray icons. The tray icon stays either way."));
        Tip(_stripScreen, Loc.T("Which screen's taskbar shows the text. A screen that isn't plugged in, or has no taskbar, gives the main screen's until it's back. Other screens have a taskbar with Show my taskbar on all displays on, in Windows' taskbar settings."));
        _strip.SelectionChanged += (_, _) => _stripScreen.Visibility = _strip.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;

        Describe(_stationOn, Loc.T("Power station"), null,
            Loc.T("Off: no Bluetooth or Wi-Fi. The taskbar and the window show only the planned outage timer."));
        _stationOn.Toggled += (_, _) => ShowStationSide();
        Describe(_boltIcon, Loc.T("Bolt icon on the taskbar"), null,
            Loc.T("Crossed out while counting to the next outage, plain while counting to power back. In front of the outage timer, or in place of the battery with the power station off."));
        Describe(_boltColours, Loc.T("Colour the bolt"), null,
            Loc.T("With the icon hidden, the timer takes the colour instead. Off: the taskbar's text colour."));
        _boltIcon.Toggled += (_, _) => ShowStationSide();
        _boltColours.Toggled += (_, _) => ShowStationSide();
        _colourRow.Children.Add(ColourButton(Loc.T("Next outage"), Loc.T("The crossed-out bolt, while counting to the next outage."),
            () => _soonColour, v => _soonColour = v ?? OutageColour.SoonDefault, OutageColour.SoonDefault,
            () => Parsed(_soonColour) ?? Colors.Transparent));
        _colourRow.Children.Add(ColourButton(Loc.T("Power back"), Loc.T("The plain bolt, while counting to power back."),
            () => _backColour, v => _backColour = v ?? OutageColour.BackDefault, OutageColour.BackDefault,
            () => Parsed(_backColour) ?? Colors.Transparent));
        // The schedule's colours: the ring, the bars and the day list in the window.
        var scheduleButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        scheduleButtons.Children.Add(ColourButton(Loc.T("Power on"), Loc.T("Power on, in the schedule. Default: green, #4F9445."),
            () => _onColour, v => _onColour = v, null, () => Parsed(_onColour ?? OutageColour.OnDefault) ?? ThemeColour("SystemFillColorSuccessBrush")));
        scheduleButtons.Children.Add(ColourButton(Loc.T("Outage"), Loc.T("Outages, in the schedule. Default: dark grey, #595959."),
            () => _offColour, v => _offColour = v, null, () => Parsed(_offColour ?? OutageColour.OffDefault) ?? Colors.Gray));
        scheduleButtons.Children.Add(ColourButton(Loc.T("Possible outage"), Loc.T("Possible outages, in the schedule. Default: dark orange, #C47300."),
            () => _maybeColour, v => _maybeColour = v, null, () => Parsed(_maybeColour ?? OutageColour.MaybeDefault) ?? Windows.UI.Color.FromArgb(255, 0xFF, 0x95, 0x00)));
        _scheduleColours.Children.Add(new TextBlock { Text = Loc.T("Schedule colours") });
        _scheduleColours.Children.Add(scheduleButtons);
        Describe(_timerColour, Loc.T("Colour the outage timer too"), null,
            Loc.T("With the power station on, the timer next to the bolt in the same colour. Off: the taskbar's text colour."));
        _onlyPanel.Children.Add(_boltIcon);
        _onlyPanel.Children.Add(_boltColours);
        _onlyPanel.Children.Add(_colourRow);
        _onlyPanel.Children.Add(_timerColour);

        // Windows' language first, then each language by its own name.
        _language.Items.Add(Loc.T("Same as Windows"));
        foreach (var l in Loc.Languages) _language.Items.Add(Loc.NativeNames[l]);
        Tip(_language, Loc.T("Power Monitor restarts to switch the language."));
        Describe(_debugLog, Loc.T("Debug log"), null,
            Loc.T("For reporting a problem: connection steps and errors go to connection.log, and where the taskbar text sits to taskbar.log, in the settings folder. Serial numbers and Bluetooth addresses are hidden. Off: neither file is written."));

        Describe(_shutdownOnLow, Loc.T("Shut down this PC when the battery is low"), null,
            Loc.T("When the station's charge is at or below this level and nothing is charging it, a one-minute countdown with Cancel comes up, then Windows shuts down. Open apps are closed even if one would hold the shutdown up, so unsaved work is lost. After a Cancel it asks again only once the charge has risen 5% above the level. Every shutdown is written to control.log."));
        _shutdownOnLow.Toggled += (_, _) => _shutdownPercent.Visibility = _shutdownOnLow.IsOn ? Visibility.Visible : Visibility.Collapsed;
        Describe(_notifyLow, Loc.T("Low battery"), null,
            Loc.T("Once when the battery falls to this level while nothing charges it, and again only after it has charged 5% above it."));
        Describe(_notifyCharged, Loc.T("Battery charged"), null,
            Loc.T("Once when the battery charges to this level, and again only after it has dropped 5% below it."));
        Describe(_notifyRange, Loc.T("Grid voltage in the red"), null,
            Loc.T("Once when the grid voltage goes outside the red limits set under Grid voltage, and again after a minute back inside them."));
        Describe(_notifyGrid, Loc.T("Grid off or back"), null,
            Loc.T("From the grid voltage, or from AC input where the station doesn't report one (the AC300 and AC500 over Wi-Fi). With only AC input, it waits 2 minutes, and a full battery with nothing plugged in can't tell."));
        Describe(_notifyDisconnected, Loc.T("No connection to the station"), null,
            Loc.T("When no reading has come in over Bluetooth or Wi-Fi for 5 minutes."));
        Describe(_notifyRemote, Loc.T("Outputs switched by other apps"), null,
            Loc.T("When an app with the API's token or Home Assistant turns the AC or DC output on or off. Only with Allow remote control on."));
        DescribeOutageSoon(AppSettings.DefaultOutageSoon);
        _outageSoonMinutes.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) DescribeOutageSoon(OutageSoonMinutes()); };
        _notifyOutageSoon.Toggled += (_, _) => _outageSoonMinutes.Visibility = _notifyOutageSoon.IsOn ? Visibility.Visible : Visibility.Collapsed;
        Describe(_notifyWontLast, Loc.T("Battery won't last the outage"), null,
            Loc.T("Once for each outage, when the forecast says the battery runs out before the grid is back."));
        Describe(_outageGuess, Loc.T("Guess outages before the schedule is out"), null,
            Loc.T("While tomorrow's schedule isn't published, its bar shows the likely outage hours from the past plans, darker the likelier. Off: the bar stays empty until the schedule is out. The battery times stay as they are."));
        Describe(_usualMedian, Loc.T("Usual load from the median day"), null,
            Loc.T("For the lighter line on the schedule: each day's average load, then the middle one of those, so one unusual day doesn't move the line. Off: one average of all the kept history. Needs Gather Data (Local)."));
        _notifyLow.Toggled += (_, _) => _lowPercent.Visibility = _notifyLow.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _notifyCharged.Toggled += (_, _) => _chargedPercent.Visibility = _notifyCharged.IsOn ? Visibility.Visible : Visibility.Collapsed;
        Describe(_checkUpdates, Loc.T("Check for updates"), Loc.F("This is version {0}.", UpdateCheck.Show(Channel.Current)),
            Loc.T("Once each time Power Monitor starts, it asks GitHub whether a newer release of this build is out, and tells you. Nothing is downloaded or installed."));
        if (_host.Update is { } update)
        {
            _updateLink.Content = Loc.F("Version {0} is available on GitHub", update.Text);
            _updateLink.Click += (_, _) => Channel.Open(update.Page);
        }
        else _updateLink.Visibility = Visibility.Collapsed;

        _gridWifiNote.Text = Loc.T("The AC300 and AC500 don't send it over Wi-Fi.");
        Tip(_limits, Loc.T("Yellow or red outside these limits, on the taskbar and in the window."));
        Tip(_gridDefaults, Loc.T("For 230 V: red outside 176-253 V (AC500 manual), yellow below 207 V (EN 50160)."));
        _gridDefaults.Click += (_, _) => ShowRange(GridRange.Default);

        // Planned outages (Ukrainian build)
        foreach (var r in OutageSources.Regions) _region.Items.Add(Loc.T(r.Name));
        _region.SelectionChanged += (_, _) => ShowRegion();
        _outagesOn.Toggled += (_, _) =>
        {
            _outagePanel.Visibility = _outagesOn.IsOn ? Visibility.Visible : Visibility.Collapsed;
            if (_outagesOn.IsOn) ShowRegion(); // now it may load the region's queues
            ShowStationSide();
        };
        _findAddress.Click += (_, _) => _ = FindAddressAsync();
        Describe(_keepAddress, Loc.T("Keep my address to update the queue"), null,
            Loc.T("Looks your address up again every 1 to 5 hours and switches the queue if the operator moves it. The address stays in the settings file on this PC."));
        _keepAddress.Toggled += (_, _) => ShowAddress();
        _showAddress.Click += (_, _) =>
        {
            _addressShown = !_addressShown;
            ShowAddress();
        };
        _updateQueue.Click += (_, _) => _ = UpdateQueueAsync();
        Describe(_outagesOn, Loc.T("Planned outages"), null,
            Loc.T("Shows the schedule in the window. The battery icon turns green if it lasts until the grid is back, yellow if it is close, red if it does not. During an outage, the time to its planned end shows beside the time left. Over Wi-Fi, no power from the grid counts as the grid being off."));
        var regionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        regionRow.Children.Add(_region);
        regionRow.Children.Add(_queue);
        _outagePanel.Children.Add(regionRow);
        var lookupRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        lookupRow.Children.Add(_findAddress);
        lookupRow.Children.Add(_lookup);
        _outagePanel.Children.Add(lookupRow);
        var addressRow = new Grid { ColumnSpacing = 8 };
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addressRow.Children.Add(_addressNote);
        Grid.SetColumn(_showAddress, 1);
        addressRow.Children.Add(_showAddress);
        _outagePanel.Children.Add(Pair(_keepAddress, addressRow));
        _outagePanel.Children.Add(_updateQueue);
        _outagePanel.Children.Add(_queueStatus);
        _outagePanel.Children.Add(_outageCredit);

        // Bluetooth
        _found.ItemsSource = new List<string>();
        _scan.Click += (_, _) => _ = ScanAsync();
        _forget.Click += (_, _) =>
        {
            _draft = _draft with { BluetoothAddress = null, BluetoothName = null, Station = null };
            ShowStation();
        };
        _secret.TextChanged += (_, _) =>
        {
            if (_secretKind is { } kind) _draft = _draft.WithSecret(kind, _secret.Text);
        };
        _ecoflowSignIn.Click += (_, _) => _ = EcoFlowSignInAsync();
        _ecoflowRow.Children.Add(new TextBlock
        {
            Text = Loc.T("Don't know it? Sign in once and the app finds it. The password is not kept."),
            Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap,
        });
        _ecoflowRow.Children.Add(_ecoflowSignIn);
        var btButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btButtons.Children.Add(_scan);
        btButtons.Children.Add(_forget);
        _bluetoothPanel.Children.Add(_station);
        _bluetoothPanel.Children.Add(_secret);
        _bluetoothPanel.Children.Add(_ecoflowRow);
        _bluetoothPanel.Children.Add(btButtons);
        _bluetoothPanel.Children.Add(_scanStatus);
        _bluetoothPanel.Children.Add(_found);
        Tip(_scan, Loc.T("The station takes one Bluetooth connection at a time, so close its phone app first."));

        // Wi-Fi
        _test.Click += (_, _) => _ = TestAsync();
        var wifiRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        wifiRow.Children.Add(_wifiHost);
        wifiRow.Children.Add(_port);
        _wifiPanel.Children.Add(wifiRow);
        _wifiPanel.Children.Add(_test);
        _wifiPanel.Children.Add(_testStatus);

        // Another Power Monitor
        var otherRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        otherRow.Children.Add(_otherHost);
        otherRow.Children.Add(_otherPort);
        _otherPanel.Children.Add(otherRow);
        _otherPanel.Children.Add(_otherToken);
        _otherPanel.Children.Add(_otherNote);
        _otherNote.Text = Loc.T("On the other PC, turn on Local API and Answer on the home network under Other apps in Power Monitor's Settings, then copy its token here. The outputs can be switched from here only if that PC allows remote control.");
        Tip(_otherToken, Loc.T("Kept encrypted for your Windows account on this PC."));

        // EcoFlow over the internet
        foreach (var r in EcoFlowAccount.Regions) _cloudRegion.Items.Add(r.Name());
        var cloudRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        cloudRow.Children.Add(_cloudRegion);
        cloudRow.Children.Add(_cloudSerial);
        _cloudPanel.Children.Add(cloudRow);
        _cloudPanel.Children.Add(_cloudAccess);
        _cloudPanel.Children.Add(_cloudSecret);
        _cloudPanel.Children.Add(_cloudNote);
        _cloudSerial.PlaceholderText = Loc.T("The first station on the account");
        Linked(_cloudNote, Loc.T("Make the access key and secret key on EcoFlow's developer site (developer.ecoflow.com, or developer-eu.ecoflow.com in Europe), signed in with the account your station is in; EcoFlow may take a few days to approve them. Readings come every 10 seconds at most, and the outputs can't be switched this way."),
            "developer.ecoflow.com", "developer-eu.ecoflow.com");
        Tip(_cloudAccess, Loc.T("Kept encrypted for your Windows account on this PC."));
        Tip(_cloudSecret, Loc.T("Kept encrypted for your Windows account on this PC."));

        // Inverter
        foreach (var k in InverterKinds.All) _inverterKind.Items.Add(k.DisplayName());
        Tip(_inverterKind, Loc.T("Experimental and read only: the app never changes the inverter's settings."));
        _inverterKind.SelectionChanged += (_, _) => ShowInverterKind();
        Tip(_loggerSerial, Loc.T("On the sticker on the Wi-Fi stick, and in the stick's own web page. The stick answers only requests that carry it."));
        _inverterTest.Click += (_, _) => _ = TestInverterAsync();
        var inverterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        inverterRow.Children.Add(_inverterHost);
        inverterRow.Children.Add(_loggerSerial);
        _inverterPanel.Children.Add(_inverterKind);
        _inverterPanel.Children.Add(_inverterHelp);
        _inverterPanel.Children.Add(inverterRow);
        _inverterPanel.Children.Add(_inverterTest);
        _inverterPanel.Children.Add(_inverterNote);

        var save = new Button { Content = Loc.T("Save"), Style = Style("AccentButtonStyle") };
        save.Click += (_, _) => _ = SaveAsync();
        var cancel = new Button { Content = Loc.T("Cancel") };
        cancel.Click += (_, _) => Close();
        // Save and Cancel stay at the bottom in a bar of their own, like a dialog's
        // buttons, with a shadow over the settings scrolling behind it.
        save.MinWidth = cancel.MinWidth = 96;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        // The data folder (settings.json, history, logs) opens from here.
        var folder = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new FontIcon { Glyph = "\uE838", FontSize = 16 }, new TextBlock { Text = Loc.T("Open settings folder") } },
            },
        };
        ToolTipService.SetToolTip(folder, Files.Folder);
        folder.Click += (_, _) => OpenFolder(Packaged.RealPath(Files.Folder));
        // Problems with what was typed show here, next to Save, where they're seen.
        var bar = new Grid { ColumnSpacing = 16 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(folder);
        _error.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_error, 1);
        bar.Children.Add(_error);
        Grid.SetColumn(buttons, 2);
        bar.Children.Add(buttons);
        var footer = new Border
        {
            Child = bar,
            Padding = new Thickness(24, 16, 24, 16),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        };
        _theme.Set(footer, Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _theme.Set(footer, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        // Sections sit on cards, as in Windows 11 Settings.
        var root = new StackPanel { Padding = new Thickness(24, 20, 24, 20), Spacing = 20 };
        // The title, with the search box at the right of its line. Type a setting's name in the app's
        // language or in English; Ctrl+F goes there.
        var title = new Grid { ColumnSpacing = 16 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(new TextBlock { Text = Loc.T("Settings"), Style = Style("TitleTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(_search, Loc.T("Search settings"));
        _search.TextChanged += (_, _) => Filter(_search.Text);
        Grid.SetColumn(_search, 1);
        title.Children.Add(_search);
        root.Children.Add(title);
        root.Children.Add(_noMatch);
        _stationPanel.Children.Add(Pair(_name, _nameNote));
        _stationPanel.Children.Add(Pair(_model, _capacityNote));
        _stationPanel.Children.Add(_capacity);
        _stationPanel.Children.Add(_connection);
        _stationPanel.Children.Add(_bluetoothPanel);
        _stationPanel.Children.Add(_wifiPanel);
        _stationPanel.Children.Add(_inverterPanel);
        _stationPanel.Children.Add(_otherPanel);
        _stationPanel.Children.Add(_cloudPanel);
        root.Children.Add(Group(Loc.T("Station"), _stationOn, _stationPanel));
        var readings = Group(Loc.T("Readings"), Pair(_interval, _intervalNote), _keepConnected, Pair(_packs, _packsNote), Pair(_efficiencyMode, _efficiencyNote), _efficiency, _gather, _showChart, _keep, _fit, _fitTop, _saveEvery);
        root.Children.Add(readings);
        root.Children.Add(Group(Loc.T("Windows"), _strip, _stripScreen, _batteryOnStrip, _startup, _shutdownOnLow, _shutdownPercent, _language, _debugLog, UpdatesRow()));
        var grid = Group(Loc.T("Grid voltage"), Pair(_gridOnStrip, _gridWifiNote), _limits, _gridDefaults);
        root.Children.Add(grid);
        foreach (var e in new UIElement[] { _stationPanel, readings, grid, _batteryOnStrip, _stationNotices }) _stationOnly.Add(e);
        // Above the source credit, which stays last.
        _outagePanel.Children.Insert(_outagePanel.Children.IndexOf(_outageCredit), _usualMedian);
        // The guess's switch with its colour beside it.
        var guessRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        guessRow.Children.Add(_outageGuess);
        var guessColour = ColourButton(Loc.T("Guess colour"), Loc.T("Tomorrow's guessed outage hours, darker the likelier. Default: orange, #FF9624."),
            () => _guessColour, v => _guessColour = v, null, () => Parsed(_guessColour ?? OutageColour.GuessDefault) ?? Colors.Orange);
        guessColour.VerticalAlignment = VerticalAlignment.Bottom;
        guessRow.Children.Add(guessColour);
        _outagePanel.Children.Insert(_outagePanel.Children.IndexOf(_outageCredit), guessRow);
        _outagePanel.Children.Insert(_outagePanel.Children.IndexOf(_outageCredit), _scheduleColours);
        _outagePanel.Children.Add(_onlyPanel);
        root.Children.Add(Group(Loc.T("Planned outages"), _outagesOn, _outagePanel));
        foreach (var e in new UIElement[] { _notifyLow, _lowPercent, _notifyCharged, _chargedPercent, _notifyRange, _notifyGrid, _notifyDisconnected, _notifyRemote })
            _stationNotices.Children.Add(e);
        root.Children.Add(Group(Loc.T("Notifications"), _stationNotices, _notifyOutageSoon, _outageSoonMinutes, _notifyWontLast));
        root.Children.Add(Group(Loc.T("Other apps"), _api, _apiPanel, _mqtt, _mqttPanel, _remote));
        var scroll = new ScrollViewer { Content = root };
        var shadow = new ThemeShadow();
        shadow.Receivers.Add(scroll);
        footer.Shadow = shadow;
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.Children.Add(scroll);
        Grid.SetRow(footer, 1);
        page.Children.Add(footer);
        var find = new KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, e) =>
        {
            _search.Focus(FocusState.Keyboard);
            e.Handled = true;
        };
        page.KeyboardAccelerators.Add(find);
        Content = page;
        // Light or dark mode switched while Settings is open.
        _theme.Watch(page);
        _theme.Changed += _limits.Recolour;

        Load();

        AppWindow.Closing += (_, _) =>
        {
            _scanCts?.Cancel();
            _testCts?.Cancel();
        };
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

    void Load()
    {
        _connection.SelectedIndex = (int)_draft.Connection;
        _inverterKind.SelectedIndex = Math.Max(0, InverterKinds.All.ToList().IndexOf(_draft.InverterKind));
        ShowInverterKind();
        _inverterHost.Text = _draft.InverterHost is { } h && h != InverterKinds.UsbHost ? h : "";
        _loggerSerial.Text = _draft.LoggerSerial?.ToString(CultureInfo.InvariantCulture) ?? "";
        _inverterNote.Text = Loc.T("Experimental: not tried on a real inverter yet.");
        _wifiHost.Text = _draft.WifiHost ?? "";
        _otherHost.Text = _draft.RemoteHost ?? "";
        _otherPort.Value = _draft.RemotePort;
        _otherToken.PlaceholderText = string.IsNullOrEmpty(_draft.RemoteTokenProtected) ? "" : Loc.T("Saved; type to change it");
        _cloudRegion.SelectedIndex = Math.Max(0, EcoFlowAccount.Regions.ToList().IndexOf(_draft.EcoFlowCloudRegion));
        _cloudSerial.Text = _draft.EcoFlowCloudSerial ?? "";
        _cloudAccess.PlaceholderText = string.IsNullOrEmpty(_draft.EcoFlowAccessKeyProtected) ? "" : Loc.T("Saved; type to change it");
        _cloudSecret.PlaceholderText = string.IsNullOrEmpty(_draft.EcoFlowSecretKeyProtected) ? "" : Loc.T("Saved; type to change it");
        _port.Value = _draft.WifiPort;
        _interval.Value = _draft.Interval;
        _keepConnected.IsOn = _draft.KeepConnected;
        _gather.IsOn = _draft.GatherData;
        _showChart.IsOn = _draft.ShowChart;
        _debugLog.IsOn = _draft.DebugLog;
        _checkUpdates.IsOn = _draft.CheckUpdates;
        _notifyLow.IsOn = _draft.NotifyLowBattery;
        _shutdownOnLow.IsOn = _draft.ShutdownOnLow;
        _shutdownPercent.Value = _draft.ShutdownPercent;
        _shutdownPercent.Visibility = _draft.ShutdownOnLow ? Visibility.Visible : Visibility.Collapsed;
        _lowPercent.Value = _draft.LowBatteryPercent;
        _lowPercent.Visibility = _draft.NotifyLowBattery ? Visibility.Visible : Visibility.Collapsed;
        _notifyCharged.IsOn = _draft.NotifyCharged;
        _chargedPercent.Value = _draft.ChargedPercent;
        _chargedPercent.Visibility = _draft.NotifyCharged ? Visibility.Visible : Visibility.Collapsed;
        _notifyRange.IsOn = _draft.NotifyGridRange;
        _notifyGrid.IsOn = _draft.NotifyGrid;
        _notifyDisconnected.IsOn = _draft.NotifyDisconnected;
        _notifyRemote.IsOn = _draft.NotifyRemoteSwitch;
        _notifyOutageSoon.IsOn = _draft.NotifyOutageSoon;
        _outageSoonMinutes.Value = _draft.OutageSoonMinutes;
        _outageSoonMinutes.Visibility = _draft.NotifyOutageSoon ? Visibility.Visible : Visibility.Collapsed;
        DescribeOutageSoon(_draft.OutageSoonMinutes);
        _notifyWontLast.IsOn = _draft.NotifyWontLast;
        _usualMedian.IsOn = _draft.UsualLoadMedian;
        _outageGuess.IsOn = _draft.OutageGuess;
        _api.IsOn = _draft.LocalApi;
        _apiLan.IsOn = _draft.LocalApiLan;
        _apiWeb.IsOn = _draft.LocalApiWebPage;
        _apiPort.Value = _draft.LocalApiPort;
        ShowApi();
        _remote.IsOn = _draft.RemoteControl;
        _mqtt.IsOn = _draft.Mqtt;
        _mqttHost.Text = _draft.MqttHost;
        _mqttPort.Value = _draft.MqttPort;
        _mqttTls.IsOn = _draft.MqttTls;
        _mqttUser.Text = _draft.MqttUser ?? "";
        ShowMqtt();
        _showChart.Visibility = _draft.GatherData ? Visibility.Visible : Visibility.Collapsed;
        _saveEvery.SelectedIndex = Math.Max(0, Array.IndexOf(AppSettings.SaveChoices, _draft.HistorySaveMinutes));
        _saveEvery.IsEnabled = _gather.IsOn;
        _keep.Value = Math.Max(1, _draft.HistoryKeepMinutes / 1440);
        _efficiency.Value = _draft.InverterEfficiency;
        _efficiencyMode.SelectedIndex = _draft.EfficiencyIsAuto ? 0 : 1;
        ShowEfficiency();
        _fit.SelectedIndex = _draft.ChartTopWatts is null ? 0 : 1;
        _fitTop.Value = _draft.ChartTopWatts ?? _host.Latest?.CapacityWhNow ?? 3000;
        _fitTop.Visibility = _fit.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        _fit.IsEnabled = _fitTop.IsEnabled = _gather.IsOn;
        _keep.IsEnabled = _gather.IsOn;
        _startup.IsOn = Startup.IsOn;
        _strip.SelectedIndex = (int)_draft.TaskbarText;
        ShowScreens(_draft.TaskbarScreen, _draft.TaskbarScreenName);
        _stripScreen.Visibility = _strip.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        _language.SelectedIndex = Loc.Languages.ToList().IndexOf(_draft.Language) + 1;
        _gridOnStrip.IsOn = _draft.TaskbarGridVoltage;
        _batteryOnStrip.IsOn = _draft.TaskbarBatteryIcon;
        ShowRange(_draft.GridRange);
        _outagesOn.IsOn = _draft.OutagesOn;
        _stationOn.IsOn = _draft.StationOn;
        _boltIcon.IsOn = _draft.OutageIcon;
        _timerColour.IsOn = _draft.OutageTimerColour;
        _boltColours.IsOn = _draft.OutageColours;
        _soonColour = _draft.OutageSoonColour;
        _backColour = _draft.OutageBackColour;
        _onColour = _draft.ScheduleOnColour;
        _offColour = _draft.ScheduleOffColour;
        _guessColour = _draft.ScheduleGuessColour;
        _maybeColour = _draft.ScheduleMaybeColour;
        Paint();
        _keepAddress.IsOn = _draft.KeepOutageAddress;
        _address = _draft.OutageAddress;
        _outagePanel.Visibility = _draft.OutagesOn ? Visibility.Visible : Visibility.Collapsed;
        var region = OutageSources.Regions.ToList().FindIndex(r => r.Id == _draft.OutageRegion);
        _region.SelectedIndex = region >= 0 ? region : OutageSources.Regions.ToList().FindIndex(r => r.Id == OutageSources.DefaultRegion);
        ShowRegion();
        ShowStationSide();

        var serial = _host.Station?.Serial;
        // One name for the station over Bluetooth and Wi-Fi, kept by its serial number.
        if (_host.Station is { Serial: { } named } station)
        {
            _name.Text = _draft.NameFor(named) ?? "";
            _name.PlaceholderText = station.Model ?? station.Name;
            // The serial number shows only here, not on the window: it's in every screenshot of that.
            _nameNote.Text = Loc.F("Serial number {0}", named) + "\n" + Loc.F("Autodetected as: {0}", Detected(station));
            // The models of the same brand, then Custom; the station's own pick selected.
            _modelChoices.Add(null);
            _model.Items.Add(Loc.F("Autodetected ({0})", station.Model));
            foreach (var m in ModelCatalog.For(_host.Latest?.Brand ?? Brand.Bluetti))
            {
                _modelChoices.Add(m);
                _model.Items.Add(m);
            }
            _modelChoices.Add(AppSettings.CustomModel);
            _model.Items.Add(Loc.T("Custom"));
            var picked = _draft.ModelFor(named);
            _model.SelectedIndex = Math.Max(0, _modelChoices.IndexOf(picked));
            _capacity.Value = _draft.CapacityFor(named) ?? _host.Latest?.AutoCapacityWh ?? Reading.PackWh;
            Tip(_name, Loc.T("Shown on the window and in the tray tooltip, over Bluetooth and Wi-Fi alike. Leave it empty for the model."));
        }
        else
        {
            _name.IsEnabled = false;
            _nameNote.Text = Loc.T("The station can be named once the app has read it.");
            _model.Visibility = Visibility.Collapsed;
        }
        ShowCapacity();
        if (serial is not null && SettingsRules.HasPacks(_host.Station!.Model))
        {
            _packs.Value = _draft.PacksFor(serial) ?? 1;
            _packsNote.Visibility = Visibility.Collapsed;
            Tip(_packs, Loc.T("3072 Wh each, for the time until empty or full."));
        }
        else
        {
            _packs.Visibility = Visibility.Collapsed;
            _packsNote.Text = serial is null
                ? Loc.T("The pack count can be set once the app has read the station.")
                : "";
            _packsNote.Visibility = serial is null ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowStation();
        ShowConnection();
    }

    void ShowRange(GridRange r) => _limits.Range = r;

    OutageRegion? ChosenRegion =>
        _region.SelectedIndex >= 0 && _region.SelectedIndex < OutageSources.Regions.Count ? OutageSources.Regions[_region.SelectedIndex] : null;

    /// <summary>The queue picked, or the saved one before the list is filled.</summary>
    string PickedQueue => _queue.SelectedItem as string ?? _draft.OutageQueue;

    int _regionShown;

    /// <summary>
    /// The chosen region's site, credit and address lookup, and the queues its operator
    /// publishes: from the schedule the app has (the current region's, or one saved
    /// earlier), otherwise downloaded now, as the Mac app does when the region changes,
    /// but only once outages are turned on.
    /// </summary>
    async void ShowRegion()
    {
        if (ChosenRegion is not { } r) return;
        var shown = ++_regionShown;
        _lookup.NavigateUri = r.LookupPage;
        ToolTipService.SetToolTip(_lookup, $"{Loc.T(r.OperatorName)}: {r.LookupPage.Host}");
        _findAddress.Visibility = r.Address is null ? Visibility.Collapsed : Visibility.Visible;
        ShowAddress();
        _outageCredit.Content = r.Attribution is { } credit ? Loc.T(credit.Text) : Loc.F("Schedule data: {0}", Loc.T(r.OperatorName));
        _outageCredit.NavigateUri = r.Attribution?.Url ?? r.LookupPage;
        _queueStatus.Text = "";

        IReadOnlyList<DaySchedule> days = r.Id == _host.Outages.Region.Id ? _host.Outages.Days : [];
        if (days.Count == 0)
        {
            try { days = OutageSchedule.Load(OutageSchedule.PathFor(r.Id)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        FillQueues(OutageSchedule.QueuesIn(days));
        // Nothing is downloaded until outages are turned on here.
        if (days.Count > 0 || !_outagesOn.IsOn) return;

        _queueStatus.Text = Loc.T("Loading the queues from the operator...");
        try
        {
            var fetched = await Task.Run(() => OutageFetcher.FetchAsync(r, CancellationToken.None));
            if (shown != _regionShown) return;
            var got = OutageSchedule.Merge([], fetched.Days, DateTimeOffset.Now);
            FillQueues(OutageSchedule.QueuesIn(got));
            _queueStatus.Text = got.Count == 0 ? Loc.T("The operator hasn't published a schedule yet.") : "";
            // Kept, so the window has the schedule at once after Save.
            if (got.Count > 0)
            {
                try { OutageSchedule.Save(OutageSchedule.PathFor(r.Id), got); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e)
        {
            if (shown != _regionShown) return;
            _queueStatus.Text = Loc.F("Could not load the queues: {0}. The usual 1.1–6.2 are listed.", e switch
            {
                TaskCanceledException => Loc.T("no answer in 25 seconds"),
                HttpRequestException { StatusCode: { } code } => Loc.F("the server answered {0}", (int)code),
                HttpRequestException => Loc.T("no connection to the server"),
                _ => e.Message,
            });
        }
    }

    /// <summary>What the operator publishes, plus the queue picked so the list always has it.</summary>
    void FillQueues(IReadOnlyList<string> published, string? pick = null)
    {
        var queue = pick ?? PickedQueue;
        var choices = published.Contains(queue) ? published : Outages.SortQueues(published.Append(queue));
        _queue.Items.Clear();
        foreach (var q in choices) _queue.Items.Add(q);
        _queue.SelectedItem = queue;
    }

    async Task FindAddressAsync()
    {
        if (ChosenRegion is not { Address: not null } r || Content.XamlRoot is not { } root) return;
        var dialog = new AddressLookupDialog(root, r);
        if (await dialog.PickAsync() is { } q)
        {
            FillQueues(_queue.Items.OfType<string>().ToList(), q);
            _address = new SavedAddress(r.Id, dialog.Chosen.ToList());
            ShowAddress();
        }
    }

    /// <summary>The note under Keep my address: the address kept, or how to get one.</summary>
    void ShowAddress()
    {
        var r = ChosenRegion;
        _keepAddress.Visibility = r?.Address is null ? Visibility.Collapsed : Visibility.Visible;
        // Off needs no line: the switch already says no address is kept.
        _addressNote.Visibility = _keepAddress.Visibility == Visibility.Visible && _keepAddress.IsOn ? Visibility.Visible : Visibility.Collapsed;
        var saved = _keepAddress.IsOn && _address is { } a && a.Region == r?.Id ? _address : null;
        _addressNote.Text = saved is not null ? Loc.F("Saved: {0}.", AddressText(saved))
            : Loc.T("Use Find by address to choose the address to keep.");
        _showAddress.Visibility = saved is not null && _addressNote.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        _showAddress.Content = new FontIcon { Glyph = _addressShown ? "\uED1A" : "\uE890", FontSize = 14 };
        var tip = _addressShown ? Loc.T("Hide the address") : Loc.T("Show the address");
        ToolTipService.SetToolTip(_showAddress, tip);
        AutomationProperties.SetName(_showAddress, tip);
        _updateQueue.Visibility = saved is not null && _keepAddress.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The saved address as Settings shows it: dots until the eye button is pressed.</summary>
    string AddressText(SavedAddress a) => _addressShown ? a.Text : "••••••••";

    /// <summary>Looks the saved address up now and picks the queue it's in (saved with Save).</summary>
    async Task UpdateQueueAsync()
    {
        if (ChosenRegion is not { Address: not null } r || _address is not { } a || a.Region != r.Id) return;
        _updateQueue.IsEnabled = false;
        _addressNote.Text = Loc.T("Looking up the queue...");
        try
        {
            var found = await AddressLookup.For(r.Address).QueueAsync(a.Items, CancellationToken.None);
            if (found.Queue is { } q)
            {
                var before = PickedQueue;
                FillQueues(_queue.Items.OfType<string>().ToList(), q);
                _addressNote.Text = q == before ? Loc.F("Saved: {0}. Still queue {1}.", AddressText(a), q) : Loc.F("Saved: {0}. Now queue {1}, was {2}; Save to keep it.", AddressText(a), q, before);
            }
            else _addressNote.Text = Loc.F("Saved: {0}.", AddressText(a)) + " " + (found.Message ?? Loc.T("The operator gave no queue for it."));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or LookupNotFoundException or System.Text.Json.JsonException)
        {
            _addressNote.Text = Loc.F("Saved: {0}. The operator's service didn't answer; try again later.", AddressText(a));
        }
        finally
        {
            _updateQueue.IsEnabled = true;
        }
    }

    void ShowConnection()
    {
        var wifi = _connection.SelectedIndex == 1;
        var inverter = _connection.SelectedIndex == 2;
        var other = _connection.SelectedIndex == 3;
        var cloud = _connection.SelectedIndex == 4;
        _bluetoothPanel.Visibility = wifi || inverter || other || cloud ? Visibility.Collapsed : Visibility.Visible;
        _otherPanel.Visibility = other ? Visibility.Visible : Visibility.Collapsed;
        _cloudPanel.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        _wifiPanel.Visibility = wifi ? Visibility.Visible : Visibility.Collapsed;
        _inverterPanel.Visibility = inverter ? Visibility.Visible : Visibility.Collapsed;
        // Only the network has a floor worth a line; it keeps the station or logger from being overloaded.
        _intervalNote.Text = inverter
            ? Loc.F("For the inverter, at least {0} seconds.", InverterSource.PollFloor.TotalSeconds.ToString("0"))
            : Loc.F("Over Wi-Fi, at least {0} seconds.", ModbusTcpSource.PollFloor.TotalSeconds.ToString("0"));
        _intervalNote.Visibility = wifi || inverter ? Visibility.Visible : Visibility.Collapsed;
        _gridWifiNote.Visibility = wifi ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowStation()
    {
        var other = _draft.Station;
        _station.Text = _draft.BluetoothAddress is { } a
            ? other is not null
                ? Loc.F("Station: {0}, experimental: {1} ({2})", $"{other.Brand.DisplayName()} {other.Model}", _draft.BluetoothName ?? Loc.T("unnamed"), Found.FormatAddress(a))
                : Loc.F("Station: {0} ({1})", _draft.BluetoothName ?? Loc.T("unnamed"), Found.FormatAddress(a))
            : Loc.T("Station: the first supported station found nearby");
        _forget.IsEnabled = _draft.BluetoothAddress is not null;

        _secretKind = null; // so filling the box below doesn't count as an edit
        var kind = _draft.BluetoothAddress is not null ? other?.Secret : null;
        _secret.Visibility = kind is null ? Visibility.Collapsed : Visibility.Visible;
        _ecoflowRow.Visibility = kind == SecretKind.EcoFlowUserId ? Visibility.Visible : Visibility.Collapsed;
        if (kind is { } k)
        {
            _secret.Header = k.Label();
            _secret.PlaceholderText = k switch
            {
                SecretKind.EcoFlowUserId => Loc.T("Your EcoFlow account's user ID"),
                SecretKind.DjiPairKey => Loc.T("32 characters, from the DJI Home app"),
                _ => Loc.T("Optional: most stations work without it"),
            };
            _secret.Text = _draft.Secret(k) ?? "";
        }
        _secretKind = kind;
    }

    /// <summary>
    /// Signs in to EcoFlow once to find the account's user ID. The password goes only to
    /// EcoFlow, in this one request, and is not kept.
    /// </summary>
    async Task EcoFlowSignInAsync()
    {
        if (Content.XamlRoot is null) return;
        var login = new TextBox { Header = Loc.T("Email or phone number") };
        var password = new PasswordBox { Header = Loc.T("Password") };
        var region = new ComboBox { Header = Loc.T("Region"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var r in EcoFlowAccount.Regions) region.Items.Add(r.Name());
        region.SelectedIndex = 0;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("CaptionTextBlockStyle") };
        _theme.Set(error, TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        var panel = new StackPanel { Spacing = 10, Width = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Only to find your user ID, which the station asks for on every connection. The password is sent once to EcoFlow and not saved."),
            TextWrapping = TextWrapping.Wrap, Style = Style("CaptionTextBlockStyle"),
        });
        panel.Children.Add(login);
        panel.Children.Add(password);
        panel.Children.Add(region);
        panel.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = Loc.T("Sign in to EcoFlow"),
            Content = panel,
            PrimaryButtonText = Loc.T("Sign in"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        string? userId = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            if (login.Text.Trim().Length == 0 || password.Password.Length == 0)
            {
                error.Text = Loc.T("Enter your email or phone number and password.");
                args.Cancel = true;
                deferral.Complete();
                return;
            }
            dialog.IsPrimaryButtonEnabled = false;
            error.Text = Loc.T("Signing in...");
            try
            {
                userId = await EcoFlowAccount.UserIdAsync(login.Text, password.Password,
                    EcoFlowAccount.Regions[Math.Max(0, region.SelectedIndex)]);
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                error.Text = e is InvalidOperationException ? e.Message : Loc.F("EcoFlow sign-in failed: {0}", e.Message);
                args.Cancel = true;
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        password.Password = "";
        if (userId is null) return;
        _draft = _draft.WithSecret(SecretKind.EcoFlowUserId, userId);
        ShowStation();
    }

    async Task ScanAsync()
    {
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var found = new List<Found>();
        var unknown = new List<string>();
        _scan.IsEnabled = false;
        _found.ItemsSource = new List<string>();
        _scanStatus.Text = _host.Connected && _host.Settings.Connection == Connection.Bluetooth
            ? Loc.T("Scanning for 12 seconds. The station the app is connected to doesn't show up while connected.")
            : Loc.T("Scanning for 12 seconds...");
        try
        {
            if (await Ble.CheckAdapterAsync(_ => { }) is { } problem)
            {
                _scanStatus.Text = Loc.T(problem);
                return;
            }
            await Ble.ScanAsync(BleSource.ScanTime, f => _ui.TryEnqueue(() =>
            {
                found.RemoveAll(x => x.Address == f.Address);
                found.Add(f);
                ShowFound(found);
            }), ct, unrecognised: what =>
            {
                // With Debug log on, for reporting a model to add.
                ConnectionLog.Write($"Scan: {what} isn't a supported model.");
                lock (unknown) unknown.Add(what);
            }, log: ConnectionLog.Write);
            string[] seen;
            lock (unknown) seen = unknown.Distinct().ToArray();
            _scanStatus.Text = found.Count > 0 ? Loc.T("Pick a station, then Save.")
                : seen.Length > 0 ? Loc.F("Found {0}, a model Power Monitor doesn't support yet (the letters are the start of its serial number).", string.Join(", ", seen))
                : Loc.T("No supported power station found nearby. Close its phone app and scan again.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _scanStatus.Text = Loc.F("Scan failed: {0}", e.Message);
        }
        finally
        {
            _scan.IsEnabled = true;
        }
    }

    void ShowFound(List<Found> found)
    {
        var sorted = found.OrderByDescending(f => f.Rssi).ToList();
        _found.ItemsSource = sorted.Select(Describe).ToList();
        _found.SelectionChanged -= OnPick;
        _found.Tag = sorted;
        _found.SelectionChanged += OnPick;
    }

    /// <summary>"EcoFlow River 3, experimental  ·  needs the EcoFlow user ID  ·  AA:BB:...  ·  -60 dBm".</summary>
    static string Describe(Found f)
    {
        var parts = new List<string> { f.Other is null ? f.Name ?? Loc.T("Unnamed") : Loc.F("{0}, experimental", f.Title) };
        if (f.Other is { Secret: { } kind } && kind.IsRequired()) parts.Add(Loc.F("needs the {0}", kind.Label()));
        parts.Add(f.AddressText);
        parts.Add($"{f.Rssi} dBm");
        return string.Join("  ·  ", parts);
    }

    void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_found.Tag is not List<Found> list || _found.SelectedIndex < 0 || _found.SelectedIndex >= list.Count) return;
        var f = list[_found.SelectedIndex];
        _draft = _draft with { BluetoothAddress = f.Address, BluetoothName = f.Name, Station = f.Other };
        ShowStation();
    }

    async Task TestAsync()
    {
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = _testCts.Token;
        var host = _wifiHost.Text.Trim();
        var port = double.IsNaN(_port.Value) ? ModbusTcpClient.DefaultPort : (int)_port.Value;
        if (SettingsRules.CheckHost(host) is { } bad)
        {
            _testStatus.Text = bad;
            return;
        }
        _test.IsEnabled = false;
        _testStatus.Text = Loc.F("Connecting to {0}...", $"{host}:{port}");
        var source = new ModbusTcpSource(host, port);
        try
        {
            await source.ConnectAsync(ct);
            var r = await source.ReadAsync(ct);
            _testStatus.Text = r.Soc is { } soc
                ? Loc.F("{0} answered: {1}%.", source.Station?.Model ?? Loc.T("The station"), soc.ToString("0"))
                : Loc.F("{0} answered: no battery level.", source.Station?.Model ?? Loc.T("The station"));
        }
        catch (OperationCanceledException)
        {
            _testStatus.Text = Loc.T("No answer in 20 seconds. Check the address and that Modbus TCP is on in the station's web page.");
        }
        catch (Exception e)
        {
            _testStatus.Text = Loc.F("Failed: {0}", e.Message);
        }
        finally
        {
            await source.DisposeAsync();
            _test.IsEnabled = true;
        }
    }

    InverterKind PickedInverter => _inverterKind.SelectedIndex >= 0 ? InverterKinds.All[_inverterKind.SelectedIndex] : InverterKind.DeyeAuto;

    /// <summary>A Solarman logger needs its own serial number; the others only an address, or a COM port on a cable.</summary>
    void ShowInverterKind()
    {
        var kind = PickedInverter;
        var logger = kind.NeedsLoggerSerial();
        var link = kind.Link();
        _inverterHost.Header = link == InverterLink.Serial ? Loc.T("COM port") : logger ? Loc.T("Logger IP address") : Loc.T("IP address");
        _inverterHost.Visibility = link == InverterLink.UsbHid ? Visibility.Collapsed : Visibility.Visible;
        _loggerSerial.Visibility = logger ? Visibility.Visible : Visibility.Collapsed;
        if (link == InverterLink.Serial)
        {
            var ports = SerialPortStream.PortNames();
            _inverterHost.PlaceholderText = ports.Count > 0 ? ports[0] : "COM3";
            _inverterHelp.Text = kind.Help() + " " + (ports.Count > 0
                ? Loc.F("COM ports Windows sees now: {0}.", string.Join(", ", ports))
                : Loc.T("Windows sees no COM ports now. Plug the cable in, then open Settings again."));
        }
        else
        {
            _inverterHost.PlaceholderText = "192.168.1.20";
            _inverterHelp.Text = kind.Help();
        }
    }

    /// <summary>The inverter from what's typed, or what's wrong with it.</summary>
    (InverterAddress? Address, string? Error) TypedInverter()
    {
        var host = _inverterHost.Text.Trim();
        var kind = PickedInverter;
        switch (kind.Link())
        {
            case InverterLink.UsbHid:
                return (new InverterAddress(kind, InverterKinds.UsbHost, kind.DefaultPort()), null);
            case InverterLink.Serial:
                var (port, wrong) = SettingsRules.CheckSerialPort(host);
                return port is null ? (null, wrong) : (new InverterAddress(kind, port, kind.DefaultPort()), null);
        }
        if (SettingsRules.CheckHost(host) is { } bad) return (null, bad);
        uint serial = 0;
        if (kind.NeedsLoggerSerial())
        {
            var (n, error) = SettingsRules.CheckLoggerSerial(_loggerSerial.Text);
            if (error is not null) return (null, error);
            serial = n!.Value;
        }
        return (new InverterAddress(kind, host, kind.DefaultPort(), serial), null);
    }

    async Task TestInverterAsync()
    {
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = _testCts.Token;
        var (address, error) = TypedInverter();
        if (address is null)
        {
            _inverterNote.Text = error;
            return;
        }
        _inverterTest.IsEnabled = false;
        _inverterNote.Text = address.Kind.Link() switch
        {
            InverterLink.UsbHid => Loc.T("Looking for the inverter on USB..."),
            InverterLink.Serial => Loc.F("Connecting to {0}...", address.Host),
            _ => Loc.F("Connecting to {0}...", $"{address.Host}:{address.Port}"),
        };
        var source = new InverterSource(address, ConnectionLog.Write);
        try
        {
            await source.ConnectAsync(ct);
            var r = await source.ReadAsync(ct);
            var name = source.Station?.Model ?? Loc.T("The inverter");
            _inverterNote.Text = r.Soc is { } soc ? Loc.F("{0} answered: {1}%.", name, soc.ToString("0")) : Loc.F("{0} answered: no battery level.", name);
        }
        catch (OperationCanceledException)
        {
            _inverterNote.Text = address.Kind.IsCabled()
                ? Loc.T("No answer in 30 seconds. Check the cable, the port and that the inverter is on.")
                : address.Kind.NeedsLoggerSerial()
                ? Loc.T("No answer in 30 seconds. Check the address and the logger serial number.")
                : Loc.T("No answer in 30 seconds. Check the address and that the local access is turned on.");
        }
        catch (Exception e)
        {
            _inverterNote.Text = Loc.F("Failed: {0}", e.Message);
        }
        finally
        {
            await source.DisposeAsync();
            _inverterTest.IsEnabled = true;
        }
    }

    /// <summary>The MQTT part of Settings follows its switch; the note says how it's going.</summary>
    void ShowMqtt()
    {
        _mqttPanel.Visibility = _mqtt.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _mqttPassword.PlaceholderText = string.IsNullOrEmpty(_draft.MqttPasswordProtected) ? "" : Loc.T("Saved; type to change it");
        var lines = new List<string> { Loc.T("Topics start with powermonitor/, and Home Assistant's discovery prefix is homeassistant.") };
        if (_host.Settings.Mqtt)
        {
            if (_host.MqttConnected) lines.Add(Loc.F("Connected to {0}.", _host.Settings.MqttHost));
            else if (_host.MqttProblem is { } problem) lines.Add(problem);
        }
        _mqttNote.Text = string.Join("\n", lines);
    }

    /// <summary>The API's part of Settings follows its switch; the note says where to read it.</summary>
    void ShowApi()
    {
        _apiPanel.Visibility = _api.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _apiToken.Text = _draft.LocalApiToken ?? "";
        var port = double.IsNaN(_apiPort.Value) ? LocalApiServer.DefaultPort : (int)_apiPort.Value;
        var lines = new List<string> { Loc.F("On this PC: {0}", $"http://localhost:{port}/api/v1/status") };
        if (_apiLan.IsOn) lines.Add(Loc.F("From other devices, with the token: {0}", $"http://{Environment.MachineName.ToLowerInvariant()}:{port}/api/v1/status"));
        // Only while it's the running setup: a changed port isn't tried until Save.
        if (_host.ApiProblem is { } problem && _host.Settings.LocalApiPort == port) lines.Add(problem);
        _apiNote.Text = string.Join("\n", lines);

        // The web page's link: with the token in it, so the phone needs nothing typed. A phone rarely
        // knows the PC's name, so the link uses its address on the home network.
        var web = _apiWeb.IsOn;
        _webCopy.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        _webLink.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        if (!web) return;
        var token = Uri.EscapeDataString(_draft.LocalApiToken ?? "");
        if (_apiLan.IsOn)
        {
            _webAddress = $"http://{HomeAddress() ?? Environment.MachineName.ToLowerInvariant()}:{port}/?token={token}";
            _webLink.Text = Loc.F("On your phone or another computer: {0}", _webAddress) + "\n" +
                Loc.T("The link has the token in it, so keep it to your own devices. After a new token, open the new link.");
        }
        else
        {
            _webAddress = $"http://localhost:{port}/?token={token}";
            _webLink.Text = Loc.F("In a browser on this PC: {0}", _webAddress) + "\n" +
                Loc.T("To open it on your phone, turn on Answer on the home network.");
        }
    }

    /// <summary>This PC's IPv4 address on the home network: the first working adapter with a gateway; null when there's none.</summary>
    static string? HomeAddress()
    {
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                    || nic.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                    continue;
                var props = nic.GetIPProperties();
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)))
                    continue;
                var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (v4 is not null) return v4.Address.ToString();
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        return null;
    }

    static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }

    async Task SaveAsync()
    {
        var wifi = _connection.SelectedIndex == 1;
        var inverter = _connection.SelectedIndex == 2;
        var other = _connection.SelectedIndex == 3;
        var cloud = _connection.SelectedIndex == 4;
        if (cloud && (_cloudAccess.Password.Trim().Length == 0 && string.IsNullOrEmpty(_draft.EcoFlowAccessKeyProtected)
                || _cloudSecret.Password.Trim().Length == 0 && string.IsNullOrEmpty(_draft.EcoFlowSecretKeyProtected)))
        {
            _error.Text = Loc.T("Enter EcoFlow's access key and secret key.");
            return;
        }
        var host = _wifiHost.Text.Trim();
        var otherHost = _otherHost.Text.Trim();
        if (other && (otherHost.Length == 0 ? Loc.T("Enter the other PC's address, such as 192.168.1.20.") : SettingsRules.CheckHost(otherHost)) is { } otherWrong)
        {
            _error.Text = otherWrong;
            return;
        }
        if (other && _otherToken.Password.Trim().Length == 0 && string.IsNullOrEmpty(_draft.RemoteTokenProtected))
        {
            _error.Text = Loc.T("Enter the other Power Monitor's token.");
            return;
        }
        if (wifi && SettingsRules.CheckHost(host) is { } bad)
        {
            _error.Text = bad;
            return;
        }
        var (typed, inverterError) = TypedInverter();
        if (inverter && typed is null)
        {
            _error.Text = inverterError;
            return;
        }
        var mqttHost = _mqttHost.Text.Trim();
        if (_mqtt.IsOn && (mqttHost.Length == 0 ? Loc.T("Enter the MQTT broker's address, such as homeassistant.local.")
                : SettingsRules.CheckHost(mqttHost)) is { } mqttWrong)
        {
            _error.Text = mqttWrong;
            return;
        }
        var range = _limits.Range;
        if (range.Check() is { } wrong)
        {
            _error.Text = wrong;
            return;
        }
        if (!_stationOn.IsOn && !_outagesOn.IsOn)
        {
            _error.Text = Loc.T("Turn on the power station or planned outages.");
            return;
        }
        var queue = PickedQueue;
        var now = _host.Settings;
        var s = _draft with
        {
            StationOn = _stationOn.IsOn,
            OutageIcon = _boltIcon.IsOn,
            OutageTimerColour = _timerColour.IsOn,
            OutageColours = _boltColours.IsOn,
            OutageSoonColour = _soonColour,
            OutageBackColour = _backColour,
            ScheduleOnColour = _onColour,
            ScheduleOffColour = _offColour,
            ScheduleGuessColour = _guessColour,
            ScheduleMaybeColour = _maybeColour,
            OutagesOn = _outagesOn.IsOn,
            OutageRegion = ChosenRegion?.Id ?? OutageSources.DefaultRegion,
            OutageQueue = queue,
            // The address is saved only while its switch is on, and only for its own region.
            KeepOutageAddress = _keepAddress.IsOn,
            OutageAddress = _keepAddress.IsOn && _address is { } a && a.Region == ChosenRegion?.Id ? _address : null,
            // The window may have been detached or moved while Settings was open.
            WindowDetached = now.WindowDetached,
            WindowX = now.WindowX,
            WindowY = now.WindowY,
            ScheduleStyle = now.ScheduleStyle,
            ScheduleCollapsed = now.ScheduleCollapsed,
            UpdateNotified = now.UpdateNotified,
            TaskbarGridVoltage = _gridOnStrip.IsOn,
            TaskbarBatteryIcon = _batteryOnStrip.IsOn,
            GridRange = range,
            Connection = cloud ? Connection.EcoFlowCloud : other ? Connection.Remote : inverter ? Connection.Inverter : wifi ? Connection.Wifi : Connection.Bluetooth,
            EcoFlowCloudRegion = EcoFlowAccount.Regions[Math.Max(0, _cloudRegion.SelectedIndex)],
            EcoFlowCloudSerial = _cloudSerial.Text.Trim() is { Length: > 0 } cloudSerial ? cloudSerial : null,
            EcoFlowAccessKeyProtected = _cloudAccess.Password.Trim() is { Length: > 0 } accessKey ? ProtectedText.Protect(accessKey) : _draft.EcoFlowAccessKeyProtected,
            EcoFlowSecretKeyProtected = _cloudSecret.Password.Trim() is { Length: > 0 } secretKey ? ProtectedText.Protect(secretKey) : _draft.EcoFlowSecretKeyProtected,
            RemoteHost = otherHost.Length == 0 ? null : otherHost,
            RemotePort = double.IsNaN(_otherPort.Value) ? LocalApiServer.DefaultPort : (int)_otherPort.Value,
            RemoteTokenProtected = _otherToken.Password.Trim().Length > 0 ? ProtectedText.Protect(_otherToken.Password.Trim()) : _draft.RemoteTokenProtected,
            // What was typed for the inverter is kept when it's whole, even if it isn't used now.
            InverterKind = typed?.Kind ?? _draft.InverterKind,
            InverterHost = typed?.Host ?? _draft.InverterHost,
            InverterPort = typed?.Port ?? _draft.InverterPort,
            LoggerSerial = typed is { LoggerSerial: > 0 } t ? t.LoggerSerial : _draft.LoggerSerial,
            WifiHost = host.Length == 0 ? null : host,
            WifiPort = double.IsNaN(_port.Value) ? ModbusTcpClient.DefaultPort : (int)_port.Value,
            Interval = double.IsNaN(_interval.Value) ? 3 : Math.Clamp(_interval.Value, 2, 600),
            KeepConnected = _keepConnected.IsOn,
            GatherData = _gather.IsOn,
            ShowChart = _showChart.IsOn,
            DebugLog = _debugLog.IsOn,
            CheckUpdates = _checkUpdates.IsOn,
            ShutdownOnLow = _shutdownOnLow.IsOn,
            ShutdownPercent = double.IsNaN(_shutdownPercent.Value) ? AppSettings.DefaultShutdownPercent
                : (int)Math.Clamp(Math.Round(_shutdownPercent.Value), AppSettings.MinNoticePercent, AppSettings.MaxNoticePercent - 1),
            NotifyLowBattery = _notifyLow.IsOn,
            LowBatteryPercent = double.IsNaN(_lowPercent.Value) ? AppSettings.DefaultLowBattery
                : (int)Math.Clamp(Math.Round(_lowPercent.Value), AppSettings.MinNoticePercent, AppSettings.MaxNoticePercent - 1),
            NotifyCharged = _notifyCharged.IsOn,
            ChargedPercent = double.IsNaN(_chargedPercent.Value) ? AppSettings.MaxNoticePercent
                : (int)Math.Clamp(Math.Round(_chargedPercent.Value), AppSettings.MinNoticePercent + 1, AppSettings.MaxNoticePercent),
            NotifyGridRange = _notifyRange.IsOn,
            NotifyGrid = _notifyGrid.IsOn,
            NotifyDisconnected = _notifyDisconnected.IsOn,
            NotifyRemoteSwitch = _notifyRemote.IsOn,
            NotifyOutageSoon = _notifyOutageSoon.IsOn,
            OutageSoonMinutes = OutageSoonMinutes(),
            NotifyWontLast = _notifyWontLast.IsOn,
            UsualLoadMedian = _usualMedian.IsOn,
            OutageGuess = _outageGuess.IsOn,
            LocalApi = _api.IsOn,
            LocalApiLan = _apiLan.IsOn,
            LocalApiWebPage = _apiWeb.IsOn,
            LocalApiPort = double.IsNaN(_apiPort.Value) ? LocalApiServer.DefaultPort
                : (int)Math.Clamp(Math.Round(_apiPort.Value), LocalApiServer.MinPort, 65535),
            RemoteControl = _remote.IsOn,
            Mqtt = _mqtt.IsOn,
            MqttHost = mqttHost,
            MqttPort = double.IsNaN(_mqttPort.Value) ? (_mqttTls.IsOn ? MqttBridge.DefaultTlsPort : MqttBridge.DefaultPort)
                : (int)Math.Clamp(Math.Round(_mqttPort.Value), 1, 65535),
            MqttTls = _mqttTls.IsOn,
            MqttUser = _mqttUser.Text.Trim() is { Length: > 0 } user ? user : null,
            // An empty box keeps the saved password; with no user name there's no password either.
            MqttPasswordProtected = _mqttUser.Text.Trim().Length == 0 ? null
                : _mqttPassword.Password.Length > 0 ? ProtectedText.Protect(_mqttPassword.Password) : _draft.MqttPasswordProtected,
            MqttId = _mqtt.IsOn ? _draft.MqttId ?? HomeAssistant.NewInstallId() : _draft.MqttId,
            HistorySaveMinutes = _saveEvery.SelectedIndex >= 0 ? AppSettings.SaveChoices[_saveEvery.SelectedIndex] : 30,
            HistoryKeepMinutes = KeepMinutes(),
            ChartTopWatts = _fit.SelectedIndex == 1 && !double.IsNaN(_fitTop.Value)
                ? Math.Clamp(Math.Round(_fitTop.Value), ChartScale.MinTop, ChartScale.MaxTop) : null,
            AutoEfficiency = _efficiencyMode.SelectedIndex != 1,
            LearnedEfficiency = now.LearnedEfficiency,
            InverterEfficiency = double.IsNaN(_efficiency.Value) ? AppSettings.DefaultEfficiency
                : (int)Math.Clamp(Math.Round(_efficiency.Value), AppSettings.MinEfficiency, AppSettings.MaxEfficiency),
            TaskbarText = _strip.SelectedIndex is >= 0 and <= 2 ? (TaskbarText)_strip.SelectedIndex : TaskbarText.Off,
            TaskbarScreen = (_stripScreen.SelectedItem as ComboBoxItem)?.Tag as string,
            TaskbarScreenName = (_stripScreen.SelectedItem as ComboBoxItem)?.Tag is string and not StripScreens.All
                ? ScreenName(_stripScreen.SelectedItem as ComboBoxItem) : null,
            Language = _language.SelectedIndex > 0 ? Loc.Languages[_language.SelectedIndex - 1] : "",
        };
        if (_host.Station?.Serial is { } serial && _packs.Visibility == Visibility.Visible && !double.IsNaN(_packs.Value))
            s = s.WithPacks(serial, (int)Math.Clamp(_packs.Value, 1, 6));
        if (_host.Station?.Serial is { } chosenFor && _model.SelectedIndex >= 0 && _model.SelectedIndex < _modelChoices.Count)
        {
            var model = _modelChoices[_model.SelectedIndex];
            double? size = model == AppSettings.CustomModel && !double.IsNaN(_capacity.Value)
                ? Math.Clamp(Math.Round(_capacity.Value), AppSettings.MinCapacityWh, AppSettings.MaxCapacityWh) : null;
            s = s.WithModel(chosenFor, model == AppSettings.CustomModel && size is null ? null : model, size);
        }
        if (_host.Station?.Serial is { } named && _name.IsEnabled)
            s = s.WithName(named, _name.Text);
        if (_startup.IsOn != Startup.IsOn) Startup.Set(_startup.IsOn);
        _error.Text = "";
        // A new language shows after a restart: the text is set as the windows are built.
        var restart = Loc.Resolve(s.Language, System.Globalization.CultureInfo.CurrentUICulture) != Loc.Current
            && await AskRestartAsync();
        Close();
        await _host.ApplyAsync(s);
        if (restart) RestartRequested?.Invoke();
    }

    /// <summary>Save asked for the app to start again, for a new language.</summary>
    public event Action? RestartRequested;

    async Task<bool> AskRestartAsync()
    {
        if (Content.XamlRoot is null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = Loc.T("Restart Power Monitor?"),
            Content = Loc.T("The new language shows after Power Monitor starts again."),
            PrimaryButtonText = Loc.T("Restart now"),
            CloseButtonText = Loc.T("Later"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Shows the station's settings only while the station is on, and the bolt's settings
    /// while planned outages are on: in front of the timer, or in place of the battery.
    /// </summary>
    void ShowStationSide()
    {
        var station = _stationOn.IsOn;
        foreach (var e in _stationOnly) e.Visibility = station ? Visibility.Visible : Visibility.Collapsed;
        _strip.Header = station ? Loc.T("Battery text on the taskbar") : Loc.T("Outage timer on the taskbar");
        _onlyPanel.Visibility = _outagesOn.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _colourRow.Visibility = _boltColours.IsOn ? Visibility.Visible : Visibility.Collapsed;
        // Only where there's a coloured bolt beside a timer that could share it.
        _timerColour.Visibility = station && _boltIcon.IsOn && _boltColours.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _boltColours.Header = new TextBlock
        {
            Text = _boltIcon.IsOn ? Loc.T("Colour the bolt") : Loc.T("Colour the timer"),
            TextWrapping = TextWrapping.Wrap,
        };
    }

    /// <summary>
    /// A button showing a colour that opens a colour picker, with a button there to go
    /// back to the default. <paramref name="get"/> and <paramref name="set"/> hold the
    /// chosen "#RRGGBB" (null: the default); <paramref name="shown"/> is the colour it
    /// stands for, the default included.
    /// </summary>
    Button ColourButton(string label, string tip, Func<string?> get, Action<string?> set, string? defaultText, Func<Windows.UI.Color> shown)
    {
        var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        _theme.Set(swatch, Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _swatches.Add((swatch, shown));
        var button = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { swatch, new TextBlock { Text = label } },
            },
        };
        Tip(button, tip);
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
        };
        var quiet = false;
        void Show(Windows.UI.Color c) { quiet = true; picker.Color = c; quiet = false; }
        var reset = new Button { Content = Loc.T("Use the default") };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 12, Children = { picker, reset } } };
        flyout.Opening += (_, _) => Show(shown());
        picker.ColorChanged += (_, e) =>
        {
            if (quiet) return;
            set(OutageColour.Text(e.NewColor.R, e.NewColor.G, e.NewColor.B));
            Paint();
        };
        reset.Click += (_, _) =>
        {
            set(defaultText);
            Show(shown());
            Paint();
        };
        button.Flyout = flyout;
        return button;
    }

    static Windows.UI.Color? Parsed(string? text) =>
        OutageColour.Parse(text) is { } c ? Windows.UI.Color.FromArgb(255, c.R, c.G, c.B) : null;

    static Windows.UI.Color ThemeColour(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is SolidColorBrush brush ? brush.Color : Colors.Gray;

    /// <summary>Fills the colour buttons' swatches with the chosen colours.</summary>
    void Paint()
    {
        foreach (var (swatch, shown) in _swatches) swatch.Background = new SolidColorBrush(shown());
    }

    /// <summary>The brand and model the app recognised: "Bluetti AC500", "EcoFlow River 3".</summary>
    string Detected(StationInfo station)
    {
        var brand = (_host.Latest?.Brand ?? Brand.Bluetti).DisplayName();
        return station.Model.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? station.Model : $"{brand} {station.Model}";
    }

    /// <summary>The days in the box as minutes; a keep under a day from an earlier build stays while the box still shows 1.</summary>
    /// <summary>Fills <paramref name="block"/> with <paramref name="text"/>, the given addresses in it as links that open in the browser.</summary>
    static void Linked(TextBlock block, string text, params string[] hosts)
    {
        block.Inlines.Clear();
        foreach (var (part, url) in TextLinks.Split(text, hosts))
        {
            if (url is null) { block.Inlines.Add(new Run { Text = part }); continue; }
            var link = new Hyperlink { NavigateUri = new Uri(url) };
            link.Inlines.Add(new Run { Text = part });
            block.Inlines.Add(link);
        }
    }

    int KeepMinutes()
    {
        if (double.IsNaN(_keep.Value)) return AppSettings.DefaultKeepMinutes;
        var days = (int)Math.Clamp(Math.Round(_keep.Value), 1, AppSettings.MaxKeepDays);
        return days == 1 && _draft.HistoryKeepMinutes < 1440 ? _draft.HistoryKeepMinutes : days * 1440;
    }

    /// <summary>Under the model: where the battery size comes from; for Custom, the size's box instead.</summary>
    void ShowCapacity()
    {
        var model = _model.SelectedIndex >= 0 && _model.SelectedIndex < _modelChoices.Count ? _modelChoices[_model.SelectedIndex] : null;
        var custom = model == AppSettings.CustomModel;
        _capacity.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        _capacityNote.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        var latest = _host.Latest;
        _capacityNote.Text = model is not null && Reading.TableCapacityWh(model, latest?.Packs) is { } usual
                ? Loc.F("From the model's usual size: {0} Wh.", Math.Round(usual))
            : latest?.ReportedCapacityWh is { } reported and > 0 ? Loc.F("Reported by the station: {0} Wh.", Math.Round(reported))
            : latest is not null && Reading.TableCapacityWh(latest.Model, latest.Packs) is { } table ? Loc.F("From the model's usual size: {0} Wh.", Math.Round(table))
            : Loc.T("Not known until the app has read the station.");
    }

    /// <summary>Automatic shows what was learned (or what's used until then); Custom shows the figure's box.</summary>
    void ShowEfficiency()
    {
        var auto = _efficiencyMode.SelectedIndex != 1;
        _efficiency.Visibility = auto ? Visibility.Collapsed : Visibility.Visible;
        _efficiencyNote.Visibility = auto ? Visibility.Visible : Visibility.Collapsed;
        var fallback = double.IsNaN(_efficiency.Value) ? AppSettings.DefaultEfficiency : (int)Math.Round(_efficiency.Value);
        _efficiencyNote.Text = _host.Settings.LearnedEfficiency is { } learned ? Loc.F("Learned from the history: {0}%.", learned)
            : !_gather.IsOn ? Loc.F("Automatic needs Gather Data. {0}% until then.", fallback)
            : Loc.F("Not learned yet: it needs the battery to drop by 20% or more while nothing charges it. {0}% until then.", fallback);
    }

    /// <summary>A section: its name, then its settings on a card.</summary>
    StackPanel Group(string title, params UIElement[] items)
    {
        var body = new StackPanel { Spacing = 16 };
        var rows = new List<(Border, UIElement)>();
        foreach (var i in items)
        {
            // The host follows the row: hidden while the row is (by the rest of Settings) or doesn't match the search.
            var host = new Border { Child = i };
            rows.Add((host, i));
            i.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ShowRow(title, host, i));
            body.Children.Add(host);
        }
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(new TextBlock { Text = title, Style = Style("BodyStrongTextBlockStyle") });
        var card = new Border
        {
            Child = body,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        _theme.Set(card, Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        _theme.Set(card, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        group.Children.Add(card);
        _groups.Add((group, title, rows));
        foreach (var (host, row) in rows) ShowRow(title, host, row);
        return group;
    }

    void ShowRow(string title, Border host, UIElement row) =>
        host.Visibility = row.Visibility == Visibility.Visible && (_query.Length == 0 || SettingsSearch.Matches(_query, new[] { title }) || Matches(row))
            ? Visibility.Visible : Visibility.Collapsed;

    bool Matches(UIElement row)
    {
        var texts = new List<string>();
        Texts(row, texts, 0);
        return SettingsSearch.Matches(_query, texts);
    }

    /// <summary>Shows only the settings that match what's typed, in the language in use or in English; each card keeps its title.</summary>
    void Filter(string query)
    {
        _query = query.Trim();
        var any = false;
        foreach (var (group, title, rows) in _groups)
        {
            foreach (var (host, row) in rows) ShowRow(title, host, row);
            var shown = rows.Any(r => r.Host.Visibility == Visibility.Visible);
            // A card some other setting hides (the station's, with the station off) stays hidden; Tag keeps how it was.
            if (_query.Length == 0)
            {
                if (group.Tag is Visibility before) group.Visibility = before;
                group.Tag = null;
            }
            else
            {
                group.Tag ??= group.Visibility;
                group.Visibility = shown && (Visibility)group.Tag == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            }
            any |= group.Visibility == Visibility.Visible;
        }
        _noMatch.Visibility = _query.Length > 0 && !any ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Every text a setting shows: its name, its caption, its choices, its tooltip and its name for screen readers.</summary>
    static void Texts(object? element, List<string> texts, int depth)
    {
        if (element is null || depth > 12) return;
        switch (element)
        {
            case string text:
                texts.Add(text);
                return;
            case TextBlock block:
                texts.Add(block.Text);
                break;
            case ToggleSwitch toggle:
                Texts(toggle.Header, texts, depth + 1);
                break;
            case ComboBox combo:
                Texts(combo.Header, texts, depth + 1);
                foreach (var item in combo.Items) Texts(item is ComboBoxItem ci ? ci.Content : item, texts, depth + 1);
                break;
            case TextBox box:
                Texts(box.Header, texts, depth + 1);
                break;
            case PasswordBox password:
                Texts(password.Header, texts, depth + 1);
                break;
            case NumberBox number:
                Texts(number.Header, texts, depth + 1);
                break;
            case Slider slider:
                Texts(slider.Header, texts, depth + 1);
                break;
            case Panel panel:
                foreach (var child in panel.Children) Texts(child, texts, depth + 1);
                break;
            case Border border:
                Texts(border.Child, texts, depth + 1);
                break;
            case UserControl user:
                Texts(user.Content, texts, depth + 1);
                break;
            case ContentControl content:
                Texts(content.Content, texts, depth + 1);
                break;
        }
        if (element is DependencyObject d)
        {
            if (ToolTipService.GetToolTip(d) is { } tip) Texts(tip is ToolTip t ? t.Content : tip, texts, depth + 1);
            if (AutomationProperties.GetName(d) is { Length: > 0 } name) texts.Add(name);
        }
    }

    /// <summary>A setting with its note close under it.</summary>
    /// <summary>Check for updates, except in the Store package, which the Store updates.</summary>
    StackPanel UpdatesRow()
    {
        var row = Pair(_checkUpdates, _updateLink);
        if (Packaged.IsPackaged) row.Visibility = Visibility.Collapsed;
        return row;
    }

    static StackPanel Pair(UIElement setting, UIElement note)
    {
        var pair = new StackPanel { Spacing = 4 };
        pair.Children.Add(setting);
        pair.Children.Add(note);
        return pair;
    }

    TextBlock Caption(string text)
    {
        var caption = new TextBlock { Text = text, Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
        _theme.Set(caption, TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return caption;
    }

    /// <summary>A switch with its name, a caption under it only when one is needed,
    /// and the nice-to-know part in a tooltip.</summary>
    /// <summary>The minutes box as a whole number in its range; the default while it's empty.</summary>
    int OutageSoonMinutes() => double.IsNaN(_outageSoonMinutes.Value) ? AppSettings.DefaultOutageSoon
        : (int)Math.Clamp(Math.Round(_outageSoonMinutes.Value), AppSettings.MinOutageSoon, AppSettings.MaxOutageSoon);

    /// <summary>"Planned outage in 10 minutes", with the number from the box under it.</summary>
    void DescribeOutageSoon(int minutes) => Describe(_notifyOutageSoon, Loc.F("Planned outage in {0} minutes", minutes), null,
        Loc.F("{0} minutes before each outage on the schedule of your queue.", minutes));

    void Describe(ToggleSwitch toggle, string title, string? caption, string tip)
    {
        if (caption is null)
            toggle.Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        else
        {
            var header = new StackPanel { Spacing = 2 };
            header.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
            header.Children.Add(Caption(caption));
            toggle.Header = header;
        }
        AutomationProperties.SetName(toggle, title);
        Tip(toggle, caption is null ? tip : $"{caption} {tip}");
    }

    /// <summary>A tooltip on hover, also read out by screen readers.</summary>
    /// <summary>
    /// The screens with a taskbar now: the main screen, each other screen by its number and the monitor's name,
    /// every screen when there's more than one, and the chosen one marked as not connected while it's away.
    /// </summary>
    void ShowScreens(string? chosen, string? chosenName)
    {
        _stripScreen.Items.Clear();
        _stripScreen.Items.Add(new ComboBoxItem { Content = Loc.T("Main screen"), Tag = null });
        var taskbars = Screens.Taskbars();
        var others = taskbars.Where(t => !t.Screen.Main).ToList();
        for (var i = 0; i < others.Count; i++)
        {
            var t = others[i];
            // DataContext keeps the monitor's name, saved with the choice for when it isn't plugged in.
            var item = new ComboBoxItem { Content = Loc.F("Screen {0}: {1}", i + 2, t.Name), Tag = t.Screen.Id, DataContext = t.Name };
            _stripScreen.Items.Add(item);
            // The monitor's own name ("DELL U2720Q") comes a moment later from Windows.
            var number = i + 2;
            _ = Screens.FriendlyNameAsync(t.Screen.Id).ContinueWith(task =>
            {
                if (task.Result is { } name) DispatcherQueue.TryEnqueue(() =>
                {
                    item.Content = Loc.F("Screen {0}: {1}", number, name);
                    item.DataContext = name;
                });
            }, TaskScheduler.Default);
        }
        if (taskbars.Count > 1) _stripScreen.Items.Add(new ComboBoxItem { Content = Loc.T("Every screen"), Tag = StripScreens.All });
        if (chosen is not null && chosen != StripScreens.All && others.All(t => !string.Equals(t.Screen.Id, chosen, StringComparison.OrdinalIgnoreCase)))
            _stripScreen.Items.Add(new ComboBoxItem { Content = Loc.F("{0} (not connected)", chosenName ?? "?"), Tag = chosen, DataContext = chosenName });
        if (chosen == StripScreens.All && taskbars.Count <= 1)
            _stripScreen.Items.Add(new ComboBoxItem { Content = Loc.T("Every screen"), Tag = StripScreens.All });
        _stripScreen.SelectedItem = _stripScreen.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag as string, chosen, StringComparison.OrdinalIgnoreCase)) ?? _stripScreen.Items[0];
    }

    /// <summary>The chosen screen's monitor name, kept for when it isn't plugged in.</summary>
    static string? ScreenName(ComboBoxItem? item) => item?.DataContext as string;

    static void Tip(FrameworkElement target, string text)
    {
        ToolTipService.SetToolTip(target, text);
        AutomationProperties.SetHelpText(target, text);
    }

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    static Brush Brush(string key) => ThemeBrushes.Brush(key);
}
