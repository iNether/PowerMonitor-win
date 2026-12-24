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
    readonly GridWatch _grid = new();
    AppSettings _settings;
    StationMonitor? _monitor;
    LocalApiServer? _api;
    ApiOptions? _apiOptions;
    MqttBridge? _mqtt;
    MqttSettings? _mqttSettings;
    DateTimeOffset _savedAt = DateTimeOffset.Now;
    // Readings came in since the last save; nothing is written while the station is away.
    bool _unsaved;
    // Output power over the last hour, in memory only, for the outage forecast.
    readonly RecentOutput _recent = new();

    public MonitorHost(DispatcherQueue ui)
    {
        _ui = ui;
        _settings = AppSettings.Load();
        ConnectionLog.Enabled = _settings.DebugLog;
        // With Gather Data (Local) off nothing is read from or written to history.csv.
        _history = _settings.GatherData ? History.Load(Files.HistoryPath, DateTimeOffset.Now, KeepSeconds(_settings)) : new History();
        Outages = new OutageService(ui);
        // Each 15-minute step of the history keeps the queue's plan at the time.
        _history.PlanAt = t => Outages is { On: true } o ? OutageSchedule.PlanAt(o.PlanDays, o.Queue, t) : (byte)0;
        Outages.Changed += () =>
        {
            Changed?.Invoke();
            _mqtt?.Publish();
        };
        // The saved address is in another queue now: follow it, and say so under the schedule.
        Outages.QueueFound += queue =>
        {
            var from = _settings.OutageQueue;
            _settings = _settings with { OutageQueue = queue };
            TrySave(() => _settings.Save());
            Outages.NoteMove(from, queue);
            Outages.Apply(_settings);
        };
        Outages.Apply(_settings);
    }

    /// <summary>The planned outage schedule (Ukrainian build).</summary>
    public OutageService Outages { get; }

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

    /// <summary>For the outage guess: the minutes of the last <paramref name="range"/> seconds, the 15-minute steps before them, and the steps around <paramref name="day"/> in earlier years.</summary>
    public (List<HistoryPoint> Minutes, List<Quarter> Steps, List<Quarter> PastYears) GuessHistory(double range, DateTimeOffset day)
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        lock (_history)
            return (_history.MinutePoints(range, now), _history.QuartersIn(now - range, now).Steps,
                _history.SameDaysEarlierYears(day.AddHours(12).ToUnixTimeMilliseconds() / 1000.0));
    }

    /// <summary>The 15-minute steps of the last two years, for the guess where the kept plans don't reach.</summary>
    public List<Quarter> PlanSteps()
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        lock (_history) return _history.QuartersIn(now - (OutageGuess.MaxAgeDays + 1) * 86400.0, now).Steps;
    }

    /// <summary>The plan kept in the history's 15-minute steps from <paramref name="from"/> to <paramref name="to"/>, for the chart before the saved plans.</summary>
    public List<PlanSpan> PlanFromHistory(double from, double to)
    {
        lock (_history) return OutageSchedule.SpansFromSteps(_history.QuartersIn(from - Quarter.Seconds, to).Steps);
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
        // Outage-only mode: no Bluetooth, no Wi-Fi; the schedule alone.
        if (_settings.OutageOnly)
        {
            ConnectingSince = null;
            SourceText = "";
            ConnectionLog.Write("The station is off in Settings: showing planned outages only.");
            Post();
            return;
        }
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
            if (Station is { } old && (old.Model, old.Serial) != (station.Model, station.Serial))
            {
                _ui.TryEnqueue(_grid.Reset);
                lock (_recent) _recent.Clear();
            }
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
            // On the UI thread, where the outage texts read it.
            _ui.TryEnqueue(() => _grid.Update(r, Outages.Periods));
            lock (_recent) _recent.Add(r.Updated.ToUnixTimeMilliseconds() / 1000.0, r.TotalOut);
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
        Outages.Apply(settings);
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

    /// <summary>Reads now instead of waiting for the next poll, and downloads the outage schedule again.</summary>
    public void Refresh()
    {
        _monitor?.Refresh();
        Outages.Refresh();
    }

    /// <summary>
    /// The latest reading, if it's recent enough to go by: the grid may have come back
    /// since an older one.
    /// </summary>
    public Reading? Fresh
    {
        get
        {
            if (!Connected || Latest is not { } r) return null;
            var limit = TimeSpan.FromSeconds(Math.Max(120, 4 * _settings.Interval));
            return DateTimeOffset.Now - r.Updated < limit ? r : null;
        }
    }

    /// <summary>What the outage texts need; null while the schedule is off in Settings.</summary>
    public OutageInput? OutageNow()
    {
        if (!Outages.On) return null;
        var now = DateTimeOffset.Now;
        if (_settings.OutageOnly)
            return new OutageInput(Outages.Queue, Outages.Days, Outages.Periods, Outages.Error, Outages.Emergency, null, null, now,
                StationOff: true);
        var fresh = Fresh;
        return new OutageInput(Outages.Queue, Outages.Days, Outages.Periods, Outages.Error, Outages.Emergency, fresh,
            fresh is null ? null : _grid.OffSince, now,
            // The load changes a lot (a kettle, a fridge starting). During an outage the
            // last 10 minutes show what is running now; hours ahead of one, the last hour
            // says more than a recent spike.
            off => { lock (_recent) return _recent.Average(now.AddMinutes(off ? -10 : -60).ToUnixTimeMilliseconds() / 1000.0); });
    }

    /// <summary>
    /// The battery time if the grid went off now, at the last 5 seconds' average output
    /// (the latest reading when none came in that time); null where <see cref="OutageText.IfGridOffNow"/> says.
    /// </summary>
    public GridOffProjection? IfGridOffNow(OutageInput input)
    {
        double? load;
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        // On battery the time stays in view, so it goes by the last 10 minutes, steadier than the last seconds.
        var onBattery = OutageText.OnBattery(input);
        lock (_recent) load = onBattery ? _recent.Average(now - 600) ?? _recent.Last(5, now) : _recent.Last(5, now);
        return OutageText.IfGridOffNow(input, load);
    }

    /// <summary>
    /// The battery time if the grid went off now, at the average output over all the gathered history
    /// that is kept (7 days by default, up to 14; five minutes at least); null with Gather Data off or too little history.
    /// </summary>
    public GridOffProjection? IfGridOffByHistory(OutageInput input)
    {
        if (!_settings.GatherData) return null;
        double? load;
        int minutes;
        lock (_history)
        {
            // Everything kept, as long as Settings' "Keep the history for".
            var now = DateTimeOffset.Now;
            var points = _history.Points(_history.Keep, now.ToUnixTimeMilliseconds() / 1000.0);
            load = _settings.UsualLoadMedian
                ? HistoryMath.MedianDailyOutput(points, TimeZoneInfo.Local.GetUtcOffset(now).TotalSeconds)
                : HistoryMath.AverageOutput(points);
            minutes = points.Count;
        }
        return load is null ? null : OutageText.IfGridOffNow(input, load) is { } p
            ? p with { HistoryMinutes = minutes, Median = _settings.UsualLoadMedian } : null;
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
    public string Title => _settings.OutageOnly ? Loc.T("Planned outages") : StationName ?? Latest?.Model ?? Loc.T("Power station");

    /// <summary>The few words beside Refresh: the problem, how long ago the last reading came, or that it's connecting.</summary>
    public string StatusText(DateTimeOffset now) =>
        // Outage-only mode: the schedule card says when the schedule was downloaded.
        _settings.OutageOnly ? ""
        : Problem is { } p ? Format.Problem(p)
        : LastReading is { } t ? Format.Ago(now - t) ?? ""
        : Format.Connecting(now - (ConnectingSince ?? now));

    /// <summary>Their tooltip: the whole problem, a sentence a line, or when the last reading came.</summary>
    public string? StatusTip => _settings.OutageOnly ? null : Problem is { } full ? Format.ProblemLines(full)
        : LastReading is { } at ? Loc.F("Last reading at {0}", at.ToString("HH:mm:ss")) : null;

    /// <summary>The time until full or empty, with a capital: "Empty in 3 h 20 min".</summary>
    public string EtaText => Format.Eta(Estimate) is { } eta ? char.ToUpper(eta[0], Loc.Culture) + eta[1..] : "";

    /// <summary>"5-min average +120 W", or nothing before there is one.</summary>
    public string AverageText => Average?.Net is { } net ? Loc.F("5-min average {0} W", net.ToString("+0;-0")) : "";

    // The last capacity known stays while the station is away, so the chart doesn't jump.
    double? _pageCapacity;

    PageView? IApiData.View()
    {
        var only = _settings.OutageOnly;
        var r = only ? null : Latest;
        if (r?.CapacityWhNow is { } capacity) _pageCapacity = capacity;
        return new PageView(Title, SourceText, r?.Soc, only ? "" : EtaText, only ? "" : AverageText, StatusText(DateTimeOffset.Now), StatusTip,
            r is null ? [] : WindowRows.For(r, _settings.GridRange), Connected, Switching, _settings.RemoteControl, r,
            _settings.ChartTopWatts, _pageCapacity, HistoryEarliest(), _settings.ChartRangeKept, PageOutageJson(), ShowStation: !only);
    }

    /// <summary>The schedule card for the web page, as the window's: null while the schedule is off.</summary>
    string? PageOutageJson()
    {
        if (OutageNow() is not { } input) return null;
        var status = Outages.Status;
        if (Outages.Region.Attribution is { } credit) status += "\n" + Loc.T(credit.Text);
        var countdown = OutageText.Countdown(input);
        var timer = countdown is null ? Bluetti.Core.Outages.Timer(input.Periods, input.Now) : null;
        var s = _settings;
        var crossed = OutageText.BoltCrossed(input) == true;
        var tint = s.OutageColours ? (crossed ? s.OutageSoonColour : s.OutageBackColour) : null;
        var now = IfGridOffNow(input);
        var info = OutageText.Info(input);
        return PageOutage.Json(new PageOutageInput(input, status, countdown, timer, timer is null ? null : OutageText.ScheduleLine(input, timer),
            s.OutageIcon, tint, s.OutageTimerColour || !s.OutageIcon ? tint : null, now, now is null ? null : IfGridOffByHistory(input),
            info.Tomorrow is null && s.OutageGuess ? Guess(info) : null, s.ScheduleColours));
    }

    // The guess is worked out at the start and again only for new plans, another queue or another day.
    readonly object _guessLock = new();
    (DateTimeOffset Tomorrow, string Queue)? _guessKey;
    object? _guessPlans;
    OutageGuess? _guess;

    /// <summary>Tomorrow's guess from the kept plans while its plan is not published, for the window and the web page.</summary>
    public OutageGuess? Guess(OutageInfo info)
    {
        var tomorrow = Bluetti.Core.Outages.KyivDay(info.DayStart.AddHours(36));
        lock (_guessLock)
        {
            // The kept plans are a new list only when a download changed them.
            var plans = Outages.PlanDays;
            var key = (tomorrow, Outages.Queue);
            if (_guessKey == key && ReferenceEquals(_guessPlans, plans)) return _guess;
            _guessKey = key;
            _guessPlans = plans;
            if (OutageGuess.For(plans, Outages.Queue, tomorrow, PlanSteps()) is { Any: true } g)
            {
                var (minutes, steps, pastYears) = GuessHistory((OutageGuess.LookBack + 1) * 86400.0, tomorrow);
                _guess = g.WithActual(minutes, tomorrow, steps).WithPastYears(pastYears);
            }
            else _guess = null;
            return _guess;
        }
    }

    /// <summary>
    /// The plan of the chosen queue for the history charts, past days included: the saved plans, and before them
    /// the plan kept in the history's 15-minute steps.
    /// </summary>
    public List<PlanSpan> ChartPlan(double from, double to)
    {
        if (!Outages.On) return [];
        var plans = OutageSchedule.Spans(Outages.PlanDays, Outages.Queue,
            DateTimeOffset.FromUnixTimeMilliseconds((long)(from * 1000)), DateTimeOffset.FromUnixTimeMilliseconds((long)(to * 1000)));
        var firstPlan = Outages.PlanDays.Count > 0 ? Outages.PlanDays.Min(d => d.Day).ToUnixTimeMilliseconds() / 1000.0 : to;
        if (from < firstPlan)
            plans = [.. PlanFromHistory(from, Math.Min(to, firstPlan)).Where(s => s.From.ToUnixTimeMilliseconds() / 1000.0 < firstPlan), .. plans];
        return plans;
    }

    IReadOnlyList<PagePlan> IApiData.PlanSpans(double from, double to) =>
        ChartPlan(from, to).Select(p => new PagePlan(p.From.ToUnixTimeMilliseconds() / 1000.0, p.To.ToUnixTimeMilliseconds() / 1000.0,
            p.Slot switch { Slot.Off => "off", Slot.Maybe => "maybe", _ => "on" })).ToList();

    string? IApiData.OtherStation(double t) => OtherStationAt(t);

    IReadOnlyList<HistoryPoint> IApiData.History(double seconds) => _settings.GatherData ? HistoryPoints(seconds) : [];

    bool IApiData.Gathering => _settings.GatherData;

    /// <summary>The outage now and next for Home Assistant, while the schedule is on in Settings.</summary>
    OutageNow? IApiData.Outage()
    {
        var o = Outages;
        if (!o.On) return null;
        var now = DateTimeOffset.Now;
        var periods = o.Periods;
        var current = periods.FirstOrDefault(p => p.Start <= now && now < p.PlannedEnd);
        var next = periods.Where(p => p.Start > now).OrderBy(p => p.Start).FirstOrDefault();
        return new OutageNow(o.Queue, current is not null, next?.Start, (current ?? next)?.PlannedEnd);
    }

    /// <summary>The web page's words for the schedule, while planned outages are on in Settings.</summary>
    /// <summary>The schedule while it's on in Settings. Read from the server's threads, so it takes a snapshot.</summary>
    string? IApiData.OutagesJson()
    {
        var o = Outages;
        if (!o.On) return null;
        return OutageJson.Schedule(o.Region, o.Queue, o.Days, o.Periods, o.Updated, o.Error, o.Emergency, DateTimeOffset.Now);
    }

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
        Outages.Dispose();
        SaveNow();
    }
}
