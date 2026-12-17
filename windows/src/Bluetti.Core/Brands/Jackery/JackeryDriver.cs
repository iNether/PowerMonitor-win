// SPDX-License-Identifier: GPL-2.0-or-later
// Jackery Explorer / HomePower portables over BLE ("HT" advertisements).
// Translated from Sources/BluettiCore/JackeryDriver.swift.
//
// Protocol from charlieh0tel/jackerymon (docs/protocol.md, FINDINGS.md,
// crates/jackerymon/src/{frame,status,control,identity}.rs; MIT OR Apache-2.0,
// Copyright (c) 2026 Christopher Hoover; used under MIT) and porcupin26/private_jack
// (README model table, lib/ble_client.py, lib/parser.py; MIT, Copyright (c) 2026
// Porcupin). Rewritten in Swift, then in C#; see JackeryCodec.cs for the full MIT notice.
//
// No handshake: every packet is encrypted with a per-device key. The key is either
// the one the user enters (jackerymon fetches it from Jackery's cloud once) or,
// failing that, the one private_jack derives from the advertisement.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bluetti.Core.Brands;

/// <summary>What we know about one Jackery model code (private_jack README, jackerymon identity.rs).</summary>
/// <param name="Name">Marketing name without the brand.</param>
/// <param name="Capacity">Nominal capacity in Wh, where known.</param>
/// <param name="SplitDc">USB and car outputs switch separately (<c>odcu</c>/<c>odcc</c>) instead of <c>odc</c>.</param>
internal sealed record JackeryModel(int Code, string Name, double? Capacity = null, bool HasAc = true, bool HasDc = true,
    bool SplitDc = false, JackeryCipher Cipher = JackeryCipher.Rc4);

public sealed class JackeryDriver : IStationDriver
{
    /// <summary>
    /// Model codes from private_jack's table (app names in comments). The app names
    /// "Pro2" the v2 line (jackerymon: 12 "E2000Pro2" is the Explorer 2000 v2).
    /// Capacities only where the product is unambiguous.
    /// </summary>
    internal static readonly IReadOnlyList<JackeryModel> Models =
    [
        new(1, "Explorer 3000 Pro", 3024),                              // E3000Pro
        new(2, "Explorer 2000 Plus", 2042),                             // E2000Plus
        new(4, "Explorer 300 Plus", 288, HasAc: false),                 // E300Plus
        new(5, "Explorer 1000 Plus", 1264, SplitDc: true),              // E1000Plus
        new(6, "Explorer 700 Plus", 680, HasAc: false, SplitDc: true),
        new(7, "Explorer 280 Plus", 288),                               // E280Plus
        new(8, "Explorer 1000 v2", 1070),                               // E1000Pro2
        new(9, "Explorer 240 v2", 256, HasAc: false),                   // E240
        new(10, "Explorer 600 Plus", 632),                              // E600Plus
        new(12, "Explorer 2000 v2", 2042),                              // E2000Pro2
        new(13, "Explorer 5000 Plus", 5040, SplitDc: true),
        new(14, "Explorer 3000", 3072),                                 // E3000
        new(15, "Explorer E900"),                                       // E900
        new(16, "Explorer E1800"),                                      // E1800
        new(17, "Explorer 1500 Ultra", HasDc: false),                   // E1500Ultra
        new(18, "Explorer E1100Pro2"),                                  // E1100Pro2
        new(19, "HomePower 3000", 3072),                                // HP3000
        new(20, "HomePower 3600", Cipher: JackeryCipher.Aes),           // HP3600
        new(21, "Explorer 1500 v2", Cipher: JackeryCipher.Aes),         // E1500V2
        new(22, "HomePower 5000 Plus", SplitDc: true),                  // HP5000Plus
    ];

    internal static JackeryModel ModelFor(int code) =>
        Models.FirstOrDefault(m => m.Code == code) ?? new JackeryModel(code, $"Explorer #{code}");

    public static readonly IReadOnlyDictionary<string, double> Capacities =
        Models.Where(m => m.Capacity is not null).ToDictionary(m => m.Name, m => m.Capacity!.Value);

    /// <summary>
    /// Service bdee: write ee01 (without response), notify ee02. The bdff/ff01
    /// characteristic is never written by the app (jackerymon FINDINGS.md); private_jack
    /// defines a heartbeat there but never calls it, so it is not used.
    /// </summary>
    public static readonly IReadOnlyList<GattLayout> Gatt = [new("BDEE", "EE02", "EE01")];

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.ManufacturerData is not { } mfr) return null;
        var service = ad.Data.FirstOrDefault(kv => IsJackeryService(kv.Key)).Value;
        if (service is null || JackeryAdvertisement.Decode(mfr, service) is not { } adv) return null;
        // "HL" (Explorer 2000 Ultra) speaks a different, plain-JSON protocol.
        if (ad.Name == "HL") return null;
        var info = new Dictionary<string, string>
        {
            ["modelCode"] = adv.ModelCode.ToString(CultureInfo.InvariantCulture),
            ["guid"] = Convert.ToHexString(adv.Guid),
        };
        if (adv.Battery is { } battery) info["battery"] = battery.ToString(CultureInfo.InvariantCulture);
        // The key is optional: without one the driver derives it from serial + GUID.
        return new DetectedStation(Brand.Jackery, ModelFor(adv.ModelCode).Name, adv.Serial, info, SecretKind.JackeryKey);
    }

    static bool IsJackeryService(string uuid) =>
        uuid.ToUpperInvariant() is "BDEE" or "0000BDEE-0000-1000-8000-00805F9B34FB";

    public static readonly DriverInfo Info = new(Brand.Jackery, Detect, Capacities, Gatt, (s, secret) => new JackeryDriver(s, secret));

    // Connection state

    readonly JackeryModel model;
    internal byte[] Key { get; }
    /// <summary>True when the key came from the advertisement rather than the user.</summary>
    internal bool KeyIsDerived { get; }
    internal JackeryCipher Cipher { get; private set; }
    /// <summary>Mask / suffix byte source; tests replace it.</summary>
    internal Func<byte> RandomByte { get; set; } = () => (byte)Random.Shared.Next(1, 256);

    readonly List<byte> buffer = [];
    readonly Dictionary<ushort, byte[]> pages = [];
    (byte Action, ushort Count)? pageKey;
    /// <summary>Every status key seen so far; replies and pushes are partial.</summary>
    readonly Dictionary<string, double> values = [];
    bool decodedAny;
    int invalidPackets;
    int unansweredPolls;
    bool failed;

    const byte StatusAction = 6;   // read device info (QueryDeviceProperty)
    const byte StatusType = 3;
    const byte ControlType = 4;    // property change, JSON body of one key
    const int MaxBuffer = 65_536;

    public JackeryDriver(DetectedStation station, string? secret)
    {
        int? code = station.Facts.TryGetValue("modelCode", out var c) && int.TryParse(c, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : Models.FirstOrDefault(m => m.Name == station.Model)?.Code;
        model = code is { } mc ? ModelFor(mc) : new JackeryModel(0, station.Model);
        Cipher = model.Cipher;
        if (secret?.Trim() is { Length: > 0 } text)
        {
            Key = ParseKey(text) ?? throw new DriverException(
                "The Jackery Bluetooth key should be the base64 text Jackery's server gives (e.g. from jackerymon).");
            KeyIsDerived = false;
        }
        else if (station.Serial is { } serial && station.Facts.TryGetValue("guid", out var g) && HexBytes(g) is { Length: 6 } guid)
        {
            Key = JackeryCodec.DerivedKey(serial, guid);
            KeyIsDerived = true;
        }
        else
        {
            throw new DriverException(NeedsKeyMessage);
        }
    }

    internal const string NeedsKeyMessage = "This Jackery needs its Bluetooth key: the key worked out from its advertisement doesn't work with this firmware. Get the key once with jackerymon (\"jackerymon key\") and enter it in Settings.";
    internal const string WrongKeyMessage = "The Jackery Bluetooth key in Settings doesn't fit this station. Check it (jackerymon key) and try again.";
    internal const string SilentMessage = "The Jackery doesn't answer. Close the Jackery app on your phone (only one connection at a time). If it still doesn't answer, it needs its Bluetooth key: get it with jackerymon (\"jackerymon key\") and enter it in Settings.";

    /// <summary>Base64 as Jackery's cloud returns <c>bluetoothKey</c>; hex accepted as a fallback.</summary>
    internal static byte[]? ParseKey(string text)
    {
        var b64 = text;
        if (b64.Length % 4 != 0) b64 += new string('=', 4 - b64.Length % 4);
        var decoded = new byte[b64.Length];
        if (b64.Length > 0 && !b64.Any(char.IsWhiteSpace)
            && Convert.TryFromBase64String(b64, decoded, out var written) && written > 0)
            return decoded[..written];
        return HexBytes(text);
    }

    internal static byte[]? HexBytes(string text)
    {
        if (text.Length == 0 || text.Length % 2 != 0) return null;
        var output = new byte[text.Length / 2];
        for (var i = 0; i < output.Length; i++)
            if (!byte.TryParse(text.AsSpan(2 * i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out output[i]))
                return null;
        return output;
    }

    // IStationDriver

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now) => [StatusRequest()];

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (failed) return [];
        if (!decodedAny)
        {
            // A unit that cannot decrypt our request stays silent.
            unansweredPolls++;
            if (unansweredPolls > 5)
            {
                failed = true;
                return [new DriverEvent.Failed(KeyIsDerived ? SilentMessage : WrongKeyMessage)];
            }
        }
        return [StatusRequest()];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        if (failed) return [];
        buffer.AddRange(data);
        if (buffer.Count > MaxBuffer) buffer.Clear();
        var events = new List<DriverEvent>();
        var changed = false;
        while (buffer.Count > 0)
        {
            var bytes = buffer.ToArray();
            var outcome = JackeryCodec.Decode(bytes, Key, Cipher);
            if (outcome is JackeryOutcome.Invalid && !decodedAny)
            {
                // Model table could be wrong: try the other cipher before giving up.
                var other = Cipher == JackeryCipher.Rc4 ? JackeryCipher.Aes : JackeryCipher.Rc4;
                var retry = JackeryCodec.Decode(bytes, Key, other);
                if (retry is JackeryOutcome.Frame) { Cipher = other; outcome = retry; }
            }
            switch (outcome)
            {
                case JackeryOutcome.NeedMore:
                    return Finish(events, changed, now);
                case JackeryOutcome.Invalid:
                    // Resynchronise on the next notification.
                    buffer.Clear();
                    invalidPackets++;
                    if (!decodedAny && invalidPackets >= 3)
                    {
                        failed = true;
                        events.Add(new DriverEvent.Failed(KeyIsDerived ? NeedsKeyMessage : WrongKeyMessage));
                        return events;
                    }
                    break;
                case JackeryOutcome.Frame(var frame, var length):
                    buffer.RemoveRange(0, length);
                    if (!decodedAny)
                    {
                        decodedAny = true;
                        events.Add(new DriverEvent.Ready());
                    }
                    // Nonzero result: the unit refused a request; the next status read tells the truth.
                    if (frame.ResultCode != 0 || Assemble(frame) is not { } body) continue;
                    if (Merge(body)) changed = true;
                    break;
            }
        }
        return Finish(events, changed, now);
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now)
    {
        if (!ReadingAt(now).CanSwitch.Contains(output))
            throw new DriverException($"This Jackery can't switch its {(output == Output.Ac ? "AC" : "DC")} output over Bluetooth.");
        var v = on ? 1 : 0;
        if (output == Output.Ac) return [Control(13, "oac", v)];
        // USB and car outlets are separate switches on these models.
        if (model.SplitDc) return [Control(11, "odcu", v), Control(12, "odcc", v)];
        return [Control(10, "odc", v)];
    }

    // Requests

    DriverEvent Send(byte action, byte type, byte[] body) =>
        new DriverEvent.Send(JackeryCodec.Encode(action, type, body, Key, Cipher, RandomByte()), false);

    internal DriverEvent StatusRequest() => Send(StatusAction, StatusType, []);

    /// <summary><c>{"oac":1}</c> on its action, message type 4 (jackerymon control.rs).</summary>
    internal DriverEvent Control(byte action, string key, int value) =>
        Send(action, ControlType, Encoding.UTF8.GetBytes($"{{\"{key}\":{value}}}"));

    // Responses

    /// <summary>The whole body once every page of a paginated response is in.</summary>
    byte[]? Assemble(JackeryFrame frame)
    {
        if (frame.Page is not { } index || frame.PageCount is not { } count) return frame.Body;
        if (index < 1 || index > count) return null;
        if (pageKey is { } pk && (pk.Action != frame.Action || pk.Count != count)) pages.Clear();
        pageKey = (frame.Action, count);
        pages[index] = frame.Body;
        if (pages.Count != count) return null;
        var body = new List<byte>();
        for (ushort i = 1; i <= count; i++)
            if (pages.TryGetValue(i, out var part)) body.AddRange(part);
        pages.Clear();
        pageKey = null;
        return [.. body];
    }

    /// <summary>
    /// Merges a JSON object body into the kept values. Status replies, control echoes (the
    /// resulting state) and action-0 pushes all use the same keys.
    /// </summary>
    bool Merge(byte[] body)
    {
        if (body.Length == 0) return false;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { return false; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var changed = false;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                double? number = p.Value.ValueKind switch
                {
                    JsonValueKind.Number => p.Value.GetDouble(),
                    JsonValueKind.True => 1,
                    JsonValueKind.False => 0,
                    JsonValueKind.String => double.TryParse(p.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
                    _ => null,
                };
                if (number is { } x && (!values.TryGetValue(p.Name, out var old) || old != x))
                {
                    values[p.Name] = x;
                    changed = true;
                }
            }
            return changed;
        }
    }

    IReadOnlyList<DriverEvent> Finish(List<DriverEvent> events, bool changed, DateTimeOffset now)
    {
        if (changed) events.Add(new DriverEvent.NewReading(ReadingAt(now)));
        return events;
    }

    double? Value(string key) => values.TryGetValue(key, out var v) ? v : null;

    /// <summary>The menu's view of the kept values (keys: jackerymon docs/protocol.md "Property keys").</summary>
    internal Reading ReadingAt(DateTimeOffset now)
    {
        // DC input = car (cip) + solar (acpsp, tenths of W), as the app adds them.
        var car = Value("cip");
        var solar = Value("acpsp") / 10;
        double? dcIn = car is null && solar is null ? null : (car ?? 0) + (solar ?? 0);
        var acIn = Value("acip") ?? (Value("ip") is { } ip ? Math.Max(0, ip - (dcIn ?? 0)) : null);
        var acOn = Value("oac") is { } oac ? oac != 0 : (bool?)null;
        bool? dcOn = null;
        if (Value("odc") is { } odc) dcOn = odc != 0;
        else if (Value("odcu") is not null || Value("odcc") is not null)
            dcOn = (Value("odcu") ?? 0) != 0 || (Value("odcc") ?? 0) != 0;
        // Only total output (op) is reported; give it to the output that is on.
        double? acOut = null, dcOut = null;
        if (Value("op") is { } output)
        {
            if (dcOn == true && acOn != true)
            {
                acOut = 0;
                dcOut = output;
            }
            else
            {
                acOut = output;
                dcOut = dcOn == true ? null : 0;
            }
        }
        var switches = new HashSet<Output>();
        if (model.HasAc) switches.Add(Output.Ac);
        if (model.HasDc) switches.Add(Output.Dc);
        return new Reading
        {
            Model = model.Name,
            Updated = now,
            Brand = Brand.Jackery,
            Soc = Value("rb"),
            DcIn = dcIn,
            AcIn = acIn,
            AcOn = acOn,
            DcOn = dcOn,
            AcOut = acOut,
            DcOut = dcOut,
            CanSwitch = switches,
            ReportedEta = ReportedEta(),
        };
    }

    /// <summary>
    /// <c>it</c> / <c>ot</c> are hours × 10. <c>ot</c> sits at its 99.8-99.9 h ceiling on light loads
    /// (FINDINGS.md), so values that high mean "unknown".
    /// </summary>
    Eta? ReportedEta()
    {
        var input = Value("ip") ?? 0;
        var output = Value("op") ?? 0;
        if (input > 0 && Value("it") is { } it && it > 0 && it < 990) return new Eta.ToFull((int)(it * 6));
        if (input == 0 && output > 0 && Value("ot") is { } ot && ot > 0 && ot < 990) return new Eta.ToEmpty((int)(ot * 6));
        return null;
    }
}
