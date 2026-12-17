// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/DJIDriverTests.swift.
//
// Vectors come from zuyan9/ha-dji-power-ble (0BSD): tests/test_duml.py,
// tests/test_device.py, tests/test_accessory_duml.py and
// tests/test_settings_report_ack.py. Captured frames are marked as such there.

using System.Text;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

static class DjiTestData
{
    public static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    public static byte[] Unhex(string text) => DjiDuml.HexBytes(text.Replace(" ", ""));

    public static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    public static byte[] Tlv(ushort tag, byte[] value) => [.. DjiDuml.Le16(tag), .. DjiDuml.Le16(value.Length), .. value];

    // Captured Power 1000 V2 keyed settings (test_duml.py CAPTURED_KEYED_CONFIG): AC off, no rules.
    public static readonly byte[] CapturedKeyedConfig = Unhex(
        "02000000000010005bf2f2779e0100000000000000103500434e00000f010130312e3030"
        + "2e313130300000000000000130332e30332e303030300000000000000004000000000084"
        + "03000000000210010001051018006400000046000000640000000f000000000000000000"
        + "00000610040000025000071016000002002003000000000000c800000000000000050104"
        + "09100400000200000a1000000b1000000c100d000000000000000000c0a80000000d1007"
        + "0014100300020102151002005cfe");

    // Captured 0x61 report (test_duml.py CAPTURED_REPORT): 47 %, 5940 min, discharging, USB-C 1 W.
    public static readonly byte[] CapturedReport = Unhex(
        "0100100059f2f2779e010000000000004030090007003035303031330010302600"
        + "0000343931353037622d616435382d346164372d626539322d3264323138306430"
        + "333862640020300c005c123417025c120000ce0901303025000100000031301d00"
        + "3230190003333014003430100001040001000000003830000035300000");

    /// <summary>Rules record "1e00efffff3f" (DJI Home's own declaration): rules 0-3 and 5-29, so 11 and 21 are set.</summary>
    public static readonly byte[] AllRules = [0x0C, 0x00, .. Ascii("1e00efffff3f")];
}

public class DjiDumlTests
{
    static string Hex(byte[] b) => DjiTestData.Hex(b);
    static byte[] Unhex(string t) => DjiTestData.Unhex(t);
    static byte[] Tlv(ushort tag, byte[] value) => DjiTestData.Tlv(tag, value);
    static byte[] Ascii(string t) => DjiTestData.Ascii(t);

    [Fact]
    public void EncodeMatchesCapturedAuthRequest()
    {
        var frame = new DjiFrame(0x02, 0xAB, 0x2711, 0x20, 0x5A, 0x6A, [0x00]);
        Assert.Equal("550e046602ab1127205a6a00ce38", Hex(frame.Encode()));
        Assert.Equal(frame, DjiFrame.Decode(frame.Encode()));
    }

    [Fact]
    public void BadChecksumsAreRejected()
    {
        var frame = Unhex("550e046602ab1127205a6a00ce38");
        frame[12] ^= 1;
        Assert.Null(DjiFrame.Decode(frame));
        frame = Unhex("550e046602ab1127205a6a00ce38");
        frame[3] ^= 1;
        Assert.Null(DjiFrame.Decode(frame));
    }

    [Fact]
    public void StreamReassemblesFragmentsAndRecoversAfterNoise()
    {
        var first = new DjiFrame(2, 0xAB, 1, 0x20, 0x5A, 0x6A, [0]).Encode();
        var second = new DjiFrame(0xAB, 2, 2, 0, 0x5A, 0x61, Ascii("payload")).Encode();
        var stream = new DjiFrameStream();
        Assert.Empty(stream.Feed([.. Ascii("noise"), .. first[..5]]));
        var frames = stream.Feed([.. first[5..], .. Ascii("bad"), .. second]);
        Assert.Equal([1, 2], frames.Select(f => (int)f.Sequence));
    }

    [Fact]
    public void Power1000CipherKnownAnswers()
    {
        (byte[] Plain, string Cipher)[] vectors =
        [
            (Unhex("0011223344"), "5748f5445a84623c2347b1f9fcbde0f5"),
            (Unhex("0100000000"), "dce7729163478147e55088f405885904"),
            (Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), "1d8457d6affce4d410217549ad683a7fa9d9eda83a8a41cec0450d2cfd1d2b3d"),
            (Enumerable.Range(0, 38).Select(i => (byte)i).ToArray(), "1d8457d6affce4d410217549ad683a7f4f0dab801eba83c08939050c1de81f68"
                + "8f3d0366a135382f3666b65324c1e0c0"),
        ];
        foreach (var (plain, cipher) in vectors)
        {
            Assert.Equal(cipher, Hex(DjiDuml.EncryptPower1000(plain)));
            Assert.Equal(plain, DjiDuml.DecryptPower1000(Unhex(cipher)));
        }
    }

    [Fact]
    public void CorruptPaddingBeforeTheLastByteIsRejected()
    {
        var cipher = Unhex("1d8457d6affce4d410217549ad683a7fa9d9eda83a8a41cec0450d2cfd1d2b3d");
        cipher[14] ^= 1;
        Assert.Throws<DriverException>(() => DjiDuml.DecryptPower1000(cipher));
        Assert.Throws<DriverException>(() => DjiDuml.DecryptPower1000(new byte[15]));
    }

    [Fact]
    public void Power1000AuthFrameKeepsCiphertextAndWireMetadata()
    {
        var wire = Unhex("551d04dfab020110865a6a5748f5445a84623c2347b1f9fcbde0f5bb2e");
        var frame = DjiFrame.Decode(wire);
        Assert.NotNull(frame);
        Assert.Equal(0x86, frame.Flags);
        Assert.Equal(0x06, frame.EncryptionType);
        Assert.True(frame.IsResponse);
        Assert.Equal(4097, frame.Sequence);
        Assert.Equal(Unhex("0011223344"), DjiDuml.DecryptPower1000(frame.Payload));
        Assert.Equal(wire, frame.Encode());
    }

    [Fact]
    public void KeyedHeaderAndGetPayload()
    {
        Assert.Equal("00001000e80300000000000000000000", Hex(DjiDuml.KeyedHeader(1000)));
        Assert.Equal(Unhex("00 00 10 02 10 05 10 06 10 0c 10 0d 10 0e 10 15 10"), DjiDuml.GetPayload(DjiDuml.InitialConfigKeys));
    }

    [Fact]
    public void TimestampMarkerDoesNotConfuseTheKeyedHeader()
    {
        // The timestamp holds 0x0010 at the offset a GET response's header marker uses.
        var payload = Unhex("00001000000010009e01000000000000151002003c00");
        byte[][] prefixes = [[], [0, 0, 0, 0], [1, 0, 0, 0], [2, 0, 0, 0], [3, 0, 0, 0]];
        foreach (var status in prefixes)
            Assert.Equal([0x3C, 0x00], DjiDuml.KeyedValues([.. status, .. payload])[0x15]);
    }

    [Fact]
    public void CapturedKeyedConfigSwitchRows()
    {
        var values = DjiDuml.KeyedValues(DjiTestData.CapturedKeyedConfig);
        Assert.Equal([new DjiDuml.SwitchRow(2, 1, 2)], DjiDuml.ParsePowerSwitches(values[0x0D]));
        Assert.False(values.ContainsKey(0x0E));
        Assert.Equal([0x5C, 0xFE], values[0x15]); // -420 min
    }

    [Fact]
    public void RulesDecoding()
    {
        (string Text, int[] Expected)[] cases =
        [
            ("11000f7001\0", [0, 1, 2, 3, 12, 13, 14, 16]),
            ("1e00efffff3f", [0, 1, 2, 3, .. Enumerable.Range(5, 25)]),
            ("0200ff", [0, 1]), ("0200fe", [1]), ("0000ff", []), ("0100", []), ("", []),
            ("0c000008", [11]), ("0b000008", []),
        ];
        foreach (var (text, expected) in cases)
        {
            byte[] value = [.. DjiDuml.Le16(text.Length), .. Ascii(text)];
            Assert.Equal(expected, DjiDuml.ParseRules(value));
        }
        Assert.Throws<DriverException>(() => DjiDuml.ParseRules([0x05, 0x00, .. Ascii("1e00")]));
        Assert.Throws<DriverException>(() => DjiDuml.ParseRules([0x04, 0x00, .. Ascii("zz00")]));
    }

    [Fact]
    public void CapturedReport()
    {
        var report = DjiDuml.ParseReport(DjiTestData.CapturedReport);
        Assert.Equal(47, report.BatteryPercent);
        Assert.Equal(5940, report.DurationMin);
        Assert.Equal((byte)2, report.TimeType);
        Assert.Equal(1, report.OutputW);
        Assert.Equal(0, report.InputW);
        Assert.Equal([new DjiDuml.Port(3, 1, 4, 0, 1, 0)], report.Ports!);
    }

    [Fact]
    public void AcEditPreservesOtherRowsAndTails()
    {
        // test_accessory_duml.py test_ac_edit_preserves_shared_sdc_switch_rows
        byte[][] rows = [[5, 2, 2, .. Ascii("tail")], [2, 1, 2, .. Ascii("ac-tail")], [6, 1, 1]];
        byte[] current = [.. rows.SelectMany(r => Tlv(0x1014, r))];
        var payload = DjiDuml.SwitchSetPayload(current, [new DjiDuml.SwitchRow(2, 1, 2)], on: true, fullList: true, timestampMs: 0);
        var values = DjiDuml.KeyedValues(payload);
        Assert.Equal(DjiTestData.AllRules, values[0x0E]);
        var written = DjiDuml.ParseTlvs(values[0x0D], strict: true);
        Assert.Equal([0x0D, 0x0D, 0x0D], written.Select(w => (int)w.Tag));
        Assert.Equal([rows[0], [2, 1, 1, .. Ascii("ac-tail")], rows[2]], written.Select(w => w.Value));

        var single = DjiDuml.SwitchSetPayload(current, [new DjiDuml.SwitchRow(2, 1, 2)], on: false, fullList: false, timestampMs: 0);
        var singleRows = DjiDuml.ParseTlvs(DjiDuml.KeyedValues(single)[0x0D], strict: true);
        Assert.Equal([[2, 1, 2, .. Ascii("ac-tail")]], singleRows.Select(w => w.Value));
    }

    [Fact]
    public void DuplicateOrShortRowsAreInvalid()
    {
        Assert.Throws<DriverException>(() => DjiDuml.ParsePowerSwitches([.. Tlv(0x1014, [2, 1, 1]), .. Tlv(0x1014, [2, 1, 2])]));
        Assert.Throws<DriverException>(() => DjiDuml.ParsePowerSwitches(Tlv(0x1014, [2, 1])));
        Assert.Throws<DriverException>(() => DjiDuml.ParsePowerSwitches(Ascii("bad")));
    }
}

public class DjiDriverTests
{
    static byte[] Unhex(string t) => DjiTestData.Unhex(t);
    static byte[] Tlv(ushort tag, byte[] value) => DjiTestData.Tlv(tag, value);
    static byte[] Ascii(string t) => DjiTestData.Ascii(t);

    static readonly string PairKey = string.Concat(Enumerable.Repeat("ab", 16));
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    /// <summary>A frame from the station to the app.</summary>
    static byte[] FromStation(byte command, byte[] payload, ushort sequence = 0x2000, byte flags = 0x00) =>
        new DjiFrame(0xAB, 0x02, sequence, flags, 0x5A, command, payload).Encode();

    /// <summary>Decodes the frames a driver asked to write.</summary>
    static List<DjiFrame> Sent(IEnumerable<DriverEvent> events)
    {
        var frames = new List<DjiFrame>();
        foreach (var e in events)
        {
            if (e is not DriverEvent.Send send) continue;
            Assert.True(send.WithResponse);
            if (DjiFrame.Decode(send.Data) is { } frame) frames.Add(frame);
        }
        return frames;
    }

    static List<Reading> Readings(IEnumerable<DriverEvent> events) =>
        events.OfType<DriverEvent.NewReading>().Select(r => r.Reading).ToList();

    static void AssertOutputs(IReadOnlySet<Output>? actual, params Output[] expected)
    {
        Assert.NotNull(actual);
        Assert.True(actual.SetEquals(expected), $"got {string.Join(",", actual)}");
    }

    [Fact]
    public void DetectsKnownModelsAndIgnoresOtherDjiProducts()
    {
        var ad = new Advertisement("DJI Power", Unhex("aa08971110aabbccddeeff"));
        var station = DjiDriver.Detect(ad);
        Assert.Equal(Brand.Dji, station?.Brand);
        Assert.Equal("1000 V2", station?.Model);
        Assert.Equal(SecretKind.DjiPairKey, station?.Secret);
        Assert.Equal("1", station?.Facts["bound"]);
        Assert.Equal("AA:BB:CC:DD:EE:FF", station?.Facts["mac"]);
        // Swift asks detectStation(), the brand registry; the lead registers Info in
        // Drivers.All, so this checks the entry it will hold.
        Assert.Equal(Brand.Dji, DjiDriver.Info.Detect(ad)?.Brand);

        var names = new Dictionary<byte, string>
        {
            [0x91] = "1000", [0x97] = "1000 V2", [0x98] = "1000 Mini", [0x94] = "2000", [0x9E] = "Auro 2000 Elite",
        };
        foreach (var (code, model) in names)
            Assert.Equal(model, DjiDriver.Detect(new Advertisement(ManufacturerData: [0xAA, 0x08, code, 0x01]))?.Model);
        Assert.Null(DjiDriver.Detect(new Advertisement(ManufacturerData: [0xAA, 0x08, 0xA0, 0x10]))); // e.g. a Romo
        Assert.Null(DjiDriver.Detect(new Advertisement(ManufacturerData: [0xAB, 0x08, 0x97, 0x10])));
        Assert.Equal("1000 Mini", DjiDriver.Detect(new Advertisement("Power1000Mini-1234"))?.Model);
        Assert.Equal(2048, DjiDriver.Info.Capacities["2000"]);
    }

    [Fact]
    public void PairKeyIsRequiredAndValidated()
    {
        var station = new DetectedStation(Brand.Dji, "2000", Info: new Dictionary<string, string> { ["modelCode"] = "94" },
            Secret: SecretKind.DjiPairKey);
        var e = Assert.Throws<DriverException>(() => new DjiDriver(station, null));
        Assert.Equal("DJI pair key needed", e.Message);
        Assert.Throws<DriverException>(() => new DjiDriver(station, "z" + new string('a', 31)));
        _ = new DjiDriver(station, " " + PairKey.ToUpperInvariant() + "\n");
    }

    static DjiDriver PlainDriver()
    {
        var station = new DetectedStation(Brand.Dji, "2000", Info: new Dictionary<string, string> { ["modelCode"] = "94" },
            Secret: SecretKind.DjiPairKey);
        return new DjiDriver(station, PairKey.ToUpperInvariant());
    }

    /// <summary>Runs the plaintext handshake and returns the driver in the ready state.</summary>
    static DjiDriver ReadyDriver()
    {
        var driver = PlainDriver();
        var bind = Sent(driver.Start(Now));
        driver.Receive(FromStation(0x6A, Unhex("0011223344"), sequence: bind[0].Sequence, flags: 0x80), Now);
        driver.Receive(FromStation(0x6A, [0], sequence: (ushort)(bind[0].Sequence + 1), flags: 0x80), Now);
        return driver;
    }

    [Fact]
    public void PlaintextHandshake()
    {
        var driver = PlainDriver();
        var bind = Sent(driver.Start(Now));
        Assert.Single(bind);
        Assert.Equal(0x20, bind[0].Flags);
        Assert.Equal(0x6A, bind[0].CommandId);
        Assert.Equal(0x1001, bind[0].Sequence);
        Assert.Equal([0x00], bind[0].Payload);
        Assert.Equal([0x02, 0xAB], new[] { bind[0].Source, bind[0].Destination });

        // Challenge 11223344 is echoed with the lower-case pair key and a NUL.
        var check = Sent(driver.Receive(FromStation(0x6A, Unhex("0011223344"), sequence: 0x1001, flags: 0x80), Now));
        Assert.Single(check);
        Assert.Equal([0x01, 0x11, 0x22, 0x33, 0x44, .. Ascii(PairKey), 0x00], check[0].Payload);
        Assert.Equal(38, check[0].Payload.Length);

        var done = driver.Receive(FromStation(0x6A, [0], sequence: 0x1002, flags: 0x80), Now);
        Assert.IsType<DriverEvent.Ready>(done[0]);
        Assert.Equal(0x60, Sent(done)[0].CommandId);
        Assert.Equal(Unhex("00 00 10 02 10 05 10 06 10 0c 10 0d 10 0e 10 15 10"), Sent(done)[0].Payload);
    }

    [Fact]
    public void Status03RetriesOnceThenFails()
    {
        var driver = PlainDriver();
        driver.Start(Now);
        driver.Receive(FromStation(0x6A, Unhex("0011223344"), sequence: 0x1001, flags: 0x80), Now);
        var retry = Sent(driver.Receive(FromStation(0x6A, [3, 0, 0, 0, 0, .. Ascii("extension")],
            sequence: 0x1002, flags: 0x80), Now));
        Assert.Equal([[0x00]], retry.Select(f => f.Payload));
        var second = Sent(driver.Receive(FromStation(0x6A, Unhex("0055667788"), sequence: 0x1003, flags: 0x80), Now));
        Assert.Equal([0x01, 0x55, 0x66, 0x77, 0x88, .. Ascii(PairKey), 0x00], second[0].Payload);
        var failed = driver.Receive(FromStation(0x6A, [3, 0, 0, 0, 0], sequence: 0x1004, flags: 0x80), Now);
        var text = Assert.IsType<DriverEvent.Failed>(failed[0]).Message;
        Assert.Contains("status 03", text);
    }

    [Fact]
    public void InvalidChallengeFailsWithoutSendingTheKey()
    {
        var driver = PlainDriver();
        driver.Start(Now);
        var events = driver.Receive(FromStation(0x6A, [1, 0, 0, 0, 0], sequence: 0x1001, flags: 0x80), Now);
        Assert.Empty(Sent(events));
        Assert.IsType<DriverEvent.Failed>(events[0]);
    }

    [Fact]
    public void Power1000EncryptsTheHandshake()
    {
        var station = DjiDriver.Detect(new Advertisement(ManufacturerData: [0xAA, 0x08, 0x91, 0x10]));
        Assert.NotNull(station);
        var driver = new DjiDriver(station, PairKey);
        var bind = Sent(driver.Start(Now));
        Assert.Equal(0x26, bind[0].Flags);
        Assert.Equal(16, bind[0].Payload.Length);
        Assert.Equal([0x00], DjiDuml.DecryptPower1000(bind[0].Payload));

        // Known-answer encrypted challenge response (test_duml.py POWER_1000_AUTH_FRAME), sequence 0x1001.
        var challenge = Unhex("551d04dfab020110865a6a5748f5445a84623c2347b1f9fcbde0f5bb2e");
        var check = Sent(driver.Receive(challenge, Now));
        Assert.Equal(0x26, check[0].Flags);
        Assert.Equal(48, check[0].Payload.Length);
        Assert.Equal([0x01, 0x11, 0x22, 0x33, 0x44, .. Ascii(PairKey), 0x00], DjiDuml.DecryptPower1000(check[0].Payload));

        var done = driver.Receive(FromStation(0x6A, DjiDuml.EncryptPower1000([0, 0, 0, 0, 0]),
            sequence: 0x1002, flags: 0x86), Now);
        Assert.IsType<DriverEvent.Ready>(done[0]);
    }

    [Fact]
    public void CapturedReportBecomesAReading()
    {
        var driver = ReadyDriver();
        var wire = FromStation(0x61, DjiTestData.CapturedReport);
        // Split across notifications at an odd boundary.
        Assert.Empty(driver.Receive(wire[..30], Now));
        var reading = Readings(driver.Receive(wire[30..], Now))[0];
        Assert.Equal(Brand.Dji, reading.Brand);
        Assert.Equal("2000", reading.Model);
        Assert.Equal(47, reading.Soc);
        Assert.Equal(new Eta.ToEmpty(5940), reading.ReportedEta);
        Assert.Equal(0, reading.AcIn);
        Assert.Equal(0, reading.DcIn);
        Assert.Equal(0, reading.AcOut);
        Assert.Equal(1, reading.DcOut);
        Assert.Null(reading.AcOn);
        AssertOutputs(reading.CanSwitch);
        // The same values again emit nothing.
        Assert.Empty(Readings(driver.Receive(wire, Now.AddSeconds(5))));
    }

    [Fact]
    public void PowerGroupsMapToInputsAndOutputs()
    {
        var driver = ReadyDriver();
        static byte[] Port(byte seq, byte type, int output, int input) =>
            Tlv(0x3034, [seq, type, 1, .. DjiDuml.Le16(output), .. DjiDuml.Le16(input), 0]);
        static byte[] Group(byte type, byte[] ports) => Tlv(0x3032, [type, .. Tlv(0x3033, ports)]);
        byte[] groups = [.. Group(1, Port(1, 1, 0, 500)), .. Group(2, Port(1, 2, 300, 0)),
            .. Group(3, [.. Port(1, 4, 20, 60), .. Port(1, 3, 5, 0)]),
            .. Group(5, Port(1, 7, 40, 0)), .. Group(4, Port(1, 5, 0, 200))];
        // Battery record: 80 %, 45 min, time type 1 (recharging).
        var battery = Tlv(0x3020, [.. DjiDuml.Le16(8000), .. DjiDuml.Le16(45), 1, .. DjiDuml.Le16(8000), 0, 0]);
        var power = Tlv(0x3030, [.. DjiDuml.Le16(365), .. DjiDuml.Le16(760), .. Tlv(0x3031, groups)]);
        var reading = Readings(driver.Receive(
            FromStation(0x61, [.. DjiDuml.KeyedHeader(1), .. battery, .. power]), Now))[0];
        Assert.Equal(80, reading.Soc);
        Assert.Equal(new Eta.ToFull(45), reading.ReportedEta);
        Assert.Equal(500, reading.AcIn);
        Assert.Equal(260, reading.DcIn);
        Assert.Equal(300, reading.AcOut);
        Assert.Equal(65, reading.DcOut);
    }

    [Fact]
    public void SettingsReportIsAcknowledgedAndGivesSwitches()
    {
        var driver = ReadyDriver();
        var events = driver.Receive(FromStation(0x62, DjiTestData.CapturedKeyedConfig, sequence: 0x1234, flags: 0x40), Now);
        var ack = Sent(events)[0];
        Assert.Equal([0x02, 0xAB], new[] { ack.Source, ack.Destination });
        Assert.Equal(0x1234, ack.Sequence);
        Assert.Equal(0x80, ack.Flags);
        Assert.Equal([0x5A, 0x62], new[] { ack.CommandSet, ack.CommandId });
        Assert.Equal([0x01], ack.Payload);
        var reading = Readings(events)[0];
        Assert.Equal(false, reading.AcOn);
        AssertOutputs(reading.CanSwitch); // rules not reported yet
        Assert.Throws<DriverException>(() => driver.SetOutput(Output.Ac, true, Now));

        // Rules arrive in a later settings report (as on the Power 1000 V2).
        var rules = DjiDuml.KeyedPayload([(0x0E, DjiTestData.AllRules)], 1);
        var later = driver.Receive(FromStation(0x62, rules, sequence: 0x1235, flags: 0x40), Now);
        AssertOutputs(Readings(later).FirstOrDefault()?.CanSwitch, Output.Ac);
    }

    [Fact]
    public void AcSwitchReadsFreshThenWritesThenReadsBack()
    {
        var driver = ReadyDriver();
        var config = DjiDuml.KeyedPayload([(0x0D, Tlv(0x1014, [2, 1, 2])), (0x0E, DjiTestData.AllRules)], 1);
        driver.Receive(FromStation(0x62, config, flags: 0x40), Now);

        var read = Sent(driver.SetOutput(Output.Ac, true, Now));
        Assert.Equal([0x60], read.Select(f => (int)f.CommandId));
        Assert.Equal(Unhex("00 0d 10 0e 10"), read[0].Payload);

        // GET response: u32 status 0, header, then the requested records.
        byte[] response = [0, 0, 0, 0, .. config];
        var set = Sent(driver.Receive(FromStation(0x60, response, sequence: read[0].Sequence, flags: 0x80), Now));
        Assert.Equal([0x63], set.Select(f => (int)f.CommandId));
        byte[] expected = [.. DjiDuml.KeyedHeader(1_800_000_000_000),
            .. Unhex("0d 10 0700 0d00 0300 020101"), 0x0E, 0x10, 0x0E, 0x00, .. DjiTestData.AllRules];
        Assert.Equal(DjiTestData.Hex(expected), DjiTestData.Hex(set[0].Payload));

        var ackPayload = DjiDuml.KeyedPayload([(0x0D, [0, 0, 0, 0]), (0x0E, [0, 0, 0, 0])], 2);
        var readback = Sent(driver.Receive(FromStation(0x63, ackPayload, sequence: set[0].Sequence, flags: 0x80), Now));
        Assert.Equal([Unhex("00 0d 10")], readback.Select(f => f.Payload));

        var on = DjiDuml.KeyedPayload([(0x0D, Tlv(0x1014, [2, 1, 1]))], 3);
        var events = driver.Receive(FromStation(0x60, [0, 0, 0, 0, .. on], sequence: readback[0].Sequence, flags: 0x80), Now);
        Assert.Equal(true, Readings(events).FirstOrDefault()?.AcOn);
    }

    [Fact]
    public void DcSwitchWritesOneRowAtATimeWithoutTheFullListRule()
    {
        var driver = ReadyDriver();
        byte[] rows = [.. Tlv(0x1014, [2, 1, 1]), .. Tlv(0x1014, [7, 1, 1]), .. Tlv(0x1014, [4, 1, 1]),
            .. Tlv(0x1014, [5, 1, 1])];
        // Rule 11 offers USB switches; rule 21 is clear, so each SET carries one row.
        byte[] rules = [.. DjiDuml.Le16(8), .. Ascii("0c000008")];
        var config = DjiDuml.KeyedPayload([(0x0D, rows), (0x0E, rules)], 1);
        var first = driver.Receive(FromStation(0x62, config, flags: 0x40), Now);
        AssertOutputs(Readings(first).FirstOrDefault()?.CanSwitch, Output.Ac, Output.Dc);
        Assert.Equal(true, Readings(first).FirstOrDefault()?.DcOn);

        var read = Sent(driver.SetOutput(Output.Dc, false, Now));
        var set1 = Sent(driver.Receive(FromStation(0x60, [0, 0, 0, 0, .. config], sequence: read[0].Sequence,
            flags: 0x80), Now));
        var ack = DjiDuml.KeyedPayload([(0x0D, [0, 0, 0, 0]), (0x0E, [0, 0, 0, 0])], 2);
        var set2 = Sent(driver.Receive(FromStation(0x63, ack, sequence: set1[0].Sequence, flags: 0x80), Now));
        var written = new[] { set1[0], set2[0] }
            .Select(f => DjiDuml.ParseTlvs(DjiDuml.KeyedValues(f.Payload)[0x0D], strict: true).Select(t => t.Value).ToList())
            .ToList();
        // Car outlet, then USB-C; the SDC port is left alone.
        Assert.Equal([[[7, 1, 2]], [[4, 1, 2]]], written);
        var readback = Sent(driver.Receive(FromStation(0x63, ack, sequence: set2[0].Sequence, flags: 0x80), Now));
        Assert.Equal([Unhex("00 0d 10")], readback.Select(f => f.Payload));
    }

    [Fact]
    public void PollSendsNothing()
    {
        Assert.Empty(ReadyDriver().Poll(Now));
    }
}
