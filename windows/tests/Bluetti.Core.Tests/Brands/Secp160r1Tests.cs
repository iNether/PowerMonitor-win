// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Tests/BluettiCoreTests/Secp160r1Tests.swift.
//
// Expected values were computed independently: scalar multiples of G with a
// textbook affine implementation in pure Python (big integers, pow(x, -1, p)),
// and the ECDH vector with OpenSSL (`openssl genpkey -pkeyopt
// ec_paramgen_curve:secp160r1`, `openssl pkeyutl -derive`), cross-checked
// against the same Python script.

using Bluetti.Core.Brands;
using Xunit;
using F = Bluetti.Core.Brands.Secp160r1.Field;

namespace Bluetti.Core.Tests;

public class Secp160r1Tests
{
    static string HexString(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    static byte[] HexBytes(string hex) => Secp160r1.BytesFromHex(hex);

    /// <summary>scalar × G as X‖Y hex, or null for the point at infinity.</summary>
    static string? MultiplyG(string scalarHex) =>
        Secp160r1.Multiply(HexBytes(scalarHex), Secp160r1.Generator) is { } p ? HexString([.. p.X.Bytes, .. p.Y.Bytes]) : null;

    const string N = "0100000000000000000001f4c8f927aed3ca752257";
    const string Gx = "4a96b5688ef573284664698968c38bb913cbfc82";
    const string Gy = "23a628553168947d59dcc912042351377ac5fb32";

    [Fact]
    public void GeneratorIsOnCurve() => Assert.True(Secp160r1.IsOnCurve(Secp160r1.Generator));

    [Fact]
    public void OrderTimesGeneratorIsInfinity()
    {
        Assert.Null(MultiplyG(N));
        Assert.Null(MultiplyG("00"));
    }

    [Fact]
    public void OrderMinusOneTimesGeneratorIsMinusG()
    {
        // −G = (Gx, p − Gy)
        Assert.Equal(Gx + "dc59d7aace976b82a62336edfbdcaec8053a04cd", MultiplyG("0100000000000000000001f4c8f927aed3ca752256"));
        Assert.Equal(HexBytes("dc59d7aace976b82a62336edfbdcaec8053a04cd"), (F.Zero - Secp160r1.Generator.Y).Bytes);
    }

    [Fact]
    public void KnownMultiplesOfGenerator()
    {
        (string Scalar, string Expected)[] vectors =
        [
            ("01", Gx + Gy),
            ("02", "02f997f33c5ed04c55d3edf8675d3e92e8f46686f083a323482993e9440e817e21cfb7737df8797b"),
            ("03", "7b76ff541ef363f2df13de1650bd48daa958bc59c915ca790d8c8877b55be0079d12854ffe9f6f5a"),
            ("07", "7a7f99d56472f619577c4e8c9b3a35e9614721888955c17a4aa7b3ca673c6d55ee00fae62552e356"),
            ("deadbeef", "e0339b3160311f83273cc1c108d126347876909e719561e79be28cde632a795d02c33f2935924d2a"),
            ("00fedcba9876543210fedcba9876543210fedcba98",
             "59387ed7cb06a8b888459585789e7b8d4435d744b339b93ca73f1889f6e206ec067c45f1a30e867e"),
        ];
        foreach (var (scalar, expected) in vectors) Assert.Equal(expected, MultiplyG(scalar));
    }

    [Fact]
    public void OpenSslVector()
    {
        var privateA = HexBytes("00a2cc597b76a880339f0c3783e29d9a5d2391c1db");
        var privateB = HexBytes("0002f140ea9daae8b84ec2eef4d3e63f6415056ba0");
        var publicA = HexBytes("59c70962d9b185e5773809c233b42ce9e8a00b5c6cb47ab05acaa97bcab7e89726217b4cd3363e2d");
        var publicB = HexBytes("f4f7e2623faabdb9025a7bb03cdff54239ef7407f403d3d15de5f2602b1d4d4887e01d3e594590e7");
        const string expected = "905aa6fa8a5e257bd2243edc3911871beb6544cd";

        Assert.Equal(expected, HexString(Secp160r1.SharedSecret(privateA, publicB)));
        Assert.Equal(expected, HexString(Secp160r1.SharedSecret(privateB, publicA)));
        // 20-byte private keys (leading zero dropped) are accepted too.
        Assert.Equal(expected, HexString(Secp160r1.SharedSecret(privateB[1..], publicA)));
        // The public keys are the private scalars times G.
        Assert.Equal(HexString(publicA), MultiplyG(HexString(privateA)));
        Assert.Equal(HexString(publicB), MultiplyG(HexString(privateB)));
    }

    [Fact]
    public void KeyPairShapeAndSharedSecretSymmetry()
    {
        for (var i = 0; i < 5; i++)
        {
            var alice = Secp160r1.NewKeyPair();
            var bob = Secp160r1.NewKeyPair();
            Assert.Equal(21, alice.PrivateKey.Length);
            Assert.Equal(40, alice.PublicKey.Length);
            Assert.True(alice.PrivateKey[0] <= 1);
            Assert.True(Secp160r1.IsValidScalar(alice.PrivateKey));
            Assert.NotEqual(alice.PrivateKey, bob.PrivateKey);
            Assert.Equal(HexString(alice.PublicKey), MultiplyG(HexString(alice.PrivateKey)));

            var secretA = Secp160r1.SharedSecret(alice.PrivateKey, bob.PublicKey);
            var secretB = Secp160r1.SharedSecret(bob.PrivateKey, alice.PublicKey);
            Assert.Equal(20, secretA.Length);
            Assert.Equal(secretA, secretB);
        }
    }

    [Fact]
    public void RejectsBadPublicKeys()
    {
        var privateKey = Secp160r1.NewKeyPair().PrivateKey;
        var valid = HexBytes(Gx + Gy);
        Secp160r1.SharedSecret(privateKey, valid);

        var offCurve = valid.ToArray();
        offCurve[39] ^= 0x01;
        var tooShort = valid[..^1];
        byte[] withPrefix = [0x04, .. valid];
        var zero = new byte[40];
        // x = p is not a valid coordinate even though p ≡ 0.
        byte[] xIsP = [.. HexBytes("ffffffffffffffffffffffffffffffff7fffffff"), .. valid[20..]];
        foreach (var bad in new[] { offCurve, tooShort, withPrefix, zero, xIsP, [] })
            Assert.Throws<EncryptionException>(() => Secp160r1.SharedSecret(privateKey, bad));
    }

    [Fact]
    public void RejectsBadPrivateKeys()
    {
        var peer = HexBytes(Gx + Gy);
        byte[][] bads =
        [
            new byte[21], HexBytes(N), [0x02, .. new byte[20]],
            Enumerable.Repeat((byte)1, 19).ToArray(), Enumerable.Repeat((byte)1, 22).ToArray(),
        ];
        foreach (var bad in bads)
            Assert.Throws<EncryptionException>(() => Secp160r1.SharedSecret(bad, peer));
    }

    [Fact]
    public void FieldArithmetic()
    {
        var x = new F(Gx);
        var y = new F(Gy);
        Assert.Equal(F.One, x * x.Inverse());
        Assert.Equal(x, (x - y) + y);
        Assert.Equal(F.Zero, new F("ffffffffffffffffffffffffffffffff7ffffffe") + F.One); // (p − 1) + 1
        Assert.Equal(new F("ffffffffffffffffffffffffffffffff7ffffffe"), F.Zero - F.One);
        // (p − 1)² = 1
        var minusOne = new F("ffffffffffffffffffffffffffffffff7ffffffe");
        Assert.Equal(F.One, minusOne * minusOne);
    }
}
