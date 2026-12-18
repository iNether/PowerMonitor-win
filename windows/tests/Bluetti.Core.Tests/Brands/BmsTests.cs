// SPDX-License-Identifier: GPL-2.0-or-later
// The battery drivers: JBD, Daly and JK.
//
// The JK cell info frame is the first example in syssi/esphome-jk-bms
// (components/jk_bms_ble/jk_bms_ble.cpp), Apache License 2.0; the other frames are
// built here from the field layouts.

using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class BmsTests
{
    static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    static Reading Only(IReadOnlyList<DriverEvent> events) =>
        Assert.IsType<DriverEvent.NewReading>(Assert.Single(events)).Reading;

    // Detection

    [Theory]
    [InlineData("JBD-SP04S034-L4S-200A", Brand.Jbd)]
    [InlineData("xiaoxiang BMS", Brand.Jbd)]
    [InlineData("SP15S001-P16S-100A", Brand.Jbd)]
    [InlineData("DL-40D63C214B16", Brand.Daly)]
    [InlineData("JK-B2A24S15P", Brand.Jk)]
    [InlineData("JK_PB2A16S15P", Brand.Jk)]
    public void DetectsByName(string name, Brand brand) =>
        Assert.Equal(brand, Drivers.Detect(new Advertisement(name))?.Brand);

    [Theory]
    [InlineData("AC500")]
    [InlineData("DLINK")]
    [InlineData("JKL speaker")]
    [InlineData("SPEAKER")]
    public void LeavesOtherNamesAlone(string name)
    {
        Assert.Null(JbdDriver.Detect(new Advertisement(name)));
        Assert.Null(DalyDriver.Detect(new Advertisement(name)));
        Assert.Null(JkDriver.Detect(new Advertisement(name)));
    }

    [Fact]
    public void BatteriesAreReadOnly()
    {
        foreach (var brand in new[] { Brand.Jbd, Brand.Daly, Brand.Jk })
        {
            var info = Drivers.For(brand)!;
            var driver = info.Create(new DetectedStation(brand, "BMS"), null);
            Assert.Throws<DriverException>(() => driver.SetOutput(Output.Ac, true, T0));
            Assert.True(brand.IsExperimental());
        }
    }

    // JBD

    /// <summary>A basic info answer: 52.80 V, the current given, 80 of 100 Ah, 80 %.</summary>
    static byte[] JbdBasicInfo(short centiAmps, byte flags = 0)
    {
        var d = new byte[23];
        d[0] = 0x14; d[1] = 0xA0;                                       // 5280 × 0.01 V
        d[2] = (byte)(centiAmps >> 8); d[3] = (byte)centiAmps;
        d[4] = 0x1F; d[5] = 0x40;                                       // 8000 × 0.01 Ah
        d[6] = 0x27; d[7] = 0x10;                                       // 10000 × 0.01 Ah
        d[19] = 80;
        d[20] = flags;
        d[21] = 16;
        var frame = JbdDriver.Frame(0x03, 0x00, d);
        return frame;
    }

    [Fact]
    public void JbdRequestIsTheKnownBytes() =>
        Assert.Equal(new byte[] { 0xDD, 0xA5, 0x03, 0x00, 0xFF, 0xFD, 0x77 }, JbdDriver.BasicInfoRequest);

    [Fact]
    public void JbdStartsAndReads()
    {
        var driver = new JbdDriver(new DetectedStation(Brand.Jbd, "JBD BMS"));
        Assert.Equal([new DriverEvent.Ready(), new DriverEvent.Send(JbdDriver.BasicInfoRequest, false)], driver.Start(T0));
        var r = Only(driver.Receive(JbdBasicInfo(-1250), T0));
        Assert.True(r.IsBattery);
        Assert.Equal(Brand.Jbd, r.Brand);
        Assert.Equal(52.8, r.BatteryVolts!.Value, 3);
        Assert.Equal(-12.5, r.BatteryAmps!.Value, 3);
        Assert.Equal(-660, r.BatteryWatts!.Value, 3);
        Assert.Equal(0, r.DcIn);
        Assert.Equal(660, r.DcOut!.Value, 3);
        Assert.Null(r.AcIn);
        Assert.Null(r.AcOut);
        Assert.Equal(80, r.Soc);
        Assert.Equal(5280, r.ReportedCapacityWh);
        Assert.IsType<Eta.ToEmpty>(r.Eta);
    }

    [Fact]
    public void JbdTakesSplitNotificationsAndTenthUnits()
    {
        var driver = new JbdDriver(new DetectedStation(Brand.Jbd, "JBD BMS"));
        driver.Start(T0);
        var frame = JbdBasicInfo(250, 0x80);
        Assert.Empty(driver.Receive(frame[..20], T0));
        var r = Only(driver.Receive(frame[20..], T0));
        Assert.Equal(25, r.BatteryAmps!.Value, 3);         // 250 × 0.1 A
        Assert.Equal(52800, r.ReportedCapacityWh);         // 1000 Ah × 52.8 V
        Assert.IsType<Eta.ToFull>(r.Eta);
    }

    [Fact]
    public void JbdDropsBadChecksumsAndErrors()
    {
        var driver = new JbdDriver(new DetectedStation(Brand.Jbd, "JBD BMS"));
        driver.Start(T0);
        var bad = JbdBasicInfo(0);
        bad[^2] ^= 1;
        Assert.Empty(driver.Receive(bad, T0));
        var refused = JbdDriver.Frame(0x03, 0x80, []);      // status 0x80: the board refused
        Assert.Empty(driver.Receive(refused, T0));
        Assert.Single(driver.Receive(JbdBasicInfo(0), T0));
    }

    [Fact]
    public void JbdAsksEveryFiveSeconds()
    {
        var driver = new JbdDriver(new DetectedStation(Brand.Jbd, "JBD BMS"));
        driver.Start(T0);
        Assert.Empty(driver.Poll(T0.AddSeconds(3)));
        Assert.Equal([new DriverEvent.Send(JbdDriver.BasicInfoRequest, false)], driver.Poll(T0.AddSeconds(5)));
    }

    // Daly

    static byte[] DalyAnswer(byte[] data)
    {
        byte[] body = [0xD2, 0x03, (byte)data.Length, .. data];
        var crc = Crc.Crc16(body);
        return [.. body, (byte)crc, (byte)(crc >> 8)];
    }

    /// <summary>62 status registers: 26.4 V, the current given (×0.1 A), 55.5 %.</summary>
    static byte[] DalyStatus(int deciAmps)
    {
        var data = new byte[DalyDriver.StatusRegisters * 2];
        void Put(int frameOffset, int value) { data[frameOffset - 3] = (byte)(value >> 8); data[frameOffset - 3 + 1] = (byte)value; }
        Put(83, 264);
        Put(85, 30000 + deciAmps);
        Put(87, 555);
        return DalyAnswer(data);
    }

    /// <summary>41 settings registers with the rated capacity first: 100.0 Ah.</summary>
    static byte[] DalySettings()
    {
        var data = new byte[DalyDriver.SettingsRegisters * 2];
        data[0] = 0x03; data[1] = 0xE8;
        return DalyAnswer(data);
    }

    [Fact]
    public void DalyRequestsAreTheKnownBytes()
    {
        Assert.Equal(new byte[] { 0xD2, 0x03, 0x00, 0x00, 0x00, 0x3E, 0xD7, 0xB9 }, DalyDriver.StatusRequest);
        Assert.Equal(new byte[] { 0xD2, 0x03, 0x00, 0x80, 0x00, 0x29 }, DalyDriver.SettingsRequest[..6]);
    }

    [Fact]
    public void DalyReadsSettingsThenStatus()
    {
        var driver = new DalyDriver(new DetectedStation(Brand.Daly, "Daly BMS"));
        Assert.Equal([new DriverEvent.Ready(), new DriverEvent.Send(DalyDriver.SettingsRequest, false)], driver.Start(T0));
        Assert.Equal([new DriverEvent.Send(DalyDriver.StatusRequest, false)], driver.Receive(DalySettings(), T0));
        var status = DalyStatus(-50);
        Assert.Empty(driver.Receive(status[..20], T0));
        var r = Only(driver.Receive(status[20..], T0));
        Assert.Equal(Brand.Daly, r.Brand);
        Assert.Equal(26.4, r.BatteryVolts!.Value, 3);
        Assert.Equal(-5, r.BatteryAmps!.Value, 3);
        Assert.Equal(55.5, r.Soc!.Value, 3);
        Assert.Equal(2640, r.ReportedCapacityWh);
        Assert.Equal(-132, r.BatteryWatts!.Value, 3);
    }

    [Fact]
    public void DalyReadsWithoutSettingsAfterTwoTries()
    {
        var driver = new DalyDriver(new DetectedStation(Brand.Daly, "Daly BMS"));
        driver.Start(T0);
        Assert.Equal([new DriverEvent.Send(DalyDriver.SettingsRequest, false)], driver.Poll(T0.AddSeconds(5)));
        Assert.Equal([new DriverEvent.Send(DalyDriver.StatusRequest, false)], driver.Poll(T0.AddSeconds(10)));
        var r = Only(driver.Receive(DalyStatus(20), T0.AddSeconds(10)));
        Assert.Null(r.ReportedCapacityWh);
        Assert.Equal(2, r.BatteryAmps!.Value, 3);
    }

    [Fact]
    public void DalyDropsBadCrc()
    {
        var driver = new DalyDriver(new DetectedStation(Brand.Daly, "Daly BMS"));
        driver.Start(T0);
        var bad = DalyStatus(0);
        bad[^1] ^= 1;
        Assert.Empty(driver.Receive(bad, T0));
    }

    // JK

    static byte[] Hex(string hex) => Convert.FromHexString(hex);

    /// <summary>The reference's JK02_24S cell info frame: 53.251 V, 0 A, 84 %, 81 Ah.</summary>
    static readonly byte[] JkCellInfo24 = Hex("55aaeb90028cff0c010d010dff0c010d010dff0c010d010d010d010dff0c010d010d010d010d00000000000000000000000000000000ffff0000000d000000009d0196018c0187018401840183018401850181018301860182018201830185010000000000000000000000000000000000000000000003d000000000000000000000be00bf00d2000000000000548e0b0100683c0100000000003d04000064007904ca0310000101aa06000000000000000000000000070001000000d50200000000aed63b400000000058aafdff0000000100020000ece64f00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000cd");

    static byte[] JkDeviceInfo(string software, string model = "JK_B2A24S15P")
    {
        var f = new byte[JkDriver.FrameSize];
        f[0] = 0x55; f[1] = 0xAA; f[2] = 0xEB; f[3] = 0x90; f[4] = 0x03;
        System.Text.Encoding.ASCII.GetBytes(model).CopyTo(f, 6);
        System.Text.Encoding.ASCII.GetBytes(software).CopyTo(f, 30);
        f[^1] = JkDriver.Sum(f.AsSpan(0, JkDriver.FrameSize - 1));
        return f;
    }

    /// <summary>A JK02_32S cell info frame: 26.5 V, -10 A, 42 %, 230 Ah.</summary>
    static byte[] JkCellInfo32()
    {
        var f = new byte[JkDriver.FrameSize];
        f[0] = 0x55; f[1] = 0xAA; f[2] = 0xEB; f[3] = 0x90; f[4] = 0x02;
        BitConverter.GetBytes(26_500).CopyTo(f, 118 + 32);
        BitConverter.GetBytes(-10_000).CopyTo(f, 126 + 32);
        f[141 + 32] = 42;
        BitConverter.GetBytes(230_000).CopyTo(f, 146 + 32);
        f[^1] = JkDriver.Sum(f.AsSpan(0, JkDriver.FrameSize - 1));
        return f;
    }

    [Fact]
    public void JkRequestsAreTheKnownBytes()
    {
        var cell = JkDriver.Request(JkDriver.CellInfo);
        Assert.Equal(new byte[] { 0xAA, 0x55, 0x90, 0xEB, 0x96, 0 }, cell[..6]);
        Assert.Equal(0x10, cell[19]);                         // (0xAA+0x55+0x90+0xEB+0x96) & 0xFF
        Assert.Equal(0x11, JkDriver.Request(JkDriver.DeviceInfo)[19]);
    }

    [Theory]
    [InlineData("10.07", 0)]
    [InlineData("11.21h", 32)]
    [InlineData("14.20", 32)]
    [InlineData("V11.48", 32)]
    [InlineData("3.3.0", null)]
    [InlineData("", null)]
    public void JkPicksTheLayoutByFirmware(string software, int? offset) =>
        Assert.Equal(offset, JkDriver.LayoutOffset(software));

    [Fact]
    public void JkReadsTheReferenceFrame()
    {
        Assert.Equal(300, JkCellInfo24.Length);
        var driver = new JkDriver(new DetectedStation(Brand.Jk, "JK BMS"));
        Assert.Equal([new DriverEvent.Ready(), new DriverEvent.Send(JkDriver.Request(JkDriver.DeviceInfo), false)], driver.Start(T0));
        // Cell info before the device info means nothing yet.
        Assert.Empty(driver.Receive(JkCellInfo24, T0));
        var info = JkDeviceInfo("10.07");
        Assert.Equal([new DriverEvent.Send(JkDriver.Request(JkDriver.CellInfo), false)], driver.Receive(info, T0));
        // Split across notifications, with an acknowledgement in front.
        var ack = JkDriver.Request(0xC8);
        Assert.Empty(driver.Receive([.. ack, .. JkCellInfo24[..100]], T0));
        Assert.Empty(driver.Receive(JkCellInfo24[100..250], T0));
        var r = Only(driver.Receive(JkCellInfo24[250..], T0));
        Assert.Equal("JK_B2A24S15P", r.Model);
        Assert.Equal(53.251, r.BatteryVolts!.Value, 3);
        Assert.Equal(0, r.BatteryAmps!.Value, 3);
        Assert.Equal(84, r.Soc);
        Assert.Equal(4310, r.ReportedCapacityWh);             // 81 Ah × 53.251 V, to 10 Wh
    }

    [Fact]
    public void JkReadsTheNewerLayoutAndThrottles()
    {
        var driver = new JkDriver(new DetectedStation(Brand.Jk, "JK BMS"));
        driver.Start(T0);
        driver.Receive(JkDeviceInfo("14.20"), T0);
        var r = Only(driver.Receive(JkCellInfo32(), T0));
        Assert.Equal(26.5, r.BatteryVolts!.Value, 3);
        Assert.Equal(-10, r.BatteryAmps!.Value, 3);
        Assert.Equal(42, r.Soc);
        Assert.Equal(-265, r.BatteryWatts!.Value, 3);
        Assert.Empty(driver.Receive(JkCellInfo32(), T0.AddSeconds(1)));
        Assert.Single(driver.Receive(JkCellInfo32(), T0.AddSeconds(3)));
    }

    [Fact]
    public void JkStopsOnOlderBoards()
    {
        var driver = new JkDriver(new DetectedStation(Brand.Jk, "JK BMS"));
        driver.Start(T0);
        Assert.IsType<DriverEvent.Failed>(Assert.Single(driver.Receive(JkDeviceInfo("3.3.0"), T0)));
    }

    [Fact]
    public void JkAsksAgainAfterSilence()
    {
        var driver = new JkDriver(new DetectedStation(Brand.Jk, "JK BMS"));
        driver.Start(T0);
        Assert.Empty(driver.Poll(T0.AddSeconds(10)));
        Assert.Equal([new DriverEvent.Send(JkDriver.Request(JkDriver.DeviceInfo), false)], driver.Poll(T0.AddSeconds(15)));
        driver.Receive(JkDeviceInfo("11.0"), T0.AddSeconds(16));
        Assert.Equal([new DriverEvent.Send(JkDriver.Request(JkDriver.CellInfo), false)], driver.Poll(T0.AddSeconds(31)));
    }
}
