// SPDX-License-Identifier: GPL-2.0-or-later
// Inverters on a cable: a USB or RS485 serial adapter (a COM port), read with plain
// Modbus RTU or with Voltronic's text commands. New in the Windows port. Read only:
// nothing here writes a register or sends a setting command.

using System.IO.Ports;
using System.Text.RegularExpressions;

namespace Bluetti.Core.Inverters;

/// <summary>A serial link that failed or went out of step.</summary>
public sealed class InverterException(string message) : Exception(message);

/// <summary>Reads on a stream that may never answer: each read gives up after a time.</summary>
static class StreamReads
{
    /// <summary>Fills <paramref name="buffer"/>, or throws <see cref="TimeoutException"/> when <paramref name="deadline"/> passes.</summary>
    public static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, DateTime deadline, CancellationToken ct)
    {
        var got = 0;
        while (got < buffer.Length)
        {
            var n = await ReadSomeAsync(stream, buffer[got..], deadline, ct);
            if (n == 0) throw new EndOfStreamException();
            got += n;
        }
    }

    /// <summary>
    /// One read, given up at <paramref name="deadline"/>. A serial port's read may not stop when
    /// it is cancelled, so the wait is cut short instead; the caller then closes the stream.
    /// </summary>
    public static async Task<int> ReadSomeAsync(Stream stream, Memory<byte> buffer, DateTime deadline, CancellationToken ct)
    {
        var left = deadline - DateTime.UtcNow;
        if (left <= TimeSpan.Zero) throw new TimeoutException();
        return await stream.ReadAsync(buffer, ct).AsTask().WaitAsync(left, ct);
    }
}

/// <summary>Modbus RTU over a serial stream: one request, then its answer.</summary>
public sealed class ModbusRtuStreamBus(Stream stream, byte slave) : IRegisterBus
{
    public bool IsBroken { get; private set; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(2);

    public async Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct)
    {
        if (IsBroken) throw new ModbusException("the link is closed");
        var refused = false;
        try
        {
            var deadline = DateTime.UtcNow + Timeout;
            await stream.WriteAsync(ModbusRtu.ReadRequest(slave, function, addr, count), ct).AsTask().WaitAsync(Timeout, ct);
            await stream.FlushAsync(ct);
            var head = new byte[3];
            await StreamReads.ReadExactlyAsync(stream, head, deadline, ct);
            refused = (head[1] & 0x80) != 0;
            // An error answer is 5 bytes; a read's answer carries its byte count.
            var frame = new byte[3 + (refused ? 2 : head[2] + 2)];
            head.CopyTo(frame, 0);
            await StreamReads.ReadExactlyAsync(stream, frame.AsMemory(3), deadline, ct);
            return ModbusRtu.ReadResponse(frame, slave, function, count);
        }
        catch (ModbusException) when (refused)
        {
            // The device said no to this read; the link is still in step.
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            IsBroken = true;
            throw new ModbusException(e is TimeoutException or OperationCanceledException ? "no answer from the inverter" : e.Message);
        }
        catch
        {
            IsBroken = true;
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        IsBroken = true;
        return stream.DisposeAsync();
    }
}

/// <summary>A COM port as a stream; closing the stream closes the port.</summary>
public sealed partial class SerialPortStream : Stream
{
    readonly SerialPort _port;
    readonly Stream _base;

    SerialPortStream(SerialPort port)
    {
        _port = port;
        _base = port.BaseStream;
    }

    /// <summary>COM1 to COM256, as Windows names them.</summary>
    [GeneratedRegex(@"^COM([1-9]\d{0,2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PortName();

    public static bool IsPortName(string name) => PortName().Match(name.Trim()) is { Success: true } m && int.Parse(m.Groups[1].Value) <= 256;

    /// <summary>The COM ports Windows knows now, in number order.</summary>
    public static IReadOnlyList<string> PortNames()
    {
        try
        {
            return SerialPort.GetPortNames().Where(IsPortName).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => int.Parse(p.AsSpan(3))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Opens <paramref name="name"/> at 8 data bits, no parity, one stop bit.</summary>
    public static SerialPortStream Open(string name, int baud)
    {
        var port = new SerialPort(name.Trim().ToUpperInvariant(), baud, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = 5000,
            WriteTimeout = 5000,
        };
        try
        {
            port.Open();
            port.DiscardInBuffer();
            return new SerialPortStream(port);
        }
        catch (Exception e)
        {
            port.Dispose();
            throw e switch
            {
                UnauthorizedAccessException => new InverterException(Loc.F("{0} is in use by another app.", port.PortName)),
                IOException or ArgumentException => new InverterException(Loc.F("{0} isn't there. Check the cable and the port number.", port.PortName)),
                _ => e,
            };
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _base.Flush();
    public override Task FlushAsync(CancellationToken ct) => _base.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => _base.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _base.ReadAsync(buffer, ct);
    public override void Write(byte[] buffer, int offset, int count) => _base.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _base.WriteAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _port.Dispose();
        base.Dispose(disposing);
    }
}
