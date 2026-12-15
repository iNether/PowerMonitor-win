// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/ProtocolTests.swift. Expected values come from
// the GNOME extension's protocol.js, checked byte for byte against
// bluetti-bt-lib and a real AC200PL.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class ProtocolTests
{
    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    static int[][] Plan(DeviceProfile p) => p.Reads.Select(g => new[] { g.Addr, g.Count }).ToArray();

    static byte[] Registers(int start, int count, params (int Reg, int Value)[] values)
    {
        var payload = new byte[2 * count];
        foreach (var (reg, v) in values)
        {
            payload[2 * (reg - start)] = (byte)(v >> 8);
            payload[2 * (reg - start) + 1] = (byte)(v & 0xff);
        }
        return payload;
    }

    static Dictionary<string, FieldValue?> Parse(ReadGroup group, byte[] payload, DeviceProfile p) =>
        group.Fields.ToDictionary(f => f.Name, f => FieldDecoder.Parse(f, payload, group.Addr, p.Transport, p.ProtocolVersion));

    [Fact]
    public void Frames()
    {
        Assert.Equal("0103002400080407", Hex(Command.Read(36, 8).Bytes));
        Assert.Equal("01030bbf0002f7cb", Hex(Command.Read(3007, 2).Bytes));
        Assert.Equal("01060bc000014a12", Hex(Command.Write(3008, 1).Bytes));
        Assert.Equal(24929, Crc.Crc16([1, 2, 3]));
        Assert.Equal(21, Command.Read(36, 8).ResponseSize);
    }

    [Fact]
    public void Profiles()
    {
        var ac200 = DeviceProfile.For("AC200PL")!;
        Assert.Equal(1, ac200.ProtocolVersion);
        Assert.Equal([[36, 8], [70, 8], [3007, 2]], Plan(ac200)); // 70-77: mode and grid voltage
        Assert.Equal(["dc_i_p_total", "ac_i_p_total", "ac_o_p_total", "dc_o_p_total", "b_soc_total"],
            ac200.Reads[0].Fields.Select(f => f.Name));
        Assert.Equal(3007, ac200.Switches[Output.Ac].Address);
        Assert.Equal(3008, ac200.Switches[Output.Dc].Address);

        var ac180 = DeviceProfile.For("AC180")!;
        Assert.Equal(2, ac180.ProtocolVersion);
        Assert.Equal([[102, 1], [140, 7], [1314, 1], [2011, 2]], Plan(ac180));

        var eb3a = DeviceProfile.For("EB3A")!;
        Assert.Equal([[36, 8], [77, 1], [3007, 2]], Plan(eb3a));
        Assert.Null(DeviceProfile.For("NOPE"));
        // bluetti-registers 0.0.83 has 27 of the Mac app's 29 (no EL10, PR100V2); see RegisterMapTests.
        Assert.Equal(27, RegisterMaps.Bluetooth.Count);
    }

    [Fact]
    public void Ac300Profile()
    {
        var p = DeviceProfile.For("AC300")!;
        Assert.Equal(1, p.ProtocolVersion);
        Assert.Equal([[36, 8], [70, 8], [3007, 2]], Plan(p));
        Assert.Equal(3007, p.Switches[Output.Ac].Address);
        Assert.Equal(3008, p.Switches[Output.Dc].Address);
        Assert.Equal(10, p.DeviceType!.Address);
        Assert.Equal(6, p.DeviceType.Size);

        var values = new Dictionary<string, FieldValue?>();
        foreach (var (group, payload) in new[]
                 {
                     (p.Reads[0], Registers(36, 8, (36, 382), (37, 0), (38, 388), (39, 12), (43, 64))),
                     (p.Reads[1], Registers(70, 8, (70, 1), (77, 2287))),
                     (p.Reads[2], Registers(3007, 2, (3007, 1), (3008, 0))),
                 })
            foreach (var (k, v) in Parse(group, payload, p)) values[k] = v;

        var r = Reading.From(p, values);
        Assert.Equal(64, r.Soc);
        Assert.Equal(382, r.DcIn);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(388, r.AcOut);
        Assert.Equal(12, r.DcOut);
        Assert.Equal(228.7, r.GridVoltage);
        Assert.Equal("INVERTER_OUTPUT", r.AcMode);
        Assert.True(r.AcOn);
        Assert.False(r.DcOn);
        Assert.Equal(new HashSet<Output> { Output.Ac, Output.Dc }, r.CanSwitch);
        Assert.Null(r.Eta); // net -18 W is within the +-30 W noise band
        Assert.Equal(new Eta.ToEmpty(295), (r with { DcIn = 0 }).Eta); // 0.64 * 3072 Wh / 400 W = 4.9 h
    }

    [Fact]
    public void ParseAndResponse()
    {
        var profile = DeviceProfile.For("AC200PL")!;
        var group = profile.Reads[0];
        var payload = Registers(36, 8, (36, 240), (37, 1100), (38, 501), (39, 6), (43, 87));
        // Wrap in a response frame and check it round-trips.
        var cmd = Command.Read(group.Addr, group.Count);
        var resp = new List<byte> { 0x01, 0x03, (byte)payload.Length };
        resp.AddRange(payload);
        var crc = Crc.Crc16(resp.ToArray());
        resp.Add((byte)(crc & 0xff));
        resp.Add((byte)(crc >> 8));
        Assert.Equal(21, cmd.ExpectedSize(resp.Take(3).ToArray()));
        var got = cmd.Payload(resp.ToArray());
        Assert.Equal(payload, got);

        var r = Reading.From(profile, Parse(group, got, profile));
        Assert.Equal(240, r.DcIn);
        Assert.Equal(1100, r.AcIn);
        Assert.Equal(501, r.AcOut);
        Assert.Equal(6, r.DcOut);
        Assert.Equal(87, r.Soc);
        Assert.Equal(new HashSet<Output> { Output.Ac, Output.Dc }, r.CanSwitch);

        var bad = resp.ToArray();
        bad[5] ^= 0xff;
        Assert.Throws<ModbusException>(() => cmd.Payload(bad));
        // error response: fn | 0x80
        var err = new List<byte> { 0x01, 0x83, 0x02 };
        var ecrc = Crc.Crc16(err.ToArray());
        err.Add((byte)(ecrc & 0xff));
        err.Add((byte)(ecrc >> 8));
        Assert.Equal(5, cmd.ExpectedSize(err.ToArray()));
        var e = Assert.Throws<ModbusException>(() => cmd.Payload(err.ToArray()));
        Assert.Equal("device refused the request (code 2)", e.Message);
    }

    [Fact]
    public void SwitchAndEnum()
    {
        var toggle = new FieldSpec { Name = "ac_o_switch", Address = 3007, Content = "bool", Writeable = true };
        Assert.Equal(new FieldValue.Flag(true), FieldDecoder.Parse(toggle, [0, 1], 3007, Transport.Bluetooth));
        Assert.Null(FieldDecoder.Parse(toggle, [0, 2], 3007, Transport.Bluetooth));
        var mode = RegisterMaps.Bluetooth["AC200PL"].Field("ac_o_mode")!;
        Assert.Equal(new FieldValue.Text("BYPASS_OUTPUT_C"), FieldDecoder.Parse(mode, [0, 2], 70, Transport.Bluetooth));
        // V2 stations send the device type with the bytes of each register swapped.
        var type = RegisterMaps.Bluetooth["AC180"].Field("d_inverter_type")! with { Length = 3 };
        Assert.Equal(new FieldValue.Text("AC200P"), FieldDecoder.Parse(type, "CA02P0"u8, 110, Transport.Bluetooth, 2));
        var v1Type = RegisterMaps.Bluetooth["AC300"].Field("d_inverter_type")!;
        Assert.Equal(new FieldValue.Text("AC300"), FieldDecoder.Parse(v1Type, "AC300\0\0\0\0\0\0\0"u8, 10, Transport.Bluetooth, 1));
    }

    [Fact]
    public void NamesAndEncryption()
    {
        Assert.Equal("AC200PL", Names.ModelFromName("AC200PL2425000061395"));
        Assert.Equal("AC300", Names.ModelFromName("AC3002235000123456"));
        Assert.Equal("AC180T", Names.ModelFromName("AC180T2235000123456"));
        Assert.Equal("Handsfree 1", Names.ModelFromName("Handsfree 12345"));
        Assert.Null(Names.ModelFromName("XYZ1"));
        Assert.Null(Names.ModelFromName("AC200PL"));
        Assert.Null(Names.ModelFromName(null));
        Assert.False(Names.IsEncrypted([0x42, 0x4c, .. "BLUETTI123"u8]));
        Assert.True(Names.IsEncrypted("BLUETTF12"u8));
        Assert.Null(Names.IsEncrypted([1, 2, 3]));
        Assert.False(Names.IsEncrypted(Names.WithCompanyId(0x4c42, "BLUETTI"u8)));
        Assert.Equal(FormFactor.Portable, Names.FormFactorOf("AC200PL"));
        Assert.Equal(FormFactor.Modular, Names.FormFactorOf("AC300"));
        Assert.Equal(FormFactor.Home, Names.FormFactorOf("EP800"));
        Assert.Equal(FormFactor.Compact, Names.FormFactorOf("AC180"));
    }

    [Fact]
    public void Eta()
    {
        var r = new Reading { Model = "AC200PL", Soc = 50, AcIn = 1100, DcIn = 0, AcOut = 100, DcOut = 0 };
        Assert.Equal(new Eta.ToFull(61), r.Eta); // 0.5 * 2048 Wh / 1000 W
        r = r with { AcIn = 0 };
        Assert.Equal(new Eta.ToEmpty(614), r.Eta);
        r = r with { Soc = 100, AcIn = 500 };
        Assert.Equal(new Eta.Charged(), r.Eta);
        r = r with { Soc = 80, AcOut = 495 }; // passthrough: grid feeds the load
        Assert.Null(r.Eta);
    }

    [Fact]
    public void GridVoltage()
    {
        // AC200PL: register 77 comes from ExtraDevices.swift (an override here) and is
        // read with the 70+ group, so it adds no extra request.
        var p = DeviceProfile.For("AC200PL")!;
        var group = p.Reads.First(g => g.Fields.Any(f => f.Name == "ac_i_v"));
        Assert.Equal(70, group.Addr);
        Assert.False(group.IsOptional);
        // Registers 70-79 from a real AC200PL during a grid outage: inverter on
        // (228 V at 71 is its output), grid voltage 0.
        int[] regs = [1, 228, 192, 390, 499, 175, 390, 0, 0, 0];
        var payload = regs.SelectMany(v => new[] { (byte)(v >> 8), (byte)(v & 0xff) }).ToArray();
        Assert.Equal(0, Reading.From(p, Parse(group, payload, p)).GridVoltage);
        payload[14] = 0x08; payload[15] = 0xF2; // 2290 -> 229.0 V
        Assert.Equal(229, Reading.From(p, Parse(group, payload, p)).GridVoltage);

        // V2 models read 1314 on its own, so a station that does not answer it
        // keeps its core reading.
        var ac180 = DeviceProfile.For("AC180")!;
        Assert.Contains(ac180.Reads, g => g.Addr == 1314 && g.IsOptional);
        // Models without a grid voltage register report null, not 0.
        Assert.Null(Reading.From(DeviceProfile.For("AC2A")!, new Dictionary<string, FieldValue?>()).GridVoltage);
    }
}

public class CapacityAndPrinting
{
    [Fact]
    public void Ac500CapacityFollowsPacksSetByUser()
    {
        var profile = DeviceProfile.For("AC500", Transport.ModbusTcp)!;
        // d_num_battery_packs always reads 6 on the AC500, whatever is attached, so it is not polled.
        Assert.DoesNotContain(profile.Reads, g => g.Fields.Any(f => f.Name == "d_num_battery_packs"));
        var values = new Dictionary<string, FieldValue?>
        {
            [AppFields.Soc] = new FieldValue.Number(42),
            [AppFields.GridPower] = new FieldValue.Number(0),
            [AppFields.SolarIn] = new FieldValue.Number(0),
            [AppFields.AcOut] = new FieldValue.Number(315),
        };
        var one = Reading.From(profile, values);
        Assert.Equal(3072, one.CapacityWhNow);
        // 42 % of 3072 Wh at 315 W.
        Assert.Equal(new Eta.ToEmpty(246), one.Eta);
        Assert.Equal(6144, Reading.From(profile, values, packs: 2).CapacityWhNow);
        Assert.Equal(3072, Reading.From(profile, values, packs: 9).CapacityWhNow);
        Assert.Equal(1152, Reading.From(DeviceProfile.For("AC180")!, values, packs: 3).CapacityWhNow);
    }

    [Fact]
    public void ValuesPrintPlainly()
    {
        Assert.Equal("315", new FieldValue.Number(315).ToString());
        Assert.Equal("51.8", new FieldValue.Number(51.8).ToString());
        Assert.Equal("on", new FieldValue.Flag(true).ToString());
        Assert.Equal("OffGrid", new FieldValue.Text("OffGrid").ToString());
    }
}
