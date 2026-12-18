// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/EcoFlowPacket.swift.
//
// EcoFlow BLE framing: checksums, the inner 0xAA packet and the outer
// 0x5A5A frame, plus the reassemblers for each encrypt_type.
//
// Ported from rabits/ha-ef-ble (https://github.com/rabits/ha-ef-ble),
// custom_components/ef_ble/eflib/{crc,packet,encpacket,frame_assembler}.py,
// Apache License 2.0, Copyright (c) rabits and the ha-ef-ble contributors.
// Modified: rewritten in Swift, then C#, without the V4 packet format (not used
// by the portable stations supported here). Cross-checked with
// arselzer/ecoflow-bluetooth (MIT, Copyright (c) 2026 arselzer),
// docs/reverse-engineering-notes.md.

namespace Bluetti.Core.Brands;

internal static class EcoFlowCrc
{
    /// <summary>CRC-8/SMBUS: poly 0x07, init 0, no reflection. Covers the first 4 header bytes.</summary>
    public static byte Crc8(ReadOnlySpan<byte> bytes)
    {
        byte crc = 0;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        }
        return crc;
    }

    /// <summary>CRC-16/ARC: poly 0x8005 reflected (0xA001), init 0. Unlike Bluetti's MODBUS CRC, init is 0.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}

/// <summary>
/// The inner packet ("V2/V3/V19"):
/// <c>AA ver lenLE16 crc8 0D seq(4) 00 00 src dst [dsrc ddst] cmdSet cmdId payload crc16LE</c>.
/// dsrc/ddst exist only for version 3 and up. Version 0x13 ("V19", gen3 telemetry)
/// XORs the payload with seq[0].
/// </summary>
internal sealed record EcoFlowPacket
{
    public byte Src { get; init; }
    public byte Dst { get; init; }
    public byte CmdSet { get; init; }
    public byte CmdId { get; init; }
    public byte[] Payload { get; init; }
    public byte Dsrc { get; init; } = 1;
    public byte Ddst { get; init; } = 1;
    public byte Version { get; init; }
    public byte[] Seq { get; init; } = [0, 0, 0, 0];

    public EcoFlowPacket(byte src, byte dst, byte cmdSet, byte cmdId, byte[]? payload = null, byte version = 3)
    {
        Src = src;
        Dst = dst;
        CmdSet = cmdSet;
        CmdId = cmdId;
        Payload = payload ?? [];
        Version = version;
    }

    public enum ParseError { BadPrefix, TooShort, BadHeaderCrc, BadCrc }

    public sealed class ParseException(ParseError error) : Exception($"EcoFlow packet: {error}")
    {
        public ParseError Error { get; } = error;
    }

    public bool Equals(EcoFlowPacket? other) =>
        other is not null && Src == other.Src && Dst == other.Dst && CmdSet == other.CmdSet && CmdId == other.CmdId
        && Dsrc == other.Dsrc && Ddst == other.Ddst && Version == other.Version
        && Payload.AsSpan().SequenceEqual(other.Payload) && Seq.AsSpan().SequenceEqual(other.Seq);

    public override int GetHashCode() => HashCode.Combine(Src, Dst, CmdSet, CmdId, Version, Payload.Length);

    public override string ToString() =>
        $"EcoFlowPacket({Src:X2}->{Dst:X2} {CmdSet:X2}:{CmdId:X2} v{Version:X2} seq {Convert.ToHexString(Seq)} {Convert.ToHexString(Payload)})";

    public byte[] Bytes()
    {
        var out_ = new List<byte> { 0xAA, Version, (byte)(Payload.Length & 0xFF), (byte)(Payload.Length >> 8) };
        out_.Add(EcoFlowCrc.Crc8(out_.ToArray()));
        out_.Add(0x0D); // product byte, always 0x0D from the app side
        out_.AddRange(Seq);
        out_.AddRange([0, 0]);
        out_.AddRange([Src, Dst]);
        if (Version >= 3) out_.AddRange([Dsrc, Ddst]);
        out_.AddRange([CmdSet, CmdId]);
        out_.AddRange(Payload);
        var crc = EcoFlowCrc.Crc16(out_.ToArray());
        out_.AddRange([(byte)(crc & 0xFF), (byte)(crc >> 8)]);
        return [.. out_];
    }

    /// <summary>Parses one whole packet. <paramref name="xorPayload"/> undoes the seq[0] XOR the gen3 and
    /// Delta 2 / Delta Pro stations apply to telemetry.</summary>
    public static EcoFlowPacket Parse(byte[] data, bool xorPayload)
    {
        if (data.Length == 0 || data[0] != 0xAA) throw new ParseException(ParseError.BadPrefix);
        if (data.Length < 5) throw new ParseException(ParseError.TooShort);
        var versionByte = data[1];
        var version = versionByte & 0x0F;
        // "Sentinel" frames (0x13) are not CRC16-checked by the reference.
        var sentinel = (versionByte & 0x10) != 0;
        // Versions below 2 take the long layout too, so they need as many bytes as V3.
        if ((version == 2 && data.Length < 18) || (version != 2 && data.Length < 20)) throw new ParseException(ParseError.TooShort);
        var length = data[2] | data[3] << 8;
        if (!sentinel && !(data[^2] == 0xBB && data[^1] == 0xBB))
        {
            var crc = (ushort)(data[^2] | data[^1] << 8);
            if (EcoFlowCrc.Crc16(data.AsSpan(0, data.Length - 2)) != crc) throw new ParseException(ParseError.BadCrc);
        }
        if (EcoFlowCrc.Crc8(data.AsSpan(0, 4)) != data[4]) throw new ParseException(ParseError.BadHeaderCrc);
        var seq = data[6..10];
        byte dsrc, ddst, cmdSet, cmdId;
        int start;
        if (version == 2)
        {
            (dsrc, ddst, cmdSet, cmdId, start) = (0, 0, data[14], data[15], 16);
        }
        else
        {
            (dsrc, ddst, cmdSet, cmdId, start) = (data[14], data[15], data[16], data[17], 18);
        }
        byte[] payload = [];
        if (length > 0)
        {
            payload = data[Math.Min(start, data.Length)..Math.Min(start + length, data.Length)];
            // ha-ef-ble XORs every packet of these models; arselzer found that plain
            // V3 packets (the 0x35 auth replies) are not XORed, so only V2 and 0x13 are.
            if (xorPayload && seq[0] != 0 && versionByte != 0x03)
                payload = payload.Select(b => (byte)(b ^ seq[0])).ToArray();
            if (sentinel && payload.Length >= 2 && payload[^2] == 0xBB && payload[^1] == 0xBB) payload = payload[..^2];
        }
        return new EcoFlowPacket(data[12], data[13], cmdSet, cmdId, payload, versionByte) { Dsrc = dsrc, Ddst = ddst, Seq = seq };
    }

    /// <summary>Length of the whole packet starting at <paramref name="header"/> (needs 5 bytes), as the
    /// plain-text reassembler counts it.</summary>
    public static int FrameLength(ReadOnlySpan<byte> header)
    {
        var length = header[2] | header[3] << 8;
        // 5-byte header + addressing/command block + payload + CRC16
        return 5 + ((header[1] & 0x0F) >= 3 ? 15 : 13) + length;
    }
}

/// <summary>Outer frame (encrypt_type 7): <c>5A 5A type&lt;&lt;4 01 lenLE16 payload crc16LE</c>, where len counts payload + CRC.</summary>
internal static class EcoFlowFrame
{
    public const byte CommandType = 0; // plain handshake frames
    public const byte ProtocolType = 1; // AES-encrypted inner packets

    public static byte[] Encode(byte type, byte[] payload)
    {
        var length = payload.Length + 2;
        byte[] head = [0x5A, 0x5A, (byte)(type << 4), 0x01, (byte)(length & 0xFF), (byte)(length >> 8)];
        byte[] body = [.. head, .. payload];
        var crc = EcoFlowCrc.Crc16(body);
        return [.. body, (byte)(crc & 0xFF), (byte)(crc >> 8)];
    }
}

/// <summary>Finds whole 0x5A5A frames in a stream of notifications. Frames may be split
/// across notifications or several may arrive in one (ha-ef-ble issue #569).</summary>
internal sealed class EcoFlowFrameReader
{
    List<byte> buffer = [];

    /// <summary>Returns (frame type, payload) for every complete frame with a valid CRC.</summary>
    public List<(byte Type, byte[] Payload)> Feed(byte[] data)
    {
        var d = buffer;
        d.AddRange(data);
        buffer = [];
        var frames = new List<(byte Type, byte[] Payload)>();
        while (d.Count > 0)
        {
            if (Prefix(d, 0) is not { } start) { d.Clear(); break; }
            if (start > 0) d.RemoveRange(0, start);
            if (d.Count < 8) break;
            var length = d[4] | d[5] << 8;
            // An absurd length means a false prefix inside other data.
            if (length > 10_000) { d.RemoveRange(0, 2); continue; }
            var end = 6 + length;
            if (end > d.Count)
            {
                // Incomplete, or a false prefix: if another prefix follows, try it instead.
                if (Prefix(d, 2) is { } next) { d.RemoveRange(0, next); continue; }
                break;
            }
            var payload = d.GetRange(6, end - 8).ToArray();
            var crc = (ushort)(d[end - 2] | d[end - 1] << 8);
            if (EcoFlowCrc.Crc16([.. d.GetRange(0, 6), .. payload]) != crc) { d.RemoveRange(0, 2); continue; }
            frames.Add(((byte)(d[2] >> 4), payload));
            d.RemoveRange(0, end);
        }
        buffer = d;
        return frames;
    }

    static int? Prefix(List<byte> d, int from)
    {
        for (var i = from; i + 1 < d.Count; i++)
            if (d[i] == 0x5A && d[i + 1] == 0x5A) return i;
        return null;
    }
}

/// <summary>Finds whole inner packets in plain (type 0) or header-plain, body-encrypted
/// (type 1) streams. Type 1 keeps the 5-byte header in clear and encrypts the
/// rest with AES-CBC and zero padding.</summary>
internal sealed class EcoFlowPacketReader(EcoFlowCipher? cipher)
{
    /// <summary>null for encrypt_type 0.</summary>
    public EcoFlowCipher? Cipher { get; } = cipher;
    List<byte> buffer = [];

    /// <summary>Returns raw (decrypted) inner packets.</summary>
    public List<byte[]> Feed(byte[] data)
    {
        var d = buffer;
        d.AddRange(data);
        buffer = [];
        var packets = new List<byte[]>();
        while (d.Count > 0)
        {
            var start = d.IndexOf(0xAA);
            if (start < 0) { d.Clear(); break; }
            if (start > 0) d.RemoveRange(0, start);
            if (d.Count < 5) break;
            var header = d.GetRange(0, 5).ToArray();
            if (EcoFlowCrc.Crc8(header.AsSpan(0, 4)) != header[4]) { d.RemoveAt(0); continue; }
            if (Cipher is { } c)
            {
                var length = d[2] | d[3] << 8;
                // Bytes after the header that are not payload: 13-byte command
                // block + CRC16 for V3 and V19, 11 + CRC16 for V2 (as the reference counts).
                var overhead = d[1] >= 3 ? 15 : 13;
                var inner = overhead + length;
                var total = 5 + (inner + 15) / 16 * 16;
                if (d.Count < total) break;
                byte[] plain;
                try { plain = c.DecryptRaw(d.GetRange(5, total - 5).ToArray()); }
                catch (EncryptionException) { plain = []; }
                d.RemoveRange(0, total);
                packets.Add([.. header, .. plain.Take(inner)]);
            }
            else
            {
                var total = EcoFlowPacket.FrameLength(header);
                if (d.Count < total) break;
                packets.Add(d.GetRange(0, total).ToArray());
                d.RemoveRange(0, total);
            }
        }
        buffer = d;
        return packets;
    }
}
