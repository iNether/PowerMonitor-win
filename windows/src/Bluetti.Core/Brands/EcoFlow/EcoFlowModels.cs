// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/EcoFlowModels.swift.
//
// EcoFlow models (by serial-number prefix) and the decoders that turn their
// telemetry into a Reading: gen3 protobuf DisplayPropertyUpload, and the gen2
// packed little-endian heartbeat structs (PD / EMS / INV / MPPT / BMS).
//
// Ported from rabits/ha-ef-ble (https://github.com/rabits/ha-ef-ble),
// custom_components/ef_ble/eflib/devices/*.py, eflib/model/*.py and
// proto/{pr705,pd335_sys,mr521}.proto, Apache License 2.0,
// Copyright (c) rabits and the ha-ef-ble contributors. Modified: rewritten in
// Swift, then C#, reduced to the values the menu shows; struct offsets computed
// from the Python struct formats.

namespace Bluetti.Core.Brands;

/// <summary>Protocol families: which telemetry format and which commands a model uses.</summary>
internal enum EcoFlowFamily
{
    /// <summary>River 2 / 2 Max / 2 Pro: gen2 structs, AC state in the MPPT heartbeat.</summary>
    River2,
    /// <summary>Delta 2, Delta 2 Black, Delta 3 1500.</summary>
    Delta2,
    /// <summary>Delta 2 Max: different PD/MPPT layouts, AC commands to the inverter (0x04).</summary>
    Delta2Max,
    /// <summary>Delta Pro (first generation): must be woken up and polled.</summary>
    DeltaPro,
    /// <summary>River 3 family: protobuf.</summary>
    River3,
    /// <summary>Delta 3 family: protobuf.</summary>
    Delta3,
    /// <summary>Delta Pro 3: protobuf with separate high- and low-voltage AC outputs.</summary>
    DeltaPro3,
}

internal static class EcoFlowFamilies
{
    public static bool IsGen3(this EcoFlowFamily f) => f is EcoFlowFamily.River3 or EcoFlowFamily.Delta3 or EcoFlowFamily.DeltaPro3;
    /// <summary>Version of the auth and command packets.</summary>
    public static byte PacketVersion(this EcoFlowFamily f) => f.IsGen3() ? (byte)3 : (byte)2;
    /// <summary>Where auth packets go (the Delta Pro answers on 0x32).</summary>
    public static byte AuthAddress(this EcoFlowFamily f) => f == EcoFlowFamily.DeltaPro ? (byte)0x32 : (byte)0x35;
}

/// <param name="Capacity">Usable capacity in Wh (for the app's own estimate when the station sends no time).</param>
/// <param name="XorPayload">Whether the station XORs telemetry payloads with seq[0].</param>
/// <param name="HasSecondAc">A second AC outlet group with its own switch (Delta 3 Max Plus / Ultra Plus).</param>
internal sealed record EcoFlowModel(string Name, EcoFlowFamily Family, string[] Prefixes, double Capacity,
    bool XorPayload, bool Has12VSwitch, bool HasUsbSwitch, bool HasSecondAc = false)
{
    public bool CanSwitchDc => Has12VSwitch || HasUsbSwitch;

    public static readonly IReadOnlyList<EcoFlowModel> All =
    [
        new("River 2", EcoFlowFamily.River2, ["R601", "R603"], 256, XorPayload: false, Has12VSwitch: true, HasUsbSwitch: false),
        new("River 2 Max", EcoFlowFamily.River2, ["R611", "R613"], 512, XorPayload: false, Has12VSwitch: true, HasUsbSwitch: false),
        new("River 2 Pro", EcoFlowFamily.River2, ["R621", "R623"], 768, XorPayload: false, Has12VSwitch: true, HasUsbSwitch: false),
        new("Delta 2", EcoFlowFamily.Delta2, ["R331", "R335"], 1024, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 2 Black", EcoFlowFamily.Delta2, ["R701"], 1024, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 3 1500", EcoFlowFamily.Delta2, ["D361", "D365"], 1536, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 2 Max", EcoFlowFamily.Delta2Max, ["R351", "R354"], 2048, XorPayload: false, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta Pro", EcoFlowFamily.DeltaPro, ["DCA", "DCK", "DCE", "DCC", "DCU", "DCT", "DCG", "DCS", "DCF", "DCJ", "Z1", "R511"],
            3600, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: false),
        new("River 3", EcoFlowFamily.River3, ["R651", "R653"], 245, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: false),
        new("River 3 UPS", EcoFlowFamily.River3, ["R654", "R655"], 245, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: false),
        new("River 3 Plus", EcoFlowFamily.River3, ["R631", "R634", "R635"], 286, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: false),
        new("Delta 3", EcoFlowFamily.Delta3, ["P231"], 1024, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 3 Classic", EcoFlowFamily.Delta3, ["P321", "P322"], 1024, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: false),
        new("Delta 3 Plus", EcoFlowFamily.Delta3, ["P351"], 1024, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 3 Max", EcoFlowFamily.Delta3, ["D3N1"], 2048, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 3 Max Plus", EcoFlowFamily.Delta3, ["D3M1"], 2048, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true, HasSecondAc: true),
        new("Delta 3 Ultra", EcoFlowFamily.Delta3, ["D751"], 3072, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
        new("Delta 3 Ultra Plus", EcoFlowFamily.Delta3, ["D511"], 3072, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true, HasSecondAc: true),
        new("Delta 3 1000 Air", EcoFlowFamily.Delta3, ["PR11", "PR12"], 960, XorPayload: true, Has12VSwitch: false, HasUsbSwitch: false),
        new("Delta 3 2000 Air", EcoFlowFamily.Delta3, ["PR21"], 1920, XorPayload: true, Has12VSwitch: false, HasUsbSwitch: false),
        new("Delta Pro 3", EcoFlowFamily.DeltaPro3, ["MR51", "MR54"], 4096, XorPayload: true, Has12VSwitch: true, HasUsbSwitch: true),
    ];

    /// <summary>The model whose prefix matches the serial (4-, then 3-, then 2-character prefixes, as the Delta Pro needs).</summary>
    public static EcoFlowModel? ForSerial(string serial)
    {
        foreach (var n in new[] { 4, 3, 2 })
        {
            var p = serial[..Math.Min(n, serial.Length)];
            if (All.FirstOrDefault(m => m.Prefixes.Contains(p)) is { } model) return model;
        }
        return null;
    }

    public static EcoFlowModel? Named(string name) => All.FirstOrDefault(m => m.Name == name);
}

/// <summary>Gen3 protobuf fields (identical numbers in pr705, pd335_sys and mr521).</summary>
internal static class EcoFlowField
{
    public const int PowInSum = 3, PowOutSum = 4;
    public const int QcUsb1 = 9, QcUsb2 = 10, TypeC1 = 11, TypeC2 = 12, TypeC3 = 100;
    public const int FlowUsb = 13, Flow12V = 33;
    public const int PvHigh = 35, PvLow = 36, Out12V = 37;
    public const int FlowAcHigh = 48, FlowAcLow = 49;
    public const int AcIn = 54, AcOutHigh = 55, AcOutLow = 56, AcOutTT30 = 57;
    public const int Pv2 = 70, Battery = 158;
    public const int Pv = 361, FlowAc = 367, AcOut = 368, FlowAc2 = 971;
    public const int Soc = 262, DischargeMinutes = 268, ChargeMinutes = 269;

    // ConfigWrite
    public const int CfgHighAcOut = 15, CfgLowAcOut = 16, Cfg12VOut = 18, CfgUsb = 19;
    public const int CfgAcOut = 76, CfgAc2Out = 377;
}

/// <summary>Decoded state of a station. Partial updates are merged in, so it always holds
/// the latest of every value seen.</summary>
internal sealed class EcoFlowState(EcoFlowModel model)
{
    public EcoFlowModel Model { get; } = model;
    /// <summary>Gen3: latest value of every top-level protobuf scalar.</summary>
    public Dictionary<int, double> Fields { get; } = [];
    /// <summary>Gen2: latest heartbeat payload of each kind.</summary>
    public byte[] Pd = [], Ems = [], Inv = [], Mppt = [], Bms = [];

    public void Merge(byte[] protobuf)
    {
        foreach (var (k, v) in EcoFlowProtobuf.Scalars(protobuf)) Fields[k] = v;
    }

    /// <summary>Overlays a heartbeat on the stored one: a shorter (older firmware) payload
    /// updates its own fields and leaves the rest as they were.</summary>
    public static byte[] Overlay(byte[] old, byte[] @new) =>
        @new.Length >= old.Length ? @new : [.. @new, .. old.AsSpan(@new.Length)];

    // Reading

    public Reading ToReading(DateTimeOffset updated)
    {
        var r = Model.Family.IsGen3() ? Gen3Reading() : Gen2Reading();
        var switches = new HashSet<Output> { Output.Ac };
        if (Model.CanSwitchDc) switches.Add(Output.Dc);
        return r with
        {
            Brand = Brand.EcoFlow,
            Model = Model.Name,
            Updated = updated,
            CanSwitch = switches,
            Soc = r.Soc is { } soc ? Math.Round(soc * 100, MidpointRounding.AwayFromZero) / 100 : null,
        };
    }

    double? F(int n) => Fields.TryGetValue(n, out var v) ? v : null;

    /// <summary>Output powers are reported negative (ha-ef-ble's <c>out_power</c> negates them).</summary>
    double? Out(int n) => F(n) is { } v ? Math.Max(0, -v) : null;

    /// <summary><c>flow_info_*</c>: on when the low two bits are 2 or 3 (as the EcoFlow app checks).</summary>
    bool? FlowOn(int n) => F(n) is { } v ? ((long)v & 3) is 2 or 3 : null;

    static double? NonNegative(double? v) => v is { } x ? Math.Max(0, x) : null;

    Reading Gen3Reading()
    {
        double? acOut, dcIn;
        bool? acOn;
        if (Model.Family == EcoFlowFamily.DeltaPro3)
        {
            acOut = Sum(Out(EcoFlowField.AcOutHigh), Out(EcoFlowField.AcOutLow), Out(EcoFlowField.AcOutTT30));
            dcIn = NonNegative(Sum(F(EcoFlowField.PvHigh), F(EcoFlowField.PvLow)));
            acOn = Any(FlowOn(EcoFlowField.FlowAcHigh), FlowOn(EcoFlowField.FlowAcLow));
        }
        else
        {
            acOut = Out(EcoFlowField.AcOut);
            dcIn = NonNegative(Sum(F(EcoFlowField.Pv), Model.Family == EcoFlowFamily.Delta3 ? F(EcoFlowField.Pv2) : null));
            acOn = Any(FlowOn(EcoFlowField.FlowAc), Model.HasSecondAc ? FlowOn(EcoFlowField.FlowAc2) : null);
        }
        var soc = F(EcoFlowField.Soc);
        // The battery's own power says which way it goes; totals are the fallback.
        var net = F(EcoFlowField.Battery)
            ?? (F(EcoFlowField.PowInSum) is { } i && F(EcoFlowField.PowOutSum) is { } o ? i - o : null);
        return new Reading
        {
            Model = Model.Name,
            Soc = soc,
            AcIn = NonNegative(F(EcoFlowField.AcIn)),
            AcOut = acOut,
            DcIn = dcIn,
            DcOut = Sum(Out(EcoFlowField.Out12V), Out(EcoFlowField.QcUsb1), Out(EcoFlowField.QcUsb2),
                Out(EcoFlowField.TypeC1), Out(EcoFlowField.TypeC2), Out(EcoFlowField.TypeC3)),
            AcOn = acOn,
            DcOn = Any(FlowOn(EcoFlowField.Flow12V), Model.HasUsbSwitch ? FlowOn(EcoFlowField.FlowUsb) : null),
            ReportedEta = ChooseEta(soc, net, F(EcoFlowField.ChargeMinutes), F(EcoFlowField.DischargeMinutes)),
        };
    }

    Reading Gen2Reading()
    {
        var pd = Pd; var ems = Ems; var inv = Inv; var mppt = Mppt; var bms = Bms;
        var usb = Sum(U8(pd, 25), U8(pd, 26), U8(pd, 27), U8(pd, 28), U8(pd, 29), U8(pd, 30));
        double? soc, acIn, dcIn, dcOut;
        bool? acOn, dcOn;
        switch (Model.Family)
        {
            case EcoFlowFamily.River2:
                soc = F32(bms, 53);
                acIn = U16(inv, 9);
                dcIn = U16(mppt, 16);
                dcOut = Sum(U8(pd, 34), usb);
                acOn = U8(mppt, 66) is { } a ? a == 1 : null;
                dcOn = U8(mppt, 56) is { } d ? d == 1 : null;
                break;
            case EcoFlowFamily.Delta2Max:
                soc = F32(ems, 26);
                acIn = U16(inv, 9);
                dcIn = Sum(U16(pd, 120), U16(pd, 123));
                dcOut = Sum(U8(pd, 34), usb);
                acOn = U8(inv, 45) is { } a2 ? a2 == 1 : null;
                dcOn = Any(U8(pd, 33) is { } x ? x == 1 : null, U8(pd, 24) is { } y ? y == 1 : null);
                break;
            case EcoFlowFamily.DeltaPro:
                soc = F32(ems, 26);
                acIn = U16(inv, 9);
                // The Delta Pro MPPT reports tenths of a watt.
                dcIn = U16(mppt, 16) / 10;
                dcOut = Sum(U16(mppt, 52) / 10, U16(mppt, 42), usb);
                acOn = U8(inv, 45) is { } a3 ? a3 == 1 : null;
                dcOn = U8(mppt, 56) is { } d3 ? d3 == 1 : null;
                break;
            default: // Delta2
                soc = F32(ems, 26);
                acIn = U16(pd, 112);
                dcIn = U16(pd, 116);
                dcOut = Sum(U16(pd, 118), usb);
                acOn = U8(inv, 45) is { } a4 ? a4 == 1 : null;
                dcOn = Any(U8(pd, 33) is { } x4 ? x4 == 1 : null, U8(pd, 24) is { } y4 ? y4 == 1 : null);
                break;
        }
        var net = U16(pd, 17) is { } i && U16(pd, 15) is { } o ? i - o : (double?)null;
        return new Reading
        {
            Model = Model.Name,
            Soc = soc,
            AcIn = acIn,
            AcOut = U16(inv, 11),
            GridVoltage = Reading.PlausibleVoltage(U32(inv, 23) / 1000), // millivolts
            DcIn = dcIn,
            DcOut = dcOut,
            AcOn = acOn,
            DcOn = dcOn,
            ReportedEta = ChooseEta(soc, net, U32(ems, 17), U32(ems, 21)),
        };
    }

    /// <summary>
    /// Picks the station's own time to full or empty by the direction of the
    /// battery power. 5939 minutes (just under 99 h) is the "unknown" value seen
    /// in captures; very small flows are treated as idle.
    /// </summary>
    public static Eta? ChooseEta(double? soc, double? net, double? toFull, double? toEmpty)
    {
        if (net is not { } n) return null;
        static int? Valid(double? m) => m is { } x && x > 0 && x < 5939 ? (int)x : null;
        if (soc is { } s && s >= 100 && n >= 0) return new Eta.Charged();
        if (n > 5) return Valid(toFull) is { } f ? new Eta.ToFull(f) : null;
        if (n < -5) return Valid(toEmpty) is { } e ? new Eta.ToEmpty(e) : null;
        return null;
    }

    // Helpers

    static double? Sum(params double?[] values)
    {
        var present = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return present.Count == 0 ? null : present.Sum();
    }

    static bool? Any(params bool?[] values)
    {
        var present = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return present.Count == 0 ? null : present.Contains(true);
    }

    // A field exists only if the payload reaches its end, like the reference's
    // decoding of truncated structs.
    static double? U8(byte[] d, int at) => at < d.Length ? d[at] : null;
    static double? U16(byte[] d, int at) => at + 2 <= d.Length ? (ushort)(d[at] | d[at + 1] << 8) : null;
    static uint? RawU32(byte[] d, int at) =>
        at + 4 <= d.Length ? (uint)(d[at] | d[at + 1] << 8 | d[at + 2] << 16 | d[at + 3] << 24) : null;
    static double? U32(byte[] d, int at) => RawU32(d, at);
    static double? F32(byte[] d, int at) => RawU32(d, at) is { } bits ? BitConverter.UInt32BitsToSingle(bits) : null;
}
