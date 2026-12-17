// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Tests/BluettiCoreTests/EcoFlowProtocolTests.swift.
//
// EcoFlow framing, crypto, handshake and command tests. Expected bytes were
// produced with rabits/ha-ef-ble's own Packet / EncPacket code (Apache-2.0) and
// pyca/cryptography for AES, from the inputs shown in each test.

using System.Text;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class EcoFlowProtocolTests
{
    const string Serial = "R331ZEB4ZE1A2345";
    const string UserId = "1234567890123456789";

    static byte[] EcoHex(string s) => EcoFlowTestSupport.EcoHex(s);
    static DriverEvent[] Events(params DriverEvent[] events) => events;
    static EcoFlowDriver EcoReadyDriver(string serial) => EcoFlowTestSupport.EcoReadyDriver(serial);
    static readonly Dictionary<string, string> Type1 = new() { ["encryptType"] = "1" };
    static readonly Dictionary<string, string> Type7 = new() { ["encryptType"] = "7" };

    /// <summary>Manufacturer data as CoreBluetooth gives it: company ID B5B5, proto 0x13,
    /// 16-byte serial, status, product type, 3 bytes, capability flags.</summary>
    static Advertisement Ad(string serial, byte flags)
    {
        byte[] m = [0xB5, 0xB5, 0x13, .. Encoding.ASCII.GetBytes(serial), .. new byte[16 - serial.Length],
            0x80, 0x45, 0x00, 0x00, 0x00, flags, 0x00];
        return new Advertisement("EF-R3P50256", m);
    }

    // Detection

    [Fact]
    public void DetectsRiver3PlusWithEncryptType7()
    {
        var s = EcoFlowDriver.Detect(Ad("R631ZE1AWH550256", 0b0011_1111));
        Assert.NotNull(s);
        Assert.Equal(new DetectedStation(Brand.EcoFlow, "River 3 Plus", "R631ZE1AWH550256", Type7, SecretKind.EcoFlowUserId), s);
        Assert.Equal(286, EcoFlowDriver.Capacities["River 3 Plus"]);
    }

    [Fact]
    public void DetectsDelta2WithEncryptType1()
    {
        var s = EcoFlowDriver.Detect(Ad(Serial, 0b0000_1011));
        Assert.NotNull(s);
        Assert.Equal("Delta 2", s.Model);
        Assert.Equal("1", s.Facts["encryptType"]);
    }

    [Fact]
    public void DetectsDeltaProByShortPrefix() =>
        Assert.Equal("Delta Pro", EcoFlowDriver.Detect(Ad("DCABZ8ZE5130XXXX", 0x0B))?.Model);

    [Fact]
    public void IgnoresOtherCompaniesAndUnsupportedModels()
    {
        var ad = Ad(Serial, 0x38);
        ad.ManufacturerData![0] = 0x4C;
        Assert.Null(EcoFlowDriver.Detect(ad));
        // A Smart Home Panel 2 serial: not a portable station.
        Assert.Null(EcoFlowDriver.Detect(Ad("HD31ZAB1234567", 0x38)));
    }

    [Fact]
    public void InitNeedsTheUserId()
    {
        var station = new DetectedStation(Brand.EcoFlow, "Delta 2", Serial, Type1, SecretKind.EcoFlowUserId);
        Assert.Throws<DriverException>(() => new EcoFlowDriver(station, null));
        Assert.Throws<DriverException>(() => new EcoFlowDriver(station, "  "));
    }

    // Packets and checksums

    [Fact]
    public void Checksums()
    {
        // CRC-8/SMBUS and CRC-16/ARC check values for "123456789".
        Assert.Equal(0xF4, EcoFlowCrc.Crc8("123456789"u8));
        Assert.Equal(0xBB3D, EcoFlowCrc.Crc16("123456789"u8));
    }

    [Fact]
    public void InnerPacketRoundTrip()
    {
        var status = new EcoFlowPacket(0x21, 0x35, 0x35, 0x89, version: 2);
        Assert.Equal(EcoHex("aa020000b50d00000000000021353589c584"), status.Bytes());
        var config = new EcoFlowPacket(0x20, 0x02, 0xFE, 0x11, [0xE0, 0x04, 0x01], 0x13);
        Assert.Equal(EcoHex("aa130300430d00000000000020020101fe11e004013242"), config.Bytes());
        Assert.Equal(config, EcoFlowPacket.Parse(config.Bytes(), xorPayload: true));
        var v2 = status with { Dsrc = 0, Ddst = 0 };
        Assert.Equal(v2, EcoFlowPacket.Parse(status.Bytes(), xorPayload: false));
    }

    [Fact]
    public void ParseRejectsBadChecksums()
    {
        var b = new EcoFlowPacket(0x21, 0x35, 0x35, 0x89, version: 3).Bytes();
        b[^1] ^= 1;
        Assert.Throws<EcoFlowPacket.ParseException>(() => EcoFlowPacket.Parse(b, xorPayload: false));
        b[^1] ^= 1;
        b[4] ^= 1;
        Assert.Throws<EcoFlowPacket.ParseException>(() => EcoFlowPacket.Parse(b, xorPayload: false));
    }

    [Fact]
    public void XorIsUndoneForV19ButNotForPlainV3()
    {
        var p = new EcoFlowPacket(0x35, 0x21, 0x35, 0x86, [0x04], 3) { Seq = [0x02, 0, 0, 0] };
        // A V3 sign-in reply keeps its code (arselzer's XOR finding).
        Assert.Equal(new byte[] { 0x04 }, EcoFlowPacket.Parse(p.Bytes(), xorPayload: true).Payload);
        p = p with { Version = 0x13 };
        Assert.Equal(new byte[] { 0x06 }, EcoFlowPacket.Parse(p.Bytes(), xorPayload: true).Payload);
    }

    [Fact]
    public void OuterFrameReassembly()
    {
        var forty = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        var a = EcoFlowFrame.Encode(1, forty);
        var b = EcoFlowFrame.Encode(0, [0x02]);
        Assert.Equal(EcoHex("5a5a000103000286c2"), b);
        var reader = new EcoFlowFrameReader();
        // Noise, then a frame split in three, with the second frame in the last piece.
        Assert.Empty(reader.Feed([0x01, 0x02, .. a[..5]]));
        Assert.Empty(reader.Feed(a[5..30]));
        var frames = reader.Feed([.. a[30..], .. b]);
        Assert.Equal(new byte[] { 1, 0 }, frames.Select(f => f.Type));
        Assert.Equal(2, frames.Count);
        Assert.Equal(forty, frames[0].Payload);
        Assert.Equal(new byte[] { 0x02 }, frames[1].Payload);
        // A corrupted frame is skipped.
        var bad = a.ToArray();
        bad[10] ^= 0xFF;
        Assert.Empty(reader.Feed(bad));
    }

    [Fact]
    public void ProtobufReader()
    {
        // field 262 float 75.0, field 367 varint 2, field 5 bytes (skipped), field 268 varint 3807
        byte[] msg = [0xB5, 0x10, 0x00, 0x00, 0x96, 0x42, 0xF8, 0x16, 0x02, 0x2A, 0x02, 0xAA, 0xBB, 0xE0, 0x10, 0xDF, 0x1D];
        Assert.Equal(new Dictionary<int, double> { [262] = 75, [367] = 2, [268] = 3807 }, EcoFlowProtobuf.Scalars(msg));
        Assert.Equal(new byte[] { 0xE0, 0x04, 0x01 }, EcoFlowProtobuf.Field(76, 1));
    }

    // Crypto

    [Fact]
    public void Type1KeysFromSerial()
    {
        var c = EcoFlowCrypto.Type1Cipher(Serial);
        Assert.Equal(EcoHex("7b5010b99c6c824165e1db971bd1dbaa"), c.Key);
        Assert.Equal(EcoHex("86c4ea106c0da4e469c06ee3772028c2"), c.Iv);
    }

    [Fact]
    public void AuthPayloadIsUppercaseHexMd5() =>
        Assert.Equal("27A2625700452C9F8DF7DEAAAADE6F0B", Encoding.UTF8.GetString(EcoFlowCrypto.AuthPayload(UserId, Serial)));

    [Fact]
    public void KeyTable()
    {
        Assert.Equal(65_280, EcoFlowKeyData.Table.Length);
        Assert.Equal(EcoHex("7b670dee9677ca6dff5285656484dfa9"), BluettiCrypto.Md5(EcoFlowKeyData.Table));
    }

    [Fact]
    public void SessionKeyDerivation()
    {
        var srand = EcoHex("00112233445566778899aabbccddeeff");
        Assert.Equal(EcoHex("421fd38ea1dcbd7f58824038494c0420"), EcoFlowCrypto.SessionKey([0x05, 0x01], srand));
        Assert.Equal(EcoHex("65ad7ec70f539272842adb2ed4e7d99c"), EcoFlowCrypto.SessionKey([0x9C, 0x2F], srand));
        Assert.Throws<DriverException>(() => EcoFlowCrypto.SessionKey([0xFF, 0x00], srand));
    }

    // Handshakes

    [Fact]
    public void Type1SignInAndRefusal()
    {
        var station = new DetectedStation(Brand.EcoFlow, "Delta 2", Serial, Type1, SecretKind.EcoFlowUserId);
        var driver = new EcoFlowDriver(station, UserId);
        Assert.Equal(Events(
            new DriverEvent.Send(EcoHex("aa020000b53adeb92064228ff6aa1677c5765565bc"), false),
            new DriverEvent.Send(EcoHex("aa0220001b377dd562d59fba4e7ea8ff743bc826db27088597681a4fa2c9a0e42c9fc5b0b212d8ed67f2af440bea08edb928c13fe2"), false)),
            driver.Start(DateTimeOffset.Now));
        Assert.Equal(Events(new DriverEvent.Ready()), driver.Receive(EcoHex("aa020100a02214c586e4eef4e27f59c2fcd2e5c9f2"), DateTimeOffset.Now));

        var other = new EcoFlowDriver(station, UserId);
        other.Start(DateTimeOffset.Now);
        Assert.Equal(Events(new DriverEvent.Failed("Wrong EcoFlow user ID")),
            other.Receive(EcoHex("aa020100a05eb52aafa2f47787381011ad70fb9eaf"), DateTimeOffset.Now));
    }

    [Fact]
    public void Type7HandshakeAfterEcdh()
    {
        var station = new DetectedStation(Brand.EcoFlow, "River 3", "R651ZE1AWH550256", Type7, SecretKind.EcoFlowUserId);
        var driver = new EcoFlowDriver(station, UserId);
        // The ECDH step itself belongs to Secp160r1; continue from a known shared secret.
        var shared = Enumerable.Range(0x10, 0x14).Select(i => (byte)i).ToArray();
        Assert.Equal(Events(new DriverEvent.Send(EcoHex("5a5a000103000286c2"), true)), driver.DidAgree(shared));
        Assert.Equal(EcoHex("101112131415161718191a1b1c1d1e1f"), driver.Cipher?.Key);
        Assert.Equal(EcoHex("1f6098d4697246af6edc4ee252f28c1a"), driver.Cipher?.Iv);

        // Reply 02 + AES(srand ‖ seed 05 01): the session key follows, then the status query.
        var keyInfo = EcoHex("5a5a00012300028205a3fb50fa1c59668cf37c7410923b79c3d2d21634f541c0b813bc8deec3981778");
        Assert.Empty(driver.Receive(keyInfo[..10], DateTimeOffset.Now));
        Assert.Equal(Events(new DriverEvent.Send(EcoHex("5a5a1001220008ebe12672e4ebe402dc2b69457aa5e944b1a126ce76e5e29c7a9c70d2223b190a5c"), true)),
            driver.Receive(keyInfo[10..], DateTimeOffset.Now));
        Assert.Equal(EcoHex("421fd38ea1dcbd7f58824038494c0420"), driver.Cipher?.Key);

        // Status reply (0x35:0x89) → the sign-in, encrypted with the session key.
        var events = driver.Receive(EcoHex("5a5a10012200ec3403f5fcd52c5bc9817ae4e60b06a236afe57b1024da4260008fd7b1607de1c1ca"), DateTimeOffset.Now);
        var send = Assert.IsType<DriverEvent.Send>(Assert.Single(events));
        Assert.True(send.WithResponse);
        var frame = Assert.Single(new EcoFlowFrameReader().Feed(send.Data)).Payload;
        Assert.NotNull(driver.Cipher);
        var auth = EcoFlowPacket.Parse(driver.Cipher.Decrypt(frame), xorPayload: false);
        Assert.Equal(new byte[] { 0x21, 0x35, 0x35, 0x86, 3 }, new[] { auth.Src, auth.Dst, auth.CmdSet, auth.CmdId, auth.Version });
        Assert.Equal(EcoFlowCrypto.AuthPayload(UserId, "R651ZE1AWH550256"), auth.Payload);

        Assert.Equal(Events(new DriverEvent.Ready()),
            driver.Receive(EcoHex("5a5a10012200ec3403f5fcd52c5bc9817ae4e60b06a229f42ff3d8f2c8d0b710268d351034d2ba87"), DateTimeOffset.Now));
    }

    [Fact]
    public void StartFailsWithoutSecp160r1()
    {
        // Until Secp160r1 is in place its key pair is empty; the driver must not send garbage.
        if (Secp160r1.NewKeyPair().PublicKey.Length == 40) return;
        var station = new DetectedStation(Brand.EcoFlow, "River 3", "R651ZE1AWH550256", Type7, SecretKind.EcoFlowUserId);
        Assert.Throws<DriverException>(() => new EcoFlowDriver(station, UserId).Start(DateTimeOffset.Now));
    }

    [Fact]
    public void AuthRefusalTexts()
    {
        Assert.Equal("Wrong EcoFlow user ID", EcoFlowDriver.AuthFailure([0x06]));
        Assert.Contains("not bound", EcoFlowDriver.AuthFailure([0x04]));
        Assert.Contains("09", EcoFlowDriver.AuthFailure([0x09]));
    }

    // Commands and time

    [Fact]
    public void Gen3OutputCommands()
    {
        var driver = EcoReadyDriver("R651TEST1234");
        Assert.Equal(Events(new DriverEvent.Send(EcoHex("aa130300430d00000000000020020101fe11e004013242"), false)),
            driver.SetOutput(Output.Ac, true, DateTimeOffset.Now));
        var dc = driver.OutputPackets(Output.Dc, false);
        Assert.Equal([[0x90, 0x01, 0x00]], dc.Select(p => p.Payload)); // cfg_dc_12v_out_open = 18
        var dp3 = EcoReadyDriver("MR51TEST12345678");
        Assert.Equal([[0x78, 0x01], [0x80, 0x01, 0x01]], dp3.OutputPackets(Output.Ac, true).Select(p => p.Payload));
        var maxPlus = EcoReadyDriver("D3M1TEST1234");
        Assert.Equal([[0xE0, 0x04, 0x00], [0xC8, 0x17, 0x00]], maxPlus.OutputPackets(Output.Ac, false).Select(p => p.Payload));
        var air = EcoReadyDriver("PR11TEST1234");
        Assert.Throws<DriverException>(() => air.SetOutput(Output.Dc, true, DateTimeOffset.Now));
    }

    [Fact]
    public void Gen2OutputCommands()
    {
        var delta2 = EcoReadyDriver(Serial);
        Assert.Equal(Events(new DriverEvent.Send(EcoHex("aa020700de0d0000000000002105204201ffffffffffff6b11"), false)),
            delta2.SetOutput(Output.Ac, true, DateTimeOffset.Now));
        var dc = delta2.OutputPackets(Output.Dc, true);
        Assert.Equal([[0x05, 0x20, 0x51], [0x02, 0x20, 0x22]], dc.Select(p => new[] { p.Dst, p.CmdSet, p.CmdId }));
        Assert.Equal([[1], [1]], dc.Select(p => p.Payload));
        var max = EcoReadyDriver("R351TEST1234");
        Assert.Equal((byte)0x04, max.OutputPackets(Output.Ac, false).First().Dst);
        var river2 = EcoReadyDriver("R601TEST1234");
        Assert.Single(river2.OutputPackets(Output.Dc, true));
    }

    [Fact]
    public void SetOutputBeforeSignInThrows()
    {
        var station = new DetectedStation(Brand.EcoFlow, "Delta 2", Serial, Type1, SecretKind.EcoFlowUserId);
        Assert.Throws<DriverException>(() => new EcoFlowDriver(station, UserId).SetOutput(Output.Ac, true, DateTimeOffset.Now));
    }

    [Fact]
    public void TimeRequestIsAnsweredOnce()
    {
        var driver = EcoReadyDriver("R651TEST1234");
        var request = new EcoFlowPacket(0x35, 0x21, 0x01, 0x52, version: 3).Bytes();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_780_000_000);
        var events = driver.Receive(request, now);
        Assert.Equal(3, events.Count);
        var utc = Assert.IsType<DriverEvent.Send>(events[0]).Data;
        var packet = EcoFlowPacket.Parse(utc, xorPayload: false);
        Assert.Equal(new byte[] { 0x0B, 0x01, 0x55, 0x13 }, new[] { packet.Dst, packet.CmdSet, packet.CmdId, packet.Version });
        Assert.Equal(new Dictionary<int, double> { [1] = 1_780_000_000 }, EcoFlowProtobuf.Scalars(packet.Payload));
        var rtc = Assert.IsType<DriverEvent.Send>(events[1]).Data;
        Assert.Equal(new byte[] { 0x00, 0xA5, 0x18, 0x6A }, EcoFlowPacket.Parse(rtc, xorPayload: false).Payload[..4]);
        Assert.Empty(driver.Receive(request, now.AddSeconds(5)));
        Assert.Equal(3, driver.Receive(request, now.AddSeconds(31)).Count);
    }

    [Fact]
    public void OnlyDeltaProPolls()
    {
        Assert.Empty(EcoReadyDriver("R651TEST1234").Poll(DateTimeOffset.Now));
        var pro = EcoReadyDriver("DCABZ8ZE5130XXXX");
        // Dormant until the station reports its dormancy status.
        Assert.Empty(pro.Poll(DateTimeOffset.Now));
        var dormancy = new EcoFlowPacket(0x03, 0x21, 0x32, 0x05, version: 2).Bytes();
        var reply = pro.Receive(dormancy, DateTimeOffset.Now);
        Assert.Equal(Events(new DriverEvent.Send(new EcoFlowPacket(0x21, 0x32, 0x33, 0x01, [1], 2).Bytes(), false)), reply);
        Assert.Equal(5, pro.Poll(DateTimeOffset.Now).Count);
    }

    [Fact]
    public void EtaChoice()
    {
        Assert.Equal<Eta?>(new Eta.ToFull(90), EcoFlowState.ChooseEta(50, 120, 90, 600));
        Assert.Equal<Eta?>(new Eta.ToEmpty(600), EcoFlowState.ChooseEta(50, -120, 90, 600));
        Assert.Equal<Eta?>(new Eta.Charged(), EcoFlowState.ChooseEta(100, 3, 0, 600));
        Assert.Null(EcoFlowState.ChooseEta(50, 2, 90, 600));
        Assert.Null(EcoFlowState.ChooseEta(50, 100, 5939, 5939));
    }
}
