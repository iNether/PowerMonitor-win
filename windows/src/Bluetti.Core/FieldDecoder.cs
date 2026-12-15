// SPDX-License-Identifier: GPL-2.0-or-later
// Parses register fields out of a read payload. Bluetooth rules follow
// parseField in Sources/BluettiCore/Protocol.swift (bluetti-bt-lib); Modbus
// TCP rules follow bluetti-modbus, which reads the same JSON maps.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Bluetti.Core;

/// <summary>A parsed register value: a number, an on/off flag or text.</summary>
public abstract record FieldValue
{
    public sealed record Number(double Value) : FieldValue;
    public sealed record Flag(bool Value) : FieldValue;
    public sealed record Text(string Value) : FieldValue;

    public double? AsNumber => (this as Number)?.Value;
    public bool? AsFlag => (this as Flag)?.Value;
    public string? AsText => (this as Text)?.Value;

    // Sealed, so the derived records print their value and not a record dump.
    public sealed override string ToString() => this switch
    {
        Number n => n.Value.ToString(CultureInfo.InvariantCulture),
        Flag f => f.Value ? "on" : "off",
        Text t => t.Value,
        _ => "",
    };
}

public static class FieldDecoder
{
    /// <summary>
    /// Parses <paramref name="field"/> out of <paramref name="payload"/>, which holds the
    /// registers from <paramref name="groupAddr"/> on. Returns null for values the
    /// Mac app would discard (out of range, not 0/1 for a switch, unknown enum value).
    /// </summary>
    public static FieldValue? Parse(FieldSpec field, ReadOnlySpan<byte> payload, int groupAddr, Transport transport,
        int protocolVersion = 1)
    {
        var off = 2 * (field.Address - groupAddr);
        var len = 2 * field.Size;
        if (off < 0 || off + len > payload.Length) return null;
        var data = payload.Slice(off, len);
        var u16 = BinaryPrimitives.ReadUInt16BigEndian(data);

        switch (field.Content)
        {
            case "uint" or "uint16" or "uint32":
            {
                double raw = field.Size >= 2 ? BinaryPrimitives.ReadUInt32BigEndian(data) : u16;
                var v = Scaled(field, raw);
                return v >= 0 && InRange(field, v) ? new FieldValue.Number(v) : null;
            }
            case "int" or "int16":
            {
                double raw = field.Size >= 2 ? BinaryPrimitives.ReadInt32BigEndian(data) : (short)u16;
                var v = Scaled(field, raw);
                return InRange(field, v) ? new FieldValue.Number(v) : null;
            }
            case "float32":
            {
                var v = Scaled(field, BinaryPrimitives.ReadSingleBigEndian(data));
                return double.IsFinite(v) && InRange(field, v) ? new FieldValue.Number(v) : null;
            }
            case "bool":
                return u16 is 0 or 1 ? new FieldValue.Flag(u16 == 1) : null;
            case "enum":
                if (field.Size > 1) return new FieldValue.Text(Convert.ToHexString(data)); // bit flags, e.g. warnings
                return field.Options is not null && RegisterMaps.Enums.TryGetValue(field.Options, out var names) &&
                       names.TryGetValue(u16, out var name)
                    ? new FieldValue.Text(name)
                    : null;
            case "string":
                // Bluetooth: plain on V1 stations, byte-swapped on V2 (bluetti-bt-lib's
                // SwapStringField for device_type at 110). Modbus TCP: bluetti-modbus
                // reads "string" with the bytes of each register swapped.
                return new FieldValue.Text(Ascii(data, swapped: transport == Transport.ModbusTcp || protocolVersion >= 2));
            case "string_swapped" or "swstring":
                // Over Modbus TCP "swapped" means the plain byte order (bluetti-modbus).
                return new FieldValue.Text(Ascii(data, swapped: transport == Transport.Bluetooth));
            case "serial":
                return new FieldValue.Text(Words(data, lowFirst: true).ToString(CultureInfo.InvariantCulture));
            case "version":
                return new FieldValue.Text(transport == Transport.Bluetooth
                    ? (Words(data, lowFirst: true) / 100.0).ToString("0.00", CultureInfo.InvariantCulture)
                    : Dotted3((long)Words(data, lowFirst: true)));
            case "version2":
            {
                var raw = (long)Words(data, lowFirst: true);
                return new FieldValue.Text($"{raw / 100}.{raw % 100:00}");
            }
            default:
                return null;
        }
    }

    static double Scaled(FieldSpec f, double raw) => f.Scale is { } s ? Math.Round(raw * s, 4) : raw;

    static bool InRange(FieldSpec f, double v) => (f.Min is null || v >= f.Min) && (f.Max is null || v <= f.Max);

    /// <summary>Registers as one unsigned number, lowest register first or highest first.</summary>
    static ulong Words(ReadOnlySpan<byte> data, bool lowFirst)
    {
        ulong v = 0;
        var n = data.Length / 2;
        for (var i = 0; i < n; i++)
        {
            ulong w = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(2 * i, 2));
            v |= w << (16 * (lowFirst ? i : n - 1 - i));
        }
        return v;
    }

    static string Dotted3(long raw) => $"{raw / 10000}.{raw / 100 % 100:00}.{raw % 100:00}";

    static string Ascii(ReadOnlySpan<byte> data, bool swapped)
    {
        var bytes = data.ToArray();
        if (swapped)
            for (var i = 0; i + 1 < bytes.Length; i += 2)
                (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
        var end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0) end--;
        var sb = new StringBuilder(end);
        foreach (var b in bytes.AsSpan(0, end))
            if (b < 0x80) sb.Append((char)b);
        return sb.ToString();
    }
}
