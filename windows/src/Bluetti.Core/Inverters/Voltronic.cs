// SPDX-License-Identifier: GPL-2.0-or-later
// Voltronic-made off-grid inverters, sold as Axpert, MUST, EASun, MPP Solar and
// others, read over their USB or RS232 port. New in the Windows port. Protocol
// facts (the PI30 commands, their CRC and the QPIGS fields) follow the mpp-solar
// project (MIT, Copyright (c) 2017 jblance); no code is copied.
//
// A command is ASCII, then a CRC-16/XMODEM (high byte first), then CR. The answer is
// "(" and space-separated fields, the same CRC and CR. A CRC byte that would read as
// "(", CR, LF or NUL is sent one higher, on both sides. "(NAK" means refused.
// Read only: only Q... inquiry commands are sent, never a setting command.

using System.Globalization;
using System.Text;
using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public static class VoltronicFrame
{
    public const int Baud = 2400;

    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        static int Adjust(int b) => b is 0x28 or 0x0D or 0x0A or 0x00 ? b + 1 : b;
        return (ushort)((Adjust(crc >> 8) << 8) | Adjust(crc & 0xff));
    }

    /// <summary>An inquiry command as sent. Only Q commands: the app never sends a setting.</summary>
    public static byte[] Command(string command)
    {
        if (command.Length == 0 || command[0] != 'Q' || command.Any(c => c is < 'A' or > 'Z')) throw new ArgumentOutOfRangeException(nameof(command));
        var f = new byte[command.Length + 3];
        Encoding.ASCII.GetBytes(command, f);
        var crc = Crc(f.AsSpan(0, command.Length));
        f[^3] = (byte)(crc >> 8);
        f[^2] = (byte)crc;
        f[^1] = 0x0D;
        return f;
    }

    /// <summary>The text of a complete answer (from "(" to CR), without "(" and the CRC.</summary>
    public static string Answer(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4 || frame[0] != (byte)'(' || frame[^1] != 0x0D) throw new InverterException("not an inverter answer");
        var body = frame[..^3];
        var crc = Crc(body);
        if (frame[^3] != (byte)(crc >> 8) || frame[^2] != (byte)crc) throw new InverterException("bad checksum");
        var text = Encoding.ASCII.GetString(body[1..]);
        if (text == "NAK") throw new InverterException("the inverter refused the command");
        return text;
    }
}

/// <summary>What QPIGS (general status) answers.</summary>
public sealed record VoltronicStatus(
    double GridVolts, double OutputWatts, double BatteryVolts, double ChargeAmps, double Soc,
    double DischargeAmps, double SolarWatts)
{
    public static VoltronicStatus Parse(string answer)
    {
        var f = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length < 16) throw new InverterException($"short status answer ({f.Length} fields)");
        double N(int i) => double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v : throw new InverterException($"field {i} isn't a number");
        // Newer firmware sends the solar power itself (field 19); older only its current and voltage.
        var solar = f.Length > 19 && double.TryParse(f[19], NumberStyles.Float, CultureInfo.InvariantCulture, out var pv)
            ? pv : Math.Round(N(12) * N(13));
        return new VoltronicStatus(N(0), N(5), N(8), N(9), N(10), N(15), solar);
    }

    public Reading ToReading(StationInfo station, DateTimeOffset now)
    {
        var amps = ChargeAmps - DischargeAmps;
        return InverterRead.Inverter(Brand.Voltronic, station, now) with
        {
            Soc = InverterRead.Percent(Soc),
            DcIn = SolarWatts,
            AcOut = OutputWatts,
            BatteryWatts = Math.Round(BatteryVolts * amps),
            BatteryVolts = BatteryVolts > 0 ? BatteryVolts : null,
            BatteryAmps = amps,
            // The grid's voltage is sent, its power isn't.
            GridVoltage = Reading.PlausibleVoltage(GridVolts),
        };
    }
}

/// <summary>A Voltronic inverter on a serial or USB link: one command, then its answer.</summary>
public sealed class VoltronicClient : IInverterLink
{
    /// <summary>The protocols that answer QPI but use other commands.</summary>
    static readonly string[] Unsupported = ["PI16", "PI17", "PI18"];

    readonly Stream _stream;
    readonly List<byte> _pending = [];

    VoltronicClient(Stream stream) => _stream = stream;

    public bool IsBroken { get; private set; }
    public StationInfo Station { get; private set; } = new("Voltronic", null);
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);

    public static async Task<VoltronicClient> ConnectAsync(Stream stream, Action<string>? log, CancellationToken ct, TimeSpan? timeout = null)
    {
        var c = new VoltronicClient(stream) { Timeout = timeout ?? TimeSpan.FromSeconds(3) };
        try
        {
            var protocol = await c.TryQueryAsync("QPI", log, ct);
            if (protocol is not null && Unsupported.Contains(protocol))
                throw new InverterException(Loc.F("This inverter uses the {0} protocol, which the app doesn't read yet.", protocol));
            var serial = await c.TryQueryAsync("QID", log, ct);
            var status = VoltronicStatus.Parse(await c.QueryAsync("QPIGS", ct));
            log?.Invoke($"Voltronic {protocol ?? "(no protocol id)"}, battery at {status.Soc}%.");
            c.Station = new StationInfo(protocol is null ? "Voltronic" : $"Voltronic {protocol}",
                serial is { Length: > 0 } s && s.All(char.IsAsciiLetterOrDigit) ? s : null);
            return c;
        }
        catch
        {
            await c.DisposeAsync();
            throw;
        }
    }

    public async Task<Reading> ReadAsync(CancellationToken ct) =>
        VoltronicStatus.Parse(await QueryAsync("QPIGS", ct)).ToReading(Station, DateTimeOffset.Now);

    /// <summary>The answer, or null where the inverter refuses the command.</summary>
    async Task<string?> TryQueryAsync(string command, Action<string>? log, CancellationToken ct)
    {
        try
        {
            return await QueryAsync(command, ct);
        }
        catch (InverterException e) when (!IsBroken)
        {
            log?.Invoke($"Voltronic {command}: {e.Message}");
            return null;
        }
    }

    public async Task<string> QueryAsync(string command, CancellationToken ct)
    {
        if (IsBroken) throw new InverterException("the link is closed");
        var answered = false;
        try
        {
            var deadline = DateTime.UtcNow + Timeout;
            _pending.Clear();
            await _stream.WriteAsync(VoltronicFrame.Command(command), ct).AsTask().WaitAsync(Timeout, ct);
            await _stream.FlushAsync(ct);
            var frame = await ReadFrameAsync(deadline, ct);
            answered = true;
            return VoltronicFrame.Answer(frame);
        }
        catch (InverterException) when (answered)
        {
            // A whole answer came, and was a refusal or garbled: the next command can still go.
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            IsBroken = true;
            throw new InverterException(e is TimeoutException or OperationCanceledException ? "no answer from the inverter" : e.Message);
        }
        catch
        {
            IsBroken = true;
            throw;
        }
    }

    /// <summary>Bytes from "(" to CR; anything before "(" is left over from earlier and dropped.</summary>
    async Task<byte[]> ReadFrameAsync(DateTime deadline, CancellationToken ct)
    {
        var buffer = new byte[64];
        while (true)
        {
            var n = await StreamReads.ReadSomeAsync(_stream, buffer, deadline, ct);
            if (n == 0) throw new EndOfStreamException();
            foreach (var b in buffer.AsSpan(0, n))
            {
                if (_pending.Count == 0 && b != (byte)'(') continue;
                _pending.Add(b);
                if (b == 0x0D) return [.. _pending];
                if (_pending.Count > 512) throw new InverterException("answer too long");
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        IsBroken = true;
        return _stream.DisposeAsync();
    }
}
