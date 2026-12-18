// SPDX-License-Identifier: GPL-2.0-or-later
// FOSSiBOT, SYDPOWER, AFERIY and ABOK stations (the BrightEMS / Sydpower "V0" platform).
// Translated from Sources/BluettiCore/FossibotDriver.swift.
//
// Ported from aogden24-byte/brightems_ble (custom_components/brightems_ble/protocol.py),
// MIT License, Copyright (c) 2026 aogden24-byte.
// Register meanings cross-checked against Ylianst/ESP-FBot (components/fbot/fbot.h, fbot.cpp;
// Apache-2.0; only facts were compared, no code was taken from it) and iamslan/ha-fossibot
// (docs/PROTOCOL_AUDIT.md, sydpower/registers.py, switch.py; MIT License, Copyright (c) 2025 iamslan).
//
// The protocol is plain Modbus RTU over BLE, no encryption and no pairing:
//
//     read     11 03|04 00 00 00 50 CRC          80 holding (settings) | input (live) registers
//     answer   11 03|04 00 00 00 50 <160 bytes> CRC   (unlike real Modbus, start and count are echoed)
//     write    11 06 RR RR VV VV CRC             echoed back unchanged
//     refused  11 83|84|86 EE CRC                Modbus exception
//
// The CRC is CRC-16/MODBUS sent HIGH byte first (Bluetti sends it low byte first).

namespace Bluetti.Core.Brands;

public sealed class FossibotDriver : IStationDriver
{
    /// <summary>
    /// Advertised name prefixes, from brightems_ble's manifest. Most units advertise
    /// "POWER-XXXX" (last four hex digits of an internal id), which says nothing about
    /// the brand or model. VEVOR is left out on purpose: it names many unrelated products.
    /// </summary>
    internal static readonly string[] NamePrefixes = ["FOSSIBOT", "AFERIY", "FOSS_", "ABOK", "INDIEN", "SOLARPLAY"];

    public static DetectedStation? Detect(Advertisement ad)
    {
        var raw = ad.Name?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        var name = raw.ToUpperInvariant();
        if (name.StartsWith("POWER-", StringComparison.Ordinal))
        {
            // Exactly four hex digits, so "POWER-BANK" and friends are not taken.
            var suffix = name["POWER-".Length..];
            if (suffix.Length != 4 || !suffix.All(Uri.IsHexDigit)) return null;
            return new DetectedStation(Brand.Fossibot, raw, Info: new Dictionary<string, string> { ["name"] = raw });
        }
        var maker = NamePrefixes.FirstOrDefault(p => name.StartsWith(p, StringComparison.Ordinal));
        if (maker is null) return null;
        // "FOSS_..." is the F1800, which uses the FFFF layout (untested upstream).
        var info = new Dictionary<string, string> { ["name"] = raw, ["maker"] = maker == "FOSS_" ? "FOSSIBOT" : maker };
        return new DetectedStation(Brand.Fossibot, ModelName(name) ?? raw, Info: info);
    }

    /// <summary>
    /// Finds a marketing model ("F2400", "F3600 Pro", "N052", "P310", "Ark3600") in an
    /// upper-cased advertised name, if the name carries one at all.
    /// </summary>
    internal static string? ModelName(string name)
    {
        var tokens = SplitTokens(name);
        for (var i = 0; i < tokens.Count; i++)
        {
            var core = tokens[i];
            var pro = i + 1 < tokens.Count && tokens[i + 1] == "PRO";
            if (core.EndsWith("PRO", StringComparison.Ordinal) && core.Length > 3)
            {
                core = core[..^3];
                pro = true;
            }
            if (core.Length > 0 && "FNP".Contains(core[0]) && core.Length - 1 is >= 3 and <= 4
                && core[1..].All(char.IsNumber))
                return core + (pro ? " Pro" : "");
            if (core.StartsWith("ARK", StringComparison.Ordinal) && core.Length > 3 && core[3..].All(char.IsNumber))
                return "Ark" + core[3..];
        }
        return null;
    }

    static List<string> SplitTokens(string name)
    {
        var tokens = new List<string>();
        var start = -1;
        for (var i = 0; i <= name.Length; i++)
        {
            var word = i < name.Length && (char.IsLetter(name[i]) || char.IsNumber(name[i]));
            if (word && start < 0) start = i;
            else if (!word && start >= 0)
            {
                tokens.Add(name[start..i]);
                start = -1;
            }
        }
        return tokens;
    }

    /// <summary>
    /// Rated battery capacity in Wh. The P310's registers (holding 40/41) give 3840 Wh,
    /// the rest are the makers' ratings.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, double> Capacities = new Dictionary<string, double>
    {
        ["F2400"] = 2048, ["F3600 Pro"] = 3840, ["F1800"] = 1024,
        ["N052"] = 2048, ["N066"] = 3840,
        ["P210"] = 2048, ["P310"] = 3840,
    };

    /// <summary>
    /// The first layout is used by AFERIY P210/P310, FOSSiBOT F2400/F3600 Pro and ABOK;
    /// the others were reported on newer or smaller models (brightems_ble GATT_LAYOUTS).
    /// </summary>
    public static readonly IReadOnlyList<GattLayout> Gatt =
    [
        new("A002", "C305", "C304"),
        new("FFF0", "FFF1", "FFF2"),
        new("FFFF", "FF02", "FF01"),
    ];

    /// <summary>Declared after the tables it uses, which static fields need.</summary>
    public static readonly DriverInfo Info = new(Brand.Fossibot, Detect, Capacities, Gatt,
        (station, secret) => new FossibotDriver(station, secret));

    // Registers

    internal const byte Address = 0x11;
    internal const byte ReadHolding = 0x03;
    internal const byte ReadInput = 0x04;
    internal const byte WriteSingle = 0x06;
    internal const int RegisterCount = 80;

    /// <summary>Holding registers that switch outputs; 1 = on, 0 = off.</summary>
    internal const ushort UsbRegister = 24;
    internal const ushort DcRegister = 25;
    internal const ushort AcRegister = 26;

    /// <summary>How long a request may go unanswered before the next one is sent.</summary>
    internal static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(5);
    /// <summary>Unanswered reads on a fresh connection before we tell the user.</summary>
    internal const int MaxMissedReads = 3;

    // State

    readonly DetectedStation _station;
    FossibotFrameAssembler _assembler = new();
    /// <summary>
    /// Requests waiting to be sent. The station answers one request at a time, so
    /// writes and reads are queued and sent after the previous reply (or a timeout).
    /// </summary>
    readonly List<byte[]> _queue = [];
    (byte Function, DateTimeOffset SentAt)? _inFlight;
    int _missedReads;
    bool _gotData;
    bool _failed;

    /// <summary>Last live data; switch states are kept apart so a write echo can update them.</summary>
    FossibotLiveData? _live;
    bool? _acOn;
    bool? _dc12On;
    bool? _usbOn;

    public FossibotDriver(DetectedStation station, string? secret)
    {
        _station = station;
    }

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        _assembler = new FossibotFrameAssembler();
        _queue.Clear();
        _queue.Add(ReadRequest(ReadInput));
        _inFlight = null;
        return [new DriverEvent.Ready(), .. SendNext(now)];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        foreach (var frame in _assembler.Feed(data, now))
        {
            if (_inFlight is { } f && f.Function == frame.Function)
            {
                _inFlight = null;
                _missedReads = 0;
            }
            switch (frame)
            {
                case FossibotFrame.Registers { Function: ReadInput } regs:
                    var live = new FossibotLiveData(regs.Values);
                    _live = live;
                    _acOn = live.AcOn;
                    _dc12On = live.Dc12On;
                    _usbOn = live.UsbOn;
                    _gotData = true;
                    events.Add(new DriverEvent.NewReading(MakeReading(now)));
                    break;
                case FossibotFrame.Write write:
                    // The echo means the station took the write; show it at once,
                    // the next input read confirms it.
                    switch (write.Register)
                    {
                        case AcRegister: _acOn = write.Value == 1; break;
                        case DcRegister: _dc12On = write.Value == 1; break;
                        case UsbRegister: _usbOn = write.Value == 1; break;
                    }
                    if (_live is not null) events.Add(new DriverEvent.NewReading(MakeReading(now)));
                    break;
                default:
                    // Holding registers are not needed for the menu. A refused write
                    // changes nothing; the next input read shows the real state.
                    break;
            }
        }
        if (_inFlight is null) events.AddRange(SendNext(now));
        return events;
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (_inFlight is { } f)
        {
            if (now - f.SentAt < ResponseTimeout) return [];
            _inFlight = null;
            if (f.Function == ReadInput)
            {
                _missedReads++;
                if (!_gotData && _missedReads >= MaxMissedReads && !_failed)
                {
                    _failed = true;
                    return [new DriverEvent.Failed("The station does not answer. Close the BrightEMS app (the station "
                        + "takes one Bluetooth connection at a time) and try again. Newer models "
                        + "such as the FOSSiBOT F7200 use another protocol and are not supported.")];
                }
            }
        }
        var read = ReadRequest(ReadInput);
        if (!_queue.Any(q => q.AsSpan().SequenceEqual(read))) _queue.Add(read);
        return SendNext(now);
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        // Some firmware (seen on the F2400 by iamslan/ha-fossibot) treats any write to
        // these registers as a toggle, whatever the value. So write only the registers
        // whose known state differs from the target; with no reading yet, write anyway.
        (ushort Register, bool? State)[] targets = output == Output.Ac
            ? [(AcRegister, _acOn)]
            // The menu's DC switch means "12 V and USB": the station has separate
            // switches for them, so both are set together.
            : [(DcRegister, _dc12On), (UsbRegister, _usbOn)];
        var writes = targets.Where(t => t.State != on).Select(t => WriteRequest(t.Register, (ushort)(on ? 1 : 0))).ToList();
        if (writes.Count == 0) return [];
        // A newer command for the same register replaces one still waiting.
        var registers = writes.Select(RegisterOf).ToHashSet();
        _queue.RemoveAll(frame => frame[1] == WriteSingle && registers.Contains(RegisterOf(frame)));
        _queue.AddRange(writes);
        var read = ReadRequest(ReadInput);
        _queue.RemoveAll(q => q.AsSpan().SequenceEqual(read));
        _queue.Add(read); // refresh right after the writes
        return _inFlight is null ? SendNext(now) : [];
    }

    static int RegisterOf(byte[] frame) => frame[2] << 8 | frame[3];

    List<DriverEvent> SendNext(DateTimeOffset now)
    {
        if (_inFlight is not null || _queue.Count == 0) return [];
        var frame = _queue[0];
        _queue.RemoveAt(0);
        _inFlight = (frame[1], now);
        // ESP-FBot writes without response, and that works on real stations.
        return [new DriverEvent.Send(frame, false)];
    }

    Reading MakeReading(DateTimeOffset now)
    {
        var r = new Reading
        {
            Brand = Brand.Fossibot,
            Model = _station.Model,
            Updated = now,
            CanSwitch = new HashSet<Output> { Output.Ac, Output.Dc },
            AcOn = _acOn,
            DcOn = _dc12On is { } dc12 ? dc12 || (_usbOn ?? false) : _usbOn,
        };
        if (_live is not { } d) return r;
        return r with
        {
            Soc = d.Soc,
            AcIn = d.AcChargePower + d.BypassPower,
            DcIn = d.DcInputPower + d.UsbCInputPower,
            AcOut = d.AcOutputPower,
            DcOut = d.PortOutputPower,
            GridVoltage = d.GridPresent ? Reading.PlausibleVoltage(d.GridVoltage) : 0,
            AcMode = _acOn == true ? d.GridPresent ? "Grid passthrough" : "Inverter (from battery)" : null,
            ReportedEta = d.Eta,
        };
    }

    // Frames

    /// <summary><c>11 fc 00 00 00 50 CRC</c>: read all 80 registers of one kind.</summary>
    internal static byte[] ReadRequest(byte function) => WithCrc([Address, function, 0, 0, 0, RegisterCount]);

    /// <summary><c>11 06 RR RR VV VV CRC</c>: write one holding register.</summary>
    internal static byte[] WriteRequest(ushort register, ushort value) =>
        WithCrc([Address, WriteSingle, (byte)(register >> 8), (byte)(register & 0xFF), (byte)(value >> 8), (byte)(value & 0xFF)]);

    /// <summary>The body with its CRC-16/MODBUS appended high byte first.</summary>
    internal static byte[] WithCrc(byte[] body)
    {
        var crc = Crc.Crc16(body);
        return [.. body, (byte)(crc >> 8), (byte)(crc & 0xFF)];
    }
}
