// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/EcoFlowDriver.swift.
//
// EcoFlow power stations over Bluetooth LE: detection, the sign-in handshake
// (encrypt_type 0, 1 and 7), telemetry and output switching.
//
// Ported from rabits/ha-ef-ble (https://github.com/rabits/ha-ef-ble),
// custom_components/ef_ble/eflib/{connection,devicebase,commands}.py and
// eflib/devices/*.py, Apache License 2.0, Copyright (c) rabits and the
// ha-ef-ble contributors. Modified: rewritten in Swift, then C#, as an I/O-free
// state machine. Cross-checked with arselzer/ecoflow-bluetooth (MIT, Copyright (c)
// 2026 arselzer), docs/reverse-engineering-notes.md.

using System.Globalization;
using System.Text;

namespace Bluetti.Core.Brands;

public sealed class EcoFlowDriver : IStationDriver
{
    /// <summary>EcoFlow's manufacturer company ID in advertisements.</summary>
    internal const ushort CompanyId = 0xB5B5;

    /// <summary>
    /// Recognises a station by its manufacturer data: proto version, 16-byte
    /// serial, status, product type, and capability flags at [22] whose bits 3-5
    /// hold the encrypt_type. Offsets here are +2 for the company ID.
    /// </summary>
    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.ManufacturerData is not { Length: >= 3 } m || (m[0] | m[1] << 8) != CompanyId) return null;
        var body = m[2..];
        if (body.Length < 2) return null;
        var serialBytes = body[1..Math.Min(17, body.Length)].Where(b => b != 0).ToArray();
        if (serialBytes.Length == 0 || serialBytes.Any(b => b > 0x7F)) return null;
        var serial = Encoding.ASCII.GetString(serialBytes);
        if (EcoFlowModel.ForSerial(serial) is not { } model) return null;
        // Short advertisements default to type 7, as in the reference.
        var flags = body.Length > 22 ? body[22] : 0b0011_1000;
        var encryptType = (flags & 0b0011_1000) >> 3;
        return new DetectedStation(Brand.EcoFlow, model.Name, serial,
            new Dictionary<string, string> { ["encryptType"] = encryptType.ToString(CultureInfo.InvariantCulture) },
            SecretKind.EcoFlowUserId);
    }

    /// <summary>
    /// For an EcoFlow advertisement that <see cref="Detect"/> turns down: the start of its serial
    /// number, which tells the model ("R331" is a Delta 2), or "?" when there's none to read.
    /// Null for anything that isn't EcoFlow's or that Detect takes.
    /// </summary>
    public static string? Unrecognised(Advertisement ad)
    {
        if (ad.ManufacturerData is not { Length: >= 3 } m || (m[0] | m[1] << 8) != CompanyId || Detect(ad) is not null) return null;
        var body = m[2..];
        var start = body.Length < 2 ? [] : body[1..Math.Min(5, body.Length)].TakeWhile(b => b is >= 0x21 and <= 0x7E).ToArray();
        return start.Length == 0 ? "?" : Encoding.ASCII.GetString(start);
    }

    public static readonly IReadOnlyDictionary<string, double> Capacities =
        EcoFlowModel.All.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First().Capacity);

    public static readonly IReadOnlyList<GattLayout> Gatt =
    [
        // "RFCOMM-like" service 0x0001 (River 2 / Delta 2 and most others).
        new("0001", "0003", "0002"),
        // Nordic UART service.
        new("6E400001-B5A3-F393-E0A9-E50E24DCCA9E", "6E400003-B5A3-F393-E0A9-E50E24DCCA9E", "6E400002-B5A3-F393-E0A9-E50E24DCCA9E"),
    ];

    public static readonly DriverInfo Info = new(Brand.EcoFlow, Detect, Capacities, Gatt,
        (station, secret) => new EcoFlowDriver(station, secret));

    internal enum Stage { Idle, AwaitingPublicKey, AwaitingKeyInfo, AwaitingAuthStatus, Authenticating, Ready, Failed }

    internal EcoFlowModel Model { get; }
    internal string Serial { get; }
    internal string UserId { get; }
    internal int EncryptType { get; }
    internal Stage CurrentStage { get; private set; } = Stage.Idle;
    internal EcoFlowState State { get; }

    byte[] privateKey = [];
    /// <summary>The temporary (type 7, before the session key) or session cipher.</summary>
    internal EcoFlowCipher? Cipher { get; private set; }
    EcoFlowFrameReader frames = new();
    EcoFlowPacketReader packets = new(null);
    Reading? lastReading;
    DateTimeOffset? lastTimeSync;
    // Delta Pro (gen 1): it has to be told we are awake, then asked for heartbeats.
    bool dormant = true;
    bool kitSeen;
    bool wakeUpSent;

    /// <summary>Throws <see cref="DriverException"/> without a serial, for an unknown model, or without the user ID.</summary>
    public EcoFlowDriver(DetectedStation station, string? secret)
    {
        if (string.IsNullOrEmpty(station.Serial)) throw new DriverException("EcoFlow station without a serial number");
        var serial = station.Serial;
        Model = EcoFlowModel.ForSerial(serial) ?? EcoFlowModel.Named(station.Model)
            ?? throw new DriverException($"Unsupported EcoFlow model {station.Model}");
        var userId = (secret ?? "").Trim();
        if (userId.Length == 0) throw new DriverException(Loc.T("EcoFlow needs your EcoFlow account user ID"));
        Serial = serial;
        UserId = userId;
        EncryptType = int.TryParse(station.Facts.GetValueOrDefault("encryptType") ?? "7", NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var t) ? t : 7;
        State = new EcoFlowState(Model);
    }

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        frames = new EcoFlowFrameReader();
        switch (EncryptType)
        {
            case 0 or 1:
                Cipher = EncryptType == 1 ? EcoFlowCrypto.Type1Cipher(Serial) : null;
                packets = new EcoFlowPacketReader(Cipher);
                CurrentStage = Stage.Authenticating;
                // The reference sends the status query and the sign-in back to back.
                return [Send(AuthStatusPacket()), Send(AuthPacket())];
            default:
                var pair = Secp160r1.NewKeyPair();
                if (pair.PublicKey.Length != 40) throw new DriverException("secp160r1 key generation is not available");
                privateKey = pair.PrivateKey;
                CurrentStage = Stage.AwaitingPublicKey;
                return [new DriverEvent.Send(EcoFlowFrame.Encode(EcoFlowFrame.CommandType, [0x01, 0x00, .. pair.PublicKey]), true)];
        }
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        switch (CurrentStage)
        {
            case Stage.Idle or Stage.Failed:
                return [];
            case Stage.AwaitingPublicKey or Stage.AwaitingKeyInfo:
                foreach (var frame in frames.Feed(data))
                    if (frame.Type == EcoFlowFrame.CommandType) events.AddRange(Handshake(frame.Payload));
                return events;
            default:
                foreach (var raw in Decode(data))
                {
                    EcoFlowPacket packet;
                    try { packet = EcoFlowPacket.Parse(raw, Model.XorPayload); }
                    catch (EcoFlowPacket.ParseException) { continue; }
                    events.AddRange(Handle(packet, now));
                    if (CurrentStage == Stage.Failed) break;
                }
                return events;
        }
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        // Only the first-generation Delta Pro has to be asked; the rest push.
        if (Model.Family != EcoFlowFamily.DeltaPro || CurrentStage != Stage.Ready || dormant) return [];
        (byte Dst, byte CmdSet, byte CmdId)[] requests =
            [(0x02, 0x20, 0x02), (DeltaProMppt, 0x20, 0x02), (0x04, 0x20, 0x02), (0x03, 0x20, 0x02), (0x03, 0x20, 0x32)];
        var events = new List<DriverEvent>();
        foreach (var r in requests)
        {
            try { events.Add(Send(new EcoFlowPacket(0x21, r.Dst, r.CmdSet, r.CmdId, [0x00], version: 2))); }
            catch (DriverException) { }
            catch (EncryptionException) { }
        }
        return events;
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        if (CurrentStage != Stage.Ready) throw new DriverException(Loc.T("The EcoFlow station is not connected yet"));
        return OutputPackets(output, on).Select(Send).ToList();
    }

    // Handshake (encrypt_type 7)

    List<DriverEvent> Handshake(byte[] payload)
    {
        switch (CurrentStage)
        {
            case Stage.AwaitingPublicKey:
                // 01 status curve X(20) Y(20); stations may repeat earlier replies, so check the type.
                if (payload.Length < 43 || payload[0] != 0x01) return [];
                var peer = payload[3..43];
                return DidAgree(Secp160r1.SharedSecret(privateKey, peer));
            case Stage.AwaitingKeyInfo:
                if (payload.Length < 33 || payload[0] != 0x02 || Cipher is not { } temp) return [];
                var plain = temp.Decrypt(payload[1..]);
                if (plain.Length < 18) throw new DriverException("EcoFlow session key reply too short");
                var key = EcoFlowCrypto.SessionKey(plain[16..18], plain[..16]);
                Cipher = new EcoFlowCipher(key, temp.Iv, EcoFlowCipher.PaddingKind.Pkcs7);
                // Anything buffered so far was handshake data.
                frames = new EcoFlowFrameReader();
                CurrentStage = Stage.AwaitingAuthStatus;
                return [Send(AuthStatusPacket())];
            default:
                return [];
        }
    }

    /// <summary>After ECDH: the temporary cipher, then ask for the session key info.</summary>
    internal List<DriverEvent> DidAgree(byte[] sharedSecret)
    {
        if (sharedSecret.Length < 16) throw new DriverException("EcoFlow key exchange failed");
        Cipher = EcoFlowCrypto.Type7TempCipher(sharedSecret);
        frames = new EcoFlowFrameReader();
        CurrentStage = Stage.AwaitingKeyInfo;
        return [new DriverEvent.Send(EcoFlowFrame.Encode(EcoFlowFrame.CommandType, [0x02]), true)];
    }

    // Packets

    /// <summary>Splits notifications into whole, decrypted inner packets.</summary>
    List<byte[]> Decode(byte[] data)
    {
        if (EncryptType != 7) return packets.Feed(data);
        if (Cipher is not { } cipher) return [];
        // Plain command frames are handshake replies some stations repeat late.
        var out_ = new List<byte[]>();
        foreach (var frame in frames.Feed(data))
        {
            if (frame.Type == EcoFlowFrame.CommandType) continue;
            try { out_.Add(cipher.Decrypt(frame.Payload)); }
            catch (EncryptionException) { }
        }
        return out_;
    }

    /// <summary>Frames a packet for this station's encrypt_type.</summary>
    internal DriverEvent Send(EcoFlowPacket packet)
    {
        var raw = packet.Bytes();
        switch (EncryptType)
        {
            case 0:
                return new DriverEvent.Send(raw, false);
            case 1:
                if (Cipher is not { } c1) throw new DriverException("EcoFlow session not set up");
                return new DriverEvent.Send([.. raw[..5], .. c1.Encrypt(raw[5..])], false);
            default:
                if (Cipher is not { } c7) throw new DriverException("EcoFlow session not set up");
                return new DriverEvent.Send(EcoFlowFrame.Encode(EcoFlowFrame.ProtocolType, c7.Encrypt(raw)), true);
        }
    }

    internal EcoFlowPacket AuthStatusPacket() =>
        new(0x21, Model.Family.AuthAddress(), 0x35, 0x89, version: Model.Family.PacketVersion());

    internal EcoFlowPacket AuthPacket() =>
        new(0x21, Model.Family.AuthAddress(), 0x35, 0x86, EcoFlowCrypto.AuthPayload(UserId, Serial), Model.Family.PacketVersion());

    List<DriverEvent> Handle(EcoFlowPacket packet, DateTimeOffset now)
    {
        var fromAuth = packet.Src == Model.Family.AuthAddress() && packet.CmdSet == 0x35;
        switch (CurrentStage)
        {
            case Stage.AwaitingAuthStatus:
                if (fromAuth)
                {
                    CurrentStage = Stage.Authenticating;
                    return [Send(AuthPacket())];
                }
                return Data(packet, now);
            case Stage.Authenticating:
                if (fromAuth && packet.CmdId == 0x86)
                {
                    if (packet.Payload is [0x00])
                    {
                        CurrentStage = Stage.Ready;
                        return [new DriverEvent.Ready()];
                    }
                    CurrentStage = Stage.Failed;
                    return [new DriverEvent.Failed(AuthFailure(packet.Payload))];
                }
                // Other 0x35 replies (the status) do not confirm sign-in; data does.
                if (fromAuth) return [];
                CurrentStage = Stage.Ready;
                return [new DriverEvent.Ready(), .. Data(packet, now)];
            case Stage.Ready:
                return Data(packet, now);
            default:
                return [];
        }
    }

    internal static string AuthFailure(byte[] payload) => payload switch
    {
        [0x01] => Loc.T("The station wants a fresh EcoFlow sign-in. Open the EcoFlow app once, then try again."),
        [0x02] => Loc.T("The station reported an internal error while signing in. Try again."),
        [0x03] => Loc.T("The station is bound to another EcoFlow account. Use that account's user ID."),
        [0x04] => Loc.T("The station is not bound to an EcoFlow account yet. Add it in the EcoFlow app first."),
        [0x05] => Loc.T("The station could not read the sign-in data. Try again."),
        [0x06] => Loc.T("Wrong EcoFlow user ID"),
        [0x07] => Loc.T("The EcoFlow account has reached its maximum number of devices."),
        _ => $"EcoFlow sign-in failed (code {Convert.ToHexString(payload)}).",
    };

    // Telemetry

    List<DriverEvent> Data(EcoFlowPacket p, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        var changed = false;
        var s = State;
        var src = p.Src; var set = p.CmdSet; var id = p.CmdId;
        var slot0 = p.Payload is [0, ..]; // slot 0 is the built-in pack
        switch (Model.Family)
        {
            case EcoFlowFamily.River3 or EcoFlowFamily.Delta3 or EcoFlowFamily.DeltaPro3:
                if ((src, set, id) == (0x02, 0xFE, 0x15))
                {
                    s.Merge(p.Payload);
                    changed = true;
                }
                else if ((src, set, id) == (0x35, 0x01, 0x52) && p.Payload.Length == 0)
                {
                    // The station asks for the time; without an answer it never sends
                    // remaining times or settings.
                    events.AddRange(TimeSync(now));
                }
                break;
            case EcoFlowFamily.River2:
                changed = true;
                switch ((src, set, id))
                {
                    case (0x02, 0x20, 0x02): s.Pd = EcoFlowState.Overlay(s.Pd, p.Payload); break;
                    case (0x03, 0x20, 0x02): s.Ems = EcoFlowState.Overlay(s.Ems, p.Payload); break;
                    case (0x03, 0x20, 0x32): s.Bms = EcoFlowState.Overlay(s.Bms, p.Payload); break;
                    case (0x05, 0x20, 0x02): s.Mppt = EcoFlowState.Overlay(s.Mppt, p.Payload); break;
                    case (0x04, _, 0x02): s.Inv = EcoFlowState.Overlay(s.Inv, p.Payload); break;
                    default: changed = false; break;
                }
                break;
            case EcoFlowFamily.Delta2 or EcoFlowFamily.Delta2Max:
                changed = true;
                switch ((src, set, id))
                {
                    case (0x02, 0x20, 0x02): s.Pd = EcoFlowState.Overlay(s.Pd, p.Payload); break;
                    case (0x03, 0x20, 0x02): s.Ems = EcoFlowState.Overlay(s.Ems, p.Payload); break;
                    case (_, 0x20, 0x32) when slot0: s.Bms = EcoFlowState.Overlay(s.Bms, p.Payload); break;
                    case (0x04, _, 0x02): s.Inv = EcoFlowState.Overlay(s.Inv, p.Payload); break;
                    case (0x05, 0x20, 0x02): s.Mppt = EcoFlowState.Overlay(s.Mppt, p.Payload); break;
                    default: changed = false; break;
                }
                break;
            case EcoFlowFamily.DeltaPro:
                if ((src, set, id) == (0x03, 0x03, 0x0E))
                    kitSeen = true;
                else if ((src, set, id) == (0x03, 0x32, 0x05))
                {
                    if (dormant)
                    {
                        // Answer the dormancy status so the station starts answering requests.
                        events.Add(Send(new EcoFlowPacket(0x21, 0x32, 0x33, 0x01, [0x01], version: 2)));
                        dormant = false;
                    }
                }
                else if ((src, set, id) == (0x02, 0x20, 0x02)) { s.Pd = EcoFlowState.Overlay(s.Pd, p.Payload); changed = true; }
                else if ((set, id) == (0x20, 0x32) && slot0) { s.Bms = EcoFlowState.Overlay(s.Bms, p.Payload); changed = true; }
                else if ((src, set, id) == (0x03, 0x20, 0x02)) { s.Ems = EcoFlowState.Overlay(s.Ems, p.Payload); changed = true; }
                else if ((src, set, id) == (0x04, 0x20, 0x02)) { s.Inv = EcoFlowState.Overlay(s.Inv, p.Payload); changed = true; }
                else if ((src, set, id) == (DeltaProMppt, 0x20, 0x02)) { s.Mppt = EcoFlowState.Overlay(s.Mppt, p.Payload); changed = true; }
                else return [];
                if (kitSeen && !wakeUpSent)
                {
                    wakeUpSent = true;
                    events.Add(Send(new EcoFlowPacket(0x21, 0x03, 0x32, 0x05, [0x01], version: 2)));
                }
                break;
        }
        if (changed)
        {
            var reading = State.ToReading(now);
            if (!SameValues(reading, lastReading))
            {
                lastReading = reading;
                events.Add(new DriverEvent.NewReading(reading));
            }
        }
        return events;
    }

    static bool SameValues(Reading a, Reading? b) =>
        b is not null && a.CanSwitch.SetEquals(b.CanSwitch) && a == b with { Updated = a.Updated, CanSwitch = a.CanSwitch };

    /// <summary>The Delta Pro's MPPT answers on 0x07 for "R511" serials, 0x05 otherwise.</summary>
    byte DeltaProMppt => Serial.StartsWith("R511", StringComparison.Ordinal) ? (byte)0x07 : (byte)0x05;

    /// <summary>
    /// UTC time (protobuf, 0x01:0x55), then the RTC answer (0x01:0x52) and RTC
    /// check (0x01:0x53) with <c>&lt;u32 time&gt;&lt;i8 tz hours&gt;&lt;i8 tz minutes&gt;</c>. Repeats
    /// within 30 s are dropped: some stations ask in a tight loop.
    /// </summary>
    internal List<DriverEvent> TimeSync(DateTimeOffset now)
    {
        if (lastTimeSync is { } last && (now - last).TotalSeconds < 30) return [];
        lastTimeSync = now;
        var seconds = (uint)Math.Max(0, now.ToUnixTimeSeconds());
        var offset = TimeZoneInfo.Local.GetUtcOffset(now).TotalSeconds / 3600;
        var hours = (int)offset;
        // As the reference: the fraction of an hour times 100 (5.5 h gives 5 and 50).
        var minutes = (int)((offset - hours) * 100);
        byte[] rtc = [(byte)(seconds & 0xFF), (byte)(seconds >> 8 & 0xFF), (byte)(seconds >> 16 & 0xFF), (byte)(seconds >> 24),
            (byte)(sbyte)Math.Clamp(hours, sbyte.MinValue, sbyte.MaxValue), (byte)(sbyte)Math.Clamp(minutes, sbyte.MinValue, sbyte.MaxValue)];
        return
        [
            Send(new EcoFlowPacket(0x21, 0x0B, 0x01, 0x55, EcoFlowProtobuf.Field(1, seconds), 0x13)),
            Send(new EcoFlowPacket(0x21, 0x35, 0x01, 0x52, rtc, 3)),
            Send(new EcoFlowPacket(0x21, 0x35, 0x01, 0x53, rtc, 3)),
        ];
    }

    // Commands

    /// <summary>The packets that switch an output. "DC" covers the 12 V outlet and, where
    /// the model has a separate switch, the USB ports, as both feed DcOut.</summary>
    internal List<EcoFlowPacket> OutputPackets(Output output, bool on)
    {
        if (output == Output.Dc && !Model.CanSwitchDc) throw new DriverException(Loc.T("This EcoFlow model has no DC switch"));
        byte v = on ? (byte)1 : (byte)0;
        if (Model.Family.IsGen3())
        {
            var fields = new List<int>();
            if (output == Output.Ac && Model.Family == EcoFlowFamily.DeltaPro3)
                fields.AddRange([EcoFlowField.CfgHighAcOut, EcoFlowField.CfgLowAcOut]);
            else if (output == Output.Ac)
                fields.AddRange(Model.HasSecondAc ? [EcoFlowField.CfgAcOut, EcoFlowField.CfgAc2Out] : [EcoFlowField.CfgAcOut]);
            else
            {
                if (Model.Has12VSwitch) fields.Add(EcoFlowField.Cfg12VOut);
                if (Model.HasUsbSwitch) fields.Add(EcoFlowField.CfgUsb);
            }
            // One ConfigWrite per field, as the reference sends each switch on its own.
            return fields.Select(f => new EcoFlowPacket(0x20, 0x02, 0xFE, 0x11, EcoFlowProtobuf.Field(f, v), 0x13)).ToList();
        }
        static EcoFlowPacket Gen2(byte dst, byte cmdId, byte[] payload) => new(0x21, dst, 0x20, cmdId, payload, 2);
        if (output == Output.Ac)
        {
            var dst = Model.Family is EcoFlowFamily.Delta2Max or EcoFlowFamily.DeltaPro ? (byte)0x04 : (byte)0x05;
            // [enabled, xboost, …]: 0xFF leaves a setting unchanged.
            return [Gen2(dst, 0x42, [v, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF])];
        }
        var out_ = new List<EcoFlowPacket> { Gen2(Model.Family == EcoFlowFamily.DeltaPro ? DeltaProMppt : (byte)0x05, 0x51, [v]) };
        if (Model.HasUsbSwitch) out_.Add(Gen2(0x02, 0x22, [v]));
        return out_;
    }
}
