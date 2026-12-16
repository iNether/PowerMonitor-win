// SPDX-License-Identifier: GPL-2.0-or-later
// Settings: how to reach the station (Bluetooth from a scan, or Wi-Fi by
// address with a Test button), how often to read, whether to stay connected,
// the battery pack count, start with Windows, and (Ukrainian build) the planned
// outage schedule's region and queue. Saving restarts the monitor.
// Nothing here writes to the station. Built in code, no XAML.

using Bluetti.Ble;
using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerStationMonitor;

sealed class SettingsWindow : Window
{
    const int WidthDip = 520, HeightDip = 720;

    readonly MonitorHost _host;
    readonly DispatcherQueue _ui;

    readonly RadioButtons _connection = new() { MaxColumns = 2 };
    readonly StackPanel _bluetoothPanel = new() { Spacing = 8 };
    readonly StackPanel _wifiPanel = new() { Spacing = 8 };

    readonly TextBlock _station = new() { TextWrapping = TextWrapping.Wrap };
    readonly ListView _found = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 180 };
    readonly Button _scan = new() { Content = "Scan" };
    readonly Button _forget = new() { Content = "Forget" };
    readonly TextBlock _scanStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };

    readonly TextBox _wifiHost = new() { Header = "Station IP address", PlaceholderText = "192.168.1.150", Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    readonly NumberBox _port = new() { Header = "Port", Minimum = 1, Maximum = 65535, Width = 120, HorizontalAlignment = HorizontalAlignment.Left,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
    readonly Button _test = new() { Content = "Test" };
    readonly TextBlock _testStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };

    readonly NumberBox _interval = new() { Header = "Read every (seconds)", Minimum = 2, Maximum = 600, SmallChange = 1, Width = 200,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly TextBlock _intervalNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ToggleSwitch _keepConnected = new() { Header = "Stay connected between readings" };
    readonly NumberBox _packs = new() { Header = "Battery packs", Minimum = 1, Maximum = 6, SmallChange = 1, Width = 200,
        HorizontalAlignment = HorizontalAlignment.Left, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    readonly TextBlock _packsNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ToggleSwitch _startup = new() { Header = "Start with Windows" };
    readonly ComboBox _strip = new() { Header = "Battery text on the taskbar", Width = 260 };
    readonly ToggleSwitch _gridOnStrip = new() { Header = "While charging, show grid voltage in the taskbar text instead of power out" };
    readonly ToggleSwitch _batteryOnStrip = new() { Header = "Show a battery icon left of the taskbar text" };
    readonly VoltageLimitsSlider _limits = new();
    readonly Button _gridDefaults = new() { Content = "Use the defaults" };
    readonly TextBlock _gridNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _gridWifiNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _stripNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly ToggleSwitch _outagesOn = new() { Header = "Follow the planned outage schedule" };
    readonly ComboBox _region = new() { Header = "Region", Width = 300 };
    readonly ComboBox _queue = new() { Header = "Your queue", Width = 140 };
    readonly Button _findAddress = new() { Content = "Find by address…" };
    readonly HyperlinkButton _lookup = new() { Content = "Operator's site" };
    readonly TextBlock _queueStatus = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    readonly TextBlock _outageNote = new() { Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap };
    readonly HyperlinkButton _outageCredit = new() { Padding = new Thickness(0) };
    readonly StackPanel _outagePanel = new() { Spacing = 8 };
    readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };

    AppSettings _draft;
    CancellationTokenSource? _scanCts;
    CancellationTokenSource? _testCts;

    public SettingsWindow(MonitorHost host)
    {
        _host = host;
        _ui = DispatcherQueue.GetForCurrentThread();
        _draft = host.Settings;
        Title = "Power Station Monitor settings";
        SystemBackdrop = new MicaBackdrop();

        var secondary = Brush("TextFillColorSecondaryBrush");
        foreach (var t in new[] { _scanStatus, _testStatus, _intervalNote, _packsNote, _stripNote, _gridNote, _gridWifiNote, _outageNote, _queueStatus })
            t.Foreground = secondary;
        _error.Foreground = Brush("SystemFillColorCriticalBrush");

        _connection.Header = "Connect over";
        _connection.Items.Add("Bluetooth");
        _connection.Items.Add("Wi-Fi");
        _connection.SelectionChanged += (_, _) => ShowConnection();

        _strip.Items.Add("Off");
        _strip.Items.Add("Left side of the taskbar");
        _strip.Items.Add("Next to the tray icons");
        _stripNote.Text = "Shows the battery and the time left, with power in and out, on the taskbar itself. " +
            "It sits beside the weather, not on it. With the taskbar icons aligned left, the left side is the Start " +
            "button's, so it goes next to the tray icons instead. The tray icon stays either way.";

        _gridWifiNote.Text = "While the station sends no grid voltage (the AC300 and AC500 don't over Wi-Fi today), " +
            "the taskbar text keeps showing power out, and the window shows --.";
        _gridNote.Text = "Green is the range between the yellow limits. The grid voltage shows yellow or red outside these limits, in the taskbar text and the window. " +
            "Drag a handle, or select it and use the arrow keys; double-click it or press Enter to type a value. " +
            "The defaults are for 230 V grids: red outside 176-253 V, the AC input range in Bluetti's AC500 manual, " +
            "and yellow below 207 V, the lower limit of the European standard EN 50160 (230 V ± 10 %).";
        _gridDefaults.Click += (_, _) => ShowRange(GridRange.Default);

        // Planned outages (Ukrainian build)
        foreach (var r in OutageSources.Regions) _region.Items.Add(r.Name);
        _region.SelectionChanged += (_, _) => ShowRegion();
        _outagesOn.Toggled += (_, _) => _outagePanel.Visibility = _outagesOn.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _findAddress.Click += (_, _) => _ = FindAddressAsync();
        _outageNote.Text = "The window shows today's and tomorrow's outages for your queue and whether the battery lasts. " +
            "The battery icon turns green if it lasts until the grid is back, yellow if it is close, red if it does not. " +
            "During an outage the time to its planned end shows in the window, the tooltip and the taskbar text: green (+1:20) " +
            "until then, red (−0:15) once it has passed and the grid is still off. Over Wi-Fi the AC300 and AC500 don't send " +
            "the grid voltage, so no power coming in from the grid counts as the grid being off.";
        var regionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        regionRow.Children.Add(_region);
        regionRow.Children.Add(_queue);
        _outagePanel.Children.Add(regionRow);
        var lookupRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        lookupRow.Children.Add(_findAddress);
        lookupRow.Children.Add(_lookup);
        _outagePanel.Children.Add(lookupRow);
        _outagePanel.Children.Add(_queueStatus);
        _outagePanel.Children.Add(_outageCredit);

        // Bluetooth
        _found.ItemsSource = new List<string>();
        _scan.Click += (_, _) => _ = ScanAsync();
        _forget.Click += (_, _) =>
        {
            _draft = _draft with { BluetoothAddress = null, BluetoothName = null };
            ShowStation();
        };
        var btButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btButtons.Children.Add(_scan);
        btButtons.Children.Add(_forget);
        _bluetoothPanel.Children.Add(_station);
        _bluetoothPanel.Children.Add(btButtons);
        _bluetoothPanel.Children.Add(_scanStatus);
        _bluetoothPanel.Children.Add(_found);

        // Wi-Fi
        _test.Click += (_, _) => _ = TestAsync();
        var wifiRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        wifiRow.Children.Add(_wifiHost);
        wifiRow.Children.Add(_port);
        _wifiPanel.Children.Add(wifiRow);
        _wifiPanel.Children.Add(_test);
        _wifiPanel.Children.Add(_testStatus);

        var save = new Button { Content = "Save", Style = Style("AccentButtonStyle") };
        save.Click += (_, _) => _ = SaveAsync();
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Close();
        // Save and Cancel stay at the bottom in a bar of their own, like a dialog's
        // buttons, with a shadow over the settings scrolling behind it.
        save.MinWidth = cancel.MinWidth = 96;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        // Problems with what was typed show here, next to Save, where they're seen.
        var bar = new Grid { ColumnSpacing = 16 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _error.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_error);
        Grid.SetColumn(buttons, 1);
        bar.Children.Add(buttons);
        var footer = new Border
        {
            Child = bar,
            Padding = new Thickness(24, 16, 24, 16),
            Background = Brush("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        };

        var root = new StackPanel { Padding = new Thickness(24, 20, 24, 20), Spacing = 14 };
        root.Children.Add(new TextBlock { Text = "Settings", Style = Style("TitleTextBlockStyle") });
        root.Children.Add(Section("Station"));
        root.Children.Add(_connection);
        root.Children.Add(_bluetoothPanel);
        root.Children.Add(_wifiPanel);
        root.Children.Add(Section("Readings"));
        root.Children.Add(_interval);
        root.Children.Add(_intervalNote);
        root.Children.Add(_keepConnected);
        root.Children.Add(_packs);
        root.Children.Add(_packsNote);
        root.Children.Add(Section("Windows"));
        root.Children.Add(_strip);
        root.Children.Add(_stripNote);
        root.Children.Add(_batteryOnStrip);
        root.Children.Add(_startup);
        root.Children.Add(Section("Grid voltage"));
        root.Children.Add(_gridOnStrip);
        root.Children.Add(_gridWifiNote);
        root.Children.Add(_limits);
        root.Children.Add(_gridDefaults);
        root.Children.Add(_gridNote);
        root.Children.Add(Section("Planned outages"));
        root.Children.Add(_outagesOn);
        root.Children.Add(_outagePanel);
        root.Children.Add(_outageNote);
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
        Content = page;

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
        _connection.SelectedIndex = _draft.Connection == Connection.Wifi ? 1 : 0;
        _wifiHost.Text = _draft.WifiHost ?? "";
        _port.Value = _draft.WifiPort;
        _interval.Value = _draft.Interval;
        _keepConnected.IsOn = _draft.KeepConnected;
        _startup.IsOn = Startup.IsOn;
        _strip.SelectedIndex = (int)_draft.TaskbarText;
        _gridOnStrip.IsOn = _draft.TaskbarGridVoltage;
        _batteryOnStrip.IsOn = _draft.TaskbarBatteryIcon;
        ShowRange(_draft.GridRange);
        _outagesOn.IsOn = _draft.OutagesOn;
        _outagePanel.Visibility = _draft.OutagesOn ? Visibility.Visible : Visibility.Collapsed;
        var region = OutageSources.Regions.ToList().FindIndex(r => r.Id == _draft.OutageRegion);
        _region.SelectedIndex = region >= 0 ? region : OutageSources.Regions.ToList().FindIndex(r => r.Id == OutageSources.DefaultRegion);
        ShowRegion();

        var serial = _host.Station?.Serial;
        if (serial is not null && SettingsRules.HasPacks(_host.Station!.Model))
        {
            _packs.Value = _draft.PacksFor(serial) ?? 1;
            _packsNote.Text = $"For {_host.Station.Model} {serial}. Each pack holds 3072 Wh; the time until empty or full uses this.";
        }
        else
        {
            _packs.Visibility = Visibility.Collapsed;
            _packsNote.Text = serial is null
                ? "The pack count can be set once the app has read the station."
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
    /// earlier), otherwise downloaded now, as the Mac app does when the region changes.
    /// </summary>
    async void ShowRegion()
    {
        if (ChosenRegion is not { } r) return;
        var shown = ++_regionShown;
        _lookup.NavigateUri = r.LookupPage;
        ToolTipService.SetToolTip(_lookup, $"{r.OperatorName}: {r.LookupPage.Host}");
        _findAddress.Visibility = r.Address is null ? Visibility.Collapsed : Visibility.Visible;
        _outageCredit.Content = r.Attribution?.Text ?? $"Schedule data: {r.OperatorName}";
        _outageCredit.NavigateUri = r.Attribution?.Url ?? r.LookupPage;
        _queueStatus.Text = "";

        IReadOnlyList<DaySchedule> days = r.Id == _host.Outages.Region.Id ? _host.Outages.Days : [];
        if (days.Count == 0)
        {
            try { days = OutageSchedule.Load(OutageSchedule.PathFor(r.Id)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        FillQueues(OutageSchedule.QueuesIn(days));
        if (days.Count > 0) return;

        _queueStatus.Text = "Loading the queues from the operator…";
        try
        {
            var fetched = await Task.Run(() => OutageFetcher.FetchAsync(r, CancellationToken.None));
            if (shown != _regionShown) return;
            var got = OutageSchedule.Merge([], fetched.Days, DateTimeOffset.Now);
            FillQueues(OutageSchedule.QueuesIn(got));
            _queueStatus.Text = got.Count == 0 ? "The operator hasn't published a schedule yet." : "";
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
            _queueStatus.Text = "Could not load the queues: " + e switch
            {
                TaskCanceledException => "no answer in 25 seconds",
                HttpRequestException { StatusCode: { } code } => $"the server answered {(int)code}",
                HttpRequestException => "no connection to the server",
                _ => e.Message,
            } + ". The usual 1.1–6.2 are listed.";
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
        if (await new AddressLookupDialog(root, r).PickAsync() is { } q)
            FillQueues(_queue.Items.OfType<string>().ToList(), q);
    }

    void ShowConnection()
    {
        var wifi = _connection.SelectedIndex == 1;
        _bluetoothPanel.Visibility = wifi ? Visibility.Collapsed : Visibility.Visible;
        _wifiPanel.Visibility = wifi ? Visibility.Visible : Visibility.Collapsed;
        _intervalNote.Text = wifi
            ? $"Over Wi-Fi the app reads at most every {ModbusTcpSource.PollFloor.TotalSeconds:0} seconds, so the station isn't overloaded."
            : "Over Bluetooth, 3 seconds is the default.";
    }

    void ShowStation()
    {
        _station.Text = _draft.BluetoothAddress is { } a
            ? $"Station: {_draft.BluetoothName ?? "unnamed"} ({Found.FormatAddress(a)})"
            : "Station: the first Bluetti station found nearby";
        _forget.IsEnabled = _draft.BluetoothAddress is not null;
    }

    async Task ScanAsync()
    {
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var found = new List<Found>();
        _scan.IsEnabled = false;
        _found.ItemsSource = new List<string>();
        _scanStatus.Text = _host.Connected && _host.Settings.Connection == Connection.Bluetooth
            ? "Scanning for 12 seconds. The station the app is connected to doesn't show up while connected."
            : "Scanning for 12 seconds...";
        try
        {
            if (await Ble.CheckAdapterAsync(_ => { }) is { } problem)
            {
                _scanStatus.Text = problem;
                return;
            }
            await Ble.ScanAsync(BleSource.ScanTime, f => _ui.TryEnqueue(() =>
            {
                found.RemoveAll(x => x.Address == f.Address);
                found.Add(f);
                ShowFound(found);
            }), ct);
            _scanStatus.Text = found.Count == 0 ? "No Bluetti station found nearby." : "Pick a station, then Save.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _scanStatus.Text = $"Scan failed: {e.Message}";
        }
        finally
        {
            _scan.IsEnabled = true;
        }
    }

    void ShowFound(List<Found> found)
    {
        var sorted = found.OrderByDescending(f => f.Rssi).ToList();
        _found.ItemsSource = sorted.Select(f => $"{f.Name ?? "Unnamed"}  ·  {f.AddressText}  ·  {f.Rssi} dBm").ToList();
        _found.SelectionChanged -= OnPick;
        _found.Tag = sorted;
        _found.SelectionChanged += OnPick;
    }

    void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_found.Tag is not List<Found> list || _found.SelectedIndex < 0 || _found.SelectedIndex >= list.Count) return;
        var f = list[_found.SelectedIndex];
        _draft = _draft with { BluetoothAddress = f.Address, BluetoothName = f.Name };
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
        _testStatus.Text = $"Connecting to {host}:{port}...";
        var source = new ModbusTcpSource(host, port);
        try
        {
            await source.ConnectAsync(ct);
            var r = await source.ReadAsync(ct);
            var who = source.Station is { } s ? $"{s.Model}{(s.Serial is null ? "" : $" {s.Serial}")}" : "The station";
            _testStatus.Text = $"{who} answered: {(r.Soc is { } soc ? $"{soc:0}%" : "no battery level")}.";
        }
        catch (OperationCanceledException)
        {
            _testStatus.Text = "No answer in 20 seconds. Check the address and that Modbus TCP is on in the station's web page.";
        }
        catch (Exception e)
        {
            _testStatus.Text = $"Failed: {e.Message}";
        }
        finally
        {
            await source.DisposeAsync();
            _test.IsEnabled = true;
        }
    }

    async Task SaveAsync()
    {
        var wifi = _connection.SelectedIndex == 1;
        var host = _wifiHost.Text.Trim();
        if (wifi && SettingsRules.CheckHost(host) is { } bad)
        {
            _error.Text = bad;
            return;
        }
        var range = _limits.Range;
        if (range.Check() is { } wrong)
        {
            _error.Text = wrong;
            return;
        }
        var queue = PickedQueue;
        var now = _host.Settings;
        var s = _draft with
        {
            OutagesOn = _outagesOn.IsOn,
            OutageRegion = ChosenRegion?.Id ?? OutageSources.DefaultRegion,
            OutageQueue = queue,
            // The window may have been detached or moved while Settings was open.
            WindowDetached = now.WindowDetached,
            WindowX = now.WindowX,
            WindowY = now.WindowY,
            ScheduleStyle = now.ScheduleStyle,
            ScheduleCollapsed = now.ScheduleCollapsed,
            TaskbarGridVoltage = _gridOnStrip.IsOn,
            TaskbarBatteryIcon = _batteryOnStrip.IsOn,
            GridRange = range,
            Connection = wifi ? Connection.Wifi : Connection.Bluetooth,
            WifiHost = host.Length == 0 ? null : host,
            WifiPort = double.IsNaN(_port.Value) ? ModbusTcpClient.DefaultPort : (int)_port.Value,
            Interval = double.IsNaN(_interval.Value) ? 3 : Math.Clamp(_interval.Value, 2, 600),
            KeepConnected = _keepConnected.IsOn,
            TaskbarText = _strip.SelectedIndex is >= 0 and <= 2 ? (TaskbarText)_strip.SelectedIndex : TaskbarText.Off,
        };
        if (_host.Station?.Serial is { } serial && _packs.Visibility == Visibility.Visible && !double.IsNaN(_packs.Value))
            s = s.WithPacks(serial, (int)Math.Clamp(_packs.Value, 1, 6));
        if (_startup.IsOn != Startup.IsOn) Startup.Set(_startup.IsOn);
        _error.Text = "";
        Close();
        await _host.ApplyAsync(s);
    }

    static TextBlock Section(string text) =>
        new() { Text = text, Style = Style("BodyStrongTextBlockStyle"), Margin = new Thickness(0, 8, 0, 0) };

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
}
