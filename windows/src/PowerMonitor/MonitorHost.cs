// SPDX-License-Identifier: GPL-2.0-or-later
// Runs the station monitor for the app: picks the source from settings, keeps
// the history file, remembers a scanned station, and reports every change on
// the UI thread. Runs the local API and Home Assistant over MQTT, and switches the
// outputs for the window and, with Allow remote control on, for both of them.

using Bluetti.Ble;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Bluetti.Core.Inverters;
using Bluetti.Core.LocalApi;
using Bluetti.Core.Mqtt;
using Microsoft.UI.Dispatching;

namespace PowerMonitor;

sealed class MonitorHost : IAsyncDisposable, IApiData
{
    readonly DispatcherQueue _ui;
    readonly History _history;
    AppSettings _settings;
    StationMonitor? _monitor;
    LocalApiServer? _api;
    ApiOptions? _apiOptions;
    MqttBridge? _mqtt;
    MqttSettings? _mqttSettings;
    DateTimeOffset _savedAt = DateTimeOffset.Now;
    // Readings came in since the last save; nothing is written while the station is away.
    bool _unsaved;

    public MonitorHost(DispatcherQueue ui)
    {
        _ui = ui;
        _settings = AppSettings.Load();
        ConnectionLog.Enabled = _settings.DebugLog;
        // With Gather Data (Local) off nothing is read from or written to history.csv.
        _history = _settings.GatherData ? History.Load(Files.HistoryPath, DateTimeOffset.Now, KeepSeconds(_settings)) : new History();
    }

    /// <summary>Something shown changed: a reading, a connection or an error. Raised on the UI thread.</summary>
    public event Action? Changed;

    public AppSettings Settings => _settings;

    /// <summary>The name the user gave the station in Settings, else its model (the Bluetooth name holds the serial number).</summary>
    public string? StationName => Station is { } s ? _settings.NameFor(s.Serial) ?? s.Model ?? s.Name : null;
    public Reading? Latest => _monitor?.Latest;

    /// <summary>The chart's points for the last <paramref name="range"/> seconds, oldest first.</summary>
    public List<HistoryPoint> HistoryPoints(double range)
    {
        lock (_history) return _history.Points(range, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
    }

    /// <summary>When the oldest kept reading is from, Unix seconds; now with none yet.</summary>
    /// <summary>
    /// The name of the station the history at <paramref name="t"/> came from, when it isn't the one
    /// connected now (its battery level is only history); null when it's this one's.
    /// </summary>
    public string? OtherStationAt(double t)
    {
        string id;
        lock (_history)
        {
            if (!_history.FromOtherStation(t)) return null;
            id = _history.StationAt(t);
        }
        var slash = id.IndexOf('/');
        var model = slash < 0 ? id : id[..slash];
        var serial = slash < 0 ? null : id[(slash + 1)..];
        return _settings.NameFor(serial) ?? (model.Length > 0 ? model : id);
    }

    public double HistoryEarliest()
    {
        lock (_history) return _history.Earliest ?? DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
    }
    public Eta? Estimate => _monitor?.Estimate;
    public PowerAverage? Average => _monitor?.Average;
    public StationInfo? Station { get; private set; }
    public string? Problem { get; private set; }
    bool _connected;
    public bool Connected
    {
        get => _connected;
        private set
        {
            if (value && !_connected) ConnectedAt = DateTimeOffset.Now;
            _connected = value;
        }
    }
    /// <summary>When the station last connected; the notifications wait a few seconds after it (<see cref="Notifier.Settling"/>).</summary>
    public DateTimeOffset? ConnectedAt { get; private set; }
    /// <summary>A newer release of this build, found by the check at launch; null when there's none.</summary>
    public UpdateInfo? Update { get; set; }
    public string SourceText { get; private set; } = "";
    public DateTimeOffset? LastReading { get; private set; }
    /// <summary>When the current connection attempt started; null once a reading has arrived.</summary>
    public DateTimeOffset? ConnectingSince { get; private set; }

    /// <summary>Why the local API isn't running though it's on (the port is taken), or null.</summary>
    public string? ApiProblem { get; private set; }

    /// <summary>Home Assistant over MQTT: connected to the broker now.</summary>
    public bool MqttConnected => _mqtt?.Connected == true;

    /// <summary>Why MQTT isn't connected though it's on, or null.</summary>
    public string? MqttProblem => _mqtt is null ? _mqttSetupProblem : _mqtt.Problem;
    string? _mqttSetupProblem;

    /// <summary>The Settings window saved new settings and the monitor started over with them.</summary>
    public event Action? SettingsApplied;

    public void Start()
    {
        StartApi();
        StartMqtt();
        ConnectingSince = DateTimeOffset.Now;
        ConnectionLog.Write($"Starting over {_settings.Connection}.");
        _remote = null;
        IStationSource source;
        if (_settings.Connection == Connection.Wifi)
        {
            if (string.IsNullOrWhiteSpace(_settings.WifiHost))
            {
                Problem = Loc.T("No Wi-Fi address set");
                Post();
                return;
            }
            source = new ModbusTcpSource(_settings.WifiHost, _settings.WifiPort);
            SourceText = $"Wi-Fi, {_settings.WifiHost}";
        }
        else if (_settings.Connection == Connection.Remote)
        {
            var token = _settings.RemoteTokenProtected is { } stored ? ProtectedText.Unprotect(stored) : null;
            if (string.IsNullOrWhiteSpace(_settings.RemoteHost) || string.IsNullOrEmpty(token))
            {
                Problem = string.IsNullOrWhiteSpace(_settings.RemoteHost) || _settings.RemoteTokenProtected is null
                    ? Loc.T("No address or token set for the other Power Monitor")
                    : Loc.T("The saved token can't be read on this PC; enter it again in Settings.");
                Post();
                return;
            }
            var remote = new RemoteSource(new RemoteAddress(_settings.RemoteHost.Trim(), _settings.RemotePort, token));
            _remote = remote;
            source = remote;
            SourceText = Loc.F("Power Monitor at {0}", _settings.RemoteHost.Trim());
        }
        else if (_settings.Connection == Connection.EcoFlowCloud)
        {
            var access = _settings.EcoFlowAccessKeyProtected is { } a ? ProtectedText.Unprotect(a) : null;
            var secret = _settings.EcoFlowSecretKeyProtected is { } s ? ProtectedText.Unprotect(s) : null;
            if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(secret))
            {
                Problem = _settings.EcoFlowAccessKeyProtected is null || _settings.EcoFlowSecretKeyProtected is null
                    ? Loc.T("No access key or secret key set for EcoFlow")
                    : Loc.T("The saved EcoFlow keys can't be read on this PC; enter them again in Settings.");
                Post();
                return;
            }
            source = new EcoFlowCloudSource(new EcoFlowCloudAccount(_settings.EcoFlowCloudRegion, access, secret, _settings.EcoFlowCloudSerial));
            SourceText = Loc.T("EcoFlow over the internet");
        }
        else if (_settings.Connection == Connection.Inverter)
        {
            if (_settings.Inverter is not { } inverter)
            {
                Problem = Loc.T("No inverter address or logger serial number set");
                Post();
                return;
            }
            source = new InverterSource(inverter, ConnectionLog.Write);
            SourceText = $"{inverter.Kind.Brand().DisplayName()}, {inverter.Host}";
        }
        else
        {
            // Each step of connecting goes to connection.log, for when it fails.
            var ble = new BleSource(_settings.BluetoothAddress, _settings.BluetoothName, log: ConnectionLog.Write,
                station: _settings.Station, secret: kind => _settings.Secret(kind))
            {
                PollSeconds = _settings.Interval,
            };
            ble.StationFound += f =>
            {
                _settings = _settings with { BluetoothAddress = f.Address, BluetoothName = f.Name, Station = f.Other };
                TrySave(() => _settings.Save());
            };
            source = ble;
            SourceText = "Bluetooth";
        }

        _monitor = new StationMonitor(source, new MonitorOptions
        {
            Interval = _settings.Connection switch
            {
                Connection.Wifi => Math.Max(_settings.Interval, ModbusTcpSource.PollFloor.TotalSeconds),
                Connection.Inverter => Math.Max(_settings.Interval, InverterSource.PollFloor.TotalSeconds),
                Connection.Remote => Math.Max(_settings.Interval, RemoteSource.PollFloor.TotalSeconds),
                Connection.EcoFlowCloud => Math.Max(_settings.Interval, EcoFlowCloudSource.PollFloor.TotalSeconds),
                _ => _settings.Interval,
            },
            KeepConnected = _settings.KeepConnected,
            PacksFor = _settings.PacksFor,
            InverterEfficiency = _settings.EffectiveEfficiency / 100.0,
            ModelFor = _settings.ModelFor,
            CapacityFor = _settings.CapacityFor,
        });
        _monitor.Connected += station =>
        {
            ConnectionLog.Write($"Connected to the {station.Model}.");
            Station = station;
            Connected = true;
            lock (_history) _unsaved |= _history.SetDevice($"{station.Model}/{station.Serial}");
            if (_remote is { } other) _ = ImportRemoteHistoryAsync(other);
            Post();
            PublishOut();
        };
        _monitor.ReadingReceived += r =>
        {
            Connected = true;
            Problem = null;
            LastReading = r.Updated;
            ConnectingSince = null;
            // Locked: the window reads the history for its chart on the UI thread.
            if (_settings.GatherData)
                lock (_history)
                {
                    _unsaved |= _history.Add(r);
                    // A checkpoint every so often (Settings, half an hour by default), and on quit.
                    if (DateTimeOffset.Now - _savedAt > TimeSpan.FromMinutes(_settings.HistorySaveMinutes)) SaveHistory();
                }
            LearnEfficiency(r);
            Post();
            PublishOut();
        };
        _monitor.Failed += message =>
        {
            ConnectionLog.Write($"Failed: {message}");
            Connected = false;
            Problem = message;
            Post();
            PublishOut();
        };
        _monitor.Start();
        Post();
    }

    /// <summary>Switches between Bluetooth, Wi-Fi and the inverter, saves the choice and starts over.</summary>
    public async Task UseAsync(Connection connection)
    {
        if (connection == _settings.Connection) return;
        await StopMonitorAsync();
        _settings = AppSettings.Load() with { Connection = connection };
        TrySave(() => _settings.Save());
        Station = null;
        Problem = null;
        Connected = false;
        LastReading = null;
        Start();
    }

    /// <summary>Saves a setting that needs no restart, like where the detached window is.</summary>
    public void Remember(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings);
        TrySave(() => _settings.Save());
    }

    static double KeepSeconds(AppSettings s) => s.HistoryKeepMinutes * 60.0;

    /// <summary>Saves settings from the Settings window and starts over with them.</summary>
    public async Task ApplyAsync(AppSettings settings)
    {
        await StopMonitorAsync();
        ConnectionLog.Enabled = settings.DebugLog;
        if (settings.GatherData != _settings.GatherData)
            lock (_history)
            {
                // Off: save what was gathered, then keep nothing in memory. On: pick up the saved history.
                if (!settings.GatherData)
                {
                    SaveHistory(final: true);
                    _history.Clear();
                }
                else _history.Replace(History.Load(Files.HistoryPath, DateTimeOffset.Now, KeepSeconds(settings)));
            }
        if (settings.HistoryKeepMinutes != _settings.HistoryKeepMinutes)
            lock (_history)
            {
                // A shorter limit drops what's older straight away.
                _history.Keep = KeepSeconds(settings);
                _history.Trim(DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
            }
        if (!Same(settings.Models, _settings.Models) || !Same(settings.Capacities, _settings.Capacities))
        {
            // The efficiency rests on the battery's size: work it out again from the first reading.
            settings = settings with { LearnedEfficiency = null };
            _learnedAt = default;
        }
        _settings = settings;
        TrySave(() => _settings.Save());
        Station = null;
        Problem = null;
        Connected = false;
        LastReading = null;
        Start();
        SettingsApplied?.Invoke();
    }

    static bool Same<T>(Dictionary<string, T> a, Dictionary<string, T> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && EqualityComparer<T>.Default.Equals(v, kv.Value));

    RemoteSource? _remote;

    /// <summary>The other Power Monitor's last day, for the chart: what this PC hasn't gathered itself.</summary>
    async Task ImportRemoteHistoryAsync(RemoteSource remote)
    {
        if (!_settings.GatherData) return;
        try
        {
            var points = await remote.HistoryAsync(CancellationToken.None);
            int added;
            lock (_history)
            {
                added = _history.Import(points, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
                _unsaved |= added > 0;
            }
            if (added > 0) ConnectionLog.Write($"Took {added} minutes of history from the other Power Monitor.");

            // Older history in 15-minute steps: only the months the other PC has more of, so after
            // the first time it's mostly the month under way.
            var steps = 0;
            foreach (var (month, count) in await remote.StepMonthsAsync(CancellationToken.None))
            {
                int have;
                lock (_history) have = _history.QuarterMonths().FirstOrDefault(m => m.Month == month).Steps;
                if (count <= have) continue;
                var (rows, stations) = await remote.StepsAsync(month, CancellationToken.None);
                lock (_history)
                {
                    var n = _history.ImportQuarters(rows, stations, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
                    steps += n;
                    _unsaved |= n > 0;
                }
            }
            if (steps > 0) ConnectionLog.Write($"Took {steps} older 15-minute steps of history from the other Power Monitor.");
            if (added > 0 || steps > 0) Post();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or HttpRequestException)
        {
            ConnectionLog.Write($"The other Power Monitor's history: {e.Message}");
        }
    }

    async Task StopMonitorAsync()
    {
        if (_monitor is null) return;
        var m = _monitor;
        _monitor = null;
        _remote = null;
        ConnectionLog.Write("Stopping.");
        await m.StopAsync();
        await m.DisposeAsync();
    }

    /// <summary>An output is being switched; the window's switches wait meanwhile.</summary>
    public bool Switching { get; private set; }

    /// <summary>
    /// Switches the AC or DC output, when the user flips its switch in the window.
    /// True once the station reports the new state. Ask before turning one off.
    /// </summary>
    /// <summary>Switches an output and writes it to control.log. Call on the UI thread.</summary>
    /// <param name="source">Who asked, for the log: the window unless another app or Home Assistant did.</param>
    public async Task<bool> SetOutputAsync(Output output, bool on, string source = WindowSource)
    {
        var monitor = _monitor ?? throw new InvalidOperationException(Loc.T("Not connected to the station."));
        Switching = true;
        Changed?.Invoke();
        try
        {
            var confirmed = await monitor.SetOutputAsync(output, on);
            ControlLog.Write(source, output, on, new SwitchResult("ok", Latest?.IsOn(output), confirmed, ""));
            if (source != WindowSource) RemoteSwitched?.Invoke(output, on, source);
            return confirmed;
        }
        catch (Exception e)
        {
            ControlLog.Write(source, output, on, SwitchResult.Refused("failed", StationMonitor.ShortMessage(e)));
            throw;
        }
        finally
        {
            Switching = false;
            Changed?.Invoke();
            PublishOut();
        }
    }

    const string WindowSource = "Power Monitor window";

    /// <summary>Another app or Home Assistant switched an output (on the UI thread): who, and to what.</summary>
    public event Action<Output, bool, string>? RemoteSwitched;

    bool IApiData.RemoteControl => _settings.RemoteControl;

    /// <summary>A switch asked for by another app or Home Assistant, from their threads; runs on the UI thread like the window's.</summary>
    async Task<SwitchResult> IApiData.SwitchAsync(Output output, bool on, string source, CancellationToken ct)
    {
        SwitchResult result;
        if (!_settings.RemoteControl)
            result = SwitchResult.Refused("remote_control_off", "Remote control is off in Power Monitor's Settings.");
        else if (!Connected || Latest is not { } reading || _monitor is null)
            result = SwitchResult.Refused("not_connected", "Power Monitor isn't connected to the station.");
        else if (!reading.CanSwitch.Contains(output))
            result = SwitchResult.Refused("not_switchable", "This station can't switch that output from Power Monitor.");
        else if (Switching)
            result = SwitchResult.Refused("busy", "An output is being switched; try again in a few seconds.");
        else
        {
            var done = new TaskCompletionSource<SwitchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_ui.TryEnqueue(async () =>
                {
                    try
                    {
                        // Logged inside, like the window's switches.
                        var confirmed = await SetOutputAsync(output, on, source);
                        done.TrySetResult(new SwitchResult("ok", Latest?.IsOn(output), confirmed,
                            confirmed ? "Switched." : "Sent, but the station didn't confirm it."));
                    }
                    catch (Exception e)
                    {
                        done.TrySetResult(SwitchResult.Refused("failed", StationMonitor.ShortMessage(e)));
                    }
                }))
                return SwitchResult.Refused("failed", "Power Monitor is closing.");
            return await done.Task.WaitAsync(ct);
        }
        ControlLog.Write(source, output, on, result);
        return result;
    }

    /// <summary>
    /// Starts, restarts or stops the local API to match the settings. A server that is already
    /// running with the same options keeps running, so its event streams stay open.
    /// </summary>
    void StartApi()
    {
        var options = _settings.LocalApiOptions;
        if (options == _apiOptions && (_api is not null || options is null)) return;
        StopApi();
        _apiOptions = options;
        ApiProblem = null;
        if (options is null) return;
        try
        {
            _api = LocalApiServer.Start(this, options, ConnectionLog.Write);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            ConnectionLog.Write($"Local API: {e.Message}");
            ApiProblem = Loc.F("Port {0} is in use by another app; pick another port.", options.Port);
        }
    }

    void StopApi()
    {
        if (_api is not { } api) return;
        _api = null;
        // Stopping only closes sockets; it doesn't wait on the station.
        api.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>A new reading or state for the local API and Home Assistant.</summary>
    void PublishOut()
    {
        _api?.Publish();
        _mqtt?.Publish();
    }

    /// <summary>Starts, restarts or stops Home Assistant over MQTT to match the settings.</summary>
    void StartMqtt()
    {
        MqttSettings? wanted = null;
        _mqttSetupProblem = null;
        if (_settings.MqttReady)
        {
            string? password = null;
            if (!string.IsNullOrEmpty(_settings.MqttUser) && _settings.MqttPasswordProtected is { } stored)
            {
                password = ProtectedText.Unprotect(stored);
                if (password is null) _mqttSetupProblem = Loc.T("The saved MQTT password can't be read on this PC; enter it again in Settings.");
            }
            wanted = new MqttSettings(_settings.MqttHost.Trim(), _settings.MqttPort, _settings.MqttTls,
                string.IsNullOrEmpty(_settings.MqttUser) ? null : _settings.MqttUser, password, _settings.MqttId!, _settings.RemoteControl);
        }
        if (wanted == _mqttSettings && (_mqtt is not null || wanted is null)) return;
        if (_mqtt is { } old)
        {
            _mqtt = null;
            old.StatusChanged -= Post;
            // Says offline to the broker in the background; nothing waits on it.
            _ = old.DisposeAsync().AsTask();
        }
        _mqttSettings = wanted;
        if (wanted is null) return;
        _mqtt = MqttBridge.Start(this, wanted, ConnectionLog.Write);
        _mqtt.StatusChanged += Post;
    }

    ApiState IApiData.State() => new(Latest, Station, StationName, Connected, Problem, Estimate, DateTimeOffset.Now, _settings.RemoteControl);

    /// <summary>The window's title: the station's name, else its model.</summary>
    public string Title => StationName ?? Latest?.Model ?? Loc.T("Power station");

    /// <summary>The few words beside Refresh: the problem, how long ago the last reading came, or that it's connecting.</summary>
    public string StatusText(DateTimeOffset now) =>
        Problem is { } p ? Format.Problem(p)
        : LastReading is { } t ? Format.Ago(now - t) ?? ""
        : Format.Connecting(now - (ConnectingSince ?? now));

    /// <summary>Their tooltip: the whole problem, a sentence a line, or when the last reading came.</summary>
    public string? StatusTip => Problem is { } full ? Format.ProblemLines(full)
        : LastReading is { } at ? Loc.F("Last reading at {0}", at.ToString("HH:mm:ss")) : null;

    /// <summary>The time until full or empty, with a capital: "Empty in 3 h 20 min".</summary>
    public string EtaText => Format.Eta(Estimate) is { } eta ? char.ToUpper(eta[0], Loc.Culture) + eta[1..] : "";

    /// <summary>"5-min average +120 W", or nothing before there is one.</summary>
    public string AverageText => Average?.Net is { } net ? Loc.F("5-min average {0} W", net.ToString("+0;-0")) : "";

    // The last capacity known stays while the station is away, so the chart doesn't jump.
    double? _pageCapacity;

    PageView? IApiData.View()
    {
        var r = Latest;
        if (r?.CapacityWhNow is { } capacity) _pageCapacity = capacity;
        return new PageView(Title, SourceText, r?.Soc, EtaText, AverageText, StatusText(DateTimeOffset.Now), StatusTip,
            r is null ? [] : WindowRows.For(r, _settings.GridRange), Connected, Switching, _settings.RemoteControl, r,
            _settings.ChartTopWatts, _pageCapacity, HistoryEarliest(), _settings.ChartRangeKept, PageOutageJson());
    }

    /// <summary>The schedule card for the web page, in the outages build; null here.</summary>
    static string? PageOutageJson() => null;

    string? IApiData.OtherStation(double t) => OtherStationAt(t);

    IReadOnlyList<HistoryPoint> IApiData.History(double seconds) => _settings.GatherData ? HistoryPoints(seconds) : [];

    bool IApiData.Gathering => _settings.GatherData;

    (IReadOnlyList<Quarter> Steps, IReadOnlyList<StationSpan> Stations) IApiData.Steps(string month)
    {
        if (!DateTime.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var start)) return ([], []);
        var from = new DateTimeOffset(start, TimeSpan.Zero);
        lock (_history) return _history.QuartersIn(from.ToUnixTimeSeconds(), from.AddMonths(1).ToUnixTimeSeconds());
    }

    IReadOnlyList<(string Month, int Steps)> IApiData.StepMonths()
    {
        lock (_history) return _history.QuarterMonths();
    }

    /// <summary>Reads now instead of waiting for the next poll.</summary>
    public void Refresh() => _monitor?.Refresh();

    /// <summary>After sleep: the Bluetooth link and the TCP socket are both dead.</summary>
    public void Reconnect()
    {
        if (_monitor is null) return;
        if (!Connected) ConnectingSince ??= DateTimeOffset.Now;
        _monitor.Reconnect();
    }

    void Post() => _ui.TryEnqueue(() => Changed?.Invoke());

    DateTimeOffset _learnedAt;

    /// <summary>
    /// Every 10 minutes, works the inverter's efficiency out from the history again, with the
    /// battery size the app uses everywhere (Settings' size on Custom, else the station's or the
    /// table's: <see cref="Reading.CapacityWhNow"/>); a new figure
    /// is saved and, on Automatic, used from the next reading on. Called on the reading's thread.
    /// </summary>
    void LearnEfficiency(Reading r)
    {
        if (!_settings.GatherData || r.CapacityWhNow is not { } capacity || r.Updated - _learnedAt < TimeSpan.FromMinutes(10)) return;
        _learnedAt = r.Updated;
        EfficiencyResult? found;
        lock (_history) found = EfficiencyEstimate.From(_history.PointsOfThisStation(History.MinutesKeep, r.Updated.ToUnixTimeMilliseconds() / 1000.0), capacity);
        if (found is null || found.Percent == _settings.LearnedEfficiency) return;
        ConnectionLog.Write($"Inverter efficiency from the history: {found.Percent}% ({found.OutWh:0} Wh out for {found.Drop:0}% of the battery).");
        _ui.TryEnqueue(() =>
        {
            Remember(s => s with { LearnedEfficiency = found.Percent });
            if (_monitor is { } monitor) monitor.InverterEfficiency = _settings.EffectiveEfficiency / 100.0;
        });
    }

    /// <summary>
    /// Adds what was gathered since the last write to history.csv. <paramref name="final"/>
    /// (on quit): the minute under way too. Call with the history locked.
    /// </summary>
    void SaveHistory(bool final = false)
    {
        _savedAt = DateTimeOffset.Now;
        if (!_settings.GatherData || !(_unsaved || final && _history.HasUnsaved)) return;
        _unsaved = false;
        TrySave(() => _history.Save(Files.HistoryPath, final));
    }

    /// <summary>Windows is signing out or shutting down: write the history now, as on quit.</summary>
    public void SaveNow()
    {
        lock (_history) SaveHistory(final: true);
    }

    static void TrySave(Action save)
    {
        try { save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        StopApi();
        if (_mqtt is { } mqtt)
        {
            _mqtt = null;
            await mqtt.DisposeAsync();
        }
        await StopMonitorAsync();
        SaveNow();
    }
}
