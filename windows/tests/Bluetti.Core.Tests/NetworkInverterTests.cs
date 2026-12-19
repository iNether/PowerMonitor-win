// SPDX-License-Identifier: GPL-2.0-or-later
// The other inverters on the network: Sofar and Solis through the Solarman logger,
// Victron and Huawei over plain Modbus TCP, Zendure over its HTTP API.

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Bluetti.Core.Inverters;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>A bus that refuses some addresses, as a device without a meter or battery does.</summary>
sealed class RefusingBus(FakeBus inner, params int[] refused) : IRegisterBus
{
    public bool IsBroken => inner.IsBroken;

    public Task<ushort[]> ReadAsync(byte function, int addr, int count, CancellationToken ct) =>
        refused.Any(r => r >= addr && r < addr + count)
            ? throw new ModbusException("device refused the request (code 2)")
            : inner.ReadAsync(function, addr, count, ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Answers every HTTP request with one body.</summary>
sealed class FixedHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
{
    public List<Uri> Asked { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Asked.Add(request.RequestUri!);
        Assert.Equal(HttpMethod.Get, request.Method);
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}

public class NetworkInverterTests
{
    static InverterSource Source(InverterKind kind, IRegisterBus bus) =>
        new(new InverterAddress(kind, "192.168.1.20", kind.DefaultPort(), kind.NeedsLoggerSerial() ? 2700000001u : 0),
            connect: (_, _) => Task.FromResult(bus));

    [Fact]
    public void KindsKnowTheirLink()
    {
        Assert.Equal(8899, InverterKind.SofarG3.DefaultPort());
        Assert.True(InverterKind.SolisHybrid.NeedsLoggerSerial());
        Assert.Equal(502, InverterKind.VictronGx.DefaultPort());
        Assert.False(InverterKind.HuaweiSun2000.NeedsLoggerSerial());
        Assert.Equal(80, InverterKind.Zendure.DefaultPort());
        Assert.Equal(Brand.Zendure, InverterKind.Zendure.Brand());
        Assert.All(InverterKinds.All, k => Assert.False(string.IsNullOrEmpty(k.Help())));
        Assert.All(InverterKinds.All, k => Assert.True(k.Brand().IsExperimental()));
    }

    [Fact]
    public void ModbusTcpFrames()
    {
        Assert.Equal("1234000000066403034800 0F".Replace(" ", ""),
            Convert.ToHexString(ModbusTcpRead.Request(0x1234, 100, ModbusRtu.ReadHolding, 840, 15)));
        var ok = Convert.FromHexString("1234000000076403040050FF38");
        Assert.Equal(new ushort[] { 80, 0xFF38 }, ModbusTcpRead.Response(ok, 0x1234, 100, ModbusRtu.ReadHolding, 2));
        Assert.Contains("another request", Assert.Throws<ModbusException>(() => ModbusTcpRead.Response(ok, 0x1235, 100, ModbusRtu.ReadHolding, 2)).Message);
        Assert.Contains("unit 100, not 1", Assert.Throws<ModbusException>(() => ModbusTcpRead.Response(ok, 0x1234, 1, ModbusRtu.ReadHolding, 2)).Message);
        Assert.Equal("device refused the request (code 2)",
            Assert.Throws<ModbusException>(() => ModbusTcpRead.Response(Convert.FromHexString("123400000003648302"), 0x1234, 100, ModbusRtu.ReadHolding, 2)).Message);
        // Only the two read functions can be asked for.
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusTcpRead.Request(1, 1, 0x06, 0, 1));
    }

    [Fact]
    public async Task ModbusTcpOverASocket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var s = client.GetStream();
            var req = new byte[12];
            await s.ReadExactlyAsync(req);
            Assert.Equal(100, req[6]);
            Assert.Equal(ModbusRtu.ReadHolding, req[7]);
            byte[] resp = [req[0], req[1], 0, 0, 0, 5, 100, 3, 2, 0, 76];
            await s.WriteAsync(resp);
        });
        await using var bus = await ModbusTcpBus.ConnectAsync("127.0.0.1", port, 100);
        Assert.Equal(new ushort[] { 76 }, await bus.ReadAsync(ModbusRtu.ReadHolding, 843, 1, CancellationToken.None));
        await server;
    }

    [Fact]
    public async Task Sofar()
    {
        var bus = new FakeBus();
        bus.Set(1160, -230); // buying 2.3 kW (the inverter sends selling as positive)
        bus.Set(1165, 2312);
        bus.Set(1199, 310); // the house uses 3.1 kW
        bus.Set(1414, 40);
        bus.Set(1417, 25);
        bus.Set(1540, 5120);
        bus.Set(1542, -150); // discharging 1.5 kW
        bus.Set(1544, 64);
        await using var source = Source(InverterKind.SofarG3, bus);
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Sofar, r.Brand);
        Assert.True(r.IsInverter);
        Assert.Equal(64, r.Soc);
        Assert.Equal(2300, r.AcIn);
        Assert.Equal(2300, r.GridWatts);
        Assert.Equal(3100, r.AcOut);
        Assert.Equal(650, r.DcIn);
        Assert.Equal(-1500, r.BatteryWatts);
        Assert.Equal(231.2, r.GridVoltage);
        Assert.All(bus.Reads, x => Assert.Equal(ModbusRtu.ReadHolding, x.Fn));
    }

    [Fact]
    public async Task Solis()
    {
        var bus = new FakeBus();
        bus.Set32(33058, 33057, 2600); // the solar panels
        bus.Set32(33131, 33130, 400); // selling 400 W
        bus.Set(33135, 0); // charging
        bus.Set(33139, 81);
        bus.Set(33147, 900);
        bus.Set32(33150, 33149, 1300);
        bus.Set(33251, 2287);
        await using var source = Source(InverterKind.SolisHybrid, bus);
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Solis, r.Brand);
        Assert.Equal(81, r.Soc);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(-400, r.GridWatts);
        Assert.Equal(2600, r.DcIn);
        Assert.Equal(900, r.AcOut);
        Assert.Equal(1300, r.BatteryWatts);
        Assert.Equal(228.7, r.GridVoltage);
        Assert.All(bus.Reads, x => Assert.Equal(ModbusRtu.ReadInput, x.Fn));
        // Discharging: the size comes with the direction in its own register.
        bus.Set(33135, 1);
        Assert.Equal(-1300, (await source.ReadAsync(CancellationToken.None)).BatteryWatts);
    }

    [Fact]
    public async Task SolisWithoutAMeterVoltage()
    {
        var inner = new FakeBus();
        inner.Set(33139, 50);
        await using var source = Source(InverterKind.SolisHybrid, new RefusingBus(inner, 33251));
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(50, r.Soc);
        Assert.Null(r.GridVoltage);
    }

    static FakeBus VictronBus()
    {
        var bus = new FakeBus();
        bus.Ascii(800, "c0619ab00001");
        bus.Set(808, 300); // PV inverter on the output
        bus.Set(817, 700);
        bus.Set(818, 200);
        bus.Set(820, 150); // buying on L1
        bus.Set(821, -50);
        bus.Set(840, 528);
        bus.Set(842, -900); // discharging
        bus.Set(843, 72);
        bus.Set(844, 2);
        bus.Set(846, 108); // 10800 s
        bus.Set(850, 450); // MPPT chargers
        return bus;
    }

    [Fact]
    public async Task Victron()
    {
        var bus = VictronBus();
        await using var source = Source(InverterKind.VictronGx, bus);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(new StationInfo("Victron GX", "c0619ab00001"), source.Station);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Victron, r.Brand);
        Assert.Equal(72, r.Soc);
        Assert.Equal(100, r.GridWatts);
        Assert.Equal(100, r.AcIn);
        Assert.Equal(900, r.AcOut);
        Assert.Equal(750, r.DcIn);
        Assert.Equal(-900, r.BatteryWatts);
        // The GX's own time to go wins: 10800 s.
        Assert.Equal(new Eta.ToEmpty(180), r.Eta);
        Assert.Null(r.GridVoltage);
    }

    [Fact]
    public async Task VictronWithoutAcValues()
    {
        var bus = VictronBus();
        bus.Set(844, 1); // charging: no time to go
        await using var source = Source(InverterKind.VictronGx, new RefusingBus(bus, 808, 850));
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(72, r.Soc);
        Assert.Null(r.GridWatts);
        Assert.Null(r.AcOut);
        Assert.Null(r.DcIn);
        Assert.Null(r.ReportedEta);
    }

    static FakeBus HuaweiBus()
    {
        var bus = new FakeBus();
        bus.Ascii(30000, "SUN2000-5KTL-L1");
        bus.Ascii(30015, "HV2300000001");
        bus.Set32(32065, 32064, 3200); // solar
        bus.Set(32069, 2301);
        bus.Set32(32081, 32080, 2500); // the inverter's output
        bus.Set32(37102, 37101, 2295);
        bus.Set32(37114, 37113, 600); // selling 600 W
        bus.Set32(37759, 37758, 10000);
        bus.Set(37760, 655); // 65.5%
        bus.Set32(37766, 37765, 700); // charging
        return bus;
    }

    [Fact]
    public async Task Huawei()
    {
        var bus = HuaweiBus();
        await using var source = Source(InverterKind.HuaweiSun2000, bus);
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(new StationInfo("Huawei SUN2000-5KTL-L1", "HV2300000001"), source.Station);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Huawei, r.Brand);
        Assert.Equal(65.5, r.Soc);
        Assert.Equal(-600, r.GridWatts);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(1900, r.AcOut); // 2500 out of the inverter, 600 of it sold
        Assert.Equal(3200, r.DcIn);
        Assert.Equal(700, r.BatteryWatts);
        Assert.Equal(10000, r.CapacityWhNow);
        Assert.Equal(229.5, r.GridVoltage);
        // 34.5% of 10 kWh at 700 W.
        Assert.Equal(new Eta.ToFull(296), r.EtaFor(700));
    }

    [Fact]
    public async Task HuaweiWithoutMeterOrBattery()
    {
        var bus = HuaweiBus();
        bus.Set32(37759, 37758, 0); // no battery
        await using var source = Source(InverterKind.HuaweiSun2000, new RefusingBus(bus, 37101));
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Null(r.Soc);
        Assert.Null(r.BatteryWatts);
        Assert.Null(r.GridWatts);
        Assert.Null(r.AcIn);
        Assert.Equal(2500, r.AcOut);
        Assert.Equal(230.1, r.GridVoltage); // the inverter's own phase A
    }

    [Fact]
    public async Task HuaweiNoValue()
    {
        var bus = HuaweiBus();
        bus.Set32(32065, 32064, 0x7FFFFFFF);
        bus.Set(37760, 0xFFFF);
        await using var source = Source(InverterKind.HuaweiSun2000, bus);
        await source.ConnectAsync(CancellationToken.None);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Null(r.DcIn);
        Assert.Null(r.Soc);
    }

    const string ZendureReport = """
        {"timestamp":1734500000,"messageId":12,"sn":"HOA1NAH4N000001","version":2,"product":"solarFlow800Pro",
         "properties":{"electricLevel":58,"solarInputPower":420,"gridInputPower":0,"outputHomePower":600,
         "gridOffPower":0,"outputPackPower":0,"packInputPower":180,"remainOutTime":245,"BatVolt":5120,"packNum":1},
         "packData":[{"sn":"CO4H0000001","socLevel":58}]}
        """;

    [Fact]
    public async Task Zendure()
    {
        var handler = new FixedHandler(ZendureReport);
        await using var source = new InverterSource(new InverterAddress(InverterKind.Zendure, "192.168.1.20", 80), http: new HttpClient(handler));
        await source.ConnectAsync(CancellationToken.None);
        Assert.Equal(new StationInfo("Zendure solarFlow800Pro", "HOA1NAH4N000001"), source.Station);
        var r = await source.ReadAsync(CancellationToken.None);
        Assert.Equal(Brand.Zendure, r.Brand);
        Assert.Equal(58, r.Soc);
        Assert.Equal(420, r.DcIn);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(600, r.AcOut);
        Assert.Equal(-180, r.BatteryWatts);
        Assert.Equal(new Eta.ToEmpty(245), r.Eta);
        Assert.All(handler.Asked, u => Assert.Equal("http://192.168.1.20/properties/report", u.ToString()));
        Assert.NotNull(source.CannotSwitch(Output.Ac));
    }

    [Fact]
    public void ZendureMissingValuesStayEmpty()
    {
        using var doc = JsonDocument.Parse("""{"sn":"x","properties":{"electricLevel":40}}""");
        var r = Inverters.Zendure.Parse(doc.RootElement, new StationInfo("Zendure SolarFlow", null), DateTimeOffset.Now);
        Assert.Equal(40, r.Soc);
        Assert.Null(r.AcIn);
        Assert.Null(r.AcOut);
        Assert.Null(r.DcIn);
        Assert.Null(r.BatteryWatts);
        Assert.Null(r.Eta);
    }

    [Fact]
    public async Task ZendureNotTheApi()
    {
        await using var source = new InverterSource(new InverterAddress(InverterKind.Zendure, "h", 80),
            http: new HttpClient(new FixedHandler("<html>router</html>")));
        Assert.Contains("isn't the Zendure API", (await Assert.ThrowsAsync<ModbusException>(() => source.ConnectAsync(CancellationToken.None))).Message);
        await using var refused = new InverterSource(new InverterAddress(InverterKind.Zendure, "h", 80),
            http: new HttpClient(new FixedHandler("", HttpStatusCode.NotFound)));
        Assert.Contains("HTTP 404", (await Assert.ThrowsAsync<ModbusException>(() => refused.ConnectAsync(CancellationToken.None))).Message);
    }
}
