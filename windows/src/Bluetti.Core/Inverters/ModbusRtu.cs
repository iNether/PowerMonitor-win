// SPDX-License-Identifier: GPL-2.0-or-later
// Modbus RTU frames with a slave id and the two read functions, for inverters.
// New in the Windows port. A Solarman logger carries these frames inside its own
// (SolarmanV5.cs); a USB or RS485 link would carry them as they are.
//
// Request:  [slave, fn, addrHi, addrLo, countHi, countLo, crcLo, crcHi]
// Response: [slave, fn, byteCount, data..., crcLo, crcHi]
// Error:    [slave, fn | 0x80, code, crcLo, crcHi]

namespace Bluetti.Core.Inverters;

public static class ModbusRtu
{
    public const byte ReadHolding = 0x03;
    public const byte ReadInput = 0x04;

    /// <summary>The most registers one read asks for; every inverter here takes this many.</summary>
    public const int MaxCount = 100;

    public static byte[] ReadRequest(byte slave, byte function, int addr, int count)
    {
        if (count is < 1 or > MaxCount) throw new ArgumentOutOfRangeException(nameof(count));
        var f = new byte[8];
        f[0] = slave;
        f[1] = function;
        f[2] = (byte)(addr >> 8);
        f[3] = (byte)addr;
        f[4] = (byte)(count >> 8);
        f[5] = (byte)count;
        var crc = Crc.Crc16(f.AsSpan(0, 6));
        f[6] = (byte)crc;
        f[7] = (byte)(crc >> 8);
        return f;
    }

    /// <summary>
    /// The registers in a complete response to a read of <paramref name="count"/> registers.
    /// Some Solarman loggers add a second CRC (two zero bytes) to the frame; that is taken off.
    /// </summary>
    public static ushort[] ReadResponse(ReadOnlySpan<byte> resp, byte slave, byte function, int count)
    {
        if (resp.Length >= 5 && resp[1] == (function | 0x80) && CrcOk(resp[..5]))
            throw new ModbusException($"device refused the request (code {resp[2]})");
        var size = 5 + 2 * count;
        if (resp.Length == size + 2 && resp[^1] == 0 && resp[^2] == 0) resp = resp[..size];
        if (resp.Length != size) throw new ModbusException($"unexpected response length {resp.Length}");
        if (!CrcOk(resp)) throw new ModbusException("bad checksum");
        if (resp[0] != slave) throw new ModbusException($"answer from device {resp[0]}, not {slave}");
        if (resp[1] != function) throw new ModbusException($"unexpected function {resp[1]}");
        if (resp[2] != 2 * count) throw new ModbusException($"unexpected byte count {resp[2]}");
        var regs = new ushort[count];
        for (var i = 0; i < count; i++) regs[i] = (ushort)((resp[3 + 2 * i] << 8) | resp[4 + 2 * i]);
        return regs;
    }

    static bool CrcOk(ReadOnlySpan<byte> frame)
    {
        var crc = Crc.Crc16(frame[..^2]);
        return frame[^2] == (byte)crc && frame[^1] == (byte)(crc >> 8);
    }
}

/// <summary>A link that reads an inverter's registers. Not thread safe: one request at a time.</summary>
public interface IRegisterBus : IAsyncDisposable
{
    /// <summary>True once the link is out of step or closed; it must be opened again.</summary>
    bool IsBroken { get; }

    /// <summary>Reads <paramref name="count"/> registers with <paramref name="function"/> (03 holding, 04 input).</summary>
    Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct);
}

/// <summary>Registers read in one request, by address.</summary>
public sealed class RegisterBlock(int start, ushort[] values)
{
    public int Start { get; } = start;
    public int End => Start + values.Length;

    public bool Has(int addr) => addr >= Start && addr < End;

    public ushort U16(int addr) => Has(addr) ? values[addr - Start] : throw new ArgumentOutOfRangeException(nameof(addr));
    public short S16(int addr) => unchecked((short)U16(addr));

    /// <summary>Two registers, the high word first (most inverters).</summary>
    public uint U32(int addr) => ((uint)U16(addr) << 16) | U16(addr + 1);
    public int S32(int addr) => unchecked((int)U32(addr));

    /// <summary>ASCII, two characters to a register, the high byte first; spaces and NULs trimmed.</summary>
    public string Ascii(int addr, int registers)
    {
        var chars = new char[2 * registers];
        for (var i = 0; i < registers; i++)
        {
            var r = U16(addr + i);
            chars[2 * i] = (char)(r >> 8);
            chars[2 * i + 1] = (char)(r & 0xff);
        }
        return new string(chars.Where(c => c is >= ' ' and <= '~').ToArray()).Trim();
    }

    public static async Task<RegisterBlock> ReadAsync(IRegisterBus bus, byte function, int start, int count, CancellationToken ct) =>
        new(start, await bus.ReadAsync(function, start, count, ct));
}

/// <summary>Several blocks read together; a value comes from whichever holds its address.</summary>
public sealed class Registers(params RegisterBlock[] blocks)
{
    RegisterBlock Block(int addr) =>
        blocks.FirstOrDefault(b => b.Has(addr)) ?? throw new ArgumentOutOfRangeException(nameof(addr), $"register {addr} was not read");

    public ushort U16(int addr) => Block(addr).U16(addr);
    public short S16(int addr) => Block(addr).S16(addr);

    /// <summary>A 32-bit value whose words sit at two addresses that need not be next to each other.</summary>
    public int S32(int low, int high) => unchecked((int)(((uint)U16(high) << 16) | U16(low)));
}
