// SPDX-License-Identifier: GPL-2.0-or-later
// DJI Power 1000, 1000 V2, 1000 Mini, 2000 and Auro 2000 Elite over BLE.
// Translated from Sources/BluettiCore/DJIDriver.swift.
//
// Ported from zuyan9/ha-dji-power-ble (custom_components/dji_power_ble/device.py,
// duml.py and docs/protocol.md, commit 01a5be9), licensed under the BSD Zero
// Clause License (0BSD). That repository carries no copyright line.
//
// Session: subscribe, then authenticate with command 0x6A (operation 0 returns a
// 4-byte challenge; operation 1 echoes it with the 32-character pair key from the
// DJI Home account). After that the station pushes power reports (0x61) and
// settings reports (0x62) by itself; the driver reads the port switches once and
// acknowledges each settings report as DJI Home does.

namespace Bluetti.Core.Brands;

public sealed class DjiDriver : IStationDriver
{
    /// <summary>Manufacturer (company) ID 0x08AA, little-endian as CoreBluetooth reports it.</summary>
    internal static readonly byte[] CompanyId = [0xAA, 0x08];
    /// <summary>Model codes in the manufacturer data. Other DJI products share the company ID.</summary>
    internal static readonly IReadOnlyDictionary<byte, string> Models = new Dictionary<byte, string>
    {
        [0x91] = "1000", [0x97] = "1000 V2", [0x98] = "1000 Mini", [0x94] = "2000", [0x9E] = "Auro 2000 Elite",
    };
    /// <summary>The original Power 1000 encrypts every payload with a fixed AES-256 key.</summary>
    internal const byte EncryptedModelCode = 0x91;

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.ManufacturerData is { Length: >= 4 } data && data.AsSpan(0, 2).SequenceEqual(CompanyId))
        {
            if (!Models.TryGetValue(data[2], out var model)) return null;
            var info = new Dictionary<string, string>
            {
                ["modelCode"] = data[2].ToString("X2"),
                // Bit 4: bound to a DJI Home account, so a pair key exists.
                ["bound"] = (data[3] & 0x10) != 0 ? "1" : "0",
            };
            if (data.Length >= 11) info["mac"] = string.Join(":", data[5..11].Select(b => b.ToString("X2")));
            return new DetectedStation(Brand.Dji, model, Info: info, Secret: SecretKind.DjiPairKey);
        }
        // Some scanners drop manufacturer data; only this name was seen on hardware.
        if (ad.Name is { } name && name.StartsWith("Power1000Mini-", StringComparison.Ordinal))
            return new DetectedStation(Brand.Dji, "1000 Mini", Secret: SecretKind.DjiPairKey);
        return null;
    }

    /// <summary>
    /// Nominal capacities from DJI's specifications (not in the reference).
    /// The Auro 2000 Elite is left out until its capacity is confirmed.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, double> Capacities = new Dictionary<string, double>
    {
        ["1000"] = 1024, ["1000 V2"] = 1024, ["1000 Mini"] = 1008, ["2000"] = 2048,
    };

    /// <summary>Prefer a002 when both services exist.</summary>
    public static readonly IReadOnlyList<GattLayout> Gatt =
    [
        new("A002", "C305", "C304"),
        new("FFF0", "FFF4", "FFF5"),
    ];

    /// <summary>Declared after the tables it uses, which static fields need.</summary>
    public static readonly DriverInfo Info = new(Brand.Dji, Detect, Capacities, Gatt,
        (station, secret) => new DjiDriver(station, secret));

    enum Phase { Idle, AwaitingChallenge, AwaitingResult, Ready, Failed }

    readonly DetectedStation _station;
    readonly byte[] _pairKey;
    readonly bool _encrypted;
    DjiFrameStream _stream = new();
    ushort _sequence = 0x1000;
    Phase _phase = Phase.Idle;
    int _authAttempts;
    ushort? _authSequence;

    // State kept across partial updates.
    double? _soc;
    byte? _timeType;
    int? _durationMin;
    double? _acIn;
    double? _dcIn;
    double? _acOut;
    double? _dcOut;
    /// <summary>Raw 0x0D value and its rows; null until read or when malformed.</summary>
    byte[]? _switchValue;
    List<DjiDuml.SwitchRow>? _switches;
    /// <summary>Station rules; null while unknown. Some stations send them only in 0x62 reports.</summary>
    List<int>? _rules;
    Reading? _lastReading;

    // A switch request: fresh read of 0x0D/0x0E, then one or more SETs, then a readback.
    (Output Output, bool On)? _pendingSwitch;
    ushort? _switchReadSequence;
    ushort? _setSequence;
    List<byte[]> _queuedSets = [];

    public DjiDriver(DetectedStation station, string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) throw new DriverException(Loc.T("DJI pair key needed"));
        _pairKey = DjiDuml.NormalizePairKey(secret)
            ?? throw new DriverException(Loc.T("The DJI pair key must be exactly 32 hexadecimal characters"));
        _station = station;
        _encrypted = station.Facts.TryGetValue("modelCode", out var code)
            ? byte.TryParse(code, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var b) && b == EncryptedModelCode
            : station.Model == Models[EncryptedModelCode];
    }

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        _stream = new DjiFrameStream();
        _authAttempts = 0;
        return StartBind();
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        foreach (var frame in _stream.Feed(data))
            if (frame.CommandSet == DjiDuml.CommandSet) events.AddRange(Handle(frame, now));
        if (_phase == Phase.Ready && MakeReading(now) is { } reading && !SameValues(reading, _lastReading))
        {
            _lastReading = reading;
            events.Add(new DriverEvent.NewReading(reading));
        }
        return events;
    }

    /// <summary>The station pushes reports by itself; the reference sends no keep-alive.</summary>
    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now) => [];

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        if (_phase != Phase.Ready) throw new DriverException(Loc.T("The station is not connected yet"));
        if (!CanSwitch.Contains(output)) throw new DriverException(Loc.T("This DJI Power station does not offer that switch"));
        // Like the reference, read the switch list and rules fresh before writing.
        _pendingSwitch = (output, on);
        _queuedSets = [];
        var (seq, request) = MakeRequest(DjiDuml.GetCommand, DjiDuml.GetPayload([DjiDuml.PowerSwitchKey, DjiDuml.RulesKey]));
        _switchReadSequence = seq;
        return [request];
    }

    // Frames

    List<DriverEvent> Handle(DjiFrame frame, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        // DJI Home acknowledges every settings report addressed to it.
        if (frame.CommandId == DjiDuml.SettingsCommand && frame.Destination == DjiDuml.AppAddress
            && !frame.IsResponse && (frame.Flags & 0x60) != 0)
            events.Add(SettingsAck(frame));
        if (Decode(frame) is not { } payload) return events;

        switch (frame.CommandId)
        {
            case DjiDuml.AuthCommand when frame.IsResponse && frame.Sequence == _authSequence:
                events.AddRange(HandleAuth(payload));
                break;
            case DjiDuml.ReportCommand:
                Apply(DjiDuml.ParseReport(payload));
                break;
            case DjiDuml.SettingsCommand when !frame.IsResponse:
                ApplyConfig(payload);
                break;
            case DjiDuml.GetCommand when frame.IsResponse:
                ApplyConfig(payload);
                if (frame.Sequence == _switchReadSequence)
                {
                    _switchReadSequence = null;
                    events.AddRange(SendSwitchSets(now));
                }
                break;
            case DjiDuml.SetCommand when frame.IsResponse && frame.Sequence == _setSequence:
                _setSequence = null;
                var accepted = DjiDuml.SetAccepted(payload, [DjiDuml.PowerSwitchKey, DjiDuml.RulesKey]);
                if (accepted && _queuedSets.Count > 0)
                {
                    var next = _queuedSets[0];
                    _queuedSets.RemoveAt(0);
                    var (seq, request) = MakeRequest(DjiDuml.SetCommand, next);
                    _setSequence = seq;
                    events.Add(request);
                }
                else
                {
                    // The ACK only means accepted; read the switches back to show the real state.
                    _queuedSets = [];
                    events.Add(MakeRequest(DjiDuml.GetCommand, DjiDuml.GetPayload([DjiDuml.PowerSwitchKey])).Event);
                }
                break;
        }
        return events;
    }

    /// <summary>The payload in plain text, or null for an encryption this model does not use.</summary>
    byte[]? Decode(DjiFrame frame)
    {
        if (frame.EncryptionType == 0) return frame.Payload;
        if (frame.EncryptionType != DjiDuml.Power1000EncryptionType || !_encrypted) return null;
        try { return DjiDuml.DecryptPower1000(frame.Payload); }
        catch (DriverException) { return null; }
    }

    (ushort Sequence, DriverEvent Event) MakeRequest(byte command, byte[] payload)
    {
        _sequence = unchecked((ushort)(_sequence + 1));
        byte flags = 0x20;
        var body = payload;
        if (_encrypted)
        {
            body = DjiDuml.EncryptPower1000(payload);
            flags |= DjiDuml.Power1000EncryptionType;
        }
        var frame = new DjiFrame(DjiDuml.AppAddress, DjiDuml.StationAddress, _sequence, flags, DjiDuml.CommandSet,
            command, body);
        return (_sequence, new DriverEvent.Send(frame.Encode(), true));
    }

    /// <summary>Reply payload 01 with the report's sequence, addresses reversed.</summary>
    DriverEvent SettingsAck(DjiFrame report)
    {
        byte[] payload = [0x01];
        byte flags = 0x80;
        if (_encrypted)
        {
            payload = DjiDuml.EncryptPower1000(payload);
            flags |= DjiDuml.Power1000EncryptionType;
        }
        var ack = new DjiFrame(report.Destination, report.Source, report.Sequence, flags, report.CommandSet,
            report.CommandId, payload, report.Version);
        return new DriverEvent.Send(ack.Encode(), true);
    }

    // Authentication

    List<DriverEvent> StartBind()
    {
        _authAttempts++;
        _phase = Phase.AwaitingChallenge;
        var (seq, request) = MakeRequest(DjiDuml.AuthCommand, [0x00]);
        _authSequence = seq;
        return [request];
    }

    List<DriverEvent> HandleAuth(byte[] payload)
    {
        var status = payload.Length > 0 ? payload[0].ToString("X2") : "missing";
        switch (_phase)
        {
            case Phase.AwaitingChallenge:
                if (payload.Length < 5 || payload[0] != 0)
                {
                    _phase = Phase.Failed;
                    return [new DriverEvent.Failed($"The DJI Power station did not start pairing (status {status}). "
                        + "Close DJI Home on other devices and try again.")];
                }
                _phase = Phase.AwaitingResult;
                var (seq, request) = MakeRequest(DjiDuml.AuthCommand, [0x01, .. payload[1..5], .. _pairKey, 0x00]);
                _authSequence = seq;
                return [request];
            case Phase.AwaitingResult:
                if (payload.Length > 0 && payload[0] == 0)
                {
                    _phase = Phase.Ready;
                    _authSequence = null;
                    var (_, get) = MakeRequest(DjiDuml.GetCommand, DjiDuml.GetPayload(DjiDuml.InitialConfigKeys));
                    return [new DriverEvent.Ready(), get];
                }
                // Status 03 gets one fresh handshake on the same connection.
                if (payload.Length >= 5 && payload[0] == 3 && _authAttempts < 2) return StartBind();
                _phase = Phase.Failed;
                return [new DriverEvent.Failed($"The DJI Power station rejected the pair key (status {status}). "
                    + "Check the key; if it is right, power-cycle the station.")];
            default:
                return [];
        }
    }

    // State

    void Apply(DjiDuml.Report report)
    {
        if (report.BatteryPercent is { } percent)
        {
            _soc = percent;
            _timeType = report.TimeType;
            _durationMin = report.DurationMin;
        }
        if (report.Ports is not { } ports) return;
        // Group 1 is the AC input port; a report can omit idle ports, which read 0.
        var acInput = ports.Where(p => p.Group == 1).Sum(p => p.InputW);
        _acIn = acInput;
        // Everything else coming in (SDC solar/car, XT60, USB-C) is DC input.
        _dcIn = Math.Max(0, (report.InputW ?? 0) - acInput);
        _acOut = ports.Where(p => p.Group == 2).Sum(p => p.OutputW);
        // USB, SDC, car outlet and XT60 outputs.
        _dcOut = ports.Where(p => p.Group is >= 3 and <= 6).Sum(p => p.OutputW);
    }

    /// <summary>Takes switches and rules from any keyed record that carries them.</summary>
    void ApplyConfig(byte[] payload)
    {
        Dictionary<byte, byte[]> values;
        try { values = DjiDuml.KeyedValues(payload); }
        catch (DriverException) { return; }
        if (values.TryGetValue(DjiDuml.PowerSwitchKey, out var value))
        {
            try
            {
                _switches = DjiDuml.ParsePowerSwitches(value);
                _switchValue = value;
            }
            catch (DriverException)
            {
                _switchValue = null;
                _switches = null;
            }
        }
        // A reply without rules keeps the last ones; a malformed record makes them unknown.
        if (values.TryGetValue(DjiDuml.RulesKey, out var rules))
        {
            try { _rules = DjiDuml.ParseRules(rules); }
            catch (DriverException) { _rules = null; }
        }
    }

    DjiDuml.SwitchRow? AcRow =>
        _switches?.Where(r => r.Type == 2 && r.Seq == 1 && r.Sw is 1 or 2).Cast<DjiDuml.SwitchRow?>().FirstOrDefault();

    /// <summary>
    /// DC rows: car outlets always; USB-A/C only when the station offers them (rule 11).
    /// SDC ports are left alone: they also carry solar and car-charger input.
    /// </summary>
    List<DjiDuml.SwitchRow> DcRows
    {
        get
        {
            var usbOffered = _rules?.Contains(DjiDuml.PortSwitchRule) ?? false;
            return (_switches ?? []).Where(r => r.Sw is 1 or 2 && (r.Type == 7 || (usbOffered && r.Type is 3 or 4))).ToList();
        }
    }

    /// <summary>Writes need known rules: they choose between a full-list and a one-row SET.</summary>
    HashSet<Output> CanSwitch
    {
        get
        {
            var outputs = new HashSet<Output>();
            if (_rules is null) return outputs;
            if (AcRow is not null) outputs.Add(Output.Ac);
            if (DcRows.Count > 0) outputs.Add(Output.Dc);
            return outputs;
        }
    }

    List<DriverEvent> SendSwitchSets(DateTimeOffset now)
    {
        if (_pendingSwitch is not { } pending) return [];
        var (output, on) = pending;
        _pendingSwitch = null;
        if (_switchValue is not { } current || _rules is not { } rules) return [];
        List<DjiDuml.SwitchRow> targets = output == Output.Ac ? AcRow is { } ac ? [ac] : [] : DcRows;
        if (targets.Count == 0) return [];
        var timestamp = (ulong)Math.Max(0, now.ToUnixTimeMilliseconds());
        var fullList = rules.Contains(DjiDuml.FullListRule);
        List<List<DjiDuml.SwitchRow>> groups = fullList ? [targets] : targets.Select(t => new List<DjiDuml.SwitchRow> { t }).ToList();
        var payloads = groups.Select(g => DjiDuml.SwitchSetPayload(current, g, on, fullList, timestamp)).ToList();
        var (seq, request) = MakeRequest(DjiDuml.SetCommand, payloads[0]);
        _setSequence = seq;
        _queuedSets = payloads.Skip(1).ToList();
        return [request];
    }

    Reading? MakeReading(DateTimeOffset now)
    {
        if (_soc is null && _acOut is null && _switches is null) return null;
        var dc = DcRows;
        Eta? eta = null;
        if (_durationMin is { } minutes)
        {
            eta = _timeType switch
            {
                1 => (_soc ?? 0) >= 100 ? new Eta.Charged() : new Eta.ToFull(minutes),
                0 or 2 => new Eta.ToEmpty(minutes),
                _ => null,
            };
        }
        return new Reading
        {
            Brand = Brand.Dji,
            Model = _station.Model,
            Updated = now,
            Soc = _soc,
            AcIn = _acIn,
            DcIn = _dcIn,
            AcOut = _acOut,
            DcOut = _dcOut,
            AcOn = AcRow is { } ac ? ac.Sw == 1 : null,
            DcOn = dc.Count == 0 ? null : dc.Any(r => r.Sw == 1),
            CanSwitch = CanSwitch,
            ReportedEta = eta,
        };
    }

    /// <summary>Same values as the last reading, whatever its time.</summary>
    static bool SameValues(Reading a, Reading? b) =>
        b is not null && a.CanSwitch.SetEquals(b.CanSwitch) && a == b with { Updated = a.Updated, CanSwitch = a.CanSwitch };
}
