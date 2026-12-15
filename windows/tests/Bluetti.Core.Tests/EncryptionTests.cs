// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Tests/BluettiCoreTests/EncryptionTests.swift. Expected values come from
// NIST SP 800-38A and from bluetti-bt-lib's own encryption.py with the
// `cryptography` package. These run on Windows in CI too, which checks the
// platform's ECDH (byte order of the raw secret) and private-key import.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class EncryptionTests
{
    static byte[] B(string hex) => Convert.FromHexString(hex);
    static string H(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    static readonly byte[] ChallengeIv = B("56b80d4da723052405a25513d238e70a");
    static readonly byte[] ChallengeKey = B("1327c87827aa44d57533b58aecdb0e37");
    static readonly byte[] L1PublicKey = B("3f29e1b8b29d8422bbb0e0f09000cf2ee2931da13cdac8129f8c09deac07f519b5ac5509ca3f3f59b234b7777a231ae595ca5aa1745fd7a62bc4d02037117dd1");
    static readonly byte[] TestStationSigningKey = Enumerable.Repeat((byte)0x33, 32).ToArray();
    static readonly byte[] Challenge = B("2a2a0104a1b2c3d402ef");

    [Fact]
    public void AesCbc()
    {
        var iv = B("000102030405060708090a0b0c0d0e0f");
        var plain = B("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51");
        (string Key, string Cipher)[] cases =
        [
            ("2b7e151628aed2a6abf7158809cf4f3c", "7649abac8119b246cee98e9b12e9197d5086cb9b507219ee95db113a917678b2"),
            ("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4",
             "f58c4c04d6e5f1ba779eabfb5f7bfbd69cfc4e967edb808d679f777bc6702c7d"),
        ];
        foreach (var (key, cipher) in cases)
        {
            var encrypted = BluettiCrypto.AesCbcEncrypt(B(key), iv, plain);
            Assert.Equal(cipher, H(encrypted));
            Assert.Equal(plain, BluettiCrypto.AesCbcDecrypt(B(key), iv, encrypted));
        }
        var k = B(cases[0].Key);
        var e = Assert.Throws<EncryptionException>(() => BluettiCrypto.AesCbcEncrypt(k, iv, plain[..15]));
        Assert.Equal("encrypted data is not a multiple of 16 bytes", e.Message);
        Assert.Throws<EncryptionException>(() => BluettiCrypto.AesCbcDecrypt(k, iv, plain[..15]));
        Assert.Throws<EncryptionException>(() => BluettiCrypto.AesCbcEncrypt(k[..15], iv, plain));
        Assert.Throws<EncryptionException>(() => BluettiCrypto.AesCbcEncrypt(k, iv[..8], plain));
    }

    [Fact]
    public void CryptoVectors()
    {
        Assert.Equal("08d6c05a21512a79a1dfeb9d2a8f262f", H(BluettiCrypto.Md5([1, 2, 3, 4])));
        using var a = BluettiCrypto.KeyPair.FromPrivateKey(Enumerable.Repeat((byte)0x11, 32).ToArray());
        using var b = BluettiCrypto.KeyPair.FromPrivateKey(Enumerable.Repeat((byte)0x22, 32).ToArray());
        Assert.Equal("0217e617f0b6443928278f96999e69a23a4f2c152bdf6d6cdf66e5b80282d4ed194a7debcb97712d2dda3ca85aa8765a56f45fc758599652f2897c65306e5794", H(a.PublicKey));
        Assert.Equal("d65a93977caa3d1b081852ff57a79e465f1660577304baead505dd3a48589cf350185e895372df6221ea3a137557e473fddb6755f05bd507c3c533fce9c91285", H(b.PublicKey));
        const string shared = "ccfc261f58193c98ca4ad4a53bbac6f0ee29bc4d48438090446908622ca79af6";
        Assert.Equal(shared, H(a.SharedSecret(b.PublicKey)));
        Assert.Equal(shared, H(b.SharedSecret(a.PublicKey)));

        Assert.Equal(L1PublicKey, BluettiCrypto.SigningPublicKey(EncryptedFrames.SigningPrivateKeyL1));
        Assert.Equal("a73abf5d2232c8c1c72e68304343c272495e3a8fd6f30ea96de2f4b3ce60b251ee21ac667cf8a71e18b46b664eaeffe3c489f24f695b6411db7e22ccc85a8594", H(EncryptedFrames.StationPublicKeyK2));
        var data = "signed data"u8.ToArray();
        var signature = BluettiCrypto.Sign(data, TestStationSigningKey);
        Assert.Equal(64, signature.Length);
        var publicKey = BluettiCrypto.SigningPublicKey(TestStationSigningKey);
        Assert.True(BluettiCrypto.Verify(signature, data, publicKey));
        var tampered = data.ToArray();
        tampered[0] ^= 1;
        Assert.False(BluettiCrypto.Verify(signature, tampered, publicKey));
        Assert.False(BluettiCrypto.Verify(signature, data, new byte[64])); // not a point on the curve
        Assert.Throws<EncryptionException>(() => a.SharedSecret(new byte[64]));
    }

    [Fact]
    public void ChallengeVector()
    {
        using var session = new EncryptedSession();
        Assert.True(EncryptedSession.IsKeyExchange(Challenge));
        Assert.False(EncryptedSession.IsKeyExchange(B("0103020057f9ba")));
        Assert.Equal([new EncryptionEvent.Send(B("2a2a020405a255130115"))], session.Receive(Challenge));
        Assert.False(session.IsReady);
        Assert.Equal("0085", H(EncryptedFrames.HexSum([0x05, 0x80, .. new byte[128]])));
    }

    [Fact]
    public void ChallengeDetection()
    {
        Assert.True(EncryptedSession.IsChallenge(Challenge, afterPartialReply: false));
        // The same bytes as the continuation of a plain Modbus reply are register data.
        Assert.False(EncryptedSession.IsChallenge(Challenge, afterPartialReply: true));
        // Plain reply fragments that happen to start with 2a 2a.
        Assert.False(EncryptedSession.IsChallenge(B("2a2a0104a1b2c3d40000"), false));
        Assert.False(EncryptedSession.IsChallenge(B("2a2a2a2a00010002000300040005000600070008"), false));
        Assert.False(EncryptedSession.IsChallenge(B("2a2a0104a1b2c3d402ef00"), false));
        // Other key-exchange messages and plain replies.
        Assert.False(EncryptedSession.IsChallenge(B("2a2a0601000007"), false));
        Assert.False(EncryptedSession.IsChallenge(B("0103020057f9ba"), false));
    }

    [Fact]
    public void FrameVectors()
    {
        var accepted = B("2a2a0601000007");
        var encrypted = EncryptedFrames.Encrypt(accepted, ChallengeKey, ChallengeIv);
        Assert.Equal("000778abc3159f291da7c8ba98d506ac8154", H(encrypted));
        Assert.Equal(accepted, EncryptedFrames.Decrypt(encrypted, ChallengeKey, ChallengeIv));

        var secureKey = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assert.Equal("0103006600016415", H(Command.Read(102, 1).Bytes));
        var request = EncryptedFrames.Encrypt(Command.Read(102, 1).Bytes, secureKey, null, [1, 2, 3, 4]);
        Assert.Equal("000801020304ed3ed23afd450394a46e2f03bb6bcdd5", H(request));
        var response = B("0007010203047dc57feb64a2f04b7390b3ae53c72153");
        Assert.Equal("0103020057f9ba", H(EncryptedFrames.Decrypt(response, secureKey, null)));
        Assert.Equal(response.Length, EncryptedFrames.ExpectedLength(response, secure: true));
        Assert.Equal(encrypted.Length, EncryptedFrames.ExpectedLength(encrypted, secure: false));
        Assert.Null(EncryptedFrames.ExpectedLength([0], secure: false));
    }

    [Fact]
    public void FullHandshakeWithSimulatedStation()
    {
        var stationSigningPublic = BluettiCrypto.SigningPublicKey(TestStationSigningKey);
        using var session = new EncryptedSession(stationSigningPublic, n => new byte[] { 1, 2, 3, 4 }[..n]);

        // Challenge, then the plain "challenge accepted" message, which needs no reply.
        Assert.Equal([new EncryptionEvent.Send(B("2a2a020405a255130115"))], session.Receive(Challenge));
        Assert.Empty(session.Receive(EncryptedFrames.KeyExchangeMessage(3, [0])));

        // The station's signed public key, encrypted with the challenge key, in 20-byte fragments.
        using var station = BluettiCrypto.KeyPair.FromPrivateKey(Enumerable.Repeat((byte)0x44, 32).ToArray());
        var stationSignature = BluettiCrypto.Sign([.. station.PublicKey, .. ChallengeIv], TestStationSigningKey);
        var peerFrame = EncryptedFrames.Encrypt(
            EncryptedFrames.KeyExchangeMessage(4, [.. station.PublicKey, .. stationSignature]), ChallengeKey, ChallengeIv);
        List<EncryptionEvent> events = [];
        for (var start = 0; start < peerFrame.Length; start += 20)
        {
            events = session.Receive(peerFrame[start..Math.Min(start + 20, peerFrame.Length)]);
            if (start + 20 < peerFrame.Length) Assert.Empty(events);
        }
        var replyFrame = Assert.IsType<EncryptionEvent.Send>(Assert.Single(events)).Bytes;

        // Our public key, signed with L1.
        var reply = EncryptedFrames.Decrypt(replyFrame, ChallengeKey, ChallengeIv);
        Assert.Equal(134, reply.Length);
        Assert.Equal("2a2a0580", H(reply[..4]));
        Assert.Equal(EncryptedFrames.HexSum(reply.AsSpan(2, 130)), reply[132..]);
        var ourPublicKey = reply[4..68];
        Assert.True(BluettiCrypto.Verify(reply[68..132], [.. ourPublicKey, .. ChallengeIv], L1PublicKey));

        // Key accepted: both sides now share the ECDH secret.
        var shared = station.SharedSecret(ourPublicKey);
        var accepted = EncryptedFrames.Encrypt(EncryptedFrames.KeyExchangeMessage(6, [0]), ChallengeKey, ChallengeIv);
        Assert.Equal([new EncryptionEvent.Ready()], session.Receive(accepted));
        Assert.True(session.IsReady);

        // Encrypted request and response.
        var read = Command.Read(102, 1).Bytes;
        var request = session.Encrypt(read);
        Assert.Equal("000801020304", H(request[..6]));
        Assert.Equal(read, EncryptedFrames.Decrypt(request, shared, null));
        var answer = B("0103020057f9ba");
        var answerFrame = EncryptedFrames.Encrypt(answer, shared, null, [9, 8, 7, 6]);
        Assert.Empty(session.Receive(answerFrame[..10]));
        Assert.Equal([new EncryptionEvent.Message(answer)], session.Receive(answerFrame[10..]));
    }

    [Fact]
    public void HandshakeErrors()
    {
        using (var fresh = new EncryptedSession())
            Assert.Equal("key exchange not finished", Assert.Throws<EncryptionException>(() => fresh.Encrypt([1])).Message);

        // A station key signed with another key than the expected one.
        using var station = BluettiCrypto.KeyPair.FromPrivateKey(Enumerable.Repeat((byte)0x44, 32).ToArray());
        var signature = BluettiCrypto.Sign([.. station.PublicKey, .. ChallengeIv], TestStationSigningKey);
        var peerFrame = EncryptedFrames.Encrypt(
            EncryptedFrames.KeyExchangeMessage(4, [.. station.PublicKey, .. signature]), ChallengeKey, ChallengeIv);
        using (var session = new EncryptedSession())
        {
            session.Receive(Challenge);
            Assert.Equal("station key signature is invalid",
                Assert.Throws<EncryptionException>(() => session.Receive(peerFrame)).Message);
        }

        // The station rejects our key.
        using (var session = new EncryptedSession(BluettiCrypto.SigningPublicKey(TestStationSigningKey)))
        {
            session.Receive(Challenge);
            session.Receive(peerFrame);
            var rejected = EncryptedFrames.Encrypt(EncryptedFrames.KeyExchangeMessage(6, [1]), ChallengeKey, ChallengeIv);
            Assert.Equal("station did not accept the key (code 1)",
                Assert.Throws<EncryptionException>(() => session.Receive(rejected)).Message);
            Assert.False(session.IsReady);
        }
    }
}
