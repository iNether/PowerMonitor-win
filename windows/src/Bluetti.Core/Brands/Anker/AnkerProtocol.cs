// SPDX-License-Identifier: GPL-2.0-or-later
// Anker SOLIX BLE building blocks: FF09 frames, fragments, TLV payloads,
// the manufacturer advertisement record, the session ciphers and the clock
// values the negotiation sends.
// Translated from Sources/BluettiCore/AnkerProtocol.swift; the ciphers use
// .NET's AES (CBC and GCM) in place of CryptoKit and AESCBC.swift.
//
// Ported from flip-dots/SolixBLE (https://github.com/flip-dots/SolixBLE),
// MIT License, Copyright (c) 2026 Harvey Lelliott — SolixBLE/constructs.py,
// advertisement.py, const.py, protocols/outer.py and utilities.py.

using System.Security.Cryptography;
using System.Text;

namespace Bluetti.Core.Brands;

static class AnkerChecksum
{
    public static byte Xor(IEnumerable<byte> bytes) => bytes.Aggregate((byte)0, (a, b) => (byte)(a ^ b));
    public static byte Sum8(IEnumerable<byte> bytes) => bytes.Aggregate((byte)0, (a, b) => (byte)(a + b));
}

// Frames

/// <summary>
/// One frame on the FF09 transport:
/// FF 09 | length LE16 (whole frame) | pattern 3 B | command 2 B | payload | XOR of all bytes before it.
/// </summary>
/// <param name="Pattern">03 &lt;composer&gt; &lt;channel&gt;; the channel routes the frame (01 negotiation, 0F/11 session).</param>
/// <param name="Command">High nibble: 0x8000 fragmented, 0x4000 encrypted; low 12 bits: message type (replies add 0x800).</param>
sealed record AnkerFrame(byte[] Pattern, ushort Command, byte[] Payload)
{
    public static readonly byte[] NegotiationPattern = [0x03, 0x00, 0x01];
    public static readonly byte[] SessionPattern = [0x03, 0x00, 0x0F];
    public const ushort FragmentedFlag = 0x8000;
    public const ushort EncryptedFlag = 0x4000;
    public const byte NegotiationChannel = 0x01;
    public static readonly IReadOnlySet<byte> SessionChannels = new HashSet<byte> { 0x0F, 0x11 };

    public bool Fragmented => (Command & FragmentedFlag) != 0;
    public bool Encrypted => (Command & EncryptedFlag) != 0;
    public ushort MessageType => (ushort)(Command & 0x0FFF);
    public byte Channel => Pattern.Length == 3 ? Pattern[2] : (byte)0;

    /// <summary>Parses one whole frame; null if the magic, length or checksum is wrong.</summary>
    public static AnkerFrame? Parse(byte[] bytes)
    {
        if (bytes.Length < 10 || bytes[0] != 0xFF || bytes[1] != 0x09
            || (bytes[2] | bytes[3] << 8) != bytes.Length
            || AnkerChecksum.Xor(bytes[..^1]) != bytes[^1]) return null;
        return new AnkerFrame(bytes[4..7], (ushort)(bytes[7] << 8 | bytes[8]), bytes[9..^1]);
    }

    public byte[] Encoded()
    {
        var length = 10 + Payload.Length;
        byte[] body = [0xFF, 0x09, (byte)(length & 0xFF), (byte)(length >> 8), .. Pattern,
            (byte)(Command >> 8), (byte)(Command & 0xFF), .. Payload];
        return [.. body, AnkerChecksum.Xor(body)];
    }
}

/// <summary>
/// Cuts a notification stream into whole frames. Notifications may hold part of
/// a frame or several frames; bytes that do not start a valid frame are dropped.
/// </summary>
sealed class AnkerFrameStream(AnkerFrameStream.Kind kind)
{
    public enum Kind
    {
        /// <summary>FF 09, length LE16 at offset 2, XOR checksum.</summary>
        Solix,
        /// <summary>757 / F1200: 09 FF, length LE16 at offset 7, sum % 256 checksum.</summary>
        PowerHouse,
    }

    readonly List<byte> _buffer = [];
    /// <summary>No real frame comes near this; a larger length means a corrupt header.</summary>
    const int MaxLength = 4096;

    byte[] Magic => kind == Kind.Solix ? [0xFF, 0x09] : [0x09, 0xFF];
    int LengthOffset => kind == Kind.Solix ? 2 : 7;

    public List<byte[]> Append(byte[] data)
    {
        _buffer.AddRange(data);
        var frames = new List<byte[]>();
        var magic = Magic;
        while (true)
        {
            // Resynchronise on the magic bytes.
            if (MagicIndex(magic) is not { } start)
            {
                var keep = _buffer.Count > 0 && _buffer[^1] == magic[0];
                _buffer.Clear();
                if (keep) _buffer.Add(magic[0]);
                break;
            }
            if (start > 0) _buffer.RemoveRange(0, start);
            if (_buffer.Count < LengthOffset + 2) break;
            var length = _buffer[LengthOffset] | _buffer[LengthOffset + 1] << 8;
            if (length < LengthOffset + 3 || length > MaxLength)
            {
                _buffer.RemoveAt(0);
                continue;
            }
            if (_buffer.Count < length) break;
            var frame = _buffer.GetRange(0, length).ToArray();
            var body = frame[..^1];
            var ok = kind == Kind.Solix ? AnkerChecksum.Xor(body) == frame[^1] : AnkerChecksum.Sum8(body) == frame[^1];
            if (ok)
            {
                frames.Add(frame);
                _buffer.RemoveRange(0, length);
            }
            else
            {
                _buffer.RemoveAt(0);
            }
        }
        return frames;
    }

    int? MagicIndex(byte[] magic)
    {
        for (var i = 0; i + 1 < _buffer.Count; i++)
            if (_buffer[i] == magic[0] && _buffer[i + 1] == magic[1]) return i;
        return null;
    }
}

/// <summary>
/// Joins fragmented payloads. A fragmented frame's payload starts with
/// index &lt;&lt; 4 | total (counting from 1); fragments are joined before decryption.
/// </summary>
sealed class AnkerFragments
{
    readonly Dictionary<string, List<byte[]>> _parts = [];

    /// <summary>Returns the whole payload once the last fragment is in, else null.</summary>
    public byte[]? Add(AnkerFrame frame)
    {
        if (frame.Payload.Length == 0) return null;
        var first = frame.Payload[0];
        int index = first >> 4, total = first & 0x0F;
        var key = Convert.ToHexString([.. frame.Pattern, (byte)(frame.Command >> 8), (byte)(frame.Command & 0xFF)]);
        var list = _parts.TryGetValue(key, out var l) ? l : [];
        list.Add(frame.Payload[1..]);
        // Out of order: start again, as SolixBLE does.
        if (index != list.Count)
        {
            _parts.Remove(key);
            return null;
        }
        if (total != list.Count)
        {
            _parts[key] = list;
            return null;
        }
        _parts.Remove(key);
        return [.. list.SelectMany(p => p)];
    }
}

// TLV payloads

/// <summary>
/// A decoded payload: an optional status byte (replies only; any first byte
/// below 0xA1, where tags start), then tag | length | bytes entries. The bytes
/// include the optional leading type byte, like SolixBLE's value_legacy.
/// </summary>
sealed class AnkerParams
{
    public byte? Status { get; }
    public Dictionary<byte, byte[]> Values { get; } = [];

    public AnkerParams(byte[] bytes)
    {
        var i = 0;
        if (bytes.Length > 0 && bytes[0] < 0xA1)
        {
            Status = bytes[0];
            i = 1;
        }
        while (i + 2 <= bytes.Length)
        {
            var tag = bytes[i];
            var length = bytes[i + 1];
            if (i + 2 + length > bytes.Length) break;
            Values[tag] = bytes[(i + 2)..(i + 2 + length)];
            i += 2 + length;
        }
    }

    public byte[]? this[byte tag] => Values.GetValueOrDefault(tag);

    /// <summary>Encodes entries in the given order; each value already holds its type byte if it has one.</summary>
    public static byte[] Encode(IEnumerable<(byte Tag, byte[] Value)> items)
    {
        var output = new List<byte>();
        foreach (var (tag, value) in items)
        {
            output.Add(tag);
            output.Add((byte)value.Length);
            output.AddRange(value);
        }
        return [.. output];
    }
}

// Advertisement

/// <summary>
/// The record Anker publishes under company ID 0xFFFF:
/// version | MAC 6 | bind type | product type 2 | SKU (3 or 4 ASCII) | capability?.
/// </summary>
sealed record AnkerAdvertRecord(byte Version, byte[] Mac, byte BindType, ushort ProductType, string Sku, byte? Capability)
{
    public const ushort CompanyId = 0xFFFF;
    /// <summary>Capability bit: the device takes the encrypted (AES-GCM) negotiation.</summary>
    public const byte EncryptedNegotiation = 0x04;

    /// <summary><paramref name="data"/> is the record without the company ID.</summary>
    public static AnkerAdvertRecord? Parse(byte[] data)
    {
        if (data.Length == 0) return null;
        var version = data[0];
        int skuLength;
        switch (version)
        {
            case 1: skuLength = 3; break;
            case 2: skuLength = 4; break;
            default: return null;
        }
        var end = 10 + skuLength;
        if (data.Length < end) return null;
        var skuBytes = data[10..end];
        if (skuBytes.Any(b => b >= 0x80)) return null;
        // Padded string: trailing NULs are padding.
        var sku = Encoding.ASCII.GetString([.. skuBytes.TakeWhile(b => b != 0)]);
        return new AnkerAdvertRecord(version, data[1..7], data[7], (ushort)(data[8] << 8 | data[9]), sku,
            data.Length > end ? data[end] : null);
    }

    /// <summary>The record in manufacturer data (company ID first, little-endian).</summary>
    public static AnkerAdvertRecord? FromManufacturerData(byte[]? m) =>
        m is { Length: > 2 } && m[0] == 0xFF && m[1] == 0xFF ? Parse(m[2..]) : null;
}

// Ciphers

static class AnkerCipher
{
    /// <summary>Static AES-GCM key, nonce and AAD of the encrypted negotiation before ECDH (const.py).</summary>
    public static readonly byte[] StaticKey = Convert.FromHexString("b8ff7422955d4eb6d554a2c470280559");
    public static readonly byte[] StaticNonce = Convert.FromHexString("6ba3e3f2f3a60f2971ce5d1f");
    public static readonly byte[] Aad = Convert.FromHexString("3322110077665544bbaa9988ffeeddcc");

    public static byte[] CbcEncrypt(byte[] key, byte[] iv, byte[] plain)
    {
        var pad = 16 - plain.Length % 16;
        return BluettiCrypto.AesCbcEncrypt(key, iv, [.. plain, .. Enumerable.Repeat((byte)pad, pad)]);
    }

    public static byte[] CbcDecrypt(byte[] key, byte[] iv, byte[] cipher)
    {
        var plain = BluettiCrypto.AesCbcDecrypt(key, iv, cipher);
        if (plain.Length == 0) throw new EncryptionException("bad PKCS#7 padding");
        var pad = plain[^1];
        if (pad < 1 || pad > 16 || pad > plain.Length || plain[^pad..].Any(b => b != pad))
            throw new EncryptionException("bad PKCS#7 padding");
        return plain[..^pad];
    }

    /// <summary>AES-GCM; the 16-byte tag follows the cipher text.</summary>
    public static byte[] GcmSeal(byte[] key, byte[] nonce, byte[] plain)
    {
        using var gcm = new AesGcm(key, 16);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        gcm.Encrypt(nonce, plain, cipher, tag, Aad);
        return [.. cipher, .. tag];
    }

    /// <summary>
    /// SolixBLE decrypts anyway when the tag fails; we drop such frames instead,
    /// because the XOR checksum already passed, so a bad tag means a wrong key.
    /// </summary>
    public static byte[] GcmOpen(byte[] key, byte[] nonce, byte[] sealedBytes)
    {
        if (sealedBytes.Length < 16) throw new EncryptionException("GCM payload too short");
        using var gcm = new AesGcm(key, 16);
        var plain = new byte[sealedBytes.Length - 16];
        gcm.Decrypt(nonce, sealedBytes.AsSpan(0, plain.Length), sealedBytes.AsSpan(plain.Length), plain, Aad);
        return plain;
    }
}

// Clock values sent during negotiation

static class AnkerClock
{
    /// <summary>Unix time, 4 bytes little-endian.</summary>
    public static byte[] Timestamp(DateTimeOffset now) => LittleEndian((uint)now.ToUnixTimeSeconds());

    /// <summary>UTC offset as int32 LE seconds *west* (POSIX sign), so east of UTC is negative.</summary>
    public static byte[] SecondsWest(TimeZoneInfo zone, DateTimeOffset now) =>
        LittleEndian(unchecked((uint)-(int)zone.GetUtcOffset(now).TotalSeconds));

    static byte[] LittleEndian(uint v) => [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)];

    /// <summary>
    /// The POSIX TZ string (e.g. EST5EDT,M3.2.0,M11.1.0): the footer of the
    /// zone's TZif file, as SolixBLE reads it from tzdata; else a fixed-offset form.
    /// </summary>
    public static string PosixString(TimeZoneInfo zone, DateTimeOffset now)
    {
        // Windows names its zones its own way; tzdata wants the IANA name.
        var id = zone.HasIanaId ? zone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        foreach (var dir in new[] { "/usr/share/zoneinfo/", "/var/db/timezone/zoneinfo/" })
        {
            try
            {
                var path = dir + id;
                if (File.Exists(path) && TzifFooter(File.ReadAllBytes(path)) is { } footer) return footer;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }
        // Windows has no tzdata files: build the same kind of string from the zone's own rules.
        if (FromRules(zone, now) is { } rules) return rules;
        return "UTC" + PosixOffset(zone.GetUtcOffset(now));
    }

    /// <summary>
    /// The POSIX TZ string from the zone's daylight saving rule in force at
    /// <paramref name="now"/>, e.g. &lt;+02&gt;-2&lt;+03&gt;,M3.5.0/3,M10.5.0/4 for Kyiv; null
    /// when the zone keeps one offset all year. Windows has no zone abbreviations, so the
    /// names are numeric, as tzdata writes them for zones without letters. Windows gives
    /// the start in standard time and the end in daylight time, as POSIX does.
    /// </summary>
    internal static string? FromRules(TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).DateTime.Date;
        var rule = zone.GetAdjustmentRules().FirstOrDefault(r => r.DateStart <= today && today <= r.DateEnd);
        if (rule is null || rule.DaylightDelta == TimeSpan.Zero) return null;
        var standard = zone.BaseUtcOffset + rule.BaseUtcOffsetDelta;
        var daylight = standard + rule.DaylightDelta;
        // The daylight offset is left out when it is one hour ahead, its default, as tzdata does.
        return PosixName(standard) + PosixOffset(standard) + PosixName(daylight)
            + (rule.DaylightDelta == TimeSpan.FromHours(1) ? "" : PosixOffset(daylight))
            + "," + PosixRule(rule.DaylightTransitionStart) + "," + PosixRule(rule.DaylightTransitionEnd);
    }

    /// <summary>A UTC offset the POSIX way, in hours west: -2 for UTC+2, 5 for UTC-5, -5:30 for UTC+5:30.</summary>
    static string PosixOffset(TimeSpan utcOffset)
    {
        var west = -(int)Math.Round(utcOffset.TotalSeconds);
        int h = Math.Abs(west) / 3600, m = Math.Abs(west) % 3600 / 60;
        return (west < 0 ? "-" : "") + h + (m > 0 ? $":{m:00}" : "");
    }

    /// <summary>A numeric zone name like tzdata's: &lt;+02&gt;, &lt;-0330&gt;.</summary>
    static string PosixName(TimeSpan utcOffset)
    {
        var east = (int)Math.Round(utcOffset.TotalMinutes);
        int h = Math.Abs(east) / 60, m = Math.Abs(east) % 60;
        return $"<{(east < 0 ? "-" : "+")}{h:00}{(m > 0 ? $"{m:00}" : "")}>";
    }

    /// <summary>
    /// One transition: Mm.w.d (week 5 is the last, as on Windows) or Jn for a fixed date,
    /// then /time unless it is the default 02:00. Windows writes midnight at the end of a
    /// day as 23:59:59.999, which rounds to /24.
    /// </summary>
    static string PosixRule(TimeZoneInfo.TransitionTime t)
    {
        var date = t.IsFixedDateRule
            // Jn counts days 1-365 and never Feb 29.
            ? $"J{new DateTime(2001, t.Month, Math.Min(t.Day, DateTime.DaysInMonth(2001, t.Month))).DayOfYear}"
            : $"M{t.Month}.{t.Week}.{(int)t.DayOfWeek}";
        var seconds = (int)Math.Round(t.TimeOfDay.TimeOfDay.TotalSeconds);
        if (seconds == 7200) return date;
        int h = seconds / 3600, m = seconds % 3600 / 60, s = seconds % 60;
        return date + "/" + h + (m > 0 || s > 0 ? $":{m:00}" : "") + (s > 0 ? $":{s:00}" : "");
    }

    /// <summary>TZif v2+ files end with \n&lt;POSIX TZ&gt;\n.</summary>
    public static string? TzifFooter(byte[] data)
    {
        if (data.Length < 4 || !data.AsSpan(0, 4).SequenceEqual("TZif"u8) || data[^1] != 0x0A) return null;
        var body = data[..^1];
        var start = Array.LastIndexOf(body, (byte)0x0A);
        if (start < 0) return null;
        var footer = body[(start + 1)..];
        if (footer.Length == 0 || footer.Any(b => b < 0x20 || b >= 0x7F)) return null;
        return Encoding.ASCII.GetString(footer);
    }
}
