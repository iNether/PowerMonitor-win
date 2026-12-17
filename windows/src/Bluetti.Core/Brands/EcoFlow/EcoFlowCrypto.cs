// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/EcoFlowCrypto.swift.
//
// EcoFlow BLE session crypto: AES-128-CBC with a fixed IV per frame, keys from
// the serial number (encrypt_type 1) or from secp160r1 ECDH plus the key table
// (encrypt_type 7), and the user-ID sign-in hash.
//
// Ported from rabits/ha-ef-ble (https://github.com/rabits/ha-ef-ble),
// custom_components/ef_ble/eflib/{encryption,connection}.py, Apache License 2.0,
// Copyright (c) rabits and the ha-ef-ble contributors. Modified: rewritten in Swift, then C#.

using System.Text;

namespace Bluetti.Core.Brands;

/// <summary>AES-128-CBC as EcoFlow uses it: every frame starts a fresh CBC with the same IV.</summary>
internal sealed record EcoFlowCipher(byte[] Key, byte[] Iv, EcoFlowCipher.PaddingKind Padding)
{
    public enum PaddingKind { Zero, Pkcs7 }

    public byte[] Encrypt(byte[] plain)
    {
        var pad = Padding == PaddingKind.Zero ? (16 - plain.Length % 16) % 16 : 16 - plain.Length % 16;
        var fill = Padding == PaddingKind.Zero ? (byte)0 : (byte)pad;
        byte[] data = [.. plain, .. Enumerable.Repeat(fill, pad)];
        return BluettiCrypto.AesCbcEncrypt(Key, Iv, data);
    }

    /// <summary>Decrypts whole blocks only (the firmware drops a trailing partial block)
    /// and strips PKCS#7 padding when it is valid; type 1 keeps the zero padding.</summary>
    public byte[] Decrypt(byte[] cipherText)
    {
        var aligned = cipherText.Length - cipherText.Length % 16;
        if (aligned == 0) return cipherText;
        var plain = BluettiCrypto.AesCbcDecrypt(Key, Iv, cipherText[..aligned]);
        if (Padding != PaddingKind.Pkcs7) return plain;
        var n = plain[^1];
        if (n < 1 || n > 16 || n > plain.Length || plain[^n..].Any(b => b != n)) return plain;
        return plain[..^n];
    }

    /// <summary>Decrypts without touching padding (type 1 frames are block-sized already).</summary>
    public byte[] DecryptRaw(byte[] cipherText) => BluettiCrypto.AesCbcDecrypt(Key, Iv, cipherText);
}

internal static class EcoFlowCrypto
{
    /// <summary>encrypt_type 1: key = MD5(SN), IV = MD5(reversed SN), zero padding.</summary>
    public static EcoFlowCipher Type1Cipher(string serial) =>
        new(BluettiCrypto.Md5(Encoding.UTF8.GetBytes(serial)),
            BluettiCrypto.Md5(Encoding.UTF8.GetBytes(new string(serial.Reverse().ToArray()))),
            EcoFlowCipher.PaddingKind.Zero);

    /// <summary>encrypt_type 7, first stage: key = shared[0..&lt;16], IV = MD5(shared) (all 20 bytes).</summary>
    public static EcoFlowCipher Type7TempCipher(byte[] sharedSecret) =>
        new(sharedSecret[..16], BluettiCrypto.Md5(sharedSecret), EcoFlowCipher.PaddingKind.Pkcs7);

    /// <summary>encrypt_type 7, session key: MD5(16 table bytes at a seed-chosen position ‖ srand).</summary>
    public static byte[] SessionKey(byte[] seed, byte[] srand)
    {
        if (seed.Length < 2 || srand.Length < 16) throw new DriverException("EcoFlow key data too short");
        var pos = seed[0] * 0x10 + (byte)(seed[1] - 1) * 0x100;
        var table = EcoFlowKeyData.Table;
        if (pos + 16 > table.Length) throw new DriverException("EcoFlow key seed out of range");
        return BluettiCrypto.Md5([.. table.AsSpan(pos, 16), .. srand.AsSpan(0, 16)]);
    }

    /// <summary>The sign-in payload: ASCII upper-case hex of MD5(userID + SN), 32 bytes.</summary>
    public static byte[] AuthPayload(string userId, string serial)
    {
        var digest = BluettiCrypto.Md5(Encoding.UTF8.GetBytes(userId + serial));
        return Encoding.ASCII.GetBytes(Convert.ToHexString(digest));
    }
}
