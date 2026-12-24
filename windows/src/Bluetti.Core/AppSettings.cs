// SPDX-License-Identifier: GPL-2.0-or-later
// The app's settings, saved as JSON in %LOCALAPPDATA%\PowerMonitor\settings.json.
// Shared by bluetti-probe and, later, the tray app.

using System.Text.Json;
using Bluetti.Core.Inverters;

namespace Bluetti.Core;

/// <summary>Bluetooth or Wi-Fi to a Bluetti station, or another brand's inverter on the network or a cable.</summary>
/// <summary>How the station is read; Remote: through Power Monitor on another PC of the home network; EcoFlowCloud: an EcoFlow station through EcoFlow's servers.</summary>
public enum Connection { Bluetooth, Wifi, Inverter, Remote, EcoFlowCloud }

/// <summary>Where the battery text goes on the taskbar, besides the tray icon.</summary>
public enum TaskbarText { Off, Left, Right }

public sealed record AppSettings
{
    // Properties have setters, not init: with init, the JSON source generator gives a
    // field missing from the file 0 or false instead of the default below.
    public Connection Connection { get; set; } = Connection.Bluetooth;

    /// <summary>The app's language, one of <see cref="Loc.Languages"/>; empty for Windows' display language.</summary>
    public string Language { get; set; } = "";

    /// <summary>The station's Bluetooth address, saved once found, so later connects need no scan.</summary>
    public ulong? BluetoothAddress { get; set; }
    public string? BluetoothName { get; set; }

    /// <summary>Another brand's station, as the scan recognised it; null for a Bluetti station.</summary>
    public Brands.DetectedStation? Station { get; set; }

    /// <summary>Secrets other brands ask for (EcoFlow user ID, DJI pair key, Jackery key), by kind.</summary>
    public Dictionary<string, string> Secrets { get; set; } = [];

    public string? Secret(Brands.SecretKind kind) =>
        Secrets.TryGetValue(kind.ToString(), out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    public AppSettings WithSecret(Brands.SecretKind kind, string? value)
    {
        var secrets = new Dictionary<string, string>(Secrets);
        if (string.IsNullOrWhiteSpace(value)) secrets.Remove(kind.ToString());
        else secrets[kind.ToString()] = value.Trim();
        return this with { Secrets = secrets };
    }

    /// <summary>The station's IP address or host name for Wi-Fi (Modbus TCP).</summary>
    public string? WifiHost { get; set; }
    public int WifiPort { get; set; } = ModbusTcpClient.DefaultPort;
    /// <summary>"Another Power Monitor": the other PC's address, the port of its local API, and its token encrypted for this Windows user.</summary>
    public string? RemoteHost { get; set; }
    public int RemotePort { get; set; } = Bluetti.Core.LocalApi.LocalApiServer.DefaultPort;
    public string? RemoteTokenProtected { get; set; }
    /// <summary>EcoFlow over the internet: the region the account is in, the developer access key and secret key (both encrypted for this Windows user), and the station's serial number (empty: the first on the account).</summary>
    public Brands.EcoFlowAccount.Region EcoFlowCloudRegion { get; set; } = Brands.EcoFlowAccount.Region.Global;
    public string? EcoFlowAccessKeyProtected { get; set; }
    public string? EcoFlowSecretKeyProtected { get; set; }
    public string? EcoFlowCloudSerial { get; set; }

    /// <summary>Another brand's inverter on the network or a cable (experimental, read only).</summary>
    public Inverters.InverterKind InverterKind { get; set; } = Inverters.InverterKind.DeyeAuto;
    /// <summary>The inverter's or its logger's IP address or host name; for one on a cable, its COM port.</summary>
    public string? InverterHost { get; set; }
    /// <summary>The TCP port; for an inverter on a cable, the baud rate.</summary>
    public int InverterPort { get; set; } = Inverters.SolarmanFrame.DefaultPort;
    /// <summary>The Solarman logger's serial number, printed on the stick; requests must carry it.</summary>
    public uint? LoggerSerial { get; set; }

    /// <summary>Where the inverter is, or null if Settings lacks what connecting needs.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Inverters.InverterAddress? Inverter =>
        InverterKind.Link() == Inverters.InverterLink.UsbHid ? new(InverterKind, Inverters.InverterKinds.UsbHost, InverterPort)
        : string.IsNullOrWhiteSpace(InverterHost) || (InverterKind.NeedsLoggerSerial() && LoggerSerial is not > 0) ? null
        : new(InverterKind, InverterHost, InverterPort, LoggerSerial ?? 0);

    /// <summary>Seconds between readings. Bluetooth default 3, as in the Mac app; Wi-Fi never faster than 15.</summary>
    public double Interval { get; set; } = 3;
    public bool KeepConnected { get; set; } = true;

    /// <summary>The taskbar text strip: off, on the left (where the weather goes), or next to the tray icons.</summary>
    public TaskbarText TaskbarText { get; set; } = TaskbarText.Off;
    /// <summary>
    /// The screen whose taskbar shows the strip: null for the main screen, <see cref="StripScreens.All"/> for every
    /// screen, or a monitor's device path. New in 1.4.
    /// </summary>
    public string? TaskbarScreen { get; set; }
    /// <summary>The chosen screen's name, for Settings to show while it isn't plugged in.</summary>
    public string? TaskbarScreenName { get; set; }

    /// <summary>While the station charges from the grid, the taskbar text shows the grid voltage instead of power out.</summary>
    public bool TaskbarGridVoltage { get; set; } = true;

    /// <summary>A battery icon left of the taskbar text, filled to the charge.</summary>
    public bool TaskbarBatteryIcon { get; set; } = true;

    /// <summary>Grid voltage outside this range shows yellow or red.</summary>
    public GridRange GridRange { get; set; } = new();

    /// <summary>The window was detached from the taskbar: a free window that stays open where it was put.</summary>
    public bool WindowDetached { get; set; }
    /// <summary>"Gather Data (Local)": keeps power and battery readings on this PC and shows the
    /// history chart. Off: nothing is recorded or written, and the window has no chart.</summary>
    public bool GatherData { get; set; } = true;
    /// <summary>"Debug log": connection.log and taskbar.log in the data folder, for reporting a problem. Off: neither is written.</summary>
    public bool DebugLog { get; set; }
    /// <summary>Notifications, each with its switch in Settings (<see cref="Notifier"/>).</summary>
    public bool NotifyLowBattery { get; set; } = true;
    /// <summary>The low-battery line, in percent.</summary>
    public int LowBatteryPercent { get; set; } = DefaultLowBattery;
    public bool NotifyCharged { get; set; }
    /// <summary>The charged line, in percent: 100 by default, lower for a battery kept at 80% or so.</summary>
    public int ChargedPercent { get; set; } = 100;
    /// <summary>Grid voltage in the red range of <see cref="GridRange"/>.</summary>
    public bool NotifyGridRange { get; set; } = true;
    /// <summary>The grid going off or coming back. Off by default.</summary>
    public bool NotifyGrid { get; set; }
    /// <summary>No reading for 5 minutes. Off by default.</summary>
    public bool NotifyDisconnected { get; set; }
    /// <summary>Another app or Home Assistant switched the AC or DC output. Off by default.</summary>
    public bool NotifyRemoteSwitch { get; set; }
    public const int DefaultLowBattery = 30, MinNoticePercent = 5, MaxNoticePercent = 100;
    /// <summary>A set number of minutes before a planned outage (outages build).</summary>
    public bool NotifyOutageSoon { get; set; } = true;
    /// <summary>How many minutes before a planned outage its notification comes.</summary>
    public int OutageSoonMinutes { get; set; } = DefaultOutageSoon;
    public const int DefaultOutageSoon = 10, MinOutageSoon = 1, MaxOutageSoon = 120;
    /// <summary>The forecast says the battery runs out before the grid is back (outages build).</summary>
    public bool NotifyWontLast { get; set; } = true;
    /// <summary>"Shut down this PC when the battery is low" (<see cref="AutoShutdown"/>). Off by default.</summary>
    public bool ShutdownOnLow { get; set; }
    /// <summary>The charge, in percent, at or below which the PC shuts down.</summary>
    public int ShutdownPercent { get; set; } = DefaultShutdownPercent;
    public const int DefaultShutdownPercent = 10;

    /// <summary>"Check for updates": once at launch, ask GitHub whether a newer release of this build is out. On by default.</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>The newest version the user was already told about, so the notification shows once per release.</summary>
    public string? UpdateNotified { get; set; }
    /// <summary>"Show chart", under Gather Data: off hides the chart in the window, and readings are still kept.</summary>
    public bool ShowChart { get; set; } = true;
    /// <summary>The window has the history chart: data is gathered and the chart isn't hidden.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ChartShown => GatherData && ShowChart;
    /// <summary>Minutes between saves of the history file (<see cref="SaveChoices"/>); it's saved on quit too.</summary>
    public int HistorySaveMinutes { get; set; } = 30;
    public static readonly int[] SaveChoices = [5, 15, 30, 60, 120];
    /// <summary>The history chart's span in seconds: 15 minutes, an hour or a day (<see cref="ChartScale.Ranges"/>).</summary>
    public double ChartRange { get; set; } = 3600;

    /// <summary>How much history to keep minute by minute, up to 14 days (Settings sets whole days; earlier builds also 15 or 60 minutes). Older history is compacted and kept three years.</summary>
    public int HistoryKeepMinutes { get; set; } = DefaultKeepMinutes;
    public const int DefaultKeepMinutes = 7 * 1440;
    public const int MinKeepMinutes = 15, MaxKeepDays = 14;

    /// <summary>
    /// "Fit graph": null for Automatic, where the chart's top is the station's capacity (the
    /// packs it has, as for the time left), or watts the chart's top is fixed at (Custom).
    /// </summary>
    public double? ChartTopWatts { get; set; }

    /// <summary>
    /// The inverter's efficiency in percent, for the time until empty. 90 by default: BLUETTI's
    /// AC500 FAQ gives 90% for its inverter in its runtime formula.
    /// </summary>
    public int InverterEfficiency { get; set; } = DefaultEfficiency;
    public const int DefaultEfficiency = 90, MinEfficiency = 50, MaxEfficiency = 100;

    /// <summary>
    /// Settings' Automatic or Custom for the efficiency; null for a settings file from before the
    /// choice, which counts as Automatic unless the figure was changed from the default.
    /// </summary>
    public bool? AutoEfficiency { get; set; }
    /// <summary>The efficiency learned from the history (<see cref="EfficiencyEstimate"/>); kept when the history moves on.</summary>
    public int? LearnedEfficiency { get; set; }
    /// <summary>
    /// "Model" in Settings, by serial number: a model from the list in place of the detected one,
    /// or <see cref="CustomModel"/> with its size in <see cref="Capacities"/>. Missing: as detected.
    /// </summary>
    public Dictionary<string, string> Models { get; set; } = [];
    /// <summary>The usable battery size in Wh by serial number, for the model Custom.</summary>
    public Dictionary<string, double> Capacities { get; set; } = [];
    public const string CustomModel = "Custom";
    public const double MinCapacityWh = 50, MaxCapacityWh = 200_000;

    /// <summary>The model picked for a serial number (or <see cref="CustomModel"/>); null: as detected.</summary>
    public string? ModelFor(string? serial) =>
        serial is not null && Models.TryGetValue(serial, out var m) && m.Length > 0 ? m : null;

    /// <summary>The size typed for a serial number whose model is Custom; null otherwise.</summary>
    public double? CapacityFor(string? serial) =>
        ModelFor(serial) == CustomModel && Capacities.TryGetValue(serial!, out var wh) && wh is >= MinCapacityWh and <= MaxCapacityWh ? wh : null;

    /// <summary>Picks the model (null: as detected) and, for Custom, the size.</summary>
    public AppSettings WithModel(string serial, string? model, double? capacityWh)
    {
        var models = new Dictionary<string, string>(Models);
        var sizes = new Dictionary<string, double>(Capacities);
        if (model is null) models.Remove(serial);
        else models[serial] = model;
        if (model == CustomModel && capacityWh is >= MinCapacityWh and <= MaxCapacityWh) sizes[serial] = capacityWh.Value;
        else sizes.Remove(serial);
        return this with { Models = models, Capacities = sizes };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EfficiencyIsAuto => AutoEfficiency ?? InverterEfficiency == DefaultEfficiency;

    /// <summary>The efficiency the time until empty uses: the learned one on Automatic once there is one, else the figure.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveEfficiency => EfficiencyIsAuto && LearnedEfficiency is { } learned ? learned : InverterEfficiency;

    /// <summary>
    /// The local API: an HTTP server in the app that other apps and scripts read
    /// (<see cref="LocalApi.LocalApiServer"/>). Off by default.
    /// </summary>
    public bool LocalApi { get; set; }
    public int LocalApiPort { get; set; } = Bluetti.Core.LocalApi.LocalApiServer.DefaultPort;
    /// <summary>Also answer on the home network, not only on this PC; every request then needs the token.</summary>
    public bool LocalApiLan { get; set; }
    /// <summary>Serve the web page at the API's address, for a phone's browser. Off by default. New in 1.4.</summary>
    public bool LocalApiWebPage { get; set; }
    /// <summary>The API's token, made the first time the API is turned on; shown in Settings.</summary>
    public string? LocalApiToken { get; set; }

    /// <summary>The API's options, or null while it is off or has no token yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Bluetti.Core.LocalApi.ApiOptions? LocalApiOptions =>
        LocalApi && !string.IsNullOrEmpty(LocalApiToken) ? new(LocalApiPort, LocalApiLan, LocalApiToken, LocalApiWebPage) : null;

    /// <summary>
    /// Allow remote control: apps with the API's token and Home Assistant may switch the AC
    /// and DC outputs. Off by default; every switch is written to control.log.
    /// </summary>
    public bool RemoteControl { get; set; }

    /// <summary>Home Assistant over MQTT (<see cref="Mqtt.MqttBridge"/>). Off by default.</summary>
    public bool Mqtt { get; set; }
    public string MqttHost { get; set; } = "";
    public int MqttPort { get; set; } = Bluetti.Core.Mqtt.MqttBridge.DefaultPort;
    public bool MqttTls { get; set; }
    public string? MqttUser { get; set; }
    /// <summary>The broker password, encrypted for the Windows user (<see cref="ProtectedText"/>); never in plain text.</summary>
    public string? MqttPasswordProtected { get; set; }
    /// <summary>This app's random id on the broker, made the first time MQTT is turned on.</summary>
    public string? MqttId { get; set; }

    /// <summary>True while MQTT is on and has a broker and an id.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MqttReady => Mqtt && !string.IsNullOrWhiteSpace(MqttHost) && !string.IsNullOrEmpty(MqttId);

    /// <summary>The chart's span, no longer than the history kept.</summary>
    public double ChartRangeKept => Math.Min(ChartRange, HistoryKeepMinutes * 60.0);

    /// <summary>Where the detached window was put, top-left in physical pixels; null before it was moved.</summary>
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }

    /// <summary>
    /// Battery packs attached to an AC300 or AC500, by the station's serial number: found
    /// by the pack scan over Bluetooth or set by the user, so a Wi-Fi connection,
    /// which cannot scan packs, keeps it.
    /// </summary>
    public Dictionary<string, int> Packs { get; set; } = [];

    /// <summary>Ukrainian build: follow the planned outage schedule of a region's sub-queue.</summary>
    public bool OutagesOn { get; set; }
    /// <summary>
    /// Ukrainian build: the usual-load line on the schedule uses the median of the days' average
    /// loads instead of one average of all the kept history. Off by default.
    /// </summary>
    public bool UsualLoadMedian { get; set; }
    /// <summary>
    /// Ukrainian build: while tomorrow's schedule isn't published, its bar shows the guessed outage hours
    /// from the kept plans. On by default, as before; off leaves the bar empty. New in 1.4.
    /// </summary>
    public bool OutageGuess { get; set; } = true;
    /// <summary>The region, an <see cref="OutageSources.Regions"/> id.</summary>
    public string OutageRegion { get; set; } = OutageSources.DefaultRegion;
    /// <summary>The sub-queue, "1.1" to "6.2" (some operators have more).</summary>
    public string OutageQueue { get; set; } = "1.1";
    /// <summary>
    /// Keep the address picked in Find by address, to look its queue up again once a day
    /// and follow the operator when it moves the house to another queue. Off by default:
    /// then no address is saved, only the region and queue.
    /// </summary>
    public bool KeepOutageAddress { get; set; }
    /// <summary>That address, step by step as the operator's service named it; only while <see cref="KeepOutageAddress"/> is on.</summary>
    public SavedAddress? OutageAddress { get; set; }
    /// <summary>
    /// Read the power station. Off, with planned outages on, the app shows only the
    /// outage timer (outage-only mode): no station is looked for or connected to.
    /// </summary>
    public bool StationOn { get; set; } = true;
    /// <summary>A lightning bolt on the taskbar: in front of the outage timer, or in outage-only mode in place of the battery.</summary>
    public bool OutageIcon { get; set; } = true;
    /// <summary>The bolt in the two colours below (with no bolt, the timer); off, the taskbar's text colour.
    /// Off by default (the user's choice); a value already saved stays.</summary>
    public bool OutageColours { get; set; }
    /// <summary>With the station on: the outage timer in the bolt's colour too. Off by default (the user's choice), so only the bolt has it.</summary>
    public bool OutageTimerColour { get; set; }
    /// <summary>The crossed-out bolt, while the timer counts down to the next outage.</summary>
    public string OutageSoonColour { get; set; } = OutageColour.SoonDefault;
    /// <summary>The plain bolt, while the timer counts down to the power coming back.</summary>
    public string OutageBackColour { get; set; } = OutageColour.BackDefault;
    /// <summary>The schedule's power-on colour, "#RRGGBB"; null for <see cref="OutageColour.OnDefault"/> (#4F9445, from 1.4; the theme's green before).</summary>
    public string? ScheduleOnColour { get; set; }
    /// <summary>The schedule's outage colour; null for <see cref="OutageColour.OffDefault"/> (#595959, from 1.4; the secondary text colour before).</summary>
    public string? ScheduleOffColour { get; set; }
    /// <summary>The schedule's possible-outage colour; null for <see cref="OutageColour.MaybeDefault"/> (#C47300, from 1.4; orange before).</summary>
    public string? ScheduleMaybeColour { get; set; }
    /// <summary>Tomorrow's guessed outage hours; null for <see cref="OutageColour.GuessDefault"/>. New in 1.4.</summary>
    public string? ScheduleGuessColour { get; set; }
    /// <summary>The schedule colours together, with the outage's default filled in.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ScheduleColours ScheduleColours => new(ScheduleOnColour ?? OutageColour.OnDefault, ScheduleOffColour ?? OutageColour.OffDefault,
        ScheduleMaybeColour ?? OutageColour.MaybeDefault, ScheduleGuessColour);
    /// <summary>Outage-only mode is on: planned outages on and the station off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OutageOnly => OutagesOn && !StationOn;

    /// <summary>How the window draws the outage schedule: a 24-hour ring or strips for today and tomorrow.</summary>
    public ScheduleStyle ScheduleStyle { get; set; } = ScheduleStyle.Strips;
    /// <summary>The outage card shows only today's bar, so the window stays small.</summary>
    public bool ScheduleCollapsed { get; set; }

    public int? PacksFor(string? serial) =>
        serial is not null && Packs.TryGetValue(serial, out var n) && n is >= 1 and <= 6 ? n : null;

    public AppSettings WithPacks(string serial, int packs) =>
        this with { Packs = new Dictionary<string, int>(Packs) { [serial] = packs } };

    /// <summary>
    /// Names the user gave stations, by serial number, so one name holds over Bluetooth
    /// and Wi-Fi alike. Kept on this PC; nothing is written to the station.
    /// </summary>
    public Dictionary<string, string> Names { get; set; } = [];

    public string? NameFor(string? serial) =>
        serial is not null && Names is not null && Names.TryGetValue(serial, out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : null;

    /// <summary>Names the station; an empty name goes back to the station's own.</summary>
    public AppSettings WithName(string serial, string? name)
    {
        var names = new Dictionary<string, string>(Names ?? []);
        if (string.IsNullOrWhiteSpace(name)) names.Remove(serial);
        else names[serial] = name.Trim();
        return this with { Names = names };
    }

    public string ToJson() => JsonSerializer.Serialize(this, CoreJson.Default.AppSettings);

    public static AppSettings? FromJson(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize(json, CoreJson.Default.AppSettings);
            // A missing, null or nonsensical range goes back to the defaults.
            if (s is not null && (s.GridRange is null || s.GridRange.Check() is not null)) s = s with { GridRange = new() };
            // An address is kept only while the switch for it is on.
            if (s is not null && !s.KeepOutageAddress && s.OutageAddress is not null) s = s with { OutageAddress = null };
            if (s is not null && OutageSources.Region(s.OutageRegion) is null) s = s with { OutageRegion = OutageSources.DefaultRegion };
            if (s is not null && string.IsNullOrWhiteSpace(s.OutageQueue)) s = s with { OutageQueue = "1.1" };
            // A colour that can't be read goes back to its default.
            if (s is not null && OutageColour.Parse(s.OutageSoonColour) is null) s = s with { OutageSoonColour = OutageColour.SoonDefault };
            if (s is not null && OutageColour.Parse(s.OutageBackColour) is null) s = s with { OutageBackColour = OutageColour.BackDefault };
            if (s is not null && s.ScheduleOnColour is not null && OutageColour.Parse(s.ScheduleOnColour) is null) s = s with { ScheduleOnColour = null };
            if (s is not null && s.ScheduleOffColour is not null && OutageColour.Parse(s.ScheduleOffColour) is null) s = s with { ScheduleOffColour = null };
            if (s is not null && s.ScheduleGuessColour is not null && OutageColour.Parse(s.ScheduleGuessColour) is null) s = s with { ScheduleGuessColour = null };
            if (s is not null && s.ScheduleMaybeColour is not null && OutageColour.Parse(s.ScheduleMaybeColour) is null) s = s with { ScheduleMaybeColour = null };
            // A chart span the window doesn't offer goes back to an hour.
            if (s is not null && !ChartScale.Ranges.Contains(s.ChartRange)) s = s with { ChartRange = 3600 };
            // A save interval Settings doesn't offer goes back to half an hour.
            if (s is not null && !SaveChoices.Contains(s.HistorySaveMinutes)) s = s with { HistorySaveMinutes = 30 };
            if (s is not null && s.HistoryKeepMinutes is not (>= MinKeepMinutes and <= MaxKeepDays * 1440)) s = s with { HistoryKeepMinutes = DefaultKeepMinutes };
            if (s is not null && s.Secrets is null) s = s with { Secrets = [] };
            if (s is not null && s.ChartTopWatts is not (>= ChartScale.MinTop and <= ChartScale.MaxTop)) s = s with { ChartTopWatts = null };
            if (s is not null && s.InverterEfficiency is not (>= MinEfficiency and <= MaxEfficiency)) s = s with { InverterEfficiency = DefaultEfficiency };
            if (s is not null && (s.Models is null || s.Capacities is null)) s = s with { Models = s.Models ?? [], Capacities = s.Capacities ?? [] };
            if (s is not null && s.LearnedEfficiency is not (null or (>= MinEfficiency and <= MaxEfficiency))) s = s with { LearnedEfficiency = null };
            if (s is not null && s.LowBatteryPercent is not (>= MinNoticePercent and < MaxNoticePercent)) s = s with { LowBatteryPercent = DefaultLowBattery };
            if (s is not null && s.OutageSoonMinutes is not (>= MinOutageSoon and <= MaxOutageSoon)) s = s with { OutageSoonMinutes = DefaultOutageSoon };
            if (s is not null && s.ShutdownPercent is not (>= MinNoticePercent and < MaxNoticePercent)) s = s with { ShutdownPercent = DefaultShutdownPercent };
            if (s is not null && s.ChargedPercent is not (> MinNoticePercent and <= MaxNoticePercent)) s = s with { ChargedPercent = 100 };
            if (s is not null && s.MqttPort is not (>= 1 and <= 65535)) s = s with { MqttPort = Bluetti.Core.Mqtt.MqttBridge.DefaultPort };
            if (s is not null && s.LocalApiPort is not (>= Bluetti.Core.LocalApi.LocalApiServer.MinPort and <= 65535)) s = s with { LocalApiPort = Bluetti.Core.LocalApi.LocalApiServer.DefaultPort };
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The saved settings, or the defaults if there are none (or they cannot be read).</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= Files.SettingsPath;
        try
        {
            if (File.Exists(path) && FromJson(File.ReadAllText(path)) is { } s) return s;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save(string? path = null) => Files.WriteAtomic(path ?? Files.SettingsPath, ToJson());
}

/// <summary>An address found by Find by address: its region and the place picked at each step.</summary>
public sealed record SavedAddress(string Region, List<LookupItem> Items)
{
    /// <summary>"Kyiv, Khreshchatyk, 1": the steps' names.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => string.Join(", ", Items.Select(i => i.Name));
}
