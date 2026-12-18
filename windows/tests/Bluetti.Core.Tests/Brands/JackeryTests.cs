// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/JackeryDriverTests.swift.
//
// Known vectors: RC4 ("Plaintext"/"Key") and CRC-16/MODBUS ("123456789") from
// charlieh0tel/jackerymon cipher.rs; request layouts (`DEED01070201` = status read
// masked with 1, `DFEC00110408{"lm":1}`) from jackerymon frame.rs / control.rs; the
// advertisement fixture (serial 123456789012345, model 12, GUID 112233445566,
// counter 7, mask 0x52) from jackerymon advertisement.rs; status JSON values from
// jackerymon status.rs live captures. No real captured frames are published, so the
// encrypted bytes were computed independently in Python with private_jack's algorithms
// (lib/key_derivation.py, lib/crypto.py, lib/crc.py) and `openssl enc -aes-128-cbc`
// for AES, with the derived key below and fixed mask/suffix bytes: requests 0x01,
// status reply 0x42, pages 0x37 and 0x99, push 0x10, AES reply suffix 0x5a.

using System.Text;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class JackeryTests
{
    static byte[] B(string hex) => Convert.FromHexString(hex);
    static string H(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    const string Serial = "123456789012345";
    /// <summary>CoreBluetooth manufacturer data: company ID 0x3102 little-endian (category 2, '1'), then the rest.</summary>
    static readonly byte[] Manufacturer = [0x02, .. Encoding.ASCII.GetBytes(Serial)];
    static readonly byte[] ServiceData = B("446e38cc10339e74b0e09009eb56");
    const string DerivedKeyBase64 = "MDEyMzQ1ESIzRFVmNipTWTFjNUI5QA==";
    static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    static readonly byte[] StatusReply = B("3350e808b708474fe90fee27a633bf76e3b8615139f02e4786fb60ea2983bff497cb5ed5d4de485643b241a6ac7d215837353d85b92063a670f5fb9de7822e9d1d2d110c7a785b5cebbf4ab26220143bb8f24d7f0f09fdd93c5d7ed7e62ab0cd5287a9773cc5837a7965c27bfb216ff711cb547333e2923bcbef57f22604a6ffaff4c65dc7f5d9bbf568441447209c3d");

    static DetectedStation Station(int code = 12) =>
        new(Brand.Jackery, JackeryDriver.ModelFor(code).Name, Serial,
            new Dictionary<string, string> { ["modelCode"] = code.ToString(), ["guid"] = "112233445566" }, SecretKind.JackeryKey);

    static Reading? ReadingOf(IEnumerable<DriverEvent> events) =>
        events.OfType<DriverEvent.NewReading>().FirstOrDefault()?.Reading;

    /// <summary>Feeds bytes as 20-byte notifications, as an MTU-23 link delivers them.</summary>
    static List<DriverEvent> Feed(JackeryDriver driver, byte[] data)
    {
        var events = new List<DriverEvent>();
        for (var start = 0; start < data.Length; start += 20)
            events.AddRange(driver.Receive(data[start..Math.Min(start + 20, data.Length)], T0));
        return events;
    }

    static DriverEvent Send(string hex) => new DriverEvent.Send(B(hex), false);

    static bool Same(IReadOnlySet<Output> set, params Output[] expected) => set.SetEquals(expected);

    [Fact]
    public void Rc4AndCrcVectors()
    {
        Assert.Equal("bbf316e8d940af0ad3", H(JackeryCodec.Rc4("Plaintext"u8.ToArray(), "Key"u8.ToArray())));
        Assert.Equal(new byte[] { 0x37, 0x4b }, JackeryCodec.Crc("123456789"u8));
    }

    [Fact]
    public void DetectsEncryptedAdvertisement()
    {
        var ad = new Advertisement("HT", Manufacturer, ["BDEE"], new Dictionary<string, byte[]> { ["BDEE"] = ServiceData });
        var s = JackeryDriver.Detect(ad);
        Assert.NotNull(s);
        Assert.Equal(Brand.Jackery, s.Brand);
        Assert.Equal("Explorer 2000 v2", s.Model);
        Assert.Equal(Serial, s.Serial);
        Assert.Equal("12", s.Facts["modelCode"]);
        Assert.Equal("112233445566", s.Facts["guid"]);
        Assert.Equal("73", s.Facts["battery"]);
        Assert.Equal(SecretKind.JackeryKey, s.Secret);
        Assert.Equal(2042, JackeryDriver.Capacities["Explorer 2000 v2"]);
        // The Swift test goes through detectStation(); Drivers.All is filled in by the lead, so use Info.
        Assert.Equal(Brand.Jackery, Drivers.Detect(ad)?.Brand);
    }

    [Fact]
    public void DetectsAdvertisementSplitOverScanResponse()
    {
        // Windows reports the advertisement and its scan response one by one; the scan
        // merges them as CoreBluetooth does, so the two halves together still detect.
        var first = new Advertisement(null, Manufacturer, ["BDEE"]);
        Assert.Null(JackeryDriver.Detect(first));
        var second = new Advertisement("HT", null, null, new Dictionary<string, byte[]> { ["BDEE"] = ServiceData });
        var s = JackeryDriver.Detect(second.Over(first));
        Assert.Equal("Explorer 2000 v2", s?.Model);
        Assert.Equal(Serial, s?.Serial);
    }

    [Fact]
    public void DetectsPlainThirteenByteVariant()
    {
        var adv = JackeryAdvertisement.Decode(Manufacturer, B("525e4370611607345255529a42"));
        Assert.NotNull(adv);
        Assert.Equal(12, adv.ModelCode);
        Assert.Equal(B("112233445566"), adv.Guid);
        Assert.Null(adv.Battery);
        Assert.Equal(7, adv.BindCounter);
    }

    [Fact]
    public void RejectsDamagedOrForeignAdvertisements()
    {
        var damaged = ServiceData.ToArray();
        damaged[13] ^= 1;
        Assert.Null(JackeryAdvertisement.Decode(Manufacturer, damaged));
        // Accessory category.
        Assert.Null(JackeryAdvertisement.Decode([0x03, .. Encoding.ASCII.GetBytes(Serial)], ServiceData));
        Assert.Null(JackeryDriver.Detect(new Advertisement("HT", Manufacturer)));
        Assert.Null(JackeryDriver.Detect(new Advertisement("Other", [0x4c, 0x00, 1, 2, 3])));
    }

    [Fact]
    public void DerivedKeyMatchesPrivateJack()
    {
        var key = JackeryCodec.DerivedKey(Serial, B("112233445566"));
        Assert.Equal(DerivedKeyBase64, Convert.ToBase64String(key));
        Assert.Equal(key, JackeryDriver.ParseKey(DerivedKeyBase64));
    }

    [Fact]
    public void StatusRequestBytes()
    {
        var driver = new JackeryDriver(Station(), null) { RandomByte = () => 1 };
        Assert.Equal([Send("7013ab4bf4cc7f408d")], driver.Start(T0));
        // Inside: DFEC00060300 masked with 1, then the mask and the CRC (jackerymon frame.rs).
        var wrapped = JackeryCodec.Rc4(B("7013ab4bf4cc7f408d"), driver.Key);
        Assert.Equal("deed01070201", H(wrapped[..6]));
    }

    [Fact]
    public void ControlRequestLayout()
    {
        var key = "test-key"u8.ToArray();
        var light = JackeryCodec.Encode(17, 4, "{\"lm\":1}"u8.ToArray(), key, JackeryCipher.Rc4, 1);
        var unmasked = JackeryCodec.Rc4(light, key)[..^3].Select(b => (byte)(b ^ 1)).ToArray();
        Assert.Equal("dfec00110408", H(unmasked[..6]));

        var driver = new JackeryDriver(Station(), null) { RandomByte = () => 1 };
        Assert.Equal([Send("7013ab40f3c5040cb74fec7ce776ad17d79c")], driver.SetOutput(Output.Ac, true, T0));
    }

    [Fact]
    public void DcSwitchOnSplitModels()
    {
        var driver = new JackeryDriver(Station(13), null) { RandomByte = () => 7 };
        var events = driver.SetOutput(Output.Dc, false, T0);
        var bodies = events.OfType<DriverEvent.Send>().Select(e =>
        {
            var inner = JackeryCodec.Rc4(e.Data, driver.Key)[..^3].Select(b => (byte)(b ^ 7)).ToArray();
            return $"{inner[3]} " + Encoding.UTF8.GetString(inner[6..]);
        }).ToArray();
        Assert.Equal(["11 {\"odcu\":0}", "12 {\"odcc\":0}"], bodies);
        var e240 = new JackeryDriver(Station(9), null);
        Assert.Throws<DriverException>(() => e240.SetOutput(Output.Ac, true, T0));
    }

    [Fact]
    public void ParsesStatusReplySplitAcrossNotifications()
    {
        var driver = new JackeryDriver(Station(), null);
        var events = Feed(driver, StatusReply);
        Assert.Equal(new DriverEvent.Ready(), events.First());
        var r = ReadingOf(events);
        Assert.NotNull(r);
        Assert.Equal(Brand.Jackery, r.Brand);
        Assert.Equal("Explorer 2000 v2", r.Model);
        Assert.Equal(87, r.Soc);
        Assert.Equal(426, r.AcIn);
        Assert.Equal(0, r.DcIn);
        Assert.Equal(120, r.AcOut);
        Assert.Equal(0, r.DcOut);
        Assert.Equal(true, r.AcOn);
        Assert.Equal(false, r.DcOn);
        Assert.Null(r.GridVoltage);
        Assert.True(Same(r.CanSwitch, Output.Ac, Output.Dc));
        Assert.Equal(new Eta.ToFull(90), r.ReportedEta); // it = 15 → 1.5 h
    }

    [Fact]
    public void PaginatedReplyAndPush()
    {
        var driver = new JackeryDriver(Station(), null);
        var page1 = B("46251d7dc2f54919ee1ac24a9913c41bc08b1a3c10c64824e2e796d8");
        var page2 = B("e88bb3d36c5fe7b440b427f669fd27eb3935a281ac184768");
        // Page 2 first, split mid-packet, then the rest joined with page 1.
        Assert.Empty(driver.Receive(page2[..3], T0));
        var events = driver.Receive([.. page2[3..], .. page1], T0);
        var r = ReadingOf(events);
        Assert.NotNull(r);
        Assert.Equal(42, r.Soc);
        Assert.Equal(true, r.DcOn);
        Assert.Equal(300, r.DcOut);
        // An action-0 push ({"op":1}) updates the kept state.
        var push = driver.Receive(B("6102ba5ce2d5151da64fbc75fd2bc18926"), T0);
        Assert.Equal(1, ReadingOf(push)?.DcOut);
        Assert.Equal(42, ReadingOf(push)?.Soc);
    }

    [Fact]
    public void AesModel()
    {
        var driver = new JackeryDriver(Station(21), null);
        Assert.Equal(JackeryCipher.Aes, driver.Cipher);
        driver.RandomByte = () => 1;
        Assert.Equal([Send("e3ff1528b616f4a346261c2ca9ab6f09")], driver.Start(T0));
        var reply = B("79ce50748ebfee2e6f57a38a1c33be493530ced2a5f3abdcab2ff2cb59e866013a75765f1e5f615acc5f9f6804bc796f4edaaf448700880fa1620867b3d94e92");
        var r = ReadingOf(Feed(driver, reply));
        Assert.NotNull(r);
        Assert.Equal(64, r.Soc);
        Assert.Equal(250, r.AcOut);
        Assert.Null(r.DcOut); // both outputs on: the split of `op` is unknown
        Assert.Equal(new Eta.ToEmpty(270), r.ReportedEta);
    }

    [Fact]
    public void WrongKeyFails()
    {
        var other = Convert.ToBase64String("some-other-key"u8.ToArray());
        var driver = new JackeryDriver(Station(), other);
        Assert.False(driver.KeyIsDerived);
        var events = new List<DriverEvent>();
        for (var i = 0; i < 3; i++) events.AddRange(driver.Receive(StatusReply, T0));
        Assert.Equal([new DriverEvent.Failed(JackeryDriver.WrongKeyMessage)], events);
    }

    [Fact]
    public void DerivedKeySilenceFails()
    {
        var driver = new JackeryDriver(Station(), null);
        driver.Start(T0);
        var failures = new List<DriverEvent>();
        for (var i = 0; i < 8; i++) failures.AddRange(driver.Poll(T0).OfType<DriverEvent.Failed>());
        Assert.Equal([new DriverEvent.Failed(JackeryDriver.SilentMessage)], failures);
    }

    [Fact]
    public void NeedsKeyWithoutGuid()
    {
        var bare = new DetectedStation(Brand.Jackery, "Explorer 2000 v2", Serial);
        Assert.Throws<DriverException>(() => new JackeryDriver(bare, null));
        _ = new JackeryDriver(bare, DerivedKeyBase64);
    }
}
