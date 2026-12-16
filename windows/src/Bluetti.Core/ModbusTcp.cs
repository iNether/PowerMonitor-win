// SPDX-License-Identifier: GPL-2.0-or-later
// Modbus TCP client for the station's Wi-Fi module (AC300, AC500 and others on
// recent IoT firmware). See the plan's "What the AC300 sends over Wi-Fi":
// unit id 1 only, one connection, one request at a time, one field per request,
// and poll no faster than every 15 seconds.
//
// Frame: MBAP header [transaction hi lo, protocol 0 0, length hi lo, unit]
// then the PDU [fn, ...]. No CRC.

using System.Buffers.Binary;
using System.Net.Sockets;

namespace Bluetti.Core;

public static class ModbusTcpFrame
{
    /// <summary>The only unit id the station answers. Others froze an AC500's Modbus stack until a power cycle.</summary>
    public const byte UnitId = 1;

    public static byte[] ReadRequest(ushort transaction, int addr, int count) =>
        Request(transaction, Command.ReadFunction, addr, count);

    public static byte[] WriteRequest(ushort transaction, int addr, int value) =>
        Request(transaction, Command.WriteFunction, addr, value);

    static byte[] Request(ushort transaction, byte fn, int a, int b)
    {
        var f = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(f, transaction);
        // bytes 2-3: protocol id 0
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(4), 6); // unit + 5-byte PDU
        f[6] = UnitId;
        f[7] = fn;
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(8), (ushort)a);
        BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(10), (ushort)b);
        return f;
    }

    /// <summary>
    /// Validates a complete response (header and PDU) to a request with
    /// <paramref name="transaction"/> and <paramref name="fn"/>, and returns its payload:
    /// the register data for a read, the written value for a write.
    /// </summary>
    public static byte[] Payload(ReadOnlySpan<byte> resp, ushort transaction, byte fn, int count = 0)
    {
        if (resp.Length < 9) throw new ModbusException("short response");
        if (BinaryPrimitives.ReadUInt16BigEndian(resp) != transaction) throw new ModbusException("response to another request");
        if (BinaryPrimitives.ReadUInt16BigEndian(resp[2..]) != 0) throw new ModbusException("not a Modbus response");
        var length = BinaryPrimitives.ReadUInt16BigEndian(resp[4..]);
        if (resp.Length != 6 + length) throw new ModbusException($"unexpected response length {resp.Length}");
        var pdu = resp[7..];
        if (pdu[0] == (fn | 0x80)) throw new ModbusException($"device refused the request (code {pdu[1]})");
        if (pdu[0] != fn) throw new ModbusException($"unexpected function {pdu[0]}");
        if (fn == Command.ReadFunction)
        {
            var n = pdu[1];
            if (pdu.Length != 2 + n || (count > 0 && n != 2 * count)) throw new ModbusException($"unexpected byte count {n}");
            return pdu[2..].ToArray();
        }
        // A write echoes address and value. The station may echo its internal
        // address (3008 for a write to 57005), which still means success.
        if (pdu.Length != 5) throw new ModbusException("unexpected write response");
        return pdu[3..5].ToArray();
    }
}

/// <summary>One connection to the station's Modbus TCP server. Not thread safe: one request at a time.</summary>
public sealed class ModbusTcpClient : IAsyncDisposable
{
    public const int DefaultPort = 502;

    readonly TcpClient _tcp;
    readonly NetworkStream _stream;
    ushort _transaction;

    /// <summary>
    /// True after a timeout or a broken frame: a late answer could still arrive and be
    /// taken for the next one, so the connection must be closed and opened again.
    /// </summary>
    public bool IsBroken { get; private set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    ModbusTcpClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public static async Task<ModbusTcpClient> ConnectAsync(string host, int port = DefaultPort, CancellationToken ct = default)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token);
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
        return new ModbusTcpClient(tcp);
    }

    /// <summary>Reads <paramref name="count"/> holding registers (function 03) from <paramref name="addr"/>.</summary>
    public async Task<byte[]> ReadAsync(int addr, int count, CancellationToken ct = default)
    {
        var t = ++_transaction;
        var resp = await ExchangeAsync(ModbusTcpFrame.ReadRequest(t, addr, count), ct);
        try
        {
            return ModbusTcpFrame.Payload(resp, t, Command.ReadFunction, count);
        }
        catch (ModbusException e) when (!e.Message.StartsWith("device refused", StringComparison.Ordinal))
        {
            IsBroken = true; // out of step with the station
            throw;
        }
    }

    /// <summary>
    /// Writes one holding register (function 06). Returns the value the station echoed;
    /// it may echo its internal address instead of <paramref name="addr"/>, which still
    /// means success.
    /// </summary>
    public async Task<int> WriteAsync(int addr, int value, CancellationToken ct = default)
    {
        var t = ++_transaction;
        var resp = await ExchangeAsync(ModbusTcpFrame.WriteRequest(t, addr, value), ct);
        try
        {
            var echo = ModbusTcpFrame.Payload(resp, t, Command.WriteFunction);
            return (echo[0] << 8) | echo[1];
        }
        catch (ModbusException e) when (!e.Message.StartsWith("device refused", StringComparison.Ordinal))
        {
            IsBroken = true;
            throw;
        }
    }

    async Task<byte[]> ExchangeAsync(byte[] request, CancellationToken ct)
    {
        if (IsBroken) throw new ModbusException("connection needs reopening");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            await _stream.WriteAsync(request, cts.Token);
            var header = new byte[6];
            await _stream.ReadExactlyAsync(header, cts.Token);
            var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            if (length is < 2 or > 260) throw new ModbusException($"bad length {length} in response");
            var resp = new byte[6 + length];
            header.CopyTo(resp, 0);
            await _stream.ReadExactlyAsync(resp.AsMemory(6), cts.Token);
            return resp;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            IsBroken = true;
            throw new ModbusException("timed out");
        }
        catch (EndOfStreamException)
        {
            IsBroken = true;
            throw new ModbusException("connection closed by the station");
        }
        catch (Exception e) when (e is IOException or ModbusException)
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
