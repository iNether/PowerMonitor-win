// SPDX-License-Identifier: GPL-2.0-or-later
// Inverters on the network: Solarman V5 framing, Modbus RTU with a slave id, the
// Deye register maps, and the source the monitor reads them through.

using System.Net;
using System.Net.Sockets;
using Bluetti.Core;
using Bluetti.Core.Inverters;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>An inverter's registers in memory; unset ones read 0.</summary>
sealed class FakeBus : IRegisterBus
{
    public Dictionary<int, ushort> Holding { get; } = [];
    public List<(byte Fn, int Addr, int Count)> Reads { get; } = [];
    public bool IsBroken { get; set; }

    public Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct)
    {
        Reads.Add((function, addr, count));
        return Task.FromResult(Enumerable.Range(addr, count).Select(a => Holding.GetValueOrDefault(a)).ToArray());
    }

    public void Set(int addr, int value) => Holding[addr] = unchecked((ushort)value);

    public void Set32(int low, int high, int value)
    {
        Holding[low] = unchecked((ushort)value);
        Holding[high] = unchecked((ushort)(value >> 16));
    }

    public void Ascii(int addr, string text)
    {
        for (var i = 0; i < text.Length; i += 2)
            Holding[addr + i / 2] = (ushort)((text[i] << 8) | (i + 1 < text.Length ? text[i + 1] : 0));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public class InverterTests
{
    const uint Logger = 2700000001;

    [Fact]
    public void RtuReadRequest() =>
        Assert.Equal("01030096002A2439", Convert.ToHexString(ModbusRtu.ReadRequest(1, ModbusRtu.ReadHolding, 150, 42)));

    [Fact]
    public void RtuReadResponse()
    {
        var ok = Convert.FromHexString("0103040050FF38BA00");
        Assert.Equal(new ushort[] { 80, 0xFF38 }, ModbusRtu.ReadResponse(ok, 1, ModbusRtu.ReadHolding, 2));
        // Some loggers put a second CRC (two zero bytes) on the end.
        Assert.Equal(new ushort[] { 80, 0xFF38 }, ModbusRtu.ReadResponse([.. ok, 0, 0], 1, ModbusRtu.ReadHolding, 2));
        Assert.Equal("device refused the request (code 2)",
            Assert.Throws<ModbusException>(() => ModbusRtu.ReadResponse(Convert.FromHexString("018302C0F1"), 1, ModbusRtu.ReadHolding, 2)).Message);
        var bad = (byte[])ok.Clone();
        bad[4] ^= 1;
        Assert.Equal("bad checksum", Assert.Throws<ModbusException>(() => ModbusRtu.ReadResponse(bad, 1, ModbusRtu.ReadHolding, 2)).Message);
        Assert.Throws<ModbusException>(() => ModbusRtu.ReadResponse(ok, 2, ModbusRtu.ReadHolding, 2));
        Assert.Throws<ModbusException>(() => ModbusRtu.ReadResponse(ok, 1, ModbusRtu.ReadHolding, 3));
    }

    [Fact]
    public void SolarmanRequestFrame()
    {
        // Logger 2700000001, sequence 0x41, read 42 registers from 150 (laid out as pysolarmanv5 does).
        var rtu = ModbusRtu.ReadRequest(1, ModbusRtu.ReadHolding, 150, 42);
        Assert.Equal("A517001045410001BBEEA002000000000000000000000000000001030096002A24391A15",
            Convert.ToHexString(SolarmanFrame.Request(Logger, 0x41, rtu)));
    }

    static readonly byte[] Answer = Convert.FromHexString("A517001015410001BBEEA002010000000000000000000000000103040050FF38BA001315");
    static readonly byte[] Heartbeat = Convert.FromHexString("A501001047050001BBEEA000A715");

    [Fact]
    public void SolarmanResponseFrame()
    {
        Assert.Equal(Answer.Length, SolarmanFrame.Length(Answer));
        Assert.Equal("0103040050FF38BA00", Convert.ToHexString(SolarmanFrame.Modbus(Answer, Logger, 0x41)!));
        // The logger's own frames, and answers to other requests, are not the answer.
        Assert.Null(SolarmanFrame.Modbus(Heartbeat, Logger, 0x41));
        Assert.Null(SolarmanFrame.Modbus(Answer, Logger, 0x42));
        Assert.Contains("logger serial", Assert.Throws<ModbusException>(() => SolarmanFrame.Modbus(Answer, Logger + 1, 0x41)).Message);
        var bad = (byte[])Answer.Clone();
        bad[30] ^= 1;
        Assert.Equal("bad Solarman checksum", Assert.Throws<ModbusException>(() => SolarmanFrame.Modbus(bad, Logger, 0x41)).Message);
    }

    [Fact]
    public async Task SolarmanClientSkipsTheLoggersOwnFrames()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var logger = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            var s = c.GetStream();
            var req = new byte[36];
            await s.ReadExactlyAsync(req);
            Assert.Equal(SolarmanFrame.RequestCode, req[4]);
            // A heartbeat first, then the answer with the request's own sequence number.
            await s.WriteAsync(Heartbeat);
            var answer = (byte[])Answer.Clone();
            answer[5] = req[5];
            answer[^2] = SolarmanFrame.Checksum(answer.AsSpan(1, answer.Length - 3));
            await s.WriteAsync(answer);
            await Task.Delay(200);
        });
        await using var client = await SolarmanClient.ConnectAsync("127.0.0.1", Logger, port);
        Assert.Equal(new ushort[] { 80, 0xFF38 }, await client.ReadAsync(ModbusRtu.ReadHolding, 184, 2, CancellationToken.None));
        Assert.False(client.IsBroken);
        await logger;
    }

    static FakeBus SinglePhase()
    {
        var bus = new FakeBus();
        bus.Set(0, 0x0003);
        bus.Ascii(3, "2300000001");
        bus.Set32(0x10, 0x11, 80000); // 8 kW, in tenths of a watt
        bus.Set(204, 100); // 100 Ah
        bus.Set(150, 2295); // 229.5 V
        bus.Set(169, -350); // selling 350 W
        bus.Set(178, 640);
        bus.Set(183, 5230); // 52.30 V
        bus.Set(184, 76);
        bus.Set(186, 900);
        bus.Set(187, 400);
        bus.Set(190, -310); // charging 310 W
        return bus;
    }

    [Fact]
    public async Task DeyeSinglePhase()
    {
        var bus = SinglePhase();
        await using var source = new InverterSource(new InverterAddress(InverterKind.DeyeAuto, "192.168.1.20", 8899, Logger),
            connect: (_, _) => Task.FromResult<IRegisterBus>(bus));
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(new StationInfo("Deye SUN-8K", "2300000001"), source.Station);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.True(r.IsInverter);
        Assert.Equal(Bluetti.Core.Brands.Brand.Deye, r.Brand);
        Assert.Equal(76, r.Soc);
        Assert.Equal(0, r.AcIn); // selling, so nothing bought
        Assert.Equal(-350, r.GridWatts);
        Assert.Equal(1300, r.DcIn);
        Assert.Equal(640, r.AcOut);
        Assert.Equal(310, r.BatteryWatts);
        Assert.Equal(310, r.Net);
        Assert.Equal(229.5, r.GridVoltage);
        Assert.Equal(5120, r.CapacityWhNow); // 100 Ah at 51.2 V
        // Only holding registers are read, and nothing is written.
        Assert.All(bus.Reads, x => Assert.Equal(ModbusRtu.ReadHolding, x.Fn));
        Assert.NotNull(source.CannotSwitch(Output.Ac));
    }

    [Fact]
    public async Task DeyeThreePhase()
    {
        var bus = new FakeBus();
        bus.Set(0, 0x0500);
        bus.Ascii(3, "2300000002");
        bus.Set32(0x14, 0x15, 120000);
        bus.Set(102, 200);
        bus.Set(587, 5150);
        bus.Set(588, 55);
        bus.Set(590, 1200); // discharging 1.2 kW
        bus.Set(598, 2310);
        bus.Set32(625, 690, 2500); // buying 2.5 kW
        bus.Set32(636, 694, 3100);
        bus.Set32(619, 708, 400);
        bus.Set(672, 100);
        bus.Set(675, 50);
        await using var source = new InverterSource(new InverterAddress(InverterKind.DeyeAuto, "192.168.1.20", 8899, Logger),
            connect: (_, _) => Task.FromResult<IRegisterBus>(bus));
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal("Deye SUN-12K", source.Station!.Model);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(55, r.Soc);
        Assert.Equal(2500, r.AcIn);
        Assert.Equal(3500, r.AcOut);
        Assert.Equal(150, r.DcIn);
        Assert.Equal(-1200, r.BatteryWatts);
        Assert.Equal(231, r.GridVoltage);
        Assert.Equal(10240, r.CapacityWhNow);
        // Draining 1.2 kW from 55% of 10.24 kWh: the measured power already counts the inverter's losses.
        Assert.Equal(new Eta.ToEmpty(282), (r with { Efficiency = 0.9 }).Eta);
    }

    [Fact]
    public async Task DeyeFamilyFromSettingsWinsAndOthersAreRefused()
    {
        var bus = SinglePhase();
        bus.Set(0, 0x0002); // a string inverter
        var source = new InverterSource(new InverterAddress(InverterKind.DeyeAuto, "h", 8899, Logger),
            connect: (_, _) => Task.FromResult<IRegisterBus>(bus));
        Assert.Contains("string inverter", (await Assert.ThrowsAsync<ModbusException>(() => source.ConnectAsync(CancellationToken.None))).Message);
        // Picked in Settings, the type register isn't asked.
        source = new InverterSource(new InverterAddress(InverterKind.DeyeSinglePhase, "h", 8899, Logger),
            connect: (_, _) => Task.FromResult<IRegisterBus>(bus));
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(76, (await source.ReadAsync(CancellationToken.None)).Soc);
    }

    [Theory]
    [InlineData(80000.0, "Deye SUN-8K")]
    [InlineData(36000.0, "Deye SUN-3.6K")]
    [InlineData(0.0, "Deye hybrid")]
    public void ModelNames(double tenths, string name) => Assert.Equal(name, Deye.ModelName(tenths / 10));

    [Fact]
    public void SettingsNeedTheLoggerSerial()
    {
        var s = new AppSettings { Connection = Connection.Inverter, InverterHost = "192.168.1.20" };
        Assert.Null(s.Inverter);
        s = s with { LoggerSerial = Logger };
        Assert.Equal(new InverterAddress(InverterKind.DeyeAuto, "192.168.1.20", 8899, Logger), s.Inverter);
        var back = AppSettings.FromJson(s.ToJson())!;
        Assert.Equal(s.Inverter, back.Inverter);
        Assert.Equal(Connection.Inverter, back.Connection);
        Assert.Equal((Logger, (string?)null), SettingsRules.CheckLoggerSerial(" 2700000001 "));
        Assert.NotNull(SettingsRules.CheckLoggerSerial("27-01").Error);
        Assert.NotNull(SettingsRules.CheckLoggerSerial("").Error);
    }

    [Fact]
    public void BatteryPowerDrivesTheAverage()
    {
        var avg = new PowerAverage();
        var t = DateTimeOffset.UnixEpoch;
        // Solar covers the house and charges the battery while selling the rest.
        avg.Add(new Reading { Model = "x", Updated = t, AcIn = 0, DcIn = 2000, AcOut = 500, BatteryWatts = 800, Soc = 50 });
        Assert.Equal(800, avg.Net);
    }
}
