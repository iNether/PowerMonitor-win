// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/AllpowersDriverTests.swift.
//
// Vectors from dedalodaelus/home-assistant-allpowers-ble tests (conftest.py,
// test_protocol_codec.py, test_stream_decoder.py, model_support.py), MIT License,
// Copyright (c) 2026 dedalodaelus; the output-command template "a56500b10101000071"
// is from madninjaskillz/allpowers-ble, MIT License, Copyright (c) 2023 James Johnston.

using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class AllpowersTests
{
    static byte[] B(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => Convert.ToByte(s, 16)).ToArray();

    /// <summary>The reference's test builder: envelope 00 00 00, then length, command, payload, XOR.</summary>
    static byte[] Notification(byte command, byte[] payload) =>
        AllpowersDriver.WithXor([0xA5, 0x65, 0, 0, 0, (byte)payload.Length, command, .. payload]);

    /// <summary>The reference's representative status: DC, AC and light on, 73 %, 300 W in, 150 W out, 120 min.</summary>
    static readonly byte[] StatusFrame = Notification(0x01, [0x13, 73, 0x01, 0x2C, 0x00, 0x96, 0x00, 0x78]);
    /// <summary>Settings with unknown bits: hardware 0x03 (the verified revision), firmware 0xAF.</summary>
    static readonly byte[] SettingsFrame = Notification(0x03, [0xB5, 4, 0xAA, 0x55, 0x03, 0xAF]);
    /// <summary>A status frame with the station's own envelope bytes (B1 00 01), from test_stream_decoder.py.</summary>
    static readonly byte[] StationStatus = B("A5 65 B1 00 01 08 01 00 32 00 64 00 32 00 78 65");

    static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    static byte Xor(byte[] b) => b.Aggregate((byte)0, (a, x) => (byte)(a ^ x));

    static DriverEvent StatusSend => new DriverEvent.Send(AllpowersDriver.StatusRequest, true);

    static AllpowersDriver Driver(string name) =>
        new(AllpowersDriver.Detect(new Advertisement(name)) ?? throw new InvalidOperationException(name), null);

    static Reading FirstReading(IReadOnlyList<DriverEvent> events) =>
        Assert.IsType<DriverEvent.NewReading>(events.FirstOrDefault()).Reading;

    // Frames

    [Fact]
    public void DecodeStatus()
    {
        var s = Assert.IsType<AllpowersPacket.Status>(AllpowersPacket.Decode(StatusFrame)).Value;
        Assert.True(s.DcOn && s.AcOn && s.LightOn);
        Assert.Equal(73, s.Battery);
        Assert.Equal(300, s.InputWatts);
        Assert.Equal(150, s.OutputWatts);
        Assert.Equal(120, s.RemainingMinutes);
        Assert.Equal(0x13, s.Flags);
    }

    [Fact]
    public void DecodeStationEnvelope()
    {
        Assert.Equal(0, Xor(StationStatus));
        var s = Assert.IsType<AllpowersPacket.Status>(AllpowersPacket.Decode(StationStatus)).Value;
        Assert.Equal([50, 100, 50, 120], new[] { s.Battery, s.InputWatts, s.OutputWatts, s.RemainingMinutes });
        Assert.False(s.AcOn || s.DcOn);
    }

    [Fact]
    public void DecodeSettings()
    {
        var s = Assert.IsType<AllpowersPacket.Settings>(AllpowersPacket.Decode(SettingsFrame)).Value;
        Assert.Equal(0xB5, s.Flags);
        Assert.Equal(4, s.EcoHours);
        Assert.Equal(0x03, s.HardwareRevision);
        Assert.Equal(0xAF, s.Firmware);
    }

    [Fact]
    public void RejectsBadFrames()
    {
        var badXor = StatusFrame.ToArray();
        badXor[9] ^= 1;
        Assert.Null(AllpowersPacket.Decode(badXor));
        var badHeader = StatusFrame.ToArray();
        badHeader[0] = 0;
        Assert.Null(AllpowersPacket.Decode(badHeader));
        var badLength = StatusFrame.ToArray();
        badLength[5] += 1;
        Assert.Null(AllpowersPacket.Decode(badLength));
        Assert.Null(AllpowersPacket.Decode(Notification(0x01, [0, 101, 0, 0, 0, 0, 0, 0]))); // battery > 100
        Assert.Null(AllpowersPacket.Decode([0xA5, 0x65]));
        Assert.Equal(new AllpowersPacket.Other(0x7E), AllpowersPacket.Decode(Notification(0x7E, [1, 2])));
    }

    [Fact]
    public void CommandBytes()
    {
        Assert.Equal(B("A5 65 B1 00 01 06 01 00 00 00 00 00"), AllpowersDriver.StatusRequest);
        // madninjaskillz's template with every output off.
        Assert.Equal(B("A5 65 00 B1 01 01 00 00 71"), AllpowersDriver.OutputCommand(false, false, false));
        Assert.Equal(B("A5 65 00 B1 01 01 00 01 70"), AllpowersDriver.OutputCommand(true, false, false));
        Assert.Equal(B("A5 65 00 B1 01 01 00 02 73"), AllpowersDriver.OutputCommand(false, true, false));
        Assert.Equal(B("A5 65 00 B1 01 01 00 23 52"), AllpowersDriver.OutputCommand(true, true, true));
        // The reference's checksum vector.
        Assert.Equal(0, Xor(AllpowersDriver.WithXor(B("A5 65 00 B1 01 01 00 03"))));
    }

    [Fact]
    public void StreamSplitJoinedAndNoisy()
    {
        var asm = new AllpowersFrameAssembler();
        byte[] data = [0x00, 0xA5, 0x11, .. StatusFrame, .. SettingsFrame, .. StationStatus];
        var packets = new List<AllpowersPacket>();
        for (var i = 0; i < data.Length; i += 5)
            packets.AddRange(asm.Feed(data[i..Math.Min(i + 5, data.Length)], T0));
        Assert.Equal(3, packets.Count);
        Assert.Empty(asm.Buffer);
    }

    [Fact]
    public void StreamSkipsInvalidCandidate()
    {
        var asm = new AllpowersFrameAssembler();
        var bad = StatusFrame.ToArray();
        bad[8] = 200; // battery out of range, so the checksum fails too
        var packets = asm.Feed([.. bad, .. StatusFrame], T0);
        Assert.Single(packets);
        // An over-long length byte is not waited for.
        Assert.Single(asm.Feed([.. B("A5 65 00 00 00 C8 01"), .. StationStatus], T0));
    }

    [Fact]
    public void StreamDropsStalePartial()
    {
        var asm = new AllpowersFrameAssembler();
        Assert.Empty(asm.Feed(B("A5 65 00 00 00 80 01"), T0));
        Assert.Single(asm.Feed(StationStatus, T0.AddSeconds(3)));
    }

    // Detection

    [Fact]
    public void Detect()
    {
        static string? Model(string name) => AllpowersDriver.Detect(new Advertisement(name))?.Model;
        Assert.Equal("R600", Model("R600"));
        Assert.Equal("R600", Model("ALLPOWERS R600 V2 1A2B"));
        Assert.Equal("R600", Model("AP R600"));
        Assert.Equal("VOLIX P1800", Model("VOLIX P1800 0F3C"));
        Assert.Equal("R1500 Lite", Model("AP R1500 LITE"));
        Assert.Equal("S300", Model("AP S300"));
        Assert.Null(Model("AP S500"));    // other protocol
        Assert.Null(Model("AP S700 V2")); // other protocol
        Assert.Equal("Power station", Model("ALLPOWERS"));
        Assert.Null(Model("POWER-7E83"));
        Assert.Null(AllpowersDriver.Detect(new Advertisement("Smart Bulb", ServiceUuids: ["FFF0"])));
        Assert.Equal(Brand.Allpowers, AllpowersDriver.Detect(new Advertisement("R600", ServiceUuids: ["FFF0"]))?.Brand);
        // The Swift test goes through batteryCapacity(); Drivers.All is filled in by the lead, so use Info.
        Assert.Equal(299, AllpowersDriver.Info.Capacities["R600"]);
    }

    // Driver

    [Fact]
    public void ReadingAndVerifiedSwitching()
    {
        var d = Driver("R600");
        Assert.Equal([new DriverEvent.Ready(), StatusSend], d.Start(T0));
        Assert.Empty(d.Poll(T0.AddSeconds(5)));

        // Status only: readable, not yet switchable (the revision is unknown).
        var events = d.Receive(StationStatus[..6], T0).Concat(d.Receive(StationStatus[6..], T0)).ToList();
        Assert.Single(events);
        var r = FirstReading(events);
        Assert.Equal(Brand.Allpowers, r.Brand);
        Assert.Equal("R600", r.Model);
        Assert.Equal(50, r.Soc);
        Assert.Equal(100, r.AcIn);
        Assert.Equal(50, r.DcOut); // all outputs off: the small draw is not AC
        Assert.Equal(0, r.AcOut);
        Assert.Equal(false, r.AcOn);
        Assert.Null(r.ReportedEta); // charging: remaining time is not used
        Assert.Empty(r.CanSwitch);
        Assert.Throws<DriverException>(() => d.SetOutput(Output.Ac, true, T0));

        // Settings report hardware 0.3: switching unlocks.
        var r2 = FirstReading(d.Receive(SettingsFrame, T0));
        Assert.True(r2.CanSwitch.SetEquals([Output.Ac, Output.Dc]));
        Assert.Equal([new DriverEvent.Send(B("A5 65 00 B1 01 01 00 02 73"), true), StatusSend], d.SetOutput(Output.Ac, true, T0));

        // Discharging with AC and DC on: time to empty, output counted as AC.
        var discharging = Notification(0x01, [0x03, 80, 0, 0, 0x00, 0xC8, 0x00, 0x5A]);
        var r3 = FirstReading(d.Receive(discharging, T0));
        Assert.Equal(200, r3.AcOut);
        Assert.Null(r3.DcOut);
        Assert.Equal(true, r3.DcOn);
        Assert.Equal(new Eta.ToEmpty(90), r3.ReportedEta);
        // DC off keeps AC on; turning on what is on sends nothing.
        Assert.Equal(new DriverEvent.Send(B("A5 65 00 B1 01 01 00 02 73"), true), d.SetOutput(Output.Dc, false, T0).First());
        Assert.Empty(d.SetOutput(Output.Ac, true, T0));

        Assert.Equal([StatusSend], d.Poll(T0.AddSeconds(25)));
    }

    [Fact]
    public void LightIsPreservedAndUnknownFlagsBlockWrites()
    {
        var d = Driver("VOLIX P1800");
        d.Start(T0);
        d.Receive(SettingsFrame, T0);
        d.Receive(Notification(0x01, [0x10, 60, 0, 0, 0, 5, 0, 30]), T0); // light on
        // Light status 0x10 becomes command bit 0x20.
        Assert.Equal(new DriverEvent.Send(AllpowersDriver.OutputCommand(true, false, true), true), d.SetOutput(Output.Dc, true, T0).First());
        var r = FirstReading(d.Receive(Notification(0x01, [0x40, 60, 0, 0, 0, 5, 0, 30]), T0));
        Assert.Empty(r.CanSwitch);
        Assert.Throws<DriverException>(() => d.SetOutput(Output.Dc, true, T0));
    }

    [Fact]
    public void UnverifiedModelIsReadOnly()
    {
        var d = Driver("AP S300");
        d.Start(T0);
        d.Receive(SettingsFrame, T0);
        var r = FirstReading(d.Receive(StatusFrame, T0));
        Assert.Empty(r.CanSwitch);
        Assert.Equal(73, r.Soc);
        Assert.Throws<DriverException>(() => d.SetOutput(Output.Ac, false, T0));
    }

    [Fact]
    public void OldRevisionIsReadOnly()
    {
        var d = Driver("R600");
        d.Start(T0);
        d.Receive(Notification(0x03, [0x02, 2, 0, 0, 0x02, 0x10]), T0);
        var r = FirstReading(d.Receive(StatusFrame, T0));
        Assert.Empty(r.CanSwitch);
    }
}
