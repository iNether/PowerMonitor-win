// SPDX-License-Identifier: GPL-2.0-or-later
// Plain Modbus TCP for inverters that answer it themselves (Victron's GX device,
// Huawei's SDongle). New in the Windows port. Read only: this class has no way to
// write a register.
//
// Frame: MBAP header [transaction hi lo, protocol 0 0, length hi lo, unit] then the
// PDU [fn, addr hi lo, count hi lo]. No CRC.

using System.Buffers.Binary;
using System.Net.Sockets;

namespace Bluetti.Core.Inverters;

public static class ModbusTcpRead
{
    public static byte[] Request(ushort transaction, byte unit, byte function, int addr, int count)
    {
        if (function is not (ModbusRtu.ReadHolding or ModbusRtu.ReadInput)) throw new ArgumentOutOfRangeException(nameof(function));
        if (count is < 1 or > ModbusRtu.MaxCount) throw new ArgumentOutOfRangeException(nameof(count));
        var f = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(f, transaction);
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(4), 6);
        f[6] = unit;
        f[7] = function;
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(8), (ushort)addr);
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(10), (ushort)count);
        return f;
    }

    /// <summary>The registers in a complete response (header and PDU) to a read.</summary>
    public static ushort[] Response(ReadOnlySpan<byte> resp, ushort transaction, byte unit, byte function, int count)
    {
        if (resp.Length < 9) throw new ModbusException("short response");
        if (BinaryPrimitives.ReadUInt16BigEndian(resp) != transaction) throw new ModbusException("response to another request");
        if (BinaryPrimitives.ReadUInt16BigEndian(resp[2..]) != 0) throw new ModbusException("not a Modbus response");
        if (resp.Length != 6 + BinaryPrimitives.ReadUInt16BigEndian(resp[4..])) throw new ModbusException($"unexpected response length {resp.Length}");
        if (resp[6] != unit) throw new ModbusException($"answer from unit {resp[6]}, not {unit}");
        var pdu = resp[7..];
        if (pdu[0] == (function | 0x80)) throw new ModbusException($"device refused the request (code {pdu[1]})");
        if (pdu[0] != function) throw new ModbusException($"unexpected function {pdu[0]}");
        if (pdu.Length != 2 + pdu[1] || pdu[1] != 2 * count) throw new ModbusException($"unexpected byte count {pdu[1]}");
        var values = new ushort[count];
        for (var i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu[(2 + 2 * i)..]);
        return values;
    }
}

public sealed class ModbusTcpBus : IRegisterBus
{
    readonly TcpClient _tcp;
    readonly NetworkStream _stream;
    readonly byte _unit;
    ushort _transaction = (ushort)Random.Shared.Next(1, 0xffff);

    public bool IsBroken { get; private set; }
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    ModbusTcpBus(TcpClient tcp, byte unit)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _unit = unit;
    }

    /// <param name="settle">Some devices drop the first request sent right after connecting (Huawei asks for a second).</param>
    public static async Task<ModbusTcpBus> ConnectAsync(string host, int port, byte unit, TimeSpan settle = default, CancellationToken ct = default)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token);
            if (settle > TimeSpan.Zero) await Task.Delay(settle, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new ModbusException($"no answer from {host}:{port}");
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        return new ModbusTcpBus(tcp, unit);
    }

    public async Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct)
    {
        if (IsBroken) throw new ModbusException("connection needs reopening");
        var transaction = _transaction = (ushort)(_transaction == 0xffff ? 1 : _transaction + 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            await _stream.WriteAsync(ModbusTcpRead.Request(transaction, _unit, function, addr, count), cts.Token);
            var head = new byte[6];
            await _stream.ReadExactlyAsync(head, cts.Token);
            var length = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
            if (length is < 3 or > 260) throw new ModbusException($"bad length {length} in a Modbus TCP frame");
            var frame = new byte[6 + length];
            head.CopyTo(frame, 0);
            await _stream.ReadExactlyAsync(frame.AsMemory(6), cts.Token);
            return ModbusTcpRead.Response(frame, transaction, _unit, function, count);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            IsBroken = true;
            throw new ModbusException("timed out");
        }
        catch (EndOfStreamException)
        {
            IsBroken = true;
            throw new ModbusException("connection closed by the device");
        }
        catch (ModbusException e) when (!e.Message.StartsWith("device refused", StringComparison.Ordinal))
        {
            IsBroken = true;
            throw;
        }
        catch (IOException)
        {
            IsBroken = true;
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        _stream.Dispose();
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
