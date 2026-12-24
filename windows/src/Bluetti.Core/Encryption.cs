// SPDX-License-Identifier: GPL-2.0-or-later
// Port of Sources/BluettiCore/Encryption.swift, BluettiCrypto.swift and the
// AES-CBC use in AESCBC.swift. BLE encryption used by newer Bluetti stations and
// by older ones on newer firmware (for example the AC500).
//
// Protocol: the station sends a plain challenge ("**" key-exchange message).
// We derive a temporary AES-128 key and IV from it, then both sides swap signed
// P-256 public keys inside that temporary channel and switch to an AES-256 key
// from ECDH. After that every Modbus frame travels as
// [BE16 length, 4-byte IV seed, AES-CBC(zero-padded frame)], IV = MD5(seed).
// The static AES key and the two signing keys were extracted from BLUETTI
// firmware and apps by the projects below; BLUETTI may change them in new firmware.
//
// The Swift code is ported from bluetti-bt-lib (https://github.com/Patrick762/bluetti-bt-lib),
// bluetti_bt_lib/bluetooth/encryption.py and device_reader.py, MIT License,
// Copyright (c) 2025 Patrick762; which is based on bluetti_mqtt
// (https://github.com/nhurman/bluetti_mqtt, bluetti_mqtt/bluetooth/encryption.py),
// MIT License, Copyright 2022 Stephen Augenstein. Their MIT notices are in
// THIRD-PARTY-NOTICES.md at the top of the repository, which ships with the app.

using System.Security.Cryptography;

namespace Bluetti.Core;

public sealed class EncryptionException(string message) : Exception(message);

/// <summary>MD5, AES-CBC without padding, ECDH P-256 and ECDSA P-256/SHA-256, in the
/// 64-byte raw forms (X‖Y and r‖s) that Bluetti stations send.</summary>
public static class BluettiCrypto
{
    public static byte[] Md5(ReadOnlySpan<byte> data) => MD5.HashData(data);

    public static byte[] AesCbcEncrypt(byte[] key, byte[] iv, byte[] data)
    {
        Check(key, iv, data);
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, iv, PaddingMode.None);
    }

    public static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] data)
    {
        Check(key, iv, data);
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    static void Check(byte[] key, byte[] iv, byte[] data)
    {
        if (key.Length is not (16 or 24 or 32)) throw new EncryptionException("AES key must be 16, 24 or 32 bytes");
        if (iv.Length != 16) throw new EncryptionException("AES IV must be 16 bytes");
        if (data.Length % 16 != 0) throw new EncryptionException("encrypted data is not a multiple of 16 bytes");
    }

    static ECParameters Private(byte[] d) => new() { Curve = ECCurve.NamedCurves.nistP256, D = d };

    static ECParameters Public(byte[] xy)
    {
        if (xy.Length != 64) throw new EncryptionException("public key must be 64 bytes");
        return new() { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = xy[..32], Y = xy[32..] } };
    }

    static byte[] Raw(ECParameters p) => [.. p.Q.X!, .. p.Q.Y!];

    /// <summary>An ECDH key pair; <see cref="PublicKey"/> is 64 bytes, X‖Y.</summary>
    public sealed class KeyPair : IDisposable
    {
        readonly ECDiffieHellman _key;
        public byte[] PublicKey { get; }

        KeyPair(ECDiffieHellman key)
        {
            _key = key;
            PublicKey = Raw(key.ExportParameters(false));
        }

        public static KeyPair Create() => new(ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256));

        public static KeyPair FromPrivateKey(byte[] d) => new(ECDiffieHellman.Create(Private(d)));

        /// <summary>The 32-byte ECDH shared secret (the X coordinate).</summary>
        public byte[] SharedSecret(byte[] peerPublicKey)
        {
            try
            {
                using var peer = ECDiffieHellman.Create(Public(peerPublicKey));
                return _key.DeriveRawSecretAgreement(peer.PublicKey);
            }
            // Windows reports a point that is not on the curve as PlatformNotSupportedException.
            catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
            {
                throw new EncryptionException("station sent an invalid public key");
            }
        }

        public void Dispose() => _key.Dispose();
    }

    /// <summary>ECDSA over SHA-256(data); returns the 64-byte r‖s signature.</summary>
    public static byte[] Sign(byte[] data, byte[] privateKey)
    {
        using var key = ECDsa.Create(Private(privateKey));
        return key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    public static bool Verify(byte[] signature, byte[] data, byte[] publicKey)
    {
        try
        {
            using var key = ECDsa.Create(Public(publicKey));
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or EncryptionException)
        {
            return false;
        }
    }

    public static byte[] SigningPublicKey(byte[] privateKey)
    {
        using var key = ECDsa.Create(Private(privateKey));
        return Raw(key.ExportParameters(false));
    }
}

/// <summary>Frame and key-exchange helpers shared by <see cref="EncryptedSession"/> and the tests.</summary>
public static class EncryptedFrames
{
    /// <summary>XORed with the challenge IV to get the temporary AES key.</summary>
    public static readonly byte[] LocalAesKey = Convert.FromHexString("459FC535808941F17091E0993EE3E93D");

    /// <summary>Signs our public key during the key exchange.</summary>
    public static readonly byte[] SigningPrivateKeyL1 =
        Convert.FromHexString("4F19A16E3E87BDD9BD24D3E5495B88041511943CBC8B969ADE9641D0F56AF337");

    /// <summary>Verifies the station's public key (raw X‖Y).</summary>
    public static readonly byte[] StationPublicKeyK2 = Convert.FromHexString(
        "A73ABF5D2232C8C1C72E68304343C272495E3A8FD6F30EA96DE2F4B3CE60B251" +
        "EE21AC667CF8A71E18B46B664EAEFFE3C489F24F695B6411DB7E22CCC85A8594");

    /// <summary>Byte sum as 2 bytes, big endian.</summary>
    public static byte[] HexSum(ReadOnlySpan<byte> body)
    {
        ushort sum = 0;
        foreach (var b in body) sum = unchecked((ushort)(sum + b));
        return [(byte)(sum >> 8), (byte)sum];
    }

    /// <summary>Key-exchange message: "**" | type, length, data | checksum.</summary>
    public static byte[] KeyExchangeMessage(byte type, byte[] data)
    {
        byte[] body = [type, (byte)data.Length, .. data];
        return [0x2a, 0x2a, .. body, .. HexSum(body)];
    }

    /// <summary>Encrypts one frame. With an IV (handshake) the header is the 2-byte length;
    /// without one the IV is MD5(seed) and the 4-byte seed follows the length.</summary>
    public static byte[] Encrypt(byte[] plain, byte[] key, byte[]? iv, byte[]? seed = null)
    {
        List<byte> header = [(byte)(plain.Length >> 8), (byte)plain.Length];
        byte[] frameIv;
        if (iv is not null) frameIv = iv;
        else
        {
            seed ??= [];
            frameIv = BluettiCrypto.Md5(seed);
            header.AddRange(seed);
        }
        var padded = new byte[(plain.Length + 15) / 16 * 16];
        plain.CopyTo(padded, 0);
        return [.. header, .. BluettiCrypto.AesCbcEncrypt(key, frameIv, padded)];
    }

    public static byte[] Decrypt(byte[] frame, byte[] key, byte[]? iv)
    {
        if (frame.Length < (iv is null ? 6 : 2)) throw new EncryptionException("encrypted frame is too short");
        var length = frame[0] << 8 | frame[1];
        var frameIv = iv ?? BluettiCrypto.Md5(frame.AsSpan(2, 4));
        var cipher = frame[(iv is null ? 6 : 2)..];
        return BluettiCrypto.AesCbcDecrypt(key, frameIv, cipher)[..Math.Min(length, cipher.Length)];
    }

    /// <summary>Total length of the encrypted frame starting <paramref name="buffer"/>, or null if the header is incomplete.</summary>
    public static int? ExpectedLength(IReadOnlyList<byte> buffer, bool secure)
    {
        if (buffer.Count < 2) return null;
        var length = buffer[0] << 8 | buffer[1];
        return (secure ? 6 : 2) + (length + 15) / 16 * 16;
    }
}

public abstract record EncryptionEvent
{
    /// <summary>Bytes to write to the station.</summary>
    public sealed record Send(byte[] Bytes) : EncryptionEvent
    {
        public bool Equals(Send? other) => other is not null && Bytes.AsSpan().SequenceEqual(other.Bytes);
        public override int GetHashCode() => Bytes.Length;
    }

    /// <summary>The key exchange finished; <see cref="EncryptedSession.Encrypt"/> can be used.</summary>
    public sealed record Ready : EncryptionEvent;

    /// <summary>A decrypted message from the station (a Modbus frame).</summary>
    public sealed record Message(byte[] Bytes) : EncryptionEvent
    {
        public bool Equals(Message? other) => other is not null && Bytes.AsSpan().SequenceEqual(other.Bytes);
        public override int GetHashCode() => Bytes.Length;
    }
}

/// <summary>
/// The client side of one encrypted BLE connection. Feed every notification to
/// <see cref="Receive"/>, write out <see cref="EncryptionEvent.Send"/> events, and use
/// <see cref="Encrypt"/> for requests once ready. Not thread-safe; the caller serialises.
/// </summary>
public sealed class EncryptedSession(byte[]? stationKey = null, Func<int, byte[]>? random = null) : IDisposable
{
    readonly byte[] _stationKey = stationKey ?? EncryptedFrames.StationPublicKeyK2;
    readonly Func<int, byte[]> _random = random ?? RandomNumberGenerator.GetBytes;
    byte[]? _challengeKey;
    byte[] _challengeIv = [];
    byte[] _peerKey = [];
    BluettiCrypto.KeyPair? _keyPair;
    byte[] _secureKey = [];
    readonly List<byte> _buffer = [];

    public bool IsReady { get; private set; }

    public static bool IsKeyExchange(ReadOnlySpan<byte> data) => data.Length >= 6 && data[0] == 0x2a && data[1] == 0x2a;

    /// <summary>
    /// True if <paramref name="data"/> is the station's plain challenge that starts the key
    /// exchange (<c>2a 2a 01 04</c>, 4 bytes, valid byte sum). <paramref name="afterPartialReply"/>:
    /// a plain Modbus reply is half assembled, so the data is its continuation, whose
    /// register data can start with <c>2a 2a</c>.
    /// </summary>
    public static bool IsChallenge(ReadOnlySpan<byte> data, bool afterPartialReply) =>
        !afterPartialReply && data.Length == 10 && data[0] == 0x2a && data[1] == 0x2a && data[2] == 1 && data[3] == 4
        && EncryptedFrames.HexSum(data[2..8]).AsSpan().SequenceEqual(data[8..]);

    public byte[] Encrypt(byte[] plain)
    {
        if (!IsReady) throw new EncryptionException("key exchange not finished");
        return EncryptedFrames.Encrypt(plain, _secureKey, null, _random(4));
    }

    public List<EncryptionEvent> Receive(byte[] data)
    {
        if (_buffer.Count == 0 && IsKeyExchange(data)) return PlainKeyExchange(data);
        if (_challengeKey is not { } challengeKey) return [];
        _buffer.AddRange(data);
        var events = new List<EncryptionEvent>();
        while (EncryptedFrames.ExpectedLength(_buffer, IsReady) is { } length && _buffer.Count >= length)
        {
            var frame = _buffer.GetRange(0, length).ToArray();
            _buffer.RemoveRange(0, length);
            var plain = IsReady
                ? EncryptedFrames.Decrypt(frame, _secureKey, null)
                : EncryptedFrames.Decrypt(frame, challengeKey, _challengeIv);
            if (IsKeyExchange(plain)) events.AddRange(ChannelKeyExchange(plain, challengeKey));
            else events.Add(new EncryptionEvent.Message(plain));
        }
        return events;
    }

    static (byte Type, byte[] Data) Split(byte[] message)
    {
        var body = message[2..^2];
        return (body[0], body[2..]);
    }

    List<EncryptionEvent> PlainKeyExchange(byte[] message)
    {
        var (type, data) = Split(message);
        if (type != 1) return [];
        if (IsReady) throw new EncryptionException("station restarted the key exchange");
        if (data.Length != 4) throw new EncryptionException($"unexpected challenge length {data.Length}");
        var iv = BluettiCrypto.Md5([.. data.Reverse()]);
        _challengeIv = iv;
        _challengeKey = [.. iv.Zip(EncryptedFrames.LocalAesKey, (a, b) => (byte)(a ^ b))];
        return [new EncryptionEvent.Send(EncryptedFrames.KeyExchangeMessage(2, iv[8..12]))];
    }

    List<EncryptionEvent> ChannelKeyExchange(byte[] message, byte[] challengeKey)
    {
        var (type, data) = Split(message);
        switch (type)
        {
            case 4:
            {
                if (data.Length != 128) throw new EncryptionException($"unexpected station key length {data.Length}");
                var key = data[..64];
                if (!BluettiCrypto.Verify(data[64..], [.. key, .. _challengeIv], _stationKey))
                    throw new EncryptionException("station key signature is invalid");
                _peerKey = key;
                _keyPair?.Dispose();
                _keyPair = BluettiCrypto.KeyPair.Create();
                var signature = BluettiCrypto.Sign([.. _keyPair.PublicKey, .. _challengeIv], EncryptedFrames.SigningPrivateKeyL1);
                var reply = EncryptedFrames.KeyExchangeMessage(5, [.. _keyPair.PublicKey, .. signature]);
                return [new EncryptionEvent.Send(EncryptedFrames.Encrypt(reply, challengeKey, _challengeIv))];
            }
            case 6:
            {
                if (data is not [0])
                    throw new EncryptionException($"station did not accept the key (code {(data.Length > 0 ? data[0].ToString() : "none")})");
                if (_keyPair is null) throw new EncryptionException("station accepted a key that was never sent");
                _secureKey = _keyPair.SharedSecret(_peerKey);
                IsReady = true;
                return [new EncryptionEvent.Ready()];
            }
            default:
                throw new EncryptionException("station restarted the key exchange");
        }
    }

    public void Dispose() => _keyPair?.Dispose();
}
