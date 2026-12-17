// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/FossibotDriverTests.swift.
//
// Frames and register dumps from aogden24-byte/brightems_ble tests/test_protocol.py
// (MIT License, Copyright (c) 2026 aogden24-byte). The two ESPFBOT dumps were first
// published by Ylianst/ESP-FBot (internals/README.md, Apache-2.0); they are used here
// re-wrapped as C# literals, values unchanged. The AFERIY P310 and FOSSiBOT F3600 Pro
// dumps were captured from real units by the brightems_ble author.

using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class FossibotTests
{
    static byte[] Bytes(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(t => Convert.ToByte(t, 16)).ToArray();

    static string Hex(IEnumerable<byte> b) => string.Join(" ", b.Select(x => x.ToString("X2")));

    /// <summary>"r2=1 r4=160 ..." -> 80 registers.</summary>
    static ushort[] Regs(string dump)
    {
        var result = new ushort[80];
        foreach (var item in dump.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item[1..].Split('=');
            result[int.Parse(parts[0])] = ushort.Parse(parts[1]);
        }
        return result;
    }

    /// <summary>An answer frame for registers 0-79, as the station sends it.</summary>
    static byte[] Frame(byte function, ushort[] regs)
    {
        var body = new List<byte> { 0x11, function, 0, 0, 0, (byte)regs.Length };
        foreach (var r in regs) body.AddRange([(byte)(r >> 8), (byte)(r & 0xFF)]);
        return FossibotDriver.WithCrc([.. body]);
    }

    static ushort Crc(IEnumerable<byte> b) => Bluetti.Core.Crc.Crc16(b.ToArray());

    // An AFERIY unit's settings and status answers, published by ESP-FBot.
    static readonly byte[] EspfbotHolding = Bytes("""
        11 03 00 00 00 50 00 00 00 00 00 FF FF FF 00 00 00 01 00 00 00 00 00 00 00 00 00 00 06 00 00 09
        00 02 05 DC 00 00 07 D0 00 14 00 73 06 40 00 14 03 00 00 E9 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 01 19 01 0A 02 03 00 00 00 00 00 00 00 00 00 03 00 00 00 00 02 50 0F 04 00 00 00 00 00 00
        00 00 00 00 00 26 00 18 00 1B 00 24 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 03 01 E0
        01 E0 01 2C 00 00 00 00 00 00 00 00 03 E8 00 05 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 00 00 00 00 CD 09
        """);
    static readonly byte[] EspfbotInput = Bytes("""
        11 04 00 00 00 50 00 00 00 00 00 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 00 00 00 00 00 00 00 00 00 00 02 58 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 00 00 30 00 40 00 00 00 00 00 00 00 00 00 00 00 03 14 00 00 03 A5 00 00 00 00 AB F1 00 00
        00 00 00 FF FF FF 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
        00 00 00 00 00 00 98 33
        """);

    // AFERIY P310 on grid bypass with one expansion pack, charging from PV.
    static readonly ushort[] AferiyInput = Regs(
        "r2=1 r4=160 r6=1216 r18=1192 r19=600 r20=1053 r21=1193 r22=6000 r39=1168 r41=2158 "
        + "r47=12288 r48=32768 r53=676 r54=786 r56=710 r57=481 r58=1199 r62=255 r63=65535");
    // FOSSiBOT F3600 Pro on inverter (no grid), PV in, no expansion pack.
    static readonly ushort[] FossiInput = Regs(
        "r2=2 r4=1740 r6=1740 r18=1197 r19=600 r20=1174 r21=6 r31=6 r39=1174 r41=2788 r42=984 "
        + "r47=12288 r48=32768 r52=180 r54=755 r56=779 r58=174 r62=255 r63=65535");

    static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    static DriverEvent.Send Send(byte[] data) => new(data, false);

    static FossibotDriver Driver(string name) => new(FossibotDriver.Detect(new Advertisement(name))!, null);

    // Framing

    [Fact]
    public void CrcMatchesPublishedFrames()
    {
        Assert.Equal(0xCD09, Crc(EspfbotHolding[..^2]));
        Assert.Equal(0x9833, Crc(EspfbotInput[..^2]));
    }

    [Fact]
    public void RequestsMatchTheApp()
    {
        Assert.Equal("11 03 00 00 00 50 66 47", Hex(FossibotDriver.ReadRequest(0x03)));
        Assert.Equal("11 04 00 00 00 50 A6 F2", Hex(FossibotDriver.ReadRequest(0x04)));
        Assert.Equal("11 06 00 39 00 01 97 9A", Hex(FossibotDriver.WriteRequest(57, 1)));
    }

    [Fact]
    public void WholeFrame()
    {
        var asm = new FossibotFrameAssembler();
        var frames = asm.Feed(EspfbotHolding, T0);
        Assert.Single(frames);
        var regs = Assert.IsType<FossibotFrame.Registers>(frames[0]);
        Assert.Equal(3, regs.Function);
        Assert.Equal(80, regs.Values.Length);
        Assert.Equal(1500, regs.Values[14]);
        Assert.Equal(5, regs.Values[68]);
    }

    [Fact]
    public void SmallMtuChunksAndBackToBackFrames()
    {
        var asm = new FossibotFrameAssembler();
        byte[] data = [.. EspfbotInput, .. EspfbotHolding];
        var functions = new List<byte>();
        for (var i = 0; i < data.Length; i += 20)
        {
            var chunk = data[i..Math.Min(i + 20, data.Length)];
            functions.AddRange(asm.Feed(chunk, T0.AddSeconds(i / 1000.0)).Select(f => f.Function));
        }
        Assert.Equal([4, 3], functions);
        Assert.Equal(0, asm.CrcErrors);
        Assert.Empty(asm.Buffer);
    }

    [Fact]
    public void ResyncsAfterGarbageAndCorruption()
    {
        var asm = new FossibotFrameAssembler();
        var bad = EspfbotInput.ToArray();
        bad[50] ^= 0xFF;
        var frames = asm.Feed([0x00, 0x41, 0x54, 0x2B, .. bad, .. EspfbotHolding], T0);
        Assert.Equal([3], frames.Select(f => f.Function));
        Assert.True(asm.CrcErrors >= 1);
    }

    [Fact]
    public void DropsStalePartial()
    {
        var asm = new FossibotFrameAssembler();
        Assert.Empty(asm.Feed(EspfbotInput[..60], T0));
        Assert.Equal([3], asm.Feed(EspfbotHolding, T0.AddSeconds(5)).Select(f => f.Function));
    }

    [Fact]
    public void ExceptionAndWriteEcho()
    {
        var asm = new FossibotFrameAssembler();
        var exc = FossibotDriver.WithCrc([0x11, 0x86, 0x02]);
        var frames = asm.Feed([.. exc, .. Bytes("11 06 00 39 00 01 97 9A")], T0);
        Assert.Equal<FossibotFrame>([new FossibotFrame.Error(6, 2), new FossibotFrame.Write(57, 1)], frames);
    }

    [Fact]
    public void FalseHeaderInsideDataDoesNotStall()
    {
        var asm = new FossibotFrameAssembler();
        Assert.Equal([4], asm.Feed([.. Bytes("11 04 00 00 00 7D 00"), .. EspfbotInput], T0).Select(f => f.Function));
        var asm2 = new FossibotFrameAssembler();
        Assert.Empty(asm2.Feed(Enumerable.Repeat((byte)0x11, 5000).ToArray(), T0));
        Assert.Equal([3], asm2.Feed(EspfbotHolding, T0.AddSeconds(0.1)).Select(f => f.Function));
    }

    // Decoding

    [Fact]
    public void DecodeEspfbotInput()
    {
        var asm = new FossibotFrameAssembler();
        var regs = Assert.IsType<FossibotFrame.Registers>(asm.Feed(EspfbotInput, T0)[0]);
        var d = new FossibotLiveData(regs.Values);
        Assert.Equal(93.3, d.Soc, 3);
        Assert.False(d.AcOn || d.Dc12On || d.UsbOn);
        // Input 59 reads 0xABF1 while idle: not a time to empty.
        Assert.Equal(0xABF1, d.TimeToEmpty);
        Assert.Null(d.Eta);
    }

    [Fact]
    public void DecodeAferiyBypassWithExpansion()
    {
        var d = new FossibotLiveData(AferiyInput);
        Assert.Equal(71.0, d.Soc);
        Assert.True(d.GridPresent);
        Assert.True(d.AcOn);
        Assert.False(d.UsbOn);
        Assert.Equal(119.3, d.GridVoltage);
        Assert.Equal(1053, d.BypassPower);
        Assert.Equal(0, d.PortOutputPower);
        Assert.Equal(new Eta.ToFull(1199), d.Eta);
    }

    [Fact]
    public void DecodeFossiInverterNoGrid()
    {
        var d = new FossibotLiveData(FossiInput);
        Assert.False(d.GridPresent);
        Assert.Equal(0, d.BypassPower); // no grid, no bypass
        Assert.Null(d.GridVoltage);     // input 21 = 6 is a state code
        Assert.Equal(0.6, d.PortOutputPower);
        Assert.True(d.UsbOn && d.AcOn);
        Assert.False(d.Dc12On);
        Assert.Equal(new Eta.ToFull(174), d.Eta);
    }

    // Detection

    [Fact]
    public void Detect()
    {
        var generic = FossibotDriver.Detect(new Advertisement("POWER-7E83", Bytes("99 A8 46 74 41 4C 42 00"), ["7E83"]));
        Assert.Equal(Brand.Fossibot, generic?.Brand);
        Assert.Equal("POWER-7E83", generic?.Model);
        Assert.Null(generic?.Secret);
        Assert.Null(FossibotDriver.Detect(new Advertisement("POWER-BANK")));
        Assert.Null(FossibotDriver.Detect(new Advertisement("POWER-12345")));
        Assert.Null(FossibotDriver.Detect(new Advertisement("R600")));
        Assert.Null(FossibotDriver.Detect(new Advertisement(null)));

        Assert.Equal("F2400", FossibotDriver.Detect(new Advertisement("FOSSIBOT F2400"))?.Model);
        Assert.Equal("F3600 Pro", FossibotDriver.Detect(new Advertisement("FOSSiBOT-F3600 Pro"))?.Model);
        Assert.Equal("F3600 Pro", FossibotDriver.Detect(new Advertisement("FOSSIBOT_F3600PRO"))?.Model);
        var aferiy = FossibotDriver.Detect(new Advertisement("AFERIY P310"));
        Assert.Equal("P310", aferiy?.Model);
        Assert.Equal("AFERIY", aferiy?.Facts["maker"]);
        Assert.Equal("Ark3600", FossibotDriver.Detect(new Advertisement("ABOK Ark3600"))?.Model);
        Assert.Equal("FOSSIBOT", FossibotDriver.Detect(new Advertisement("FOSSIBOT"))?.Model);
        // Swift asks batteryCapacity(), which goes through the brand registry; the lead
        // registers Info in Drivers.All, so this checks the table it will read.
        Assert.Equal(3840, FossibotDriver.Info.Capacities["F3600 Pro"]);
        Assert.Equal(2048, FossibotDriver.Info.Capacities["N052"]);
    }

    // Driver

    [Fact]
    public void StartReadsLiveDataAndEmitsReading()
    {
        var d = Driver("FOSSIBOT F3600 Pro");
        Assert.Equal<DriverEvent>([new DriverEvent.Ready(), Send(Bytes("11 04 00 00 00 50 A6 F2"))], d.Start(T0));
        // Still waiting for the answer: no second request.
        Assert.Empty(d.Poll(T0.AddSeconds(2)));

        var answer = Frame(4, FossiInput);
        Assert.Empty(d.Receive(answer[..20], T0.AddSeconds(0.1)));
        var events = d.Receive(answer[20..], T0.AddSeconds(0.2));
        var r = Assert.IsType<DriverEvent.NewReading>(Assert.Single(events)).Reading;
        Assert.Equal(Brand.Fossibot, r.Brand);
        Assert.Equal("F3600 Pro", r.Model);
        Assert.Equal(77.9, r.Soc);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(1740, r.DcIn);
        Assert.Equal(1174, r.AcOut);
        Assert.Equal(0.6, r.DcOut);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(true, r.DcOn); // USB on, 12 V off
        Assert.Equal(0, r.GridVoltage);
        Assert.Equal("Inverter (from battery)", r.AcMode);
        Assert.Equal(new Eta.ToFull(174), r.ReportedEta);
        Assert.True(r.CanSwitch.SetEquals([Output.Ac, Output.Dc]));

        // Answered, so the next poll asks again.
        Assert.Equal<DriverEvent>([Send(Bytes("11 04 00 00 00 50 A6 F2"))], d.Poll(T0.AddSeconds(5)));
    }

    [Fact]
    public void GridBypassReading()
    {
        var d = Driver("POWER-1A2B");
        d.Start(T0);
        var r = Assert.IsType<DriverEvent.NewReading>(d.Receive(Frame(4, AferiyInput), T0)[0]).Reading;
        Assert.Equal(1053, r.AcIn); // grid passthrough counts as AC input
        Assert.Equal(160, r.DcIn);
        Assert.Equal(1053, r.AcOut);
        Assert.Equal(119.3, r.GridVoltage);
        Assert.Equal("Grid passthrough", r.AcMode);
        Assert.Equal(false, r.DcOn);
    }

    [Fact]
    public void DcSwitchWritesTwelveVoltAndUsbAndSkipsWhatIsAlreadyOn()
    {
        var d = Driver("POWER-1A2B");
        d.Start(T0);
        d.Receive(Frame(4, FossiInput), T0); // AC on, USB on, 12 V off

        // AC is already on: some firmware toggles on any write, so nothing is sent.
        Assert.Empty(d.SetOutput(Output.Ac, true, T0));

        // DC on: only the 12 V register, USB is already on.
        var dcOn = FossibotDriver.WriteRequest(25, 1);
        Assert.Equal("11 06 00 19 00 01 " + Hex(dcOn[^2..]), Hex(dcOn));
        Assert.Equal<DriverEvent>([Send(dcOn)], d.SetOutput(Output.Dc, true, T0));
        // The echo updates the switch at once, then the queued read goes out.
        var events = d.Receive(dcOn, T0.AddSeconds(0.1));
        var r = Assert.IsType<DriverEvent.NewReading>(events[0]).Reading;
        Assert.Equal(true, r.DcOn);
        Assert.Equal(Send(FossibotDriver.ReadRequest(4)), events[^1]);
    }

    [Fact]
    public void DcOffWritesBothOneAtATime()
    {
        var d = Driver("POWER-1A2B");
        d.Start(T0);
        var allOn = FossiInput.ToArray();
        allOn[41] |= 1 << 10; // 12 V on as well
        d.Receive(Frame(4, allOn), T0);

        var off12 = FossibotDriver.WriteRequest(25, 0);
        var offUsb = FossibotDriver.WriteRequest(24, 0);
        Assert.Equal("11 06 00 18 00 00 " + Hex(offUsb[^2..]), Hex(offUsb));
        Assert.Equal<DriverEvent>([Send(off12)], d.SetOutput(Output.Dc, false, T0));
        Assert.Equal(Send(offUsb), d.Receive(off12, T0)[^1]);
        var events = d.Receive(offUsb, T0);
        var r = Assert.IsType<DriverEvent.NewReading>(events[0]).Reading;
        Assert.Equal(false, r.DcOn);
        Assert.Equal(Send(FossibotDriver.ReadRequest(4)), events[^1]);
    }

    [Fact]
    public void AcOffCommandBytes()
    {
        var d = Driver("POWER-1A2B");
        d.Start(T0);
        d.Receive(Frame(4, FossiInput), T0);
        var off = FossibotDriver.WriteRequest(26, 0);
        Assert.Equal([0x11, 0x06, 0x00, 0x1A, 0x00, 0x00], off[..6]);
        Assert.Equal(Crc(off[..6]), off[6] << 8 | off[7]);
        Assert.Equal<DriverEvent>([Send(off)], d.SetOutput(Output.Ac, false, T0));
    }

    [Fact]
    public void SilentStationFailsWithAdvice()
    {
        var d = Driver("POWER-1A2B");
        d.Start(T0);
        var failed = false;
        for (var i = 1; i <= 4; i++)
        {
            var events = d.Poll(T0.AddSeconds(i * 6));
            if (events.FirstOrDefault() is DriverEvent.Failed)
            {
                failed = true;
                break;
            }
            Assert.Equal<DriverEvent>([Send(FossibotDriver.ReadRequest(4))], events);
        }
        Assert.True(failed);
    }
}
