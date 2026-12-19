// SPDX-License-Identifier: GPL-2.0-or-later
// Inverters on a cable: Voltronic-made ones (Axpert, MUST, EASun) with the PI30
// commands, and Growatt SPF over Modbus RTU.

using System.Text;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Bluetti.Core.Inverters;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>
/// A serial port on the far side of which a device answers each command. Answers come back
/// a few bytes at a time, as a slow port gives them; a null answer is silence.
/// </summary>
sealed class ScriptedPort(Func<byte[], byte[]?> answer, int chunk = 5) : Stream
{
    readonly Queue<byte> _out = new();
    readonly SemaphoreSlim _ready = new(0);

    public List<byte[]> Written { get; } = [];
    public bool Disposed { get; private set; }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (true)
        {
            lock (_out)
            {
                if (_out.Count > 0)
                {
                    var n = Math.Min(Math.Min(chunk, buffer.Length), _out.Count);
                    for (var i = 0; i < n; i++) buffer.Span[i] = _out.Dequeue();
                    return n;
                }
            }
            await _ready.WaitAsync(ct);
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        var sent = buffer.ToArray();
        Written.Add(sent);
        if (answer(sent) is { } reply)
        {
            lock (_out)
                foreach (var b in reply) _out.Enqueue(b);
            _ready.Release();
        }
        return ValueTask.CompletedTask;
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

public class SerialInverterTests
{
    // mpp-solar's QPIGS test answer (MIT, Copyright (c) 2017 jblance), with its CRC.
    const string StatusText = "000.0 00.0 230.0 49.9 0161 0119 003 460 57.50 012 100 0069 0014 103.8 57.45 00000 00110110 00 00 00856 010";

    static byte[] Answer(string text)
    {
        var body = Encoding.ASCII.GetBytes("(" + text);
        var crc = VoltronicFrame.Crc(body);
        return [.. body, (byte)(crc >> 8), (byte)crc, 0x0D];
    }

    /// <summary>An Axpert that answers the inquiry commands, and NAK to anything else.</summary>
    static Func<byte[], byte[]?> Axpert(string protocol = "PI30", string status = StatusText) => sent =>
        Encoding.ASCII.GetString(sent[..^3]) switch
        {
            "QPI" => Answer(protocol),
            "QID" => Answer("9200000000001"),
            "QPIGS" => Answer(status),
            _ => Answer("NAK"),
        };

    [Fact]
    public void CommandsCarryTheCrc()
    {
        Assert.Equal([.. "QPIGS"u8, 0xB7, 0xA9, 0x0D], VoltronicFrame.Command("QPIGS"));
        Assert.Equal([.. "QPI"u8, 0xBE, 0xAC, 0x0D], VoltronicFrame.Command("QPI"));
        // Bytes that would read as "(", CR, LF or NUL go one higher.
        Assert.Equal(0x9A0B, VoltronicFrame.Crc("(PI30"u8));
        Assert.Equal(0xBB07, VoltronicFrame.Crc("(9293333010501"u8));
    }

    [Theory]
    [InlineData("POP00")]
    [InlineData("PCP02")]
    [InlineData("Qpigs")]
    [InlineData("")]
    public void OnlyInquiriesCanBeSent(string command) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => VoltronicFrame.Command(command));

    [Fact]
    public void ReadsTheReferenceAnswer()
    {
        // The bytes as mpp-solar has them, CRC included.
        byte[] frame = [.. Encoding.ASCII.GetBytes("(" + StatusText), 0x24, 0x8C, 0x0D];
        var status = VoltronicStatus.Parse(VoltronicFrame.Answer(frame));
        var r = status.ToReading(new StationInfo("Voltronic PI30", null), DateTimeOffset.UnixEpoch);
        Assert.Equal(Brand.Voltronic, r.Brand);
        Assert.True(r.IsInverter);
        Assert.Equal(856, r.DcIn);
        Assert.Equal(119, r.AcOut);
        Assert.Equal(100, r.Soc);
        Assert.Equal(690, r.BatteryWatts);
        Assert.Equal(57.5, r.BatteryVolts);
        Assert.Equal(12, r.BatteryAmps);
        Assert.Equal(0, r.GridVoltage);
        Assert.Null(r.GridWatts);
        Assert.Null(r.AcIn);
    }

    [Fact]
    public void OlderFirmwareGivesSolarAsCurrentAndVoltage()
    {
        var status = VoltronicStatus.Parse("229.8 50.0 230.0 50.0 0460 0400 008 380 51.20 000 064 0030 0014 103.8 00.00 00006 00010000");
        Assert.Equal(1453, status.SolarWatts);
        var r = status.ToReading(new StationInfo("Voltronic", null), DateTimeOffset.UnixEpoch);
        Assert.Equal(-307, r.BatteryWatts);
        Assert.Equal(229.8, r.GridVoltage);
    }

    [Fact]
    public void RefusalsAndDamageAreCaught()
    {
        Assert.Throws<InverterException>(() => VoltronicFrame.Answer(Answer("NAK")));
        var bad = Answer(StatusText);
        bad[3] ^= 1;
        Assert.Throws<InverterException>(() => VoltronicFrame.Answer(bad));
        Assert.Throws<InverterException>(() => VoltronicStatus.Parse("230.0 50.0"));
    }

    [Fact]
    public async Task ConnectsAndReadsOverACable()
    {
        var port = new ScriptedPort(Axpert());
        await using var source = new InverterSource(new InverterAddress(InverterKind.VoltronicSerial, "COM3", VoltronicFrame.Baud), cable: _ => port);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal("Voltronic PI30", source.Station!.Model);
        Assert.Equal("9200000000001", source.Station.Serial);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(100, r.Soc);
        Assert.Equal(856, r.DcIn);
        Assert.True(source.IsConnected);
        Assert.Equal("Voltronic COM3", source.Description);
        // Nothing but inquiries went out.
        Assert.All(port.Written, w => Assert.Equal((byte)'Q', w[0]));
    }

    [Fact]
    public async Task UsbIsFoundWithoutAPort()
    {
        var settings = new AppSettings { InverterKind = InverterKind.VoltronicUsb, InverterPort = VoltronicFrame.Baud };
        var address = settings.Inverter!;
        Assert.Equal(InverterKinds.UsbHost, address.Host);
        await using var source = new InverterSource(address, cable: _ => new ScriptedPort(Axpert()));
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal("Voltronic USB", source.Description);
        Assert.Equal(119, (await source.ReadAsync(CancellationToken.None)).AcOut);
    }

    [Fact]
    public async Task OtherProtocolsAreNamed()
    {
        var port = new ScriptedPort(Axpert("PI18"));
        var source = new InverterSource(new InverterAddress(InverterKind.VoltronicSerial, "COM3", VoltronicFrame.Baud), cable: _ => port);
        var e = await Assert.ThrowsAsync<InverterException>(() => source.ConnectAsync(CancellationToken.None));
        Assert.Contains("PI18", e.Message);
        Assert.True(port.Disposed);
    }

    [Fact]
    public async Task InvertersWithoutQpiAreStillRead()
    {
        var port = new ScriptedPort(sent => Encoding.ASCII.GetString(sent[..^3]) == "QPIGS" ? Answer(StatusText) : Answer("NAK"));
        await using var client = await VoltronicClient.ConnectAsync(port, null, CancellationToken.None);
        Assert.Equal("Voltronic", client.Station.Model);
        Assert.Null(client.Station.Serial);
        Assert.False(client.IsBroken);
    }

    [Fact]
    public async Task SilenceBreaksTheLink()
    {
        var port = new ScriptedPort(_ => null);
        await Assert.ThrowsAsync<InverterException>(() =>
            VoltronicClient.ConnectAsync(port, null, CancellationToken.None, TimeSpan.FromMilliseconds(100)));
        Assert.True(port.Disposed);
    }

    // Growatt SPF input registers 0-40 and 69-78, as the inverter would send them.
    static Dictionary<int, ushort> GrowattRegisters(bool battery = true)
    {
        var r = new Dictionary<int, ushort>
        {
            [0] = 3, [1] = 3100, [3] = 0, [4] = 12000, [5] = 0, [6] = 3000,
            [9] = 0, [10] = 8500, [17] = 5240, [18] = 76, [20] = 2301, [36] = 0, [37] = 0,
        };
        if (battery)
        {
            // Charging at 650 W: the inverter sends it as negative.
            var w = unchecked((uint)-6500);
            r[77] = (ushort)(w >> 16);
            r[78] = (ushort)w;
        }
        return r;
    }

    /// <summary>A Growatt on Modbus RTU, slave 1, that refuses <paramref name="refused"/>.</summary>
    static Func<byte[], byte[]?> Spf(Dictionary<int, ushort> registers, int refused = -1) => sent =>
    {
        Assert.Equal(8, sent.Length);
        Assert.Equal(Growatt.Slave, sent[0]);
        Assert.Equal(ModbusRtu.ReadInput, sent[1]);
        int addr = (sent[2] << 8) | sent[3], count = (sent[4] << 8) | sent[5];
        if (refused >= addr && refused < addr + count) return Rtu([Growatt.Slave, 0x84, 2]);
        var f = new List<byte> { Growatt.Slave, ModbusRtu.ReadInput, (byte)(2 * count) };
        for (var i = 0; i < count; i++)
        {
            var v = registers.GetValueOrDefault(addr + i);
            f.Add((byte)(v >> 8));
            f.Add((byte)v);
        }
        return Rtu([.. f]);
    };

    static byte[] Rtu(byte[] f)
    {
        var crc = Crc.Crc16(f);
        return [.. f, (byte)crc, (byte)(crc >> 8)];
    }

    [Fact]
    public async Task ReadsAGrowattSpf()
    {
        var port = new ScriptedPort(Spf(GrowattRegisters()), chunk: 7);
        await using var source = new InverterSource(new InverterAddress(InverterKind.GrowattSpf, "COM4", Growatt.Baud), cable: _ => port);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal("Growatt SPF", source.Station!.Model);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Growatt, r.Brand);
        Assert.Equal(76, r.Soc);
        Assert.Equal(1500, r.DcIn);
        Assert.Equal(850, r.AcOut);
        Assert.Equal(650, r.BatteryWatts);
        Assert.Equal(52.4, r.BatteryVolts);
        Assert.Equal(230.1, r.GridVoltage);
        Assert.Equal(0, r.GridWatts);
    }

    [Fact]
    public async Task AGrowattWithoutBatteryPowerIsStillRead()
    {
        var port = new ScriptedPort(Spf(GrowattRegisters(battery: false), refused: 77));
        await using var source = new InverterSource(new InverterAddress(InverterKind.GrowattSpf, "COM4", Growatt.Baud), cable: _ => port);
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Null(r.BatteryWatts);
        Assert.Equal(76, r.Soc);
        // A refusal leaves the link usable.
        Assert.True(source.IsConnected);
    }

    [Fact]
    public async Task ASilentRtuDeviceBreaksTheBus()
    {
        var port = new ScriptedPort(_ => null);
        var bus = new ModbusRtuStreamBus(port, Growatt.Slave) { Timeout = TimeSpan.FromMilliseconds(100) };
        var e = await Assert.ThrowsAsync<ModbusException>(() => bus.ReadAsync(ModbusRtu.ReadInput, 0, 41, CancellationToken.None));
        Assert.Equal("no answer from the inverter", e.Message);
        Assert.True(bus.IsBroken);
    }

    [Fact]
    public void KindsOnACable()
    {
        Assert.Equal(InverterLink.Serial, InverterKind.VoltronicSerial.Link());
        Assert.Equal(InverterLink.UsbHid, InverterKind.VoltronicUsb.Link());
        Assert.Equal(InverterLink.Serial, InverterKind.GrowattSpf.Link());
        Assert.Equal(2400, InverterKind.VoltronicSerial.DefaultPort());
        Assert.Equal(9600, InverterKind.GrowattSpf.DefaultPort());
        Assert.True(InverterKind.GrowattSpf.IsCabled());
        Assert.False(InverterKind.VictronGx.IsCabled());
        Assert.False(InverterKind.VoltronicSerial.NeedsLoggerSerial());
        Assert.Equal(Brand.Voltronic, InverterKind.VoltronicUsb.Brand());
        Assert.Equal(Brand.Growatt, InverterKind.GrowattSpf.Brand());
    }

    [Theory]
    [InlineData("COM3", "COM3")]
    [InlineData(" com12 ", "COM12")]
    [InlineData("COM256", "COM256")]
    [InlineData("COM0", null)]
    [InlineData("COM257", null)]
    [InlineData("/dev/ttyUSB0", null)]
    [InlineData("3", null)]
    [InlineData("", null)]
    public void ComPortsAreChecked(string typed, string? port)
    {
        var (got, error) = SettingsRules.CheckSerialPort(typed);
        Assert.Equal(port, got);
        Assert.Equal(port is null, error is not null);
    }
}
