// SPDX-License-Identifier: GPL-2.0-or-later
// The Solarman V5 protocol: the Wi-Fi data logger stick on Deye inverters (and
// Sofar, Solis and other IGEN-made loggers) answers on TCP port 8899 and carries
// Modbus RTU frames to the inverter. New in the Windows port; the frame layout
// follows pysolarmanv5's documentation and code (MIT).
//
// Frame:
//   [0]      0xA5 start
//   [1..2]   payload length, little-endian
//   [3..4]   control code: 0x4510 request, 0x1510 response (bytes 0x10, 0x45 / 0x15)
//   [5..6]   sequence number (byte 5 is echoed by the logger)
//   [7..10]  logger serial number, little-endian
//   [11..]   payload
//   [-2]     checksum: sum of bytes 1 .. -3, low byte
//   [-1]     0x15 end
// Request payload:  frame type 0x02, sensor type 0x0000, three 4-byte times (0), Modbus RTU frame
// Response payload: frame type 0x02, status, three 4-byte times, Modbus RTU frame (from byte 25)
//
// The logger also sends frames of its own (heartbeats, reports); they are skipped.
// Nothing is sent back to them: this app only reads.

using System.Buffers.Binary;
using System.Net.Sockets;

namespace Bluetti.Core.Inverters;

public static class SolarmanFrame
{
    public const int DefaultPort = 8899;
    public const byte Start = 0xA5, End = 0x15;
    public const byte RequestCode = 0x45, ResponseCode = 0x15, CodeSuffix = 0x10;
    /// <summary>Bytes around the payload: 11 of header, checksum and end.</summary>
    public const int Overhead = 13;

    public static byte[] Request(uint logger, byte sequence, ReadOnlySpan<byte> modbus)
    {
        var payloadLength = 15 + modbus.Length;
        var f = new byte[Overhead + payloadLength];
        f[0] = Start;
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(1), (ushort)payloadLength);
        f[3] = CodeSuffix;
        f[4] = RequestCode;
        f[5] = sequence;
        f[6] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(7), logger);
        f[11] = 0x02; // frame type; sensor type and the three times stay 0
        modbus.CopyTo(f.AsSpan(26));
        f[^2] = Checksum(f.AsSpan(1, f.Length - 3));
        f[^1] = End;
        return f;
    }

    /// <summary>The whole frame's length, from its first three bytes.</summary>
    public static int Length(ReadOnlySpan<byte> start) =>
        start[0] == Start ? Overhead + BinaryPrimitives.ReadUInt16LittleEndian(start[1..]) : throw new ModbusException("not a Solarman frame");

    /// <summary>
    /// The Modbus RTU frame in the logger's answer to request <paramref name="sequence"/>, or
    /// null when <paramref name="frame"/> is something else the logger sent (a heartbeat, a
    /// report, a late answer to an earlier request).
    /// </summary>
    public static byte[]? Modbus(ReadOnlySpan<byte> frame, uint logger, byte sequence)
    {
        if (frame.Length < Overhead || frame[0] != Start || frame[^1] != End) throw new ModbusException("broken Solarman frame");
        if (frame[^2] != Checksum(frame[1..^2])) throw new ModbusException("bad Solarman checksum");
        if (frame[3] != CodeSuffix || frame[4] != ResponseCode || frame[5] != sequence) return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(frame[7..]) != logger)
            throw new ModbusException("answer from another logger; check the logger serial number");
        if (frame.Length < 25 || frame[11] != 0x02) throw new ModbusException("unexpected Solarman frame type");
        var modbus = frame[25..^2];
        if (modbus.Length < 5) throw new ModbusException("the logger got no answer from the inverter");
        return modbus.ToArray();
    }

    public static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        var sum = 0;
        foreach (var b in bytes) sum += b;
        return (byte)sum;
    }
}

/// <summary>One connection to a Solarman V5 logger, reading the inverter behind it.</summary>
public sealed class SolarmanClient : IRegisterBus
{
    readonly TcpClient _tcp;
    readonly NetworkStream _stream;
    readonly uint _logger;
    readonly byte _slave;
    byte _sequence = (byte)Random.Shared.Next(1, 255);

    public bool IsBroken { get; private set; }

    /// <summary>Loggers are slow: an answer can take a few seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    SolarmanClient(TcpClient tcp, uint logger, byte slave)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _logger = logger;
        _slave = slave;
    }

    public static async Task<SolarmanClient> ConnectAsync(string host, uint logger, int port = SolarmanFrame.DefaultPort,
        byte slave = 1, CancellationToken ct = default)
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
        return new SolarmanClient(tcp, logger, slave);
    }

    public async Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct)
    {
        if (IsBroken) throw new ModbusException("connection needs reopening");
        var request = ModbusRtu.ReadRequest(_slave, function, addr, count);
        var seq = _sequence = (byte)(_sequence == 0xff ? 1 : _sequence + 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            await _stream.WriteAsync(SolarmanFrame.Request(_logger, seq, request), cts.Token);
            while (true)
            {
                var head = new byte[3];
                await _stream.ReadExactlyAsync(head, cts.Token);
                var length = SolarmanFrame.Length(head);
                if (length > 1024) throw new ModbusException($"bad length {length} in a Solarman frame");
                var frame = new byte[length];
                head.CopyTo(frame, 0);
                await _stream.ReadExactlyAsync(frame.AsMemory(3), cts.Token);
                if (SolarmanFrame.Modbus(frame, _logger, seq) is not { } modbus) continue; // the logger's own frame
                return ModbusRtu.ReadResponse(modbus, _slave, function, count);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            IsBroken = true;
            throw new ModbusException("timed out; check the logger serial number");
        }
        catch (EndOfStreamException)
        {
            IsBroken = true;
            throw new ModbusException("connection closed by the logger");
        }
        // A refusal leaves the link in step; anything else may not.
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
