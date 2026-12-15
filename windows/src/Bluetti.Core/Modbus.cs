// SPDX-License-Identifier: GPL-2.0-or-later
// Modbus-over-BLE framing used by Bluetti power stations (V1/V2).
// Translated from Sources/BluettiCore/Protocol.swift; keep the two in step.
//
// Request:  [0x01, fn, addrHi, addrLo, valHi, valLo, crcLo, crcHi]
//   fn 0x03 = read `val` registers from `addr`, fn 0x06 = write `val` to `addr`
// Response: read  -> [0x01, 0x03, byteCount, data..., crcLo, crcHi]
//           write -> echo of the request
//           error -> [0x01, fn | 0x80, code, crcLo, crcHi]

namespace Bluetti.Core;

public static class BluettiUuid
{
    public static readonly Guid Service = Short(0xFF00);
    public static readonly Guid Notify = Short(0xFF01);
    public static readonly Guid Write = Short(0xFF02);

    /// <summary>16-bit UUID in the Bluetooth base UUID 0000xxxx-0000-1000-8000-00805F9B34FB.</summary>
    public static Guid Short(ushort id) => new($"0000{id:x4}-0000-1000-8000-00805f9b34fb");
}

public sealed class ModbusException(string message) : Exception(message);

public static class Crc
{
    /// <summary>CRC-16/MODBUS: init 0xFFFF, reflected poly 0xA001. Sent low byte first.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xa001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}

/// <summary>One Modbus RTU request as the station's BLE link expects it.</summary>
public sealed record Command(byte Function, byte[] Bytes, int ResponseSize)
{
    public const byte ReadFunction = 0x03;
    public const byte WriteFunction = 0x06;

    public static Command Read(int addr, int count) =>
        new(ReadFunction, Frame(ReadFunction, addr, count), 2 * count + 5);

    public static Command Write(int addr, int value) =>
        new(WriteFunction, Frame(WriteFunction, addr, value), 8);

    static byte[] Frame(byte fn, int a, int b)
    {
        var bytes = new byte[8];
        bytes[0] = 0x01;
        bytes[1] = fn;
        bytes[2] = (byte)((a >> 8) & 0xff);
        bytes[3] = (byte)(a & 0xff);
        bytes[4] = (byte)((b >> 8) & 0xff);
        bytes[5] = (byte)(b & 0xff);
        var crc = Crc.Crc16(bytes.AsSpan(0, 6));
        bytes[6] = (byte)(crc & 0xff);
        bytes[7] = (byte)(crc >> 8);
        return bytes;
    }

    /// <summary>How many bytes the complete response has, given what arrived so far.</summary>
    public int ExpectedSize(ReadOnlySpan<byte> buffer) =>
        buffer.Length >= 2 && buffer[1] == (Function | 0x80) ? 5 : ResponseSize;

    /// <summary>Validates a complete response and returns its payload (register data, or the written value).</summary>
    public byte[] Payload(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 5) throw new ModbusException("short response");
        var crc = Crc.Crc16(resp[..^2]);
        if (resp[^2] != (byte)(crc & 0xff) || resp[^1] != (byte)(crc >> 8))
            throw new ModbusException("bad checksum");
        if (resp[1] == (Function | 0x80))
            throw new ModbusException($"device refused the request (code {resp[2]})");
        if (resp.Length != ResponseSize)
            throw new ModbusException($"unexpected response length {resp.Length}");
        return Function == ReadFunction ? resp[3..^2].ToArray() : resp[4..6].ToArray();
    }

    public bool Equals(Command? other) =>
        other is not null && Function == other.Function && ResponseSize == other.ResponseSize &&
        Bytes.AsSpan().SequenceEqual(other.Bytes);

    public override int GetHashCode() => HashCode.Combine(Function, ResponseSize, Convert.ToHexString(Bytes));
}
