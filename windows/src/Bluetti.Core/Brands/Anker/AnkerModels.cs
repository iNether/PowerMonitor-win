// SPDX-License-Identifier: GPL-2.0-or-later
// Anker SOLIX power station models: how to recognise them, their telemetry
// tags and their output commands.
// Translated from Sources/BluettiCore/AnkerModels.swift.
//
// FF09 models ported from flip-dots/SolixBLE (https://github.com/flip-dots/SolixBLE),
// MIT License, Copyright (c) 2026 Harvey Lelliott — SolixBLE/factory.py and
// devices/{c300,c300dc,c800,c1000,c1000g2,f2000,f2600,f3800}.py.
// 757 / F1200 ported from northmendo/anker-solix-ble
// (https://github.com/northmendo/anker-solix-ble), MIT License,
// Copyright (c) 2026 northmendo — anker_ble/protocol.py and docs/PROTOCOL.md.

namespace Bluetti.Core.Brands;

enum AnkerModel
{
    C300, C300Dc, C800, C1000, C1000Gen2, F2000, F2600, F3800,
    /// <summary>757 PowerHouse and its rebrand, the SOLIX F1200: plain protocol, no handshake.</summary>
    PowerHouse757, F1200,
}

static class AnkerModels
{
    public static readonly IReadOnlyList<AnkerModel> All = Enum.GetValues<AnkerModel>();

    /// <summary>The model name shown to the user and kept in <see cref="DetectedStation.Model"/>.</summary>
    public static string Name(this AnkerModel m) => m switch
    {
        AnkerModel.C300 => "C300",
        AnkerModel.C300Dc => "C300 DC",
        AnkerModel.C800 => "C800",
        AnkerModel.C1000 => "C1000",
        AnkerModel.C1000Gen2 => "C1000 Gen 2",
        AnkerModel.F2000 => "F2000",
        AnkerModel.F2600 => "F2600",
        AnkerModel.F3800 => "F3800",
        AnkerModel.PowerHouse757 => "757",
        _ => "F1200",
    };

    /// <summary>The model with this <see cref="Name"/>, or null.</summary>
    public static AnkerModel? Parse(string name) => All.Where(m => m.Name() == name).Select(m => (AnkerModel?)m).FirstOrDefault();

    /// <summary>Usable capacity in Wh (manufacturer figures; expansion batteries not counted).</summary>
    public static double Capacity(this AnkerModel m) => m switch
    {
        AnkerModel.C300 or AnkerModel.C300Dc => 288,
        AnkerModel.C800 => 768,
        AnkerModel.C1000 => 1056,
        AnkerModel.C1000Gen2 => 1024,
        AnkerModel.F2000 => 2048,
        AnkerModel.F2600 => 2560,
        AnkerModel.F3800 => 3840,
        _ => 1229,
    };

    public static bool UsesPlainProtocol(this AnkerModel m) => m is AnkerModel.PowerHouse757 or AnkerModel.F1200;

    /// <summary>
    /// Message types that carry telemetry. 0x300 counts on every model;
    /// 0x840 is the reply to the status request (cmd 4040).
    /// </summary>
    public static IReadOnlySet<ushort> TelemetryTypes(this AnkerModel m) => m == AnkerModel.C1000Gen2
        ? new HashSet<ushort> { 0x300, 0x421, 0x900 }
        : new HashSet<ushort> { 0x300, 0x402, 0x405, 0x840 };

    /// <summary>Models that answer the status request 4040 with full telemetry ("polled status updates").</summary>
    public static bool PollsStatus(this AnkerModel m) =>
        m is AnkerModel.C300 or AnkerModel.C800 or AnkerModel.C1000 or AnkerModel.F2000 or AnkerModel.F2600;

    /// <summary>
    /// Sent once after authorisation: the C1000 Gen 2 streams nothing until 4100,
    /// the F3800 subscribes with 4040.
    /// </summary>
    public static ushort? SubscribeType(this AnkerModel m) => m switch
    {
        AnkerModel.C1000Gen2 => 0x100,
        AnkerModel.F3800 => 0x040,
        _ => null,
    };

    /// <summary>Session message type of each output switch.</summary>
    public static IReadOnlyDictionary<Output, ushort> OutputTypes(this AnkerModel m) => m switch
    {
        AnkerModel.C300Dc => new Dictionary<Output, ushort> { [Output.Dc] = 0x04B },
        AnkerModel.C1000Gen2 => new Dictionary<Output, ushort> { [Output.Ac] = 0x101, [Output.Dc] = 0x102 },
        AnkerModel.PowerHouse757 or AnkerModel.F1200 => new Dictionary<Output, ushort> { [Output.Ac] = 0x86, [Output.Dc] = 0x87 },
        _ => new Dictionary<Output, ushort> { [Output.Ac] = 0x04A, [Output.Dc] = 0x04B },
    };

    // Recognition

    /// <summary>Advertised product_type to model (factory.py; power stations only).</summary>
    public static readonly IReadOnlyDictionary<ushort, AnkerModel> ByProductType = new Dictionary<ushort, AnkerModel>
    {
        [0xB118] = AnkerModel.C1000Gen2, [0xB119] = AnkerModel.C1000Gen2, // A1763, A1765
        [0xB106] = AnkerModel.F3800, [0xB112] = AnkerModel.F3800,         // A1790, A1790P
        [0xB103] = AnkerModel.C800,                                       // A1753 / A1754 / A1755
    };

    /// <summary>Part numbers seen in Prime-style names (A1761_ABCD), from the model docstrings.</summary>
    public static readonly IReadOnlyDictionary<string, AnkerModel> ByPartNumber = new Dictionary<string, AnkerModel>
    {
        ["A1722"] = AnkerModel.C300, ["A1728"] = AnkerModel.C300Dc, ["A1753"] = AnkerModel.C800,
        ["A1754"] = AnkerModel.C800, ["A1755"] = AnkerModel.C800, ["A1761"] = AnkerModel.C1000,
        ["A1763"] = AnkerModel.C1000Gen2, ["A1765"] = AnkerModel.C1000Gen2, ["A1780"] = AnkerModel.F2000,
        ["A1781"] = AnkerModel.F2600, ["A1790"] = AnkerModel.F3800, ["A1790P"] = AnkerModel.F3800,
    };

    static readonly (string Text, AnkerModel Model)[] NameOrder =
    [
        ("C1000", AnkerModel.C1000), ("C300", AnkerModel.C300), ("C800", AnkerModel.C800), ("F3800", AnkerModel.F3800),
        ("F2600", AnkerModel.F2600), ("F2000", AnkerModel.F2000), ("767", AnkerModel.F2000),
    ];

    /// <summary>Model from an advertised name such as "Anker SOLIX C1000" or "SOLIX C1000X Gen 2".</summary>
    public static AnkerModel? FromName(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Split('_', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } part
            && ByPartNumber.TryGetValue(part, out var byPart)) return byPart;
        if (n.Contains("C1000") && (n.Contains("GEN 2") || n.Contains("GEN2") || n.Contains("PLUS"))) return AnkerModel.C1000Gen2;
        if (n.Contains("C300") && n.Contains("DC")) return AnkerModel.C300Dc;
        foreach (var (text, model) in NameOrder)
            if (n.Contains(text)) return model;
        return null;
    }

    // Telemetry

    /// <summary>The reading for this model from merged telemetry tags (FF09 models).</summary>
    public static Reading ToReading(this AnkerModel m, AnkerTags t, DateTimeOffset now)
    {
        double? soc = null, acIn = null, acOut = null, dcIn = null, dcOut = null;
        bool? acOn = null, dcOn = null;
        long? time = null;      // tenths of an hour to full or empty
        long? charging = null;  // 0 idle, 1 discharging, 2 charging
        switch (m)
        {
            case AnkerModel.C300:
                soc = t.Number(0xBB);
                acIn = t.Number(0xA5);
                acOut = t.Number(0xA6);
                dcIn = t.Number(0xAC);
                dcOut = t.Sum([0xA7, 0xA8, 0xA9, 0xAA, 0xAB]);
                acOn = t.Port(0xB7);
                dcOn = t.Port(0xC1);
                time = t.Int(0xA4);
                charging = t.Int(0xBA);
                break;
            case AnkerModel.C300Dc:
                soc = t.Number(0xB7);
                dcIn = t.Number(0xAB);
                dcOut = t.Sum([0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA]);
                dcOn = t.Port(0xBF);
                time = t.Int(0xA3);
                charging = t.Int(0xB6);
                break;
            case AnkerModel.C800:
                soc = t.Number(0xC1);
                acIn = t.Number(0xA5);
                acOut = t.Number(0xA6);
                dcIn = t.Number(0xAE);
                dcOut = t.Sum([0xA7, 0xA8, 0xA9, 0xAA]);
                acOn = t.Port(0xBB);
                time = t.Int(0xA4);
                break;
            case AnkerModel.C1000:
                soc = t.Number(0xC1);
                acIn = t.Number(0xA5);
                acOut = t.Number(0xA6);
                dcIn = t.Number(0xAE);
                // USB ports plus the 12 V port's power (b2 after its status byte).
                dcOut = t.Sum([0xA7, 0xA8, 0xA9, 0xAA], extra: t.Number(0xB2, from: 2));
                acOn = t.Port(0xBB);
                dcOn = t.Port(0xB2, from: 1, to: 2);
                time = t.Int(0xA4);
                break;
            case AnkerModel.C1000Gen2:
                // Each port is 04 <status> <watts LE>.
                soc = t.Number(0xA5, from: 3, to: 4);
                acIn = t.Number(0xA6, from: 3, to: 5);
                acOut = t.Number(0xA7, from: 2, to: 4);
                dcIn = t.Number(0xA8, from: 2);
                var ports = new byte[] { 0xAA, 0xAB, 0xAC, 0xAE, 0xB2 }
                    .Select(p => t.Number(p, from: 2)).OfType<double>().ToList();
                dcOut = ports.Count == 0 ? null : ports.Sum();
                acOn = t.Port(0xA7, from: 1, to: 2);
                dcOn = t.Port(0xB2, from: 1, to: 2);
                break;
            case AnkerModel.F2000 or AnkerModel.F2600:
                // F2600 readings confirmed on hardware: a5 is AC wall input, a6 AC
                // sockets, af/b0 the totals. The F2000 map was never fully tested and
                // names these keys differently; we follow the F2600's (it subclasses F2000).
                soc = t.Number(0xC1);
                acIn = t.Number(0xA5);
                acOut = t.Number(0xA6);
                dcIn = t.Number(0xAE);
                dcOut = t.Sum([0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD]);
                if (m == AnkerModel.F2600)
                {
                    acOn = t.Port(0xBB);
                    dcOn = t.Port(0xCB);
                    charging = t.Int(0xBC);
                }
                time = t.Int(0xA4);
                break;
            case AnkerModel.F3800:
                soc = t.Number(0xAD);
                acIn = t.Number(0xA5);
                acOut = t.Number(0xA6);
                dcIn = t.Number(0xAE);
                dcOut = t.Sum([0xA7, 0xA8, 0xA9, 0xAA, 0xAB]);
                acOn = t.Port(0xBC);
                dcOn = t.Port(0xAC);
                time = t.Int(0xA4);
                break;
        }
        var r = new Reading
        {
            Brand = Brand.Anker,
            Model = m.Name(),
            Updated = now,
            Soc = soc, AcIn = acIn, AcOut = acOut, DcIn = dcIn, DcOut = dcOut, AcOn = acOn, DcOn = dcOn,
            CanSwitch = m.OutputTypes().Keys.ToHashSet(),
        };
        return r with { ReportedEta = StationEta(time, charging, r) };
    }

    /// <summary>The station's own time remaining, in tenths of an hour. 0 and 0xFFFF mean none.</summary>
    public static Eta? StationEta(long? tenths, long? charging, Reading r)
    {
        if (tenths is not { } t || t <= 0 || t == 0xFFFF) return null;
        var minutes = (int)(t * 6);
        switch (charging)
        {
            case 2: return new Eta.ToFull(minutes);
            case 1: return new Eta.ToEmpty(minutes);
            default:
                if (r.TotalIn > r.TotalOut) return new Eta.ToFull(minutes);
                if (r.TotalOut > r.TotalIn) return new Eta.ToEmpty(minutes);
                return null;
        }
    }
}

/// <summary>
/// Telemetry tags (raw bytes after the length, type byte first) read the way
/// SolixBLE's _parse_int does: a little-endian slice, by default from byte 1.
/// </summary>
sealed class AnkerTags
{
    public Dictionary<byte, byte[]> Values { get; init; } = [];

    public long? Int(byte tag, int from = 1, int? to = null)
    {
        if (!Values.TryGetValue(tag, out var v)) return null;
        // Python slices never fail: clamp to the value.
        int lo = Math.Min(from, v.Length), hi = Math.Max(lo, Math.Min(to ?? v.Length, v.Length));
        long n = 0;
        for (var i = 0; i < hi - lo && i < 8; i++)
            n |= (long)v[lo + i] << (8 * i);
        return n;
    }

    public double? Number(byte tag, int from = 1, int? to = null) => Int(tag, from, to) is { } n ? n : null;

    /// <summary>Sum of the tags present; null when none is.</summary>
    public double? Sum(byte[] tags, double? extra = null)
    {
        var parts = tags.Select(t => Number(t)).Append(extra).OfType<double>().ToList();
        return parts.Count == 0 ? null : parts.Sum();
    }

    /// <summary>PortStatus: 1 = output on, 0 = off; anything else (2 = input) is unknown.</summary>
    public bool? Port(byte tag, int from = 1, int? to = null) => Int(tag, from, to) switch
    {
        1 => true,
        0 => false,
        _ => null,
    };
}

/// <summary>The 757 / F1200 plain protocol: 09 FF 00 00 01 | type | cmd | length LE16 | payload | sum % 256.</summary>
static class AnkerPowerHouse
{
    public const string Service = "0159F5DA";
    /// <summary>Wake / status query; the app writes it on connect and every 30 s so the BMS keeps reporting.</summary>
    public static readonly byte[] WakeQuery = [0x08, 0xEE, 0x00, 0x00, 0x00, 0x01, 0x01, 0x0A, 0x00, 0x02];
    /// <summary>The app sends this before output toggles; without it the unit ignored them.</summary>
    public static readonly byte[] ControlQuery = [0x08, 0xEE, 0x00, 0x00, 0x00, 0x01, 0x02, 0x0A, 0x00, 0x03];
    public const int TelemetryLength = 94;

    /// <summary>08 EE 00 00 00 02 &lt;cmd&gt; 0B 00 &lt;0|1&gt; &lt;sum&gt; (cmd 0x86 AC, 0x87 DC).</summary>
    public static byte[] Toggle(byte command, bool on)
    {
        byte[] body = [0x08, 0xEE, 0x00, 0x00, 0x00, 0x02, command, 0x0B, 0x00, (byte)(on ? 1 : 0)];
        return [.. body, AnkerChecksum.Sum8(body)];
    }

    /// <summary>Decodes a 94-byte telemetry frame (offsets verified against the unit's display).</summary>
    public static Reading? Decode(byte[] f, AnkerModel model, DateTimeOffset now)
    {
        if (f.Length != TelemetryLength) return null;
        double U16(int o) => f[o] | f[o + 1] << 8;
        return new Reading
        {
            Brand = Brand.Anker,
            Model = model.Name(),
            Updated = now,
            AcIn = U16(19),
            AcOut = U16(21),
            DcIn = U16(37),
            // Only the total output is known; DC (12 V + USB) is the rest.
            DcOut = Math.Max(0, U16(41) - U16(21)),
            Soc = f[64],
            CanSwitch = new HashSet<Output> { Output.Ac, Output.Dc },
        };
    }
}
