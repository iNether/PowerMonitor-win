// SPDX-License-Identifier: GPL-2.0-or-later
// Anker SOLIX driver tests.
// Port of Tests/BluettiCoreTests/AnkerTests.swift.
//
// Frames, keys and expected values come from flip-dots/SolixBLE's tests
// (tests/const.py, test_constructs.py, test_advertisement.py, test_factory.py,
// test_devices.py, test_routing.py, tests/devices/*.py; MIT License,
// Copyright (c) 2026 Harvey Lelliott) — captured from a C1000(X) and a Prime
// charger, with their pinned P-256 keys and clocks — and from
// northmendo/anker-solix-ble (tests/fixtures/sample_telemetry.txt,
// tests/test_protocol.py; MIT License, Copyright (c) 2026 northmendo).

using System.Text;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests.Brands;

public class AnkerTests
{
    static byte[] B(string hex) => Convert.FromHexString(hex);
    static string H(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    /// The frames a driver asked to write, as hex.
    static List<string> Sent(IEnumerable<DriverEvent> events) =>
        events.OfType<DriverEvent.Send>().Select(s => H(s.Data)).ToList();

    static List<Reading> Readings(IEnumerable<DriverEvent> events) =>
        events.OfType<DriverEvent.NewReading>().Select(r => r.Reading).ToList();

    static bool HasReady(IEnumerable<DriverEvent> events) => events.OfType<DriverEvent.Ready>().Any();

    // Recorded Solix (C1000X) negotiation, plain outer — tests/const.py

    static readonly byte[] SolixKey = B("7dfbea61cd95cee49c458ad7419e817f1ade9a66136de3c7d5787af1458e39f4");
    /// Timestamp 42ad8c69 (LE) the tests pin.
    static readonly DateTimeOffset SolixNow = DateTimeOffset.FromUnixTimeSeconds(0x698CAD42);
    const string FallbackTZ = "GMT0BST,M3.5.0/1,M10.5.0";
    /// Shared secret of the recorded exchange (computed with Python `cryptography`).
    static readonly byte[] SolixSecret = B("0c4d9db9ef376fcfe627b9b73089eda514315d4bf67fb7eb299f2894ef7a059c");

    static readonly (string Request, string? Reply)[] SolixExchange =
    [
        ("ff0936000300010001a10442ad8c69a22462326463306231372d623735642d346162662d626136652d656337633939376332336537b9",
         "ff090e00030001080100a1010152"),
        ("ff093d000300010003a10442ad8c69a22462326463306231372d623735642d346162662d626136652d656337633939376332336537a30120a40200f064",
         "ff091b00030001080300a10102a202fd00a30144a40101a50102ff"),
        ("ff0936000300010029a10442ad8c69a22462326463306231372d623735642d346162662d626136652d65633763393937633233653791",
         "ff093800030001082900a10103a2054553503332a307302e302e302e33a41041504339464530453237333030323735a506f49d8a104e0c9a"),
        ("ff0940000300010005a10442ad8c69a22462326463306231372d623735642d346162662d626136652d656337633939376332336537a30120a40200f0a50140fb",
         "ff090b00030001080500f2"),
        ("ff094c000300010021a140060ea168f232aedb37fb2d120c49180329ac72ab5ec3eb8fd30a2f252dc5e151dabccd9b1dc1e288704ca760a0d8c918e5c94823a1f609a4bf07fb4c33ee219085",
         "ff094d00030001082100a140b2ade5cac4f4a0c1307e44a0e9c5363cb21e4c8485ee324c23be949fa5d5929a75e57da3207c948a0c366ca9ea1ab2cb8e57d2d046a6ebefe5d96adb5d4cb35039"),
        ("ff095a00030001402222c97d5c5bf02e0b43c62c864817cd38b9fd152113728513cc88bc4a1b4de3060868d9deacb562ca59a369397627effb179b08be8ba760943b24407712c55e6bb59f3ae7c142a726d0f46a149eeaded44b",
         null),
    ];

    // Recorded Prime negotiation, encrypted outer — tests/const.py

    static readonly byte[] PrimeKey = B("754744d72984c378bc4fa77d7fcdf6bbb6d9df119fa9be4948eb8a3b4cd6071f");
    static readonly DateTimeOffset PrimeNow = DateTimeOffset.FromUnixTimeSeconds(0x69B579EF);
    const string PrimeToken = "79ebed35-dc9c-4904-b40c-72c4e863aa10";
    static readonly byte[] PrimeSecret = B("09486817d949a232b58b47a43cc72d045a617a26f3999d30e1d27e38eae52265");

    static readonly (string Request, string Reply)[] PrimeExchange =
    [
        ("ff09200003000140010a82d0ab535303e3aa9f0c2f9c868465bc8476f556fb7d",
         "ff091e000300014801ab273ed3e27270c3f4d676ac7d69a00572793732a6"),
        ("ff09270003000140030a82d0ab53538ab3de100ac9bb87a0b8e36c1dd8167a9c25a9839d9a14d5",
         "ff092b000300014803ab273ed0443800b35db54c6d4a6ec3d48171a04ea7ebce8bf749e5e48c5d991a5e67"),
        ("ff09200003000140290a82d0ab535303e3aa9f0c2f9c868465bc8476f556fb55",
         "ff0958000300014829ab273ed144326ada9fc66fa02508c5ddf549ade014d1eeb252fea1057c15b00985ab8a724fa3830e8e5b27acbaa1224fd2172c0439d27aaf9e62a66bda5c41c424f23c5c8d7df8d3b89422ddff2266"),
        ("ff092d0003000140050a82d0ab53538ab3de100ae04aca6791257881a90164eac7460450e0c82f2c03de4f9604",
         "ff091b000300014805abab709a595a803dd04246b78a927453cf65"),
        ("ff095c0003000140210ac6ea31e4300bb2877d6ddeb628b0d7be8d768333f00ceab5454d20fbd97e091457b1f3b6efb6511eb9e98ac2b2c46eee211ae359ad246e1ae9886b4a29e41eddd5a5064d8b9ffdbfb43eb6b8e307fcde9de7",
         "ff095d000300014821ab277fc01de436d341de628c79c1384d0aea25ce030622fa3ca0808ce5d1b7365ec1b1753a11ab78fba3ca07dda95cd57c93d1267b1222bef9908f7633a758ab924eba63ee01e715be5b9c3b082e6d81c2204241"),
        ("ff094000030001402257ec76586f3500c8f858e0ba047f237f4e2ed8c50d2f39ba3587e4010275bea22242936f08784271e19d67a6275ff6bb50577acec0a068",
         "ff091b000300014822f60b45600839b2c171b33dc5790ed64ae32d"),
        ("ff094600030001402757ec76586f3501e8cf6185d8c4035707377af9af3a2e40b02b86e7531974f1c22440de6e43705566b77cf940280d70e86b1fa915ab5a360040237091b9",
         "ff091b000300014827f60b45600839b2c171b33dc5790ed64ae328"),
    ];

    // Decrypted telemetry payloads — test_devices.py

    const string C1000ACLoad = "a10131a2050300000000a3050300000000a403020800a503020000a60302d203a703020000a803020000a903020000aa03020000ab03020000ac03020000ad03020000ae03020000af03020000b00302d303b103020000b203020000b30302a600b403020000b50302ff01b60302ff01b703020000b803029a00b903020000ba0302a600bb03020100bc020100bd02011abe020100bf020101c0020100c102014fc2020100c3020164c4020100c5020100c6020100c7020100c8020100c9020100ca020100cb020100cc020100cd020100ce020100cf020100d0110041504339464530453237333030323735e5020100";
    const string C1000Idle = "a10131a2050300000000a3050300000000a403026b06a503020000a603020000a703020000a803020000a903020000aa03020000ab03020000ac03020000ad03020000ae03020000af03020000b003020100b103020000b203020000b30302a600b403020000b503020000b60302ff01b703020000b803029a00b903020000ba0302a600bb03020000bc020100bd020117be020100bf020101c0020100c1020157c2020100c3020164c4020100c5020100c6020100c7020100c8020100c9020100ca020100cb020100cc020100cd020100ce020100cf020100d0110041504339464530453237333030323735e5020100";
    const string C300USBLoad = "a10131a2050300000000a3050300000000a403021200a503020000a603025300a703020900a803022000a903021000aa03020000ab03020000ac03020000ad03020000ae03028c00af03020000b003020000b103021b04b20302fc01b30302fc01b403021c00b503027b00b603021b04b7020101b8020100b9020124ba020101bb020164bc020164bd020101be020101bf020101c0020101c1020100c2020100c3020100c4020100c51100415a5653424a30453339323030303438c603024a01c70302a005c803022c01c903023c00ca03020000cb020101cc020100cd020102ce020132cf020100d0020100d1020101";
    const string C300Passthrough = "a10131a2050300000000a3050300000000a40302ffffa503020000a603025400a703020000a803020000a903020000aa03020100ab03020000ac03020000ad03020000ae03025500af03020000b003020100b103021b04b20302fc01b30302fc01b403021c00b503027b00b603021b04b7020101b8020100b9020124ba020100bb020164bc020164bd020100be020100bf020100c0020101c1020100c2020100c3020100c4020100c51100415a5653424a30453339323030303438c603024a01c70302a005c803022c01c903023c00ca03020000cb020101cc020100cd020102ce020132cf020100d0020100d1020101";
    const string C1000Gen2DCOn = "a10134a221062011415043444b39363146333734303032393000054131373633060201010100a30b0400000000b0040058dc00a41b0400000000b0043201000000000000001e00010000000000640103a506041700646400a60a04000000000000ab2a64a70704000000010000a80404000000aa0404000000ab0404000000ac0404000000ae0404000000b20404010600d91a0400001964010000000100000000000000000000000000000000da18040000000000000000000001e00164057f00000000000000dc06040000000000f91d0406020101050005000000000005000500050300010000000000020200fa150401010101001f0300000000000000000000000000fd0e0031373634363538323735393838fe0503638c2e69f0";
    const string C1000Gen2ACOn = "a10131a221062011415043444b39363047313631303033393000054131373633030401010100a30e0400000000b0040064cc00580200a41b0400000000580232010000000000f0003c00010000000100500a00a506042400396400a60a04000000000000ab2a39a70704010000000000a80404000000aa0404000000ab0404000000ac0404000000ae0404000000b20404000000d91a04000019500a0000000000000000000000000000000000000000da18040000000000000000000001e00164057f00000000000000dc06040000000000f91d0403040101060005000000000000000000090300010000000006090200fa15040101010100170300000000000000000000000000fd0e0031373832303439353930383637fe050369f4376a";
    const string F2600ACCharging = "a10131a2050300000000a3050300000000a403020900a50302a405a603021801a703020000a803020000a903020000aa03020000ab03020000ac03020000ad03020000ae03020000af0302a405b003021801b103020000b203020000b303025a01b403022e01b503027400b603026c00b703020000b803027500b903020000ba03025a01bb03020100bc020102bd020122be020100bf020102c0020100c1020140c2020100c3020164c4020100c5020100c6020100c7020100c8020100c9020100ca020100cb020100cc020100cd020100ce020100cf020100d01100415a56334e4d30463038373030343131d10302a005d203020000d303021400d403023c00d503020000d603020000d7020101d8020100d9020103da02013cdb020100dc020100dd020101de020100f815040000000001000000000000000000000000000000fd0a0041313738315f354168fe0503372b136a";
    const string F2600Solar = "a2050300000000a3050300000000a403028400a503020000a603020000a703022d00a803020000a903020000aa03020000ab03020500ac03020000ad03020000ae03029600af03029600b003023200b303026a00b903020000ba03026e00bb020100bc020101bd02011cbe020100bf020101c1020159c2020100c3020164c4020100c5020100c6020101c7020100c8020100c9020100ca020101cb020101cf020103d0110041313738314142434445464748323334";

    /// A Solarbank 2's clear telemetry in three fragments (SolixBLE issue #1).
    static readonly string[] SolarbankFragments =
    [
        "ff09fd0003010f840513a10131a2110041504347513830463038363030333530a302015ca4020102a503020000a6050301000524a705030000061fa8050300030208a9020100aa02011fab0503f8250000ac050308020000ad02015cae020100af020100b0050360670100b10503b86e0000b205036f830200b3050345670000b402010ab5020105b602010ab7050300000000b8020101b9020100ba050328000000bb020100bc050300000000bd050300000000be050300000000bf050300000000c0110000000000000000000000000000000000c1020100c203022003c4050308020000c5020100c6020101c703023200c8050300000000c9050315",
        "ff09fd0003010f84052300000000ca050300000000cb0503da0c0000cc0503a80c0000cd0503760c0000d2020100d3050308020000d4110000000000000000000000000000000000d503020000d6110000000000000000000000000000000000d703020000d8110000000000000000000000000000000000d903020000da110000000000000000000000000000000000db03020000dc110000000000000000000000000000000000dd03020000de110000000000000000000000000000000000df03020000e0020103e1020100e2020100e3020100e4020100e5020100e6020100e7020100e8020100e9020100ea020101fe0503c6423868fb05030099",
        "ff09260003010f840533000000fc160401010101000101010101000000000000000000000080",
    ];

    /// 757 PowerHouse telemetry (tests/fixtures/sample_telemetry.txt).
    static readonly string[] PowerHouseFrames =
    [
        "09ff00000101495e0000000000000000003300000035010000000000000000010003000000000100013901000000007000ca00670000006c007000010001270133000000000001010000000000414b45523030303030303030303030319a",
        "09ff00000101495e000000000000000000330000002a010000000000000000010003000000000100012e01000000007000ca00670000006c007000010001270133000000000001010000000000414b455230303030303030303030303184",
    ];

    // Helpers

    static DetectedStation Station(string model, string? outer = null)
    {
        var info = new Dictionary<string, string> { ["transport"] = "ff09" };
        if (outer is not null) info["outer"] = outer;
        return new DetectedStation(Brand.Anker, model, Info: info);
    }

    /// A driver with SolixBLE's pinned key, clock and time zone.
    static AnkerDriver Pinned(string model, string outer, byte[] key) =>
        new(Station(model, outer), null)
        {
            MakeKeyPair = () => BluettiCrypto.KeyPair.FromPrivateKey(key),
            TimeZone = TimeZoneInfo.Utc,
            PosixTimeZone = FallbackTZ,
        };

    /// Runs the recorded C1000X negotiation; returns the driver and the events after the last reply.
    static (AnkerDriver Driver, IReadOnlyList<DriverEvent> Events) NegotiatedSolix(string model = "C1000")
    {
        var d = Pinned(model, "plain", SolixKey);
        var events = d.Start(SolixNow);
        foreach (var (request, reply) in SolixExchange)
        {
            Assert.Equal(request, Sent(events).FirstOrDefault());
            if (reply is null) break;
            events = d.Receive(B(reply), SolixNow);
        }
        return (d, events);
    }

    static byte[] TelemetryFrame(string plain, byte[] secret, ushort command = 0xC402)
    {
        var sealedBytes = AnkerCipher.CbcEncrypt(secret[..16], secret[16..32], B(plain));
        return new AnkerFrame([0x03, 0x01, 0x0F], command, [0x11, .. sealedBytes]).Encoded();
    }

    static Reading ReadingOf(AnkerModel model, string payload) =>
        model.ToReading(new AnkerTags { Values = new AnkerParams(B(payload)).Values }, SolixNow);

    static bool Switches(Reading r, params Output[] outputs) => r.CanSwitch.SetEquals(outputs);

    // Framing

    [Fact]
    public void FrameRoundTripAndChecksum()
    {
        var raw = B(SolixExchange[0].Request);
        var frame = AnkerFrame.Parse(raw);
        Assert.NotNull(frame);
        Assert.Equal([0x03, 0x00, 0x01], frame.Pattern);
        Assert.Equal(0x001, frame.MessageType);
        Assert.Equal(raw, frame.Encoded());
        var broken = (byte[])raw.Clone();
        broken[^1] ^= 0x01;
        Assert.Null(AnkerFrame.Parse(broken));
    }

    [Fact]
    public void CommandBits()
    {
        // test_constructs.py::test_packet_command
        (ushort Cmd, bool Fragmented, bool Encrypted, ushort Type)[] cases =
        [
            (0x0001, false, false, 0x001), (0x0803, false, false, 0x803), (0x4827, false, true, 0x827),
            (0xC402, true, true, 0x402), (0xC900, true, true, 0x900), (0x4A00, false, true, 0xA00),
        ];
        foreach (var (cmd, fragmented, encrypted, type) in cases)
        {
            var f = new AnkerFrame([3, 0, 1], cmd, []);
            Assert.Equal(fragmented, f.Fragmented);
            Assert.Equal(encrypted, f.Encrypted);
            Assert.Equal(type, f.MessageType);
        }
    }

    [Fact]
    public void ParamsStatusPrefix()
    {
        // test_constructs.py::test_status_prefix
        var p = new AnkerParams(B("00a10101"));
        Assert.Equal((byte)0x00, p.Status);
        Assert.Equal([0x01], p[0xA1]);
        p = new AnkerParams(B("09a1021e00"));
        Assert.Equal((byte)0x09, p.Status);
        Assert.Equal([0x1E, 0x00], p[0xA1]);
        p = new AnkerParams(B("01"));
        Assert.Equal((byte)0x01, p.Status);
        Assert.Empty(p.Values);
        p = new AnkerParams(B("a10121a2020101"));
        Assert.Null(p.Status);
        Assert.Equal(2, p.Values.Count);
        Assert.Equal([0x21], p[0xA1]);
        Assert.Equal([0x01, 0x01], p[0xA2]);
        Assert.Equal("a10121a2020101", H(AnkerParams.Encode([(0xA1, [0x21]), (0xA2, [0x01, 0x01])])));
    }

    [Fact]
    public void StreamSplitsJoinsAndResyncs()
    {
        byte[] a = B(SolixExchange[0].Reply!), b = B(SolixExchange[3].Reply!);
        var s = new AnkerFrameStream(AnkerFrameStream.Kind.Solix);
        Assert.Empty(s.Append(a[..5]));
        Assert.Equal([H(a), H(b)], s.Append([.. a[5..], .. b, 0xFF]).Select(H));
        // Junk and a frame with a bad checksum are skipped.
        var bad = (byte[])a.Clone();
        bad[6] ^= 0x10;
        Assert.Equal([H(a)], s.Append([0x00, 0x13, .. bad, .. a]).Select(H));
    }

    [Fact]
    public void FragmentsReassembleClearTelemetry()
    {
        // test_routing.py::test_clear_fragmented_telemetry_is_telemetry
        var parts = new AnkerFragments();
        byte[]? whole = null;
        foreach (var f in SolarbankFragments)
        {
            var frame = AnkerFrame.Parse(B(f))!;
            Assert.True(frame.Fragmented);
            Assert.False(frame.Encrypted);
            whole = parts.Add(frame);
        }
        var p = new AnkerParams(whole ?? []);
        Assert.Equal("APCGQ80F08600350", p[0xA2] is { } v ? Encoding.UTF8.GetString(v[1..]) : null);
        // A fragment out of order resets the buffer.
        var fresh = new AnkerFragments();
        Assert.Null(fresh.Add(AnkerFrame.Parse(B(SolarbankFragments[1]))!));
        Assert.Null(fresh.Add(AnkerFrame.Parse(B(SolarbankFragments[2]))!));
    }

    // Advertisement and detection

    [Fact]
    public void AdvertisementRecords()
    {
        // test_advertisement.py::test_parse_record
        var c1000g2 = AnkerAdvertRecord.Parse(B("02007f1d23a37000b118444b393604"));
        Assert.Equal(B("007f1d23a370"), c1000g2?.Mac);
        Assert.Equal((ushort)0xB118, c1000g2?.ProductType);
        Assert.Equal("DK96", c1000g2?.Sku);
        Assert.Equal((byte)0x04, c1000g2?.Capability);
        var f3800 = AnkerAdvertRecord.Parse(B("01aabbccddeeff02b106373434"));
        Assert.Equal("744", f3800?.Sku);
        Assert.Null(f3800?.Capability);
        Assert.Equal("", AnkerAdvertRecord.Parse(B("01e8eeccc7011802010100000004"))?.Sku);
        foreach (var malformed in new[] { "01f49d8a", "03aa12deadb34500b402514a4204", "01aa12deadb34500b402ffffff04", "1fa63fcceee8" })
            Assert.True(AnkerAdvertRecord.Parse(B(malformed)) is null, malformed);
    }

    [Fact]
    public void Detect()
    {
        string[] ff09 = ["FF09"];
        DetectedStation? Detect(string? record, string? name, string[]? services = null) =>
            AnkerDriver.Detect(new Advertisement(name, record is null ? null : [0xFF, 0xFF, .. B(record)], services ?? ff09));
        var g2 = Detect("02007f1d23a37000b118444b393604", "SOLIX C1000X Gen 2");
        Assert.Equal(Brand.Anker, g2?.Brand);
        Assert.Equal("C1000 Gen 2", g2?.Model);
        Assert.Equal("encrypted", g2?.Facts.GetValueOrDefault("outer"));
        Assert.Equal("00:7F:1D:23:A3:70", g2?.Facts.GetValueOrDefault("mac"));
        Assert.Equal("F3800", Detect("01aabbccddeeff02b106373434", null)?.Model);
        Assert.Null(Detect("01aabbccddeeff02b106373434", null)?.Facts.GetValueOrDefault("outer"));
        Assert.Equal("C800", Detect("01f49d8a8a022602b103445a4204", null)?.Model);
        Assert.Equal("C1000", Detect(null, "Anker SOLIX C1000")?.Model);
        Assert.Equal("C300 DC", Detect(null, "Anker SOLIX C300 DC")?.Model);
        Assert.Equal("F3800", Detect(null, "Anker SOLIX F3800 Plus")?.Model);
        Assert.Equal("C1000 Gen 2", Detect(null, "SOLIX C1000 Gen 2")?.Model);
        Assert.Equal("C1000", Detect(null, "A1761_A370")?.Model);
        Assert.Equal("F2600", Detect(null, "Anker SOLIX F2600")?.Model);
        // Solarbank, Prime chargers, unknown names and other transports are not ours.
        Assert.Null(Detect("01f49d8aa1b3aa02b00647513800", null));
        Assert.Null(Detect("01aa12deadb34500b402514a4204", "A2345_B345"));
        Assert.Null(Detect(null, "AFYDKPN0F49300504"));
        Assert.Null(Detect("1fa63fcceee8", "767_PowerHouse", ["1780"]));
        Assert.Null(Detect(null, "Some speaker", []));
        // 757 PowerHouse: plain protocol.
        var ph = Detect(null, "757_PowerHouse", []);
        Assert.Equal("757", ph?.Model);
        Assert.Equal("plain", ph?.Facts.GetValueOrDefault("transport"));
        Assert.Equal("757", Detect(null, null, ["0159F5DA"])?.Model);
        Assert.Equal(1056, AnkerDriver.Capacities["C1000"]);
        // Swift checks batteryCapacity("F3800"), which goes through the registered drivers;
        // the lead registers Info in Drivers.All, so this checks what that lookup reads.
        Assert.Equal(3840, Drivers.Capacity("F3800"));
        Assert.Equal(Brand.Anker, AnkerDriver.Info.Brand);
    }

    [Fact]
    public void ScanResponseKeepsTheRecordsFacts()
    {
        // The record comes in the advertisement, the name in the scan response. Merged,
        // the name-only packet no longer drops the outer and MAC the record gave.
        var advert = new Advertisement(null, [0xFF, 0xFF, .. B("02007f1d23a37000b118444b393604")], ["FF09"]);
        var response = new Advertisement("SOLIX C1000X Gen 2");
        Assert.Null(AnkerDriver.Detect(response with { ServiceUuids = [] })?.Facts.GetValueOrDefault("outer"));
        var merged = response.Over(advert);
        Assert.Equal("SOLIX C1000X Gen 2", merged.Name);
        Assert.Equal(["FF09"], merged.Services);
        var s = AnkerDriver.Detect(merged);
        Assert.Equal("C1000 Gen 2", s?.Model);
        Assert.Equal("encrypted", s?.Facts.GetValueOrDefault("outer"));
        Assert.Equal("00:7F:1D:23:A3:70", s?.Facts.GetValueOrDefault("mac"));
    }

    // Plain-outer negotiation (recorded C1000X)

    [Fact]
    public void PlainNegotiationMatchesRecording()
    {
        var (d, events) = NegotiatedSolix();
        // After x821: 4022 (CBC, client id, clock), then ready and the first status request.
        Assert.Equal(SolixExchange[^1].Request, Sent(events).FirstOrDefault());
        Assert.True(HasReady(events));
        Assert.True(d.Authorized);
        Assert.Equal("APC9FE0E27300275", d.Serial);
        Assert.Equal(SolixSecret[..16], d.Keys?.Key);
        Assert.Equal(SolixSecret[16..32], d.Keys?.Iv);
        var status = AnkerFrame.Parse(B(Sent(events)[1]))!;
        Assert.Equal([0x03, 0x00, 0x0F], status.Pattern);
        Assert.Equal(0x4040, status.Command);
        Assert.Equal("a10121fe050342ad8c69", H(AnkerCipher.CbcDecrypt(SolixSecret[..16], SolixSecret[16..], status.Payload)));
    }

    [Fact]
    public void NegotiationRepliesSplitAcrossNotifications()
    {
        var d = Pinned("C1000", "plain", SolixKey);
        d.Start(SolixNow);
        var reply = B(SolixExchange[0].Reply!);
        Assert.Empty(d.Receive(reply[..3], SolixNow));
        Assert.Equal([SolixExchange[1].Request], Sent(d.Receive(reply[3..], SolixNow)));
    }

    [Fact]
    public void OutputCommandsMatchRecording()
    {
        // tests/devices/c1000.py, c1000g2.py, c300dc.py: C1000_TEST_COMMANDS_E2E etc.
        var (c1000, _) = NegotiatedSolix();
        Assert.Equal(["ff091a0003000f404acf1b676bb8c648a6f066b90d0c2025028b"], Sent(c1000.SetOutput(Output.Ac, true, SolixNow)));
        Assert.Equal(["ff091a0003000f404aa665f0bcc4f9a3a154d50bb71d7c300e38"], Sent(c1000.SetOutput(Output.Ac, false, SolixNow)));
        Assert.Equal(["ff091a0003000f404bcf1b676bb8c648a6f066b90d0c2025028a"], Sent(c1000.SetOutput(Output.Dc, true, SolixNow)));
        var (g2, g2Events) = NegotiatedSolix("C1000 Gen 2");
        Assert.Equal((ushort)0x4100, AnkerFrame.Parse(B(Sent(g2Events)[1]))?.Command); // Gen 2 subscribes
        Assert.Equal(["ff091a0003000f4101cf1b676bb8c648a6f066b90d0c202502c1"], Sent(g2.SetOutput(Output.Ac, true, SolixNow)));
        Assert.Equal(["ff091a0003000f4102a665f0bcc4f9a3a154d50bb71d7c300e71"], Sent(g2.SetOutput(Output.Dc, false, SolixNow)));
        var (dc, _) = NegotiatedSolix("C300 DC");
        Assert.Equal(["ff091a0003000f404ba665f0bcc4f9a3a154d50bb71d7c300e39"], Sent(dc.SetOutput(Output.Dc, false, SolixNow)));
        Assert.Throws<DriverException>(() => dc.SetOutput(Output.Ac, true, SolixNow));
    }

    [Fact]
    public void CommandsNeedAuthorization()
    {
        var d = Pinned("C1000", "plain", SolixKey);
        d.Start(SolixNow);
        Assert.Throws<DriverException>(() => d.SetOutput(Output.Ac, true, SolixNow));
    }

    [Fact]
    public void EncryptedTelemetryBecomesReading()
    {
        var (d, _) = NegotiatedSolix();
        var events = d.Receive(TelemetryFrame(C1000ACLoad, SolixSecret), SolixNow);
        var r = Assert.Single(Readings(events));
        Assert.Equal(Brand.Anker, r.Brand);
        Assert.Equal("C1000", r.Model);
        Assert.Equal(79, r.Soc);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(978, r.AcOut);
        Assert.Equal(0, r.DcIn);
        Assert.Equal(0, r.DcOut);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(false, r.DcOn);
        Assert.True(Switches(r, Output.Ac, Output.Dc));
        Assert.Equal(new Eta.ToEmpty(48), r.ReportedEta);
        // The same values again emit nothing; the status reply (c840) is telemetry too.
        Assert.Empty(d.Receive(TelemetryFrame(C1000ACLoad, SolixSecret, command: 0xC840), SolixNow.AddSeconds(5)));
        var idle = Readings(d.Receive(TelemetryFrame(C1000Idle, SolixSecret), SolixNow));
        Assert.Equal(87, idle.FirstOrDefault()?.Soc);
        Assert.Equal(false, idle.FirstOrDefault()?.AcOn);
    }

    [Fact]
    public void PollSendsStatusRequestsAtMostEveryTenSeconds()
    {
        var (d, _) = NegotiatedSolix();
        Assert.Empty(d.Poll(SolixNow.AddSeconds(3)));
        var later = Sent(d.Poll(SolixNow.AddSeconds(11)));
        Assert.Single(later);
        Assert.Equal((ushort)0x4040, AnkerFrame.Parse(B(later[0]))?.Command);
        var (g2, _) = NegotiatedSolix("C1000 Gen 2");
        Assert.Empty(g2.Poll(SolixNow.AddSeconds(60))); // the Gen 2 pushes by itself
    }

    [Fact]
    public void NegotiationRestartsWhenSilent()
    {
        var d = Pinned("C1000", "plain", SolixKey);
        d.Start(SolixNow);
        Assert.Empty(d.Poll(SolixNow.AddSeconds(10)));
        Assert.Single(Sent(d.Poll(SolixNow.AddSeconds(16))));
    }

    // Encrypted-outer negotiation (recorded Prime charger)

    static (AnkerDriver Driver, IReadOnlyList<DriverEvent> Events) NegotiatedPrime()
    {
        var d = Pinned("C1000 Gen 2", "encrypted", PrimeKey);
        d.ClientToken = PrimeToken;
        var events = d.Start(PrimeNow);
        foreach (var (request, reply) in PrimeExchange)
        {
            Assert.Equal(request, Sent(events).FirstOrDefault());
            events = d.Receive(B(reply), PrimeNow);
        }
        return (d, events);
    }

    [Fact]
    public void EncryptedNegotiationMatchesRecording()
    {
        var (d, events) = NegotiatedPrime();
        Assert.Equal(AnkerDriver.OuterKind.Encrypted, d.Outer);
        Assert.True(HasReady(events));
        Assert.Equal(PrimeSecret[..16], d.Keys?.Key);
        // The subscribe goes out under AES-GCM with the ECDH key.
        var sub = AnkerFrame.Parse(B(Sent(events)[0]));
        Assert.NotNull(sub);
        Assert.Equal(0x4100, sub.Command);
        Assert.Equal("a10121fe0503ef79b569", H(AnkerCipher.GcmOpen(PrimeSecret[..16], PrimeSecret[16..28], sub.Payload)));
    }

    static byte[] Push(string plain, byte[] pattern) =>
        new AnkerFrame(pattern, 0x4827, AnkerCipher.GcmSeal(PrimeSecret[..16], PrimeSecret[16..28], B(plain))).Encoded();

    [Fact]
    public void ButtonConfirmationWaitsForGrant()
    {
        var d = Pinned("C1000 Gen 2", "encrypted", PrimeKey);
        d.ClientToken = PrimeToken;
        var events = d.Start(PrimeNow);
        foreach (var (_, reply) in PrimeExchange[..^1])
            events = d.Receive(B(reply), PrimeNow);
        Assert.Equal([PrimeExchange[^1].Request], Sent(events));
        // Status 09 with a 30 s window (test_routing.py): wait silently.
        Assert.Empty(d.Receive(Push("09a1021e00", [3, 0, 1]), PrimeNow));
        Assert.Empty(d.Poll(PrimeNow.AddSeconds(20)));
        // The grant the station pushes on 030101 after the button press.
        var granted = d.Receive(Push("00", [3, 1, 1]), PrimeNow.AddSeconds(21));
        Assert.True(HasReady(granted));
        Assert.True(d.Authorized);
    }

    [Fact]
    public void ButtonConfirmationTimesOut()
    {
        var d = Pinned("C1000 Gen 2", "encrypted", PrimeKey);
        d.ClientToken = PrimeToken;
        d.Start(PrimeNow);
        foreach (var (_, reply) in PrimeExchange[..^1]) d.Receive(B(reply), PrimeNow);
        d.Receive(Push("09a1021e00", [3, 0, 1]), PrimeNow);
        var events = d.Poll(PrimeNow.AddSeconds(31));
        var failed = Assert.IsType<DriverEvent.Failed>(events.FirstOrDefault());
        Assert.Contains("button", failed.Message);
    }

    [Fact]
    public void StaticPreKeyDecryptsRecordedReply()
    {
        // 4801 under the static GCM key: status 00, a1 = 01.
        var frame = AnkerFrame.Parse(B(PrimeExchange[0].Reply));
        Assert.NotNull(frame);
        Assert.Equal("00a10101", H(AnkerCipher.GcmOpen(AnkerCipher.StaticKey, AnkerCipher.StaticNonce, frame.Payload)));
    }

    // Per-model telemetry maps (test_devices.py)

    [Fact]
    public void C300()
    {
        var r = ReadingOf(AnkerModel.C300, C300USBLoad);
        Assert.Equal(100, r.Soc);
        Assert.Equal(83, r.AcOut);
        Assert.Equal(9 + 32 + 16, r.DcOut);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(false, r.DcOn);
        Assert.Equal(new Eta.ToEmpty(108), r.ReportedEta); // 1.8 h, discharging
        r = ReadingOf(AnkerModel.C300, C300Passthrough);
        Assert.Equal(84, r.AcOut);
        Assert.Equal(1, r.DcOut);
        Assert.Null(r.ReportedEta); // ffff means no estimate
    }

    [Fact]
    public void C1000Gen2()
    {
        var r = ReadingOf(AnkerModel.C1000Gen2, C1000Gen2DCOn);
        Assert.Equal(100, r.Soc);
        Assert.Equal(true, r.DcOn);
        Assert.Equal(6, r.DcOut);
        Assert.Equal(false, r.AcOn);
        r = ReadingOf(AnkerModel.C1000Gen2, C1000Gen2ACOn);
        Assert.Equal(57, r.Soc);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(0, r.AcIn);
        Assert.Equal(0, r.AcOut);
    }

    [Fact]
    public void F2600()
    {
        var r = ReadingOf(AnkerModel.F2600, F2600ACCharging);
        Assert.Equal(64, r.Soc);
        Assert.Equal(1444, r.AcIn);
        Assert.Equal(280, r.AcOut);
        Assert.Equal(0, r.DcIn);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(false, r.DcOn);
        Assert.Equal(new Eta.ToFull(54), r.ReportedEta);
        r = ReadingOf(AnkerModel.F2600, F2600Solar);
        Assert.Equal(89, r.Soc);
        Assert.Equal(150, r.DcIn);
        Assert.Equal(50, r.DcOut);
        Assert.Equal(true, r.DcOn);
        Assert.Equal(new Eta.ToEmpty(792), r.ReportedEta);
    }

    [Fact]
    public void C800UsesC1000Data()
    {
        var r = ReadingOf(AnkerModel.C800, C1000Idle);
        Assert.Equal(87, r.Soc);
        Assert.Equal(false, r.AcOn);
        Assert.Null(r.DcOn);
        Assert.True(Switches(r, Output.Ac, Output.Dc));
    }

    // 757 PowerHouse / F1200

    [Fact]
    public void PowerHouseTelemetryAndCommands()
    {
        var d = new AnkerDriver(new DetectedStation(Brand.Anker, "757", Info: new Dictionary<string, string> { ["transport"] = "plain" }), null);
        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var start = d.Start(now);
        Assert.Equal(["08ee00000001010a0002"], Sent(start));
        Assert.True(HasReady(start));
        // Two frames in one notification, the second split; plus a 15-byte ACK frame.
        byte[] a = B(PowerHouseFrames[0]), b = B(PowerHouseFrames[1]);
        var events = d.Receive([.. a, .. B("09ff00000101480f00010000000163"), .. b[..40]], now);
        var r = Assert.Single(Readings(events));
        Assert.Equal(0, r.AcIn);
        Assert.Equal(309, r.AcOut);
        Assert.Equal(256, r.DcIn);
        Assert.Equal(4, r.DcOut);
        Assert.Equal(51, r.Soc);
        events = d.Receive(b[40..], now);
        Assert.Equal(298, Readings(events).FirstOrDefault()?.AcOut);

        Assert.Equal(["08ee00000001020a0003", "08ee00000002860b00018a"], Sent(d.SetOutput(Output.Ac, true, now)));
        Assert.Equal("08ee00000002860b000089", Sent(d.SetOutput(Output.Ac, false, now))[^1]);
        Assert.Equal("08ee00000002870b00018b", Sent(d.SetOutput(Output.Dc, true, now))[^1]);
        Assert.Equal("08ee00000002870b00008a", Sent(d.SetOutput(Output.Dc, false, now))[^1]);

        Assert.Empty(d.Poll(now.AddSeconds(10)));
        Assert.Equal(["08ee00000001010a0002"], Sent(d.Poll(now.AddSeconds(31))));
    }

    // Clock values

    [Fact]
    public void ClockValues()
    {
        Assert.Equal("42ad8c69", H(AnkerClock.Timestamp(SolixNow)));
        var east = TimeZoneInfo.CreateCustomTimeZone("Test+0200", TimeSpan.FromSeconds(7200), "Test+0200", "Test+0200");
        Assert.Equal("e0e3ffff", H(AnkerClock.SecondsWest(east, SolixNow))); // -7200
        Assert.Equal("EST5EDT,M3.2.0,M11.1.0", AnkerClock.TzifFooter(Encoding.UTF8.GetBytes("TZif2...\nEST5EDT,M3.2.0,M11.1.0\n")));
        var india = TimeZoneInfo.CreateCustomTimeZone("Test+0530", TimeSpan.FromSeconds(19800), "Test+0530", "Test+0530");
        Assert.Equal("UTC-5:30", AnkerClock.PosixString(india, SolixNow));
        // A real zone on this machine, if tzdata is installed, ends in a POSIX rule.
        if (File.Exists("/usr/share/zoneinfo/America/New_York"))
            Assert.Equal("EST5EDT,M3.2.0,M11.1.0",
                AnkerClock.PosixString(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"), SolixNow));
    }

    [Fact]
    public void PosixStringFromZoneRulesWithoutTzdata()
    {
        // Windows has no tzdata files, so the string comes from the zone's own rules
        // (the Mac reads EET-2EEST,M3.5.0/3,M10.5.0/4 and EST5EDT,M3.2.0,M11.1.0 from tzdata).
        static TimeZoneInfo Zone(string id, double hours, TimeZoneInfo.TransitionTime start, TimeZoneInfo.TransitionTime end,
            double delta = 1) =>
            TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(hours), id, id, id + " DST",
            [
                TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date,
                    TimeSpan.FromHours(delta), start, end),
            ]);
        static TimeZoneInfo.TransitionTime Floating(int month, int week, int hour, int minute = 0, int second = 0, int ms = 0) =>
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, hour, minute, second, ms), month, week, DayOfWeek.Sunday);
        var kyiv = Zone("Test Kyiv", 2, Floating(3, 5, 3), Floating(10, 5, 4));
        Assert.Equal("<+02>-2<+03>,M3.5.0/3,M10.5.0/4", AnkerClock.PosixString(kyiv, SolixNow));
        var newYork = Zone("Test New York", -5, Floating(3, 2, 2), Floating(11, 1, 2));
        Assert.Equal("<-05>5<-04>,M3.2.0,M11.1.0", AnkerClock.PosixString(newYork, SolixNow));
        // Half-hour offsets, Windows' 23:59:59.999 for midnight, and fixed dates.
        var odd = Zone("Test Odd", 9.5, Floating(10, 1, 23, 59, 59, 999),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 30, 0), 4, 5));
        Assert.Equal("<+0930>-9:30<+1030>,M10.1.0/24,J95/3:30", AnkerClock.PosixString(odd, SolixNow));
        // A daylight shift other than one hour is written out (Lord Howe Island).
        var lordHowe = Zone("Test Lord Howe", 10.5, Floating(10, 1, 2), Floating(4, 1, 2), delta: 0.5);
        Assert.Equal("<+1030>-10:30<+11>-11,M10.1.0,M4.1.0", AnkerClock.PosixString(lordHowe, SolixNow));
    }

    // Outer hints (the Mac app's deinit, recorded at start here)

    [Fact]
    public void SilentPlainOpeningPrefersEncryptedNextTime()
    {
        var mac = "AA:BB:CC:" + Guid.NewGuid().ToString("N")[..8];
        var station = new DetectedStation(Brand.Anker, "C1000", Info: new Dictionary<string, string> { ["transport"] = "ff09", ["mac"] = mac });
        var first = new AnkerDriver(station, null);
        Assert.Equal(AnkerDriver.OuterKind.Plain, first.Outer);
        first.Start(SolixNow);
        // No reply came: the next connection tries the encrypted outer.
        var second = new AnkerDriver(station, null);
        Assert.Equal(AnkerDriver.OuterKind.Encrypted, second.Outer);
        // That one gets a reply under the static GCM key, so the note stays.
        second.Start(PrimeNow);
        second.Receive(B(PrimeExchange[0].Reply), PrimeNow);
        Assert.Equal(AnkerDriver.OuterKind.Encrypted, new AnkerDriver(station, null).Outer);
    }
}
