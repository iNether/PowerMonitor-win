// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/Secp160r1.swift.
//
// Elliptic-curve Diffie-Hellman on secp160r1, the curve EcoFlow's BLE
// handshake uses. .NET's ECDiffieHellman does not offer this curve on every
// platform, so this file implements it with System.Numerics.BigInteger: field
// arithmetic modulo p, Jacobian point doubling/addition and double-and-add
// scalar multiplication.
//
// Curve parameters: SEC 2 v1.0 ("Recommended Elliptic Curve Domain
// Parameters", Certicom 2000), section 2.4.2, secp160r1. They match OpenSSL's
// `openssl ecparam -name secp160r1` and the EcoFlow reference clients.
//
// NOT constant-time: scalar multiplication branches on key bits and the
// big-integer code takes data-dependent paths. That is acceptable here: the
// keys are ephemeral (a fresh pair per BLE connection), the attacker would need
// precise timing of this process from within Bluetooth range, and secp160r1
// itself offers only ~80-bit security, so the handshake is obfuscation for a
// local link rather than strong cryptography. Do not reuse this for anything
// that needs side-channel resistance.

using System.Numerics;
using System.Security.Cryptography;

namespace Bluetti.Core.Brands;

public static class Secp160r1
{
    /// <summary>A new key pair: private scalar (21 bytes big-endian) and public key X‖Y (20 + 20 bytes big-endian).</summary>
    public static (byte[] PrivateKey, byte[] PublicKey) NewKeyPair()
    {
        while (true)
        {
            // Rejection sampling: 161 random bits, keep values in [1, n - 1].
            var scalar = RandomNumberGenerator.GetBytes(ScalarLength);
            scalar[0] &= 0x01;
            if (!IsValidScalar(scalar) || Multiply(scalar, Generator) is not { } point) continue;
            return (scalar, [.. point.X.Bytes, .. point.Y.Bytes]);
        }
    }

    /// <summary>ECDH: the X coordinate (20 bytes big-endian) of privateKey × peer point.</summary>
    public static byte[] SharedSecret(byte[] privateKey, byte[] peerPublicKey)
    {
        if (privateKey.Length != 20 && privateKey.Length != ScalarLength)
            throw new EncryptionException("secp160r1 private key must be 20 or 21 bytes");
        var scalar = new byte[ScalarLength];
        privateKey.CopyTo(scalar, ScalarLength - privateKey.Length);
        if (!IsValidScalar(scalar)) throw new EncryptionException("secp160r1 private key is out of range");
        var peer = DecodePoint(peerPublicKey);
        if (Multiply(scalar, peer) is not { } shared)
            throw new EncryptionException("secp160r1 shared secret is the point at infinity");
        return shared.X.Bytes;
    }

    // Curve parameters (SEC 2, secp160r1)

    /// <summary>The order n is 161 bits, so scalars take 21 bytes.</summary>
    internal const int ScalarLength = 21;
    /// <summary>a = p − 3; the doubling formula below relies on a = −3.</summary>
    internal static readonly Field A = new("ffffffffffffffffffffffffffffffff7ffffffc");
    internal static readonly Field B = new("1c97befc54bd7a8b65acf89f81d4d4adc565fa45");
    internal static readonly AffinePoint Generator = new(
        new Field("4a96b5688ef573284664698968c38bb913cbfc82"),
        new Field("23a628553168947d59dcc912042351377ac5fb32"));
    /// <summary>n, big-endian, 21 bytes.</summary>
    internal static readonly byte[] Order = BytesFromHex("0100000000000000000001f4c8f927aed3ca752257");

    // Points

    internal readonly record struct AffinePoint(Field X, Field Y);

    /// <summary>Jacobian coordinates: (X, Y, Z) is the affine point (X / Z², Y / Z³); Z = 0 is infinity.</summary>
    internal readonly record struct JacobianPoint(Field X, Field Y, Field Z)
    {
        public static readonly JacobianPoint Infinity = new(Field.One, Field.One, Field.Zero);
        public bool IsInfinity => Z.IsZero;

        public JacobianPoint(AffinePoint point) : this(point.X, point.Y, Field.One) { }

        public AffinePoint? Affine
        {
            get
            {
                if (IsInfinity) return null;
                var zInverse = Z.Inverse();
                var zInverse2 = zInverse * zInverse;
                return new AffinePoint(X * zInverse2, Y * zInverse2 * zInverse);
            }
        }

        /// <summary>2P, using the a = −3 formula ("dbl-2001-b" in the Explicit-Formulas Database).</summary>
        public JacobianPoint Doubled()
        {
            if (IsInfinity || Y.IsZero) return Infinity;
            var delta = Z * Z;
            var gamma = Y * Y;
            var beta = X * gamma;
            var t = (X - delta) * (X + delta);
            var alpha = t + t + t;
            var beta4 = beta + beta + beta + beta;
            var x3 = alpha * alpha - (beta4 + beta4);
            var yz = Y + Z;
            var z3 = yz * yz - gamma - delta;
            var gamma2 = gamma * gamma;
            var gamma2x8 = gamma2 + gamma2 + gamma2 + gamma2 + gamma2 + gamma2 + gamma2 + gamma2;
            var y3 = alpha * (beta4 - x3) - gamma2x8;
            return new JacobianPoint(x3, y3, z3);
        }

        /// <summary>P + Q (general Jacobian addition; falls back to doubling when P = Q).</summary>
        public static JacobianPoint operator +(JacobianPoint lhs, JacobianPoint rhs)
        {
            if (lhs.IsInfinity) return rhs;
            if (rhs.IsInfinity) return lhs;
            var z1z1 = lhs.Z * lhs.Z;
            var z2z2 = rhs.Z * rhs.Z;
            var u1 = lhs.X * z2z2;
            var u2 = rhs.X * z1z1;
            var s1 = lhs.Y * z2z2 * rhs.Z;
            var s2 = rhs.Y * z1z1 * lhs.Z;
            if (u1 == u2) return s1 == s2 ? lhs.Doubled() : Infinity;
            var h = u2 - u1;
            var r = s2 - s1;
            var hh = h * h;
            var hhh = hh * h;
            var v = u1 * hh;
            var x3 = r * r - hhh - (v + v);
            var y3 = r * (v - x3) - s1 * hhh;
            var z3 = h * lhs.Z * rhs.Z;
            return new JacobianPoint(x3, y3, z3);
        }
    }

    /// <summary>scalar × point by left-to-right double-and-add; null for the point at infinity.</summary>
    internal static AffinePoint? Multiply(byte[] scalar, AffinePoint point)
    {
        var basePoint = new JacobianPoint(point);
        var result = JacobianPoint.Infinity;
        foreach (var b in scalar)
            for (var bit = 7; bit >= 0; bit--)
            {
                result = result.Doubled();
                if (((b >> bit) & 1) == 1) result += basePoint;
            }
        return result.Affine;
    }

    internal static bool IsOnCurve(AffinePoint point)
    {
        var x = point.X;
        return point.Y * point.Y == x * x * x + A * x + B;
    }

    /// <summary>Parses X‖Y (20 + 20 bytes) and checks the point lies on the curve.</summary>
    internal static AffinePoint DecodePoint(byte[] bytes)
    {
        if (bytes.Length != 40) throw new EncryptionException("secp160r1 public key must be 40 bytes (X||Y)");
        if (Field.FromCanonical(bytes[..20]) is not { } x || Field.FromCanonical(bytes[20..40]) is not { } y)
            throw new EncryptionException("secp160r1 public key coordinate is not below p");
        var point = new AffinePoint(x, y);
        if (!IsOnCurve(point)) throw new EncryptionException("secp160r1 public key is not on the curve");
        return point;
    }

    /// <summary>1 ≤ scalar &lt; n, for a 21-byte big-endian scalar.</summary>
    internal static bool IsValidScalar(byte[] scalar) =>
        scalar.Any(b => b != 0) && scalar.AsSpan().SequenceCompareTo(Order) < 0;

    internal static byte[] BytesFromHex(string hex) => Convert.FromHexString(hex);

    /// <summary>An element of GF(p), always fully reduced (0 ≤ value &lt; p).</summary>
    internal readonly record struct Field
    {
        /// <summary>p = 2^160 − 2^31 − 1.</summary>
        public static readonly BigInteger P = (BigInteger.One << 160) - (BigInteger.One << 31) - 1;
        public static readonly Field Zero = new(BigInteger.Zero);
        public static readonly Field One = new(BigInteger.One);

        readonly BigInteger value;

        Field(BigInteger value) => this.value = value;

        public Field(string hex) : this(FromCanonical(BytesFromHex(hex))?.value ?? throw new ArgumentException("not below p", nameof(hex))) { }

        /// <summary>20 big-endian bytes; null when the value is not below p.</summary>
        public static Field? FromCanonical(byte[] bytes)
        {
            if (bytes.Length != 20) throw new ArgumentException("a field element is 20 bytes", nameof(bytes));
            var v = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
            return v < P ? new Field(v) : null;
        }

        /// <summary>20 big-endian bytes.</summary>
        public byte[] Bytes
        {
            get
            {
                var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
                var out20 = new byte[20];
                raw.CopyTo(out20, 20 - raw.Length);
                return out20;
            }
        }

        public bool IsZero => value.IsZero;

        static Field Reduce(BigInteger v)
        {
            var r = v % P;
            return new Field(r.Sign < 0 ? r + P : r);
        }

        public static Field operator +(Field lhs, Field rhs) => Reduce(lhs.value + rhs.value);
        public static Field operator -(Field lhs, Field rhs) => Reduce(lhs.value - rhs.value);
        public static Field operator *(Field lhs, Field rhs) => Reduce(lhs.value * rhs.value);

        /// <summary>a^(p − 2) = a^(−1) by Fermat's little theorem. The inverse of 0 is 0.</summary>
        public Field Inverse() => new(BigInteger.ModPow(value, P - 2, P));
    }
}
