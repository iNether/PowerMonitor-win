// SPDX-License-Identifier: GPL-2.0-or-later
// Anker SOLIX power stations over Bluetooth LE.
// Translated from Sources/BluettiCore/AnkerDriver.swift.
//
// Two protocols share this driver:
// - FF09 (C300, C800, C1000, C1000 Gen 2, F2000, F2600, F3800): a negotiation
//   x001…x027 with P-256 ECDH, then AES-128-CBC (key = secret[0..<16],
//   IV = secret[16..<32]) on the "plain outer", or AES-GCM on the "encrypted
//   outer" newer firmware asks for (static pre-key before ECDH, then the ECDH
//   key with nonce = IV[0..<12]). Telemetry is TLV, pushed on change.
// - 757 PowerHouse / F1200: plain 94-byte frames, no handshake, and a wake
//   query every 30 s.
//
// FF09 negotiation ported from flip-dots/SolixBLE (https://github.com/flip-dots/SolixBLE),
// MIT License, Copyright (c) 2026 Harvey Lelliott — SolixBLE/device.py and
// protocols/{session,ecdh,base,outer}.py. 757 / F1200 path ported from
// northmendo/anker-solix-ble (https://github.com/northmendo/anker-solix-ble),
// MIT License, Copyright (c) 2026 northmendo.

using System.Security.Cryptography;
using System.Text;

namespace Bluetti.Core.Brands;

public sealed class AnkerDriver : IStationDriver
{
    public static readonly IReadOnlyDictionary<string, double> Capacities =
        AnkerModels.All.ToDictionary(m => m.Name(), m => m.Capacity());

    internal const string NotifyUuid = "8C850003-0302-41C5-B46E-CF057C562025";
    internal const string WriteUuid = "8C850002-0302-41C5-B46E-CF057C562025";

    /// <summary>
    /// SolixBLE writes and subscribes by characteristic only and never names the
    /// GATT service holding 8C850002/3, so FF09 (the advertised one) is a guess,
    /// with the 8C850001 sibling as a second guess.
    /// </summary>
    public static readonly IReadOnlyList<GattLayout> Gatt =
    [
        new("FF09", NotifyUuid, WriteUuid),
        new("8C850001-0302-41C5-B46E-CF057C562025", NotifyUuid, WriteUuid),
        new(AnkerPowerHouse.Service, "8888", "7777"),
    ];

    public static readonly DriverInfo Info = new(Brand.Anker, Detect, Capacities, Gatt,
        (station, secret) => new AnkerDriver(station, secret));

    // Detection

    public static DetectedStation? Detect(Advertisement ad)
    {
        var services = ad.Services.Select(s => s.ToUpperInvariant()).ToHashSet();
        var name = ad.Name ?? "";
        bool Has(string shortId) => services.Contains(shortId) || services.Contains($"0000{shortId}-0000-1000-8000-00805F9B34FB");
        bool HasLong(string id) => services.Contains(id) || services.Contains($"{id}-0000-1000-8000-00805F9B34FB");

        // Other Anker transports (legacy 1780 on old F2000 firmware, 2215 on the
        // Prime power bank) use frames we do not speak.
        if (Has("1780") || Has("2215")) return null;

        var record = AnkerAdvertRecord.FromManufacturerData(ad.ManufacturerData);
        var upper = name.ToUpperInvariant();

        // 757 PowerHouse / F1200: plain protocol, advertised as "757_PowerHouse".
        if (!Has("FF09") && (HasLong(AnkerPowerHouse.Service)
            || upper.Contains("POWERHOUSE") && upper.Contains("757") || upper.Contains("F1200")))
        {
            var plain = upper.Contains("F1200") ? AnkerModel.F1200 : AnkerModel.PowerHouse757;
            return new DetectedStation(Brand.Anker, plain.Name(), Info: new Dictionary<string, string> { ["transport"] = "plain" });
        }

        // FF09 family: the service, the 0xFFFF record or a SOLIX name, and a model we can read.
        if (!Has("FF09") && record is null && !upper.Contains("SOLIX")) return null;
        AnkerModel? model = record is not null && AnkerModels.ByProductType.TryGetValue(record.ProductType, out var byType)
            ? byType : AnkerModels.FromName(name);
        if (model is not { } m || m.UsesPlainProtocol()) return null;
        var info = new Dictionary<string, string> { ["transport"] = "ff09" };
        if (record is not null)
        {
            info["mac"] = string.Join(":", record.Mac.Select(b => b.ToString("X2")));
            info["productType"] = record.ProductType.ToString("x4");
            if (record.Capability is { } cap)
                info["outer"] = (cap & AnkerAdvertRecord.EncryptedNegotiation) != 0 ? "encrypted" : "plain";
        }
        return new DetectedStation(Brand.Anker, m.Name(), Info: info);
    }

    // State

    /// <summary>How the negotiation travels: in clear then AES-CBC, or AES-GCM throughout.</summary>
    internal enum OuterKind { Plain, Encrypted }

    internal readonly AnkerModel Model;
    internal OuterKind Outer { get; }
    readonly string? _hintKey;

    // Hooks so tests can pin the values SolixBLE's tests pin.
    internal Func<BluettiCrypto.KeyPair> MakeKeyPair { get; set; } = BluettiCrypto.KeyPair.Create;
    internal TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;
    internal string? PosixTimeZone { get; set; }
    /// <summary>Client id (a2 on the plain outer) and the token registered by x027 (SolixBLE's UUID_STRING).</summary>
    internal string ClientId { get; set; } = "b2dc0b17-b75d-4abf-ba6e-ec7c997c23e7";
    internal string ClientToken { get; set; } = "b2dc0b17-b75d-4abf-ba6e-ec7c997c23e7";

    readonly AnkerFrameStream _stream;
    readonly AnkerFragments _fragments = new();
    BluettiCrypto.KeyPair? _keyPair;
    /// <summary>Session key and IV (CBC uses the IV, GCM its first 12 bytes as nonce).</summary>
    internal (byte[] Key, byte[] Iv)? Keys { get; private set; }
    internal bool Authorized { get; private set; }
    bool _started;
    bool _replied;
    bool? _hintBefore;
    ushort? _deviceMtu;
    byte? _authMethod;
    internal string? Serial { get; private set; }
    DateTimeOffset? _lastActivity;
    DateTimeOffset? _confirmDeadline;
    DateTimeOffset? _lastStatusRequest;
    DateTimeOffset? _lastWake;
    readonly AnkerTags _tags = new();
    Reading? _lastReading;

    /// <summary>Seconds without a negotiation reply before the opening is sent again (SolixBLE: 15).</summary>
    static readonly TimeSpan NegotiationRetry = TimeSpan.FromSeconds(15);
    /// <summary>Status requests are not sent more often than this; the station also pushes on change.</summary>
    static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(10);
    static readonly TimeSpan WakeInterval = TimeSpan.FromSeconds(30);

    public AnkerDriver(DetectedStation station, string? secret)
    {
        Model = AnkerModels.Parse(station.Model) ?? throw new DriverException($"Unsupported Anker model {station.Model}");
        _stream = new AnkerFrameStream(Model.UsesPlainProtocol() ? AnkerFrameStream.Kind.PowerHouse : AnkerFrameStream.Kind.Solix);
        _hintKey = station.Facts.GetValueOrDefault("mac") ?? station.Serial;
        var outer = station.Facts.GetValueOrDefault("outer");
        Outer = outer == "encrypted" || outer is null && _hintKey is not null && AnkerOuterHints.PrefersEncrypted(_hintKey)
            ? OuterKind.Encrypted : OuterKind.Plain;
    }

    // IStationDriver

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        _started = true;
        if (Model.UsesPlainProtocol())
        {
            _lastWake = now;
            Authorized = true;
            return [new DriverEvent.Send(AnkerPowerHouse.WakeQuery, false), new DriverEvent.Ready()];
        }
        // Hardened firmware refuses the plain opening by dropping the link before
        // any reply (SolixBLE then reconnects on the encrypted outer). The Mac app
        // records this when the driver goes away; .NET has no such moment, so the
        // other outer is noted now and the old note put back once the station
        // replies. Alternates if both stay silent; this process only.
        if (_hintKey is not null && _hintBefore is null)
        {
            _hintBefore = AnkerOuterHints.PrefersEncrypted(_hintKey);
            AnkerOuterHints.Set(_hintKey, Outer == OuterKind.Plain);
        }
        return Open(now);
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        foreach (var frame in _stream.Append(data))
        {
            if (Model.UsesPlainProtocol())
            {
                if (AnkerPowerHouse.Decode(frame, Model, now) is { } r) events.AddRange(Emit(r));
                continue;
            }
            if (AnkerFrame.Parse(frame) is not { } parsed) continue;
            events.AddRange(Handle(parsed, now));
        }
        return events;
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (Model.UsesPlainProtocol())
        {
            if (_lastWake is { } wake && now - wake < WakeInterval) return [];
            _lastWake = now;
            return [new DriverEvent.Send(AnkerPowerHouse.WakeQuery, false)];
        }
        if (!Authorized)
        {
            if (_confirmDeadline is { } deadline)
            {
                // Waiting for the button press; the grant arrives by itself.
                if (now <= deadline) return [];
                _confirmDeadline = null;
                return [new DriverEvent.Failed("Press the button on the station to confirm the connection, then try again")];
            }
            if (_started && _lastActivity is { } last && now - last > NegotiationRetry)
                return Try(() => Open(now));
            return [];
        }
        if (!Model.PollsStatus()) return [];
        if (_lastStatusRequest is { } sent && now - sent < StatusInterval) return [];
        return Try(() => StatusRequest(now));
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        if (!Model.OutputTypes().TryGetValue(output, out var type))
            throw new DriverException(Loc.F("The {0} cannot switch its {1} output", Model.Name(), output == Output.Ac ? "AC" : "DC"));
        if (!Authorized) throw new DriverException(Loc.T("Not connected to the station yet"));
        if (Model.UsesPlainProtocol())
            return [new DriverEvent.Send(AnkerPowerHouse.ControlQuery, false),
                new DriverEvent.Send(AnkerPowerHouse.Toggle((byte)type, on), false)];
        return [SessionCommand(type, [(0xA1, [0x21]), (0xA2, [0x01, (byte)(on ? 1 : 0)])], now)];
    }

    /// <summary>Swift's try?: a failure to build a request sends nothing.</summary>
    static IReadOnlyList<DriverEvent> Try(Func<IReadOnlyList<DriverEvent>> make)
    {
        try { return make(); }
        catch (Exception e) when (e is CryptographicException or EncryptionException) { return []; }
    }

    // Negotiation

    /// <summary>Starts (or restarts) a negotiation with x001.</summary>
    List<DriverEvent> Open(DateTimeOffset now)
    {
        Keys = null;
        _keyPair?.Dispose();
        _keyPair = null;
        Authorized = false;
        _confirmDeadline = null;
        _lastActivity = now;
        return [Negotiation(0x001, [(0xA1, AnkerClock.Timestamp(now))], withClientId: true)];
    }

    /// <summary>
    /// A negotiation request: flagged encrypted on the encrypted outer or once
    /// keys exist; the plain outer inserts the client id as a2 after a1.
    /// </summary>
    internal DriverEvent Negotiation(ushort type, List<(byte, byte[])> items, bool withClientId = false)
    {
        if (withClientId && Outer == OuterKind.Plain)
            items.Insert(1, (0xA2, Encoding.UTF8.GetBytes(ClientId)));
        var encrypted = Outer == OuterKind.Encrypted || Keys is not null;
        var frame = new AnkerFrame(AnkerFrame.NegotiationPattern,
            (ushort)((encrypted ? AnkerFrame.EncryptedFlag : 0) | type), Seal(AnkerParams.Encode(items)));
        return new DriverEvent.Send(frame.Encoded(), true);
    }

    /// <summary>A session command (03000F), always flagged encrypted, with the typed timestamp fe.</summary>
    internal DriverEvent SessionCommand(ushort type, List<(byte, byte[])> items, DateTimeOffset now)
    {
        var payload = AnkerParams.Encode([.. items, (0xFE, [0x03, .. AnkerClock.Timestamp(now)])]);
        var frame = new AnkerFrame(AnkerFrame.SessionPattern, (ushort)(AnkerFrame.EncryptedFlag | type), Seal(payload));
        return new DriverEvent.Send(frame.Encoded(), true);
    }

    List<DriverEvent> StatusRequest(DateTimeOffset now)
    {
        _lastStatusRequest = now;
        return [SessionCommand(0x040, [(0xA1, [0x21])], now)];
    }

    byte[] Seal(byte[] plain) => (Outer, Keys) switch
    {
        (OuterKind.Plain, null) => plain,
        (OuterKind.Plain, { } k) => AnkerCipher.CbcEncrypt(k.Key, k.Iv, plain),
        (OuterKind.Encrypted, { } k) => AnkerCipher.GcmSeal(k.Key, k.Iv[..12], plain),
        _ => AnkerCipher.GcmSeal(AnkerCipher.StaticKey, AnkerCipher.StaticNonce, plain),
    };

    byte[] OpenSealed(byte[] sealedBytes) => (Outer, Keys) switch
    {
        (OuterKind.Plain, null) => sealedBytes,
        (OuterKind.Plain, { } k) => AnkerCipher.CbcDecrypt(k.Key, k.Iv, sealedBytes),
        (OuterKind.Encrypted, { } k) => AnkerCipher.GcmOpen(k.Key, k.Iv[..12], sealedBytes),
        _ => AnkerCipher.GcmOpen(AnkerCipher.StaticKey, AnkerCipher.StaticNonce, sealedBytes),
    };

    /// <summary>The payload in clear, or null if it cannot be opened.</summary>
    byte[]? TryOpen(AnkerFrame frame, byte[] payload)
    {
        if (!frame.Encrypted) return payload;
        try { return OpenSealed(payload); }
        catch (Exception e) when (e is CryptographicException or EncryptionException) { return null; }
    }

    List<DriverEvent> Handle(AnkerFrame frame, DateTimeOffset now)
    {
        var payload = frame.Payload;
        if (frame.Fragmented)
        {
            if (_fragments.Add(frame) is not { } whole) return [];
            payload = whole;
        }
        if (frame.Channel == AnkerFrame.NegotiationChannel)
        {
            if (!_started) return [];
            // A reply we cannot open is noise (or a stale session); ignore it.
            if (TryOpen(frame, payload) is not { } clear) return [];
            if (!_replied && _hintKey is not null && _hintBefore is { } before)
                AnkerOuterHints.Set(_hintKey, before);
            _replied = true;
            _lastActivity = now;
            return NegotiationReply(frame.MessageType, new AnkerParams(clear), now);
        }
        if (!AnkerFrame.SessionChannels.Contains(frame.Channel) || !Model.TelemetryTypes().Contains(frame.MessageType)) return [];
        if (TryOpen(frame, payload) is not { } plain) return [];
        var events = new List<DriverEvent>();
        // A session push we could decrypt proves the station accepted us.
        if (frame.Encrypted && Keys is not null && !Authorized)
            events.AddRange(BecomeAuthorized(now));
        foreach (var (tag, value) in new AnkerParams(plain).Values)
            _tags.Values[tag] = value;
        events.AddRange(Emit(Model.ToReading(_tags, now)));
        return events;
    }

    List<DriverEvent> NegotiationReply(ushort type, AnkerParams p, DateTimeOffset now)
    {
        var ts = AnkerClock.Timestamp(now);
        switch (type)
        {
            case 0x801:
                return [Negotiation(0x003, [(0xA1, ts), (0xA3, [0x20]), (0xA4, [0x00, 0xF0])], withClientId: true)];
            case 0x803:
                if (p[0xA2] is { Length: >= 2 } mtu) _deviceMtu = (ushort)(mtu[0] | mtu[1] << 8);
                _authMethod = p[0xA5] is { Length: > 0 } method ? method[0] : null;
                return [Negotiation(0x029, [(0xA1, ts)], withClientId: true)];
            case 0x829:
            {
                if (p[0xA4] is { } s) Serial = Encoding.ASCII.GetString([.. s.Where(b => b >= 0x20 && b < 0x7F)]);
                // ECDH: method 0x40 on the plain outer, 0x44 on the encrypted one (the
                // firmware tests a5 & 0x44). The encrypted outer echoes the device MTU and auth mode.
                List<(byte, byte[])> items = [(0xA1, ts), (0xA3, [0x20])];
                if (Outer == OuterKind.Plain)
                {
                    items.AddRange([(0xA4, [0x00, 0xF0]), (0xA5, [0x40])]);
                }
                else
                {
                    var echo = _deviceMtu ?? 0xF000;
                    items.AddRange([(0xA4, [(byte)(echo & 0xFF), (byte)(echo >> 8)]), (0xA5, [0x44])]);
                    if (_authMethod is { } auth) items.Add((0xA6, [auth]));
                }
                return [Negotiation(0x005, items, withClientId: true)];
            }
            case 0x805:
            {
                var pair = MakeKeyPair();
                _keyPair?.Dispose();
                _keyPair = pair;
                return [Negotiation(0x021, [(0xA1, pair.PublicKey)])];
            }
            case 0x821:
            {
                if (_keyPair is not { } pair || p[0xA1] is not { Length: 64 } peer) return [];
                var secret = pair.SharedSecret(peer);
                Keys = (secret[..16], secret[16..32]);
                var posix = PosixTimeZone ?? AnkerClock.PosixString(TimeZone, now);
                List<DriverEvent> events =
                [
                    Negotiation(0x022, [(0xA1, ts), (0xA3, AnkerClock.SecondsWest(TimeZone, now)),
                        (0xA5, Encoding.UTF8.GetBytes(posix))], withClientId: true),
                ];
                // The plain outer is authorised by the key exchange itself.
                if (Outer == OuterKind.Plain) events.AddRange(BecomeAuthorized(now));
                return events;
            }
            case 0x822:
                if (Authorized) return [];
                return [Negotiation(0x027, [(0xA1, ts), (0xA2, Encoding.UTF8.GetBytes(ClientToken))])];
            case 0x827:
                // The reply to x027 and the grant pushed after a button press are the same message.
                switch (p.Status)
                {
                    case 0x00:
                        return Authorized ? [] : BecomeAuthorized(now);
                    case 0x09:
                    {
                        // The station waits for its button; keep the link open for its window.
                        var window = 30;
                        if (p[0xA1] is { Length: >= 2 } a1) window = a1[0] | a1[1] << 8;
                        _confirmDeadline = now.AddSeconds(Math.Max(window, 10));
                        return [];
                    }
                    default:
                        var code = p.Status is { } st ? st.ToString("X2") : "none";
                        return [new DriverEvent.Failed($"The station refused the connection (status {code}). Close the Anker app and try again")];
                }
            default:
                return [];
        }
    }

    List<DriverEvent> BecomeAuthorized(DateTimeOffset now)
    {
        Authorized = true;
        _confirmDeadline = null;
        List<DriverEvent> events = [new DriverEvent.Ready()];
        if (Model.SubscribeType() is { } type)
        {
            var sub = Try(() => [SessionCommand(type, [(0xA1, [0x21])], now)]);
            events.AddRange(sub);
            if (sub.Count > 0 && type == 0x040) _lastStatusRequest = now;
        }
        if (Model.PollsStatus()) events.AddRange(Try(() => StatusRequest(now)));
        return events;
    }

    /// <summary>Emits the reading only when a value changed (the timestamp alone does not count).</summary>
    List<DriverEvent> Emit(Reading reading)
    {
        if (_lastReading is { } previous && SameValues(previous, reading)) return [];
        _lastReading = reading;
        return [new DriverEvent.NewReading(reading)];
    }

    /// <summary>Record equality but for the time, with the switchable outputs compared as sets.</summary>
    static bool SameValues(Reading a, Reading b) =>
        a.CanSwitch.SetEquals(b.CanSwitch) && a with { Updated = b.Updated, CanSwitch = b.CanSwitch } == b;
}

/// <summary>Which outer each station (by MAC) last needed, for this process only.</summary>
static class AnkerOuterHints
{
    static readonly Lock Gate = new();
    static readonly HashSet<string> Encrypted = [];

    public static bool PrefersEncrypted(string key)
    {
        lock (Gate) return Encrypted.Contains(key);
    }

    public static void Set(string key, bool encrypted)
    {
        lock (Gate)
        {
            if (encrypted) Encrypted.Add(key);
            else Encrypted.Remove(key);
        }
    }
}
