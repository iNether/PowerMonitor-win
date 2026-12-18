// SPDX-License-Identifier: GPL-2.0-or-later
// DJI Power BLE protocol codec: DUML v1 frames, the original Power 1000's
// transport cipher, keyed configuration records and the 0x61 power report.
// Translated from Sources/BluettiCore/DJIDuml.swift.
//
// Ported from zuyan9/ha-dji-power-ble (custom_components/dji_power_ble/duml.py,
// device.py and docs/protocol.md, commit 01a5be9), licensed under the BSD Zero
// Clause License (0BSD). That repository carries no copyright line. Only the
// parts the menu needs are ported: framing, authentication, the power report,
// the port switch list (0x0D) and the station rules (0x0E).

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bluetti.Core.Brands;

internal static class DjiDuml
{
    /// <summary>Address of the app (sender of requests).</summary>
    public const byte AppAddress = 0x02;
    /// <summary>Address of the station.</summary>
    public const byte StationAddress = 0xAB;
    public const byte CommandSet = 0x5A;

    public const byte GetCommand = 0x60;
    public const byte ReportCommand = 0x61;
    public const byte SettingsCommand = 0x62;
    public const byte SetCommand = 0x63;
    public const byte AuthCommand = 0x6A;

    public const byte PowerSwitchKey = 0x0D;
    public const byte RulesKey = 0x0E;

    /// <summary>Station rule with which DJI Home offers per-port USB and SDC switches.</summary>
    public const int PortSwitchRule = 11;
    /// <summary>Station rule that makes port writes carry the whole switch list.</summary>
    public const int FullListRule = 21;

    /// <summary>
    /// Keys DJI Home reads at connection: base info, network, charge limits,
    /// reserve, display, power switches, rules and timezone.
    /// </summary>
    public static readonly byte[] InitialConfigKeys = [0x00, 0x02, 0x05, 0x06, 0x0C, 0x0D, 0x0E, 0x15];

    /// <summary>
    /// The client rules record DJI Home 1.6.9 sends with each SET: a u16 LE text
    /// length, then ASCII hex.
    /// </summary>
    public static readonly byte[] ClientRules = [0x0C, 0x00, .. Encoding.ASCII.GetBytes("1e00efffff3f")];

    // Checksums

    /// <summary>DUML header CRC8: reflected polynomial 0x8C, initial value 0x77.</summary>
    public static byte Crc8(ReadOnlySpan<byte> data)
    {
        byte value = 0x77;
        foreach (var b in data)
        {
            value ^= b;
            for (var i = 0; i < 8; i++) value = (value & 1) != 0 ? (byte)((value >> 1) ^ 0x8C) : (byte)(value >> 1);
        }
        return value;
    }

    /// <summary>DUML frame CRC16: reflected polynomial 0x8408, initial value 0x3692.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort value = 0x3692;
        foreach (var b in data)
        {
            value ^= b;
            for (var i = 0; i < 8; i++) value = (value & 1) != 0 ? (ushort)((value >> 1) ^ 0x8408) : (ushort)(value >> 1);
        }
        return value;
    }

    // Original Power 1000 transport

    /// <summary>Encryption type in the low nibble of the frame attributes.</summary>
    public const byte Power1000EncryptionType = 0x06;
    // Fixed transport key and IV of the original Power 1000, independent of the pair key.
    static readonly byte[] Power1000Key = HexBytes("c2ffbc72909d78a160082c3c256e28365899c3d374fc3e6078ea7fbf533fdf29");
    static readonly byte[] Power1000Iv = HexBytes("bf85b37e2b370a4ab754768d04e6e3d6");

    /// <summary>AES-256-CBC with PKCS#7 padding.</summary>
    public static byte[] EncryptPower1000(byte[] payload)
    {
        if (payload.Length == 0) throw new DriverException("cannot encrypt an empty payload");
        var pad = 16 - payload.Length % 16;
        using var aes = Aes.Create();
        aes.Key = Power1000Key;
        byte[] padded = [.. payload, .. Enumerable.Repeat((byte)pad, pad)];
        return aes.EncryptCbc(padded, Power1000Iv, PaddingMode.None);
    }

    /// <summary>Reverses <see cref="EncryptPower1000"/>, checking every padding byte.</summary>
    public static byte[] DecryptPower1000(byte[] payload)
    {
        if (payload.Length == 0 || payload.Length % 16 != 0)
            throw new DriverException("encrypted payload must contain complete AES blocks");
        using var aes = Aes.Create();
        aes.Key = Power1000Key;
        var plain = aes.DecryptCbc(payload, Power1000Iv, PaddingMode.None);
        int pad = plain[^1];
        if (pad is < 1 or > 16 || plain.AsSpan(plain.Length - pad).ContainsAnyExcept((byte)pad))
            throw new DriverException("invalid encrypted payload padding");
        return plain[..^pad];
    }

    // Pair key

    /// <summary>The 32-character hex pair key as the lower-case ASCII bytes it is sent as, or null.</summary>
    public static byte[]? NormalizePairKey(string value)
    {
        var key = value.Trim().ToLowerInvariant();
        if (key.Length != 32 || !key.All(Uri.IsHexDigit)) return null;
        return Encoding.ASCII.GetBytes(key);
    }

    // Nested records

    public sealed record Tlv(ushort Tag, byte[] Value)
    {
        public bool Equals(Tlv? other) => other is not null && Tag == other.Tag && Value.AsSpan().SequenceEqual(other.Value);
        public override int GetHashCode() => HashCode.Combine(Tag, Value.Length);
    }

    /// <summary>
    /// Sequential <c>tag:u16, length:u16, value</c> records. Non-strict parsing stops at
    /// a truncated record; strict parsing rejects it and any trailing bytes.
    /// </summary>
    public static List<Tlv> ParseTlvs(byte[] data, bool strict = false)
    {
        var records = new List<Tlv>();
        var offset = 0;
        while (offset + 4 <= data.Length)
        {
            var tag = U16(data, offset);
            var end = offset + 4 + U16(data, offset + 2);
            if (end > data.Length)
            {
                if (strict) throw new DriverException("record exceeds its container");
                break;
            }
            records.Add(new Tlv(tag, data[(offset + 4)..end]));
            offset = end;
        }
        if (strict && offset != data.Length) throw new DriverException("trailing bytes in record container");
        return records;
    }

    static IEnumerable<byte[]> Values(IEnumerable<Tlv> records, ushort tag) =>
        records.Where(r => r.Tag == tag).Select(r => r.Value);

    // Keyed configuration (0x60 / 0x62 / 0x63)

    /// <summary>The 16-byte header: record slot, marker 0x0010, Unix time in ms, padding.</summary>
    public static byte[] KeyedHeader(ulong timestampMs)
    {
        var header = new List<byte> { 0x00, 0x00, 0x10, 0x00 };
        for (var i = 0; i < 8; i++) header.Add((byte)(timestampMs >> (8 * i)));
        header.AddRange([0, 0, 0, 0]);
        return [.. header];
    }

    /// <summary>A keyed SET body: header, then <c>key, 0x10, length:u16, value</c> per entry.</summary>
    public static byte[] KeyedPayload(IEnumerable<(byte Key, byte[] Value)> entries, ulong timestampMs)
    {
        var payload = new List<byte>(KeyedHeader(timestampMs));
        foreach (var (key, value) in entries)
        {
            payload.AddRange([key, 0x10, .. Le16(value.Length), .. value]);
        }
        return [.. payload];
    }

    /// <summary>A GET body: operation 0, then each key followed by 0x10.</summary>
    public static byte[] GetPayload(IEnumerable<byte> keys) => [0x00, .. keys.SelectMany(k => new byte[] { k, 0x10 })];

    /// <summary>Parses the keyed records of a 0x60 response, 0x62 report or 0x63 ACK.</summary>
    public static Dictionary<byte, byte[]> KeyedValues(byte[] payload)
    {
        // Check the shared header first: its timestamp can contain the GET marker.
        byte[] body;
        if (payload.Length >= 16 && payload[2] == 0x10 && payload[3] == 0x00) body = payload[16..];
        else if (payload.Length >= 20 && payload[6] == 0x10 && payload[7] == 0x00)
            body = payload[20..]; // GET response: u32 status, then the header
        else body = payload;
        var values = new Dictionary<byte, byte[]>();
        var offset = 0;
        while (offset + 4 <= body.Length)
        {
            var end = offset + 4 + U16(body, offset + 2);
            if (body[offset + 1] != 0x10 || end > body.Length) throw new DriverException("malformed keyed record");
            values[body[offset]] = body[(offset + 4)..end];
            offset = end;
        }
        if (offset != body.Length) throw new DriverException("trailing bytes in keyed payload");
        return values;
    }

    /// <summary>Checks that a 0x63 ACK has a zero status for every written key.</summary>
    public static bool SetAccepted(byte[] payload, IEnumerable<byte> keys)
    {
        Dictionary<byte, byte[]> statuses;
        try { statuses = KeyedValues(payload); }
        catch (DriverException) { return false; }
        return keys.All(k => statuses.TryGetValue(k, out var s) && s.AsSpan().SequenceEqual(new byte[] { 0, 0, 0, 0 }));
    }

    // Power switches (key 0x0D)

    /// <summary>
    /// One reported port switch. Types: 2 AC, 3 USB-A, 4 USB-C, 5 SDC, 6 SDC Lite,
    /// 7 car outlet. Switch: 1 on, 2 off.
    /// </summary>
    public readonly record struct SwitchRow(byte Type, byte Seq, byte Sw);

    public static List<SwitchRow> ParsePowerSwitches(byte[] value)
    {
        var rows = new List<SwitchRow>();
        foreach (var record in ParseTlvs(value, strict: true))
        {
            var row = record.Value;
            if (row.Length < 3) throw new DriverException("power-switch record must contain at least three bytes");
            if (rows.Any(r => r.Type == row[0] && r.Seq == row[1]))
                throw new DriverException("duplicate power-switch type and sequence");
            rows.Add(new SwitchRow(row[0], row[1], row[2]));
        }
        return rows;
    }

    /// <summary>
    /// The station rules: a u16 LE text length and ASCII hex (maybe NUL-ended)
    /// holding a u16 LE rule count and a little-endian mask. Text shorter than
    /// four characters means no rules, as in DJI Home.
    /// </summary>
    public static List<int> ParseRules(byte[] value)
    {
        if (value.Length < 2 || value.Length != 2 + U16(value, 0))
            throw new DriverException("rules record length does not match its text");
        var text = value.Skip(2).TakeWhile(b => b != 0).ToArray();
        if (text.Length < 4) return [];
        if (text.Length % 2 != 0 || !text.All(b => b < 0x80 && Uri.IsHexDigit((char)b)))
            throw new DriverException("rules record is not hexadecimal text");
        var bytes = HexBytes(Encoding.ASCII.GetString(text));
        int count = U16(bytes, 0);
        var mask = bytes[2..];
        return Enumerable.Range(0, count).Where(n => n / 8 < mask.Length && (mask[n / 8] >> (n % 8) & 1) == 1).ToList();
    }

    /// <summary>
    /// SET payload switching the given rows, keeping every other byte. With the
    /// full-list rule the whole list goes out; otherwise only the first target row
    /// (callers send one SET per row). Rows are re-tagged 0x000D as DJI Home does.
    /// </summary>
    public static byte[] SwitchSetPayload(byte[] current, IReadOnlyList<SwitchRow> targets, bool on, bool fullList,
        ulong timestampMs)
    {
        var rows = new List<byte[]>();
        foreach (var record in ParseTlvs(current, strict: true))
        {
            var row = record.Value;
            var isTarget = row.Length >= 3 && targets.Any(t => t.Type == row[0] && t.Seq == row[1]);
            if (isTarget) row[2] = (byte)(on ? 1 : 2);
            if (fullList || isTarget) rows.Add(row);
            if (!fullList && isTarget) break;
        }
        if (rows.Count == 0) throw new DriverException("switch is absent from the current snapshot");
        byte[] value = [.. rows.SelectMany(r => (byte[])[.. Le16(PowerSwitchKey), .. Le16(r.Length), .. r])];
        return KeyedPayload([(PowerSwitchKey, value), (RulesKey, ClientRules)], timestampMs);
    }

    // Power report (0x61)

    /// <summary>
    /// One interface record. Groups: 1 AC input ("power"), 2 AC, 3 USB, 4 SDC,
    /// 5 car outlet, 6 XT60.
    /// </summary>
    public readonly record struct Port(byte Group, byte Seq, byte Type, byte SwitchState, int OutputW, int InputW);

    public sealed record Report
    {
        /// <summary>Battery percentage, 0-100.</summary>
        public double? BatteryPercent { get; init; }
        /// <summary>Minutes to full (time type 1) or to empty (0 or 2).</summary>
        public int? DurationMin { get; init; }
        public byte? TimeType { get; init; }
        /// <summary>Station totals.</summary>
        public int? OutputW { get; init; }
        public int? InputW { get; init; }
        /// <summary>Null when the report has no power record.</summary>
        public IReadOnlyList<Port>? Ports { get; init; }
    }

    /// <summary>Decodes a battery and power push. Battery and power records can come separately.</summary>
    public static Report ParseReport(byte[] payload)
    {
        // Pushes have the 16-byte keyed header; accept a bare record tree too.
        var body = payload.Length >= 20 && payload[2] == 0x10 && payload[3] == 0x00 ? payload[16..] : payload;
        var top = ParseTlvs(body);
        var report = new Report();

        if (Values(top, 0x3020).FirstOrDefault() is { Length: >= 9 } battery)
            report = report with
            {
                BatteryPercent = U16(battery, 0) / 100.0,
                DurationMin = U16(battery, 2),
                TimeType = battery[4],
            };

        if (Values(top, 0x3030).FirstOrDefault() is not { Length: >= 4 } power) return report;
        var ports = new List<Port>();
        foreach (var container in Values(ParseTlvs(power[4..]), 0x3031))
            foreach (var group in Values(ParseTlvs(container), 0x3032).Where(g => g.Length > 0))
                foreach (var wrapper in Values(ParseTlvs(group[1..]), 0x3033))
                    foreach (var port in Values(ParseTlvs(wrapper), 0x3034).Where(p => p.Length >= 7))
                        ports.Add(new Port(group[0], port[0], port[1], port[2], U16(port, 3), U16(port, 5)));
        return report with { OutputW = U16(power, 0), InputW = U16(power, 2), Ports = ports };
    }

    // Byte helpers

    public static ushort U16(byte[] bytes, int offset) => (ushort)(bytes[offset] | bytes[offset + 1] << 8);

    public static byte[] Le16(int value) => [(byte)(value & 0xFF), (byte)((value >> 8) & 0xFF)];

    /// <summary>Pairs of hex digits to bytes; a bad pair reads 0 and a trailing odd digit is dropped.</summary>
    public static byte[] HexBytes(string hex)
    {
        var result = new byte[hex.Length / 2];
        for (var i = 0; i < result.Length; i++)
            result[i] = byte.TryParse(hex.AsSpan(2 * i, 2), NumberStyles.AllowHexSpecifier, null, out var b) ? b : (byte)0;
        return result;
    }
}

/// <summary>
/// One DUML v1 frame:
/// <c>55 | len lo | ver&lt;&lt;2 + len hi | CRC8 | sender | receiver | seq LE16 | attributes | cmd set | cmd | payload | CRC16 LE</c>.
/// </summary>
/// <param name="Flags">Bit 7 marks a response; the low nibble is the payload encryption type.</param>
internal sealed record DjiFrame(byte Source, byte Destination, ushort Sequence, byte Flags, byte CommandSet,
    byte CommandId, byte[] Payload, byte Version = 1)
{
    public byte EncryptionType => (byte)(Flags & 0x0F);
    public bool IsResponse => (Flags & 0x80) != 0;

    public bool Equals(DjiFrame? other) =>
        other is not null && Source == other.Source && Destination == other.Destination && Sequence == other.Sequence
        && Flags == other.Flags && CommandSet == other.CommandSet && CommandId == other.CommandId
        && Version == other.Version && Payload.AsSpan().SequenceEqual(other.Payload);

    public override int GetHashCode() => HashCode.Combine(Source, Destination, Sequence, Flags, CommandId, Payload.Length);

    public byte[] Encode()
    {
        byte[] body = [Source, Destination, (byte)(Sequence & 0xFF), (byte)(Sequence >> 8), Flags, CommandSet, CommandId, .. Payload];
        var length = body.Length + 6; // payload limit (1 KiB) is far above anything sent here
        byte[] prefix = [0x55, (byte)(length & 0xFF), (byte)(Version << 2 | (length >> 8) & 0x03)];
        byte[] frame = [.. prefix, DjiDuml.Crc8(prefix), .. body];
        var crc = DjiDuml.Crc16(frame);
        return [.. frame, (byte)(crc & 0xFF), (byte)(crc >> 8)];
    }

    /// <summary>Validates and decodes one complete frame.</summary>
    public static DjiFrame? Decode(byte[] frame)
    {
        if (frame.Length < 13 || frame[0] != 0x55
            || (frame[1] | (frame[2] & 0x03) << 8) != frame.Length
            || frame[3] != DjiDuml.Crc8(frame.AsSpan(0, 3))
            || DjiDuml.U16(frame, frame.Length - 2) != DjiDuml.Crc16(frame.AsSpan(0, frame.Length - 2)))
            return null;
        return new DjiFrame(frame[4], frame[5], DjiDuml.U16(frame, 6), frame[8], frame[9], frame[10],
            frame[11..^2], (byte)(frame[2] >> 2));
    }
}

/// <summary>
/// Reassembles frames from notifications, which can split frames at any byte
/// or carry several, and resynchronises on the next valid 0x55 frame.
/// </summary>
internal sealed class DjiFrameStream
{
    readonly List<byte> _buffer = [];

    public List<DjiFrame> Feed(byte[] data)
    {
        _buffer.AddRange(data);
        var frames = new List<DjiFrame>();
        while (_buffer.Count > 0)
        {
            var start = _buffer.IndexOf(0x55);
            if (start < 0)
            {
                _buffer.Clear();
                break;
            }
            _buffer.RemoveRange(0, start);
            if (_buffer.Count < 4) break;
            var length = _buffer[1] | (_buffer[2] & 0x03) << 8;
            if (length < 13)
            {
                _buffer.RemoveAt(0);
                continue;
            }
            if (_buffer.Count < length) break;
            // A false 0x55 inside corrupt data must not swallow a valid frame after it.
            if (DjiFrame.Decode(_buffer.GetRange(0, length).ToArray()) is not { } frame)
            {
                _buffer.RemoveAt(0);
                continue;
            }
            _buffer.RemoveRange(0, length);
            frames.Add(frame);
        }
        return frames;
    }
}
