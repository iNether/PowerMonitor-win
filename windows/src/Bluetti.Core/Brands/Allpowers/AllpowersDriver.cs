// SPDX-License-Identifier: GPL-2.0-or-later
// ALLPOWERS stations (R600, VOLIX P1800; others read-only).
// Translated from Sources/BluettiCore/AllpowersDriver.swift.
//
// Ported from dedalodaelus/home-assistant-allpowers-ble (docs/protocol.md,
// custom_components/allpowers_ble/protocol/codec.py, model_support.py),
// MIT License, Copyright (c) 2026 dedalodaelus.
// Cross-checked with madninjaskillz/allpowers-ble (src/allpowers_ble/allpowers_ble.py),
// MIT License, Copyright (c) 2023 James Johnston.
//
// No encryption. Frames are
//
//     A5 65 | 3 envelope bytes | length N | command | N payload bytes | XOR
//
// where the XOR of the whole frame is zero. The station pushes status (command 0x01)
// by itself; the request below nudges it. Settings (0x03) carry the hardware revision.

using System.Text.RegularExpressions;

namespace Bluetti.Core.Brands;

public sealed class AllpowersDriver : IStationDriver
{
    /// <summary>
    /// Models whose output command was checked on hardware revision 0.3 (raw 0x03).
    /// Everything else is shown read-only, as the reference does.
    /// </summary>
    internal static readonly IReadOnlySet<string> WritableModels = new HashSet<string> { "R600", "VOLIX P1800" };
    internal const byte VerifiedHardwareRevision = 0x03;

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.Name is not { } raw) return null;
        var name = raw.Trim(' ', '\t').ToUpperInvariant();
        if (ModelName(name) is not { } model) return null;
        return new DetectedStation(Brand.Allpowers, model, Info: new Dictionary<string, string> { ["name"] = raw });
    }

    /// <summary>
    /// Model from an upper-cased advertised name, null if it is not an ALLPOWERS
    /// station we can read. Names may end in a version ("V2") and a 4-hex-digit id.
    /// </summary>
    internal static string? ModelName(string name)
    {
        const string tail = @"(?:\s+V\d+(?:\.\d+)*)?(?:\s+[A-F0-9]{4})?$";
        if (Matches(name, @"^(?:(?:ALLPOWERS|AP)\s+)?R600" + tail)) return "R600";
        if (Matches(name, @"^VOLIX\s+P1800" + tail)) return "VOLIX P1800";
        if (Matches(name, @"^AP\s+R1500\s+LITE" + tail)) return "R1500 Lite";
        if (FirstGroup(name, @"^AP\s+(S\d{3,4})" + tail) is { } s)
            // The S500 and S700 V2 speak another protocol (reference: rejected).
            return s is "S500" or "S700" ? null : s;
        // Other "AP R…" names: same family by name, never verified; read-only.
        if (FirstGroup(name, @"^AP\s+(R\d{3,4})\b") is { } r) return r;
        // A generic "ALLPOWERS…" name says nothing about the model. The reference also
        // takes any device with service FFF0, but that UUID is used by countless
        // unrelated gadgets, so a scan here would list them all; it is left out.
        if (name.StartsWith("ALLPOWERS", StringComparison.Ordinal)) return "Power station";
        return null;
    }

    static bool Matches(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.CultureInvariant);

    static string? FirstGroup(string s, string pattern)
    {
        var m = Regex.Match(s, pattern, RegexOptions.CultureInvariant);
        return m.Success && m.Groups[1].Success ? m.Groups[1].Value : null;
    }

    /// <summary>Makers' ratings, for the models whose capacity is certain.</summary>
    public static readonly IReadOnlyDictionary<string, double> Capacities = new Dictionary<string, double> { ["R600"] = 299, ["S300"] = 288 };

    public static readonly IReadOnlyList<GattLayout> Gatt = [new("FFF0", "FFF1", "FFF2")];

    public static readonly DriverInfo Info = new(Brand.Allpowers, Detect, Capacities, Gatt, (s, secret) => new AllpowersDriver(s, secret));

    // Commands

    /// <summary>
    /// The status request exactly as captured from the vendor app (it is not a
    /// well-formed frame by the rules above, and is sent as is).
    /// </summary>
    internal static readonly byte[] StatusRequest = [0xA5, 0x65, 0xB1, 0x00, 0x01, 0x06, 0x01, 0, 0, 0, 0, 0];
    /// <summary>The reference asks every 20 s by default (10 s at the least).</summary>
    internal static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(20);

    // Output command flags. Note light is 0x20 here but 0x10 in status.
    internal const byte OutputDc = 0x01;
    internal const byte OutputAc = 0x02;
    internal const byte OutputLight = 0x20;

    /// <summary><c>A5 65 00 B1 01 01 00 &lt;flags&gt; &lt;xor&gt;</c>: sets DC, AC and light at once.</summary>
    internal static byte[] OutputCommand(bool dc, bool ac, bool light)
    {
        byte flags = 0;
        if (dc) flags |= OutputDc;
        if (ac) flags |= OutputAc;
        if (light) flags |= OutputLight;
        return WithXor([0xA5, 0x65, 0x00, 0xB1, 0x01, 0x01, 0x00, flags]);
    }

    internal static byte[] WithXor(byte[] body) => [.. body, body.Aggregate((byte)0, (a, b) => (byte)(a ^ b))];

    // State

    readonly DetectedStation station;
    AllpowersFrameAssembler assembler = new();
    DateTimeOffset? lastRequest;
    AllpowersStatus? status;
    byte? hardwareRevision;

    public AllpowersDriver(DetectedStation station, string? secret)
    {
        this.station = station;
    }

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        assembler = new AllpowersFrameAssembler();
        status = null;
        hardwareRevision = null; // must come from this session's settings
        lastRequest = now;
        return [new DriverEvent.Ready(), new DriverEvent.Send(StatusRequest, true)];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        foreach (var packet in assembler.Feed(data, now))
        {
            switch (packet)
            {
                case AllpowersPacket.Status(var s):
                    status = s;
                    events.Add(new DriverEvent.NewReading(ReadingAt(now)));
                    break;
                case AllpowersPacket.Settings(var s):
                    hardwareRevision = s.HardwareRevision;
                    // The switches may have become usable.
                    if (status is not null) events.Add(new DriverEvent.NewReading(ReadingAt(now)));
                    break;
            }
        }
        return events;
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (lastRequest is { } last && now - last < StatusInterval) return [];
        lastRequest = now;
        return [new DriverEvent.Send(StatusRequest, true)];
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        if (status is not { } s) throw new DriverException("No status from the station yet.");
        if (!CanSwitch)
            throw new DriverException("Switching is only enabled for the ALLPOWERS R600 and VOLIX P1800 "
                                      + "(hardware 0.3) whose commands have been checked.");
        var dc = output == Output.Dc ? on : s.DcOn;
        var ac = output == Output.Ac ? on : s.AcOn;
        // One command sets all outputs, so the others are sent as they are now.
        if (dc == s.DcOn && ac == s.AcOn) return [];
        lastRequest = now;
        return [new DriverEvent.Send(OutputCommand(dc, ac, s.LightOn), true), new DriverEvent.Send(StatusRequest, true)];
    }

    /// <summary>
    /// Writes only for a verified model and revision, and only when the status has
    /// no flag bits we do not know: the command rewrites every flag, so unknown ones
    /// could not be kept.
    /// </summary>
    bool CanSwitch =>
        WritableModels.Contains(station.Model) && hardwareRevision == VerifiedHardwareRevision
        && status is { } s && (s.Flags & ~AllpowersStatus.KnownFlags) == 0;

    Reading ReadingAt(DateTimeOffset now)
    {
        var canSwitch = CanSwitch ? new HashSet<Output> { Output.Ac, Output.Dc } : [];
        if (status is not { } s)
            return new Reading { Model = station.Model, Updated = now, CanSwitch = canSwitch, Brand = Brand.Allpowers };
        // The station reports only total input and total output. Input is shown as AC
        // (wall charging is the usual case); output goes to whichever side is on, and
        // to AC when both are, since the side cannot be told apart.
        double input = s.InputWatts, output = s.OutputWatts;
        // "Remaining time" is battery time left; it is only trusted while discharging.
        Eta? eta = null;
        if (s.Battery >= 100 && input > 0 && input >= output) eta = new Eta.Charged();
        else if (output > input && s.RemainingMinutes is >= 1 and <= 5940) eta = new Eta.ToEmpty(s.RemainingMinutes);
        return new Reading
        {
            Model = station.Model,
            Updated = now,
            CanSwitch = canSwitch,
            Brand = Brand.Allpowers,
            Soc = s.Battery,
            AcOn = s.AcOn,
            DcOn = s.DcOn,
            AcIn = input,
            AcOut = s.AcOn ? output : 0,
            DcOut = s.AcOn ? (s.DcOn ? null : 0) : output,
            ReportedEta = eta,
        };
    }
}

// Packets

/// <summary>Payload: flags, battery %, input W (BE16), output W (BE16), minutes (BE16).</summary>
internal sealed record AllpowersStatus(byte Flags, int Battery, int InputWatts, int OutputWatts, int RemainingMinutes)
{
    public const byte DcMask = 0x01;
    public const byte AcMask = 0x02;
    public const byte LightMask = 0x10;
    public const byte KnownFlags = DcMask | AcMask | LightMask;

    public bool DcOn => (Flags & DcMask) != 0;
    public bool AcOn => (Flags & AcMask) != 0;
    public bool LightOn => (Flags & LightMask) != 0;

    public static AllpowersStatus? From(ReadOnlySpan<byte> p)
    {
        if (p.Length < 8 || p[1] > 100) return null;
        return new AllpowersStatus(p[0], p[1], p[2] << 8 | p[3], p[4] << 8 | p[5], p[6] << 8 | p[7]);
    }
}

/// <summary>Payload: flags, ECO timeout h, 2 reserved, hardware version, firmware version.</summary>
internal sealed record AllpowersSettings(byte Flags, byte EcoHours, byte HardwareRevision, byte Firmware)
{
    public static AllpowersSettings? From(ReadOnlySpan<byte> p) =>
        p.Length < 6 ? null : new AllpowersSettings(p[0], p[1], p[4], p[5]);
}

internal abstract record AllpowersPacket
{
    public sealed record Status(AllpowersStatus Value) : AllpowersPacket;
    public sealed record Settings(AllpowersSettings Value) : AllpowersPacket;
    public sealed record Other(byte Command) : AllpowersPacket;

    public const int MaxPayload = 128;

    /// <summary>Decodes one complete frame; null if the checksum or payload is wrong.</summary>
    public static AllpowersPacket? Decode(byte[] frame)
    {
        if (frame.Length < 8 || frame[0] != 0xA5 || frame[1] != 0x65 || frame.Length != 8 + frame[5]
            || frame.Aggregate((byte)0, (a, b) => (byte)(a ^ b)) != 0) return null;
        var payload = frame.AsSpan(7, frame.Length - 8);
        return frame[6] switch
        {
            0x01 => AllpowersStatus.From(payload) is { } s ? new Status(s) : null,
            0x03 => AllpowersSettings.From(payload) is { } s ? new Settings(s) : null,
            _ => new Other(frame[6]),
        };
    }
}

/// <summary>
/// Rebuilds frames from notifications: split frames, several in one, leading noise.
/// The reference's look-ahead recovery is simplified to dropping a partial frame that
/// has waited more than two seconds, as the FOSSiBOT driver does.
/// </summary>
internal sealed class AllpowersFrameAssembler
{
    static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(2);
    const int MaxBuffer = 4096;
    readonly List<byte> buffer = [];
    DateTimeOffset? lastFeed;

    internal IReadOnlyList<byte> Buffer => buffer;

    public List<AllpowersPacket> Feed(byte[] data, DateTimeOffset now)
    {
        if (lastFeed is { } last && buffer.Count > 0 && now - last > StaleAfter) buffer.Clear();
        lastFeed = now;
        buffer.AddRange(data);
        if (buffer.Count > MaxBuffer) buffer.RemoveRange(0, buffer.Count - MaxBuffer);
        var packets = new List<AllpowersPacket>();
        while (true)
        {
            if (HeaderIndex() is not { } start)
            {
                // Keep a trailing A5: it may be the start of the next header.
                var keep = buffer.Count > 0 && buffer[^1] == 0xA5;
                buffer.Clear();
                if (keep) buffer.Add(0xA5);
                break;
            }
            buffer.RemoveRange(0, start);
            if (buffer.Count < 7) break;
            var length = buffer[5];
            if (length > AllpowersPacket.MaxPayload)
            {
                buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count < 8 + length) break;
            if (AllpowersPacket.Decode(buffer.GetRange(0, 8 + length).ToArray()) is { } packet)
            {
                buffer.RemoveRange(0, 8 + length);
                packets.Add(packet);
            }
            else
            {
                buffer.RemoveAt(0); // bad candidate; look for the next header
            }
        }
        return packets;
    }

    int? HeaderIndex()
    {
        for (var i = 0; i + 1 < buffer.Count; i++)
            if (buffer[i] == 0xA5 && buffer[i + 1] == 0x65) return i;
        return null;
    }
}
