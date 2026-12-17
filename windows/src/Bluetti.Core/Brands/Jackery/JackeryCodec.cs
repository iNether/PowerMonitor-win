// SPDX-License-Identifier: GPL-2.0-or-later
// Jackery Explorer BLE codec: advertisement decoding, key derivation and
// request/response framing (RC4 and AES-128-CBC variants).
// Translated from Sources/BluettiCore/JackeryCodec.swift.
//
// Ported from:
// - charlieh0tel/jackerymon (crates/jackerymon/src/advertisement.rs, frame.rs,
//   cipher.rs; docs/protocol.md), dual-licensed MIT OR Apache-2.0,
//   Copyright (c) 2026 Christopher Hoover. Used here under the MIT licence.
//   Modified: rewritten in Swift, AES variant added; then translated to C#.
// - porcupin26/private_jack (custom_components/private_jack/lib/key_derivation.py,
//   crypto.py), MIT licence, Copyright (c) 2026 Porcupin.
//
// Both MIT notices:
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System.Text;

namespace Bluetti.Core.Brands;

/// <summary>What a Jackery power station advertises (jackerymon advertisement.rs).</summary>
/// <param name="ModelCode">Product model code; picks the codec and the model name.</param>
/// <param name="Guid">Six-byte unit id; part of the derived Bluetooth key.</param>
/// <param name="Battery">Only the 14-byte encrypted variant carries it.</param>
/// <param name="BindCounter">Bind/reset counter.</param>
internal sealed record JackeryAdvertisement(string Serial, int ModelCode, byte[] Guid, int? Battery, int BindCounter)
{
    /// <summary>Manufacturer-data company-ID low byte for power stations; accessories use others.</summary>
    public const byte DeviceCategory = 2;
    public const string KeySuffix = "LYx*G!6u9#";

    /// <summary>
    /// <paramref name="manufacturerData"/> as CoreBluetooth gives it: company ID little-endian first.
    /// The ID's low byte is the category, its high byte the serial's first character.
    /// </summary>
    public static JackeryAdvertisement? Decode(byte[] manufacturerData, byte[] serviceData)
    {
        if (manufacturerData.Length < 2 || manufacturerData[0] != DeviceCategory) return null;
        var serialBytes = manufacturerData[1..];
        // Serials are decimal digits; jackerymon requires at least 8.
        if (serialBytes.Length < 8 || !serialBytes.All(b => b is >= 0x30 and <= 0x39)) return null;
        var serial = Encoding.ASCII.GetString(serialBytes);

        byte[] plain;
        switch (serviceData.Length)
        {
            case 14: plain = JackeryCodec.Rc4(serviceData, AdvertisementKey(serial)); break;
            case 13: plain = serviceData; break; // older units send it in the clear, without battery
            default: return null;
        }
        var check = plain[..^2];
        if (!JackeryCodec.Crc(check).AsSpan().SequenceEqual(plain.AsSpan(plain.Length - 2))) return null;
        var mask = check[^1];
        var body = check[..^1].Select(b => (byte)(b ^ mask)).ToArray();
        // model (BE16), GUID (6), [battery (1)], bind counter (BE16)
        return new JackeryAdvertisement(
            serial,
            body[0] << 8 | body[1],
            body[2..8],
            serviceData.Length == 14 ? body[8] : null,
            body[^2] << 8 | body[^1]);
    }

    /// <summary>RC4 key of the 14-byte service data: SN[:3] + SN[-5:] + fixed suffix.</summary>
    public static byte[] AdvertisementKey(string serial) =>
        Encoding.UTF8.GetBytes(serial[..Math.Min(3, serial.Length)] + serial[Math.Max(0, serial.Length - 5)..] + KeySuffix);

    public bool Equals(JackeryAdvertisement? other) =>
        other is not null && Serial == other.Serial && ModelCode == other.ModelCode && Guid.AsSpan().SequenceEqual(other.Guid)
        && Battery == other.Battery && BindCounter == other.BindCounter;

    public override int GetHashCode() => HashCode.Combine(Serial, ModelCode, Battery, BindCounter);
}

/// <summary>Which packet cipher a model uses.</summary>
internal enum JackeryCipher
{
    /// <summary>XOR mask byte + CRC, then RC4 (most portables).</summary>
    Rc4,
    /// <summary>Random suffix byte + CRC, PKCS#7, AES-128-CBC with IV = key (codes 20 and 21).</summary>
    Aes,
}

/// <summary>One decoded inner frame: <c>DF EC | flags | action | type | len | [page idx, count] | body</c>.</summary>
/// <param name="ResultCode">Low 7 bits of the flags byte; 0 is success.</param>
/// <param name="Page">1-based page index for paginated responses.</param>
/// <param name="PageCount">Page count for paginated responses.</param>
internal sealed record JackeryFrame(byte ResultCode, byte Action, byte MessageType, ushort? Page, ushort? PageCount, byte[] Body);

internal abstract record JackeryOutcome
{
    /// <summary>A whole packet decoded; it occupied <paramref name="Length"/> bytes of the buffer.</summary>
    public sealed record Frame(JackeryFrame Value, int Length) : JackeryOutcome;
    public sealed record NeedMore : JackeryOutcome;
    /// <summary>Wrong key, wrong cipher or corrupt bytes.</summary>
    public sealed record Invalid : JackeryOutcome;
}

internal static class JackeryCodec
{
    static readonly byte[] Magic = [0xdf, 0xec];
    const byte PaginatedFlag = 0x80;

    /// <summary>RC4, restarted for every packet as the Jackery app does. Any non-empty key length.</summary>
    public static byte[] Rc4(byte[] data, byte[] key)
    {
        if (key.Length == 0) throw new ArgumentException("RC4 key must not be empty", nameof(key));
        var s = new byte[256];
        for (var n = 0; n < 256; n++) s[n] = (byte)n;
        byte j = 0;
        for (var n = 0; n < 256; n++)
        {
            j = (byte)(j + s[n] + key[n % key.Length]);
            (s[n], s[j]) = (s[j], s[n]);
        }
        byte i = 0;
        j = 0;
        var output = new byte[data.Length];
        for (var n = 0; n < data.Length; n++)
        {
            i++;
            j = (byte)(j + s[i]);
            (s[i], s[j]) = (s[j], s[i]);
            output[n] = (byte)(data[n] ^ s[(byte)(s[i] + s[j])]);
        }
        return output;
    }

    /// <summary>CRC-16/MODBUS as it appears on the wire: low byte first.</summary>
    public static byte[] Crc(ReadOnlySpan<byte> bytes)
    {
        var c = Bluetti.Core.Crc.Crc16(bytes);
        return [(byte)(c & 0xff), (byte)(c >> 8)];
    }

    /// <summary>
    /// The GATT key private_jack derives from the advertisement:
    /// SN[-6:] + GUID + "6*SY1c5B9@" (the app base64-encodes it; these are the raw bytes).
    /// Works on the units private_jack was tested on; newer firmware takes a per-device
    /// key from Jackery's cloud instead.
    /// </summary>
    public static byte[] DerivedKey(string serial, byte[] guid) =>
        [.. Encoding.UTF8.GetBytes(serial[Math.Max(0, serial.Length - 6)..]), .. guid, .. "6*SY1c5B9@"u8];

    /// <summary>Inner request bytes: <c>DF EC 00 action type len body</c>.</summary>
    public static byte[] Inner(byte action, byte messageType, byte[] body) =>
        [.. Magic, 0, action, messageType, (byte)body.Length, .. body];

    /// <summary>Encrypts one request. <paramref name="random"/> is the mask (RC4) or suffix (AES) byte; must not be 0.</summary>
    public static byte[] Encode(byte action, byte messageType, byte[] body, byte[] key, JackeryCipher cipher, byte random)
    {
        var plain = Inner(action, messageType, body);
        if (cipher == JackeryCipher.Rc4)
        {
            byte[] wrapped = [.. plain.Select(b => (byte)(b ^ random)), random];
            return Rc4([.. wrapped, .. Crc(wrapped)], key);
        }
        byte[] data = [.. plain, random];
        byte[] checkedData = [.. data, .. Crc(data)];
        var pad = 16 - checkedData.Length % 16;
        byte[] padded = [.. checkedData, .. Enumerable.Repeat((byte)pad, pad)];
        var k = AesKey(key);
        return BluettiCrypto.AesCbcEncrypt(k, k, padded);
    }

    /// <summary>private_jack truncates or zero-pads the key to 16 bytes and uses it as the IV too.</summary>
    public static byte[] AesKey(byte[] key)
    {
        var k = new byte[16];
        key.AsSpan(0, Math.Min(16, key.Length)).CopyTo(k);
        return k;
    }

    /// <summary>Decodes the packet at the start of <paramref name="buffer"/> (packets start on a notification boundary).</summary>
    public static JackeryOutcome Decode(byte[] buffer, byte[] key, JackeryCipher cipher) =>
        cipher == JackeryCipher.Rc4 ? DecodeRc4(buffer, key) : DecodeAes(buffer, key);

    static int HeaderLength(byte flags) => (flags & PaginatedFlag) != 0 ? 10 : 6;

    static JackeryOutcome DecodeRc4(byte[] buffer, byte[] key)
    {
        if (buffer.Length < 6) return new JackeryOutcome.NeedMore();
        var wrapped = Rc4(buffer, key);
        // The first byte must be DF, so it reveals the mask before the trailer arrives.
        var mask = (byte)(wrapped[0] ^ Magic[0]);
        if ((wrapped[1] ^ mask) != Magic[1]) return new JackeryOutcome.Invalid();
        var flags = (byte)(wrapped[2] ^ mask);
        var length = HeaderLength(flags) + (wrapped[5] ^ mask) + 3;
        if (wrapped.Length < length) return new JackeryOutcome.NeedMore();
        var check = wrapped[..(length - 2)];
        if (check[^1] != mask || !Crc(check).AsSpan().SequenceEqual(wrapped.AsSpan(length - 2, 2)))
            return new JackeryOutcome.Invalid();
        var frame = check[..^1].Select(b => (byte)(b ^ mask)).ToArray();
        return new JackeryOutcome.Frame(Parse(frame), length);
    }

    static JackeryOutcome DecodeAes(byte[] buffer, byte[] key)
    {
        if (buffer.Length < 16) return new JackeryOutcome.NeedMore();
        var k = AesKey(key);
        var first = BluettiCrypto.AesCbcDecrypt(k, k, buffer[..16]);
        if (first[0] != Magic[0] || first[1] != Magic[1]) return new JackeryOutcome.Invalid();
        // header + body + suffix byte + CRC, then PKCS#7 always adds 1...16 bytes.
        var plainLength = HeaderLength(first[2]) + first[5] + 3;
        var length = (plainLength / 16 + 1) * 16;
        if (buffer.Length < length) return new JackeryOutcome.NeedMore();
        var plain = BluettiCrypto.AesCbcDecrypt(k, k, buffer[..length]);
        if (plain[length - 1] != length - plainLength) return new JackeryOutcome.Invalid();
        var check = plain[..(plainLength - 2)];
        if (!Crc(check).AsSpan().SequenceEqual(plain.AsSpan(plainLength - 2, 2))) return new JackeryOutcome.Invalid();
        return new JackeryOutcome.Frame(Parse(check[..^1]), length);
    }

    /// <summary><paramref name="frame"/> is the clear inner frame, from DF EC to the end of the body.</summary>
    static JackeryFrame Parse(byte[] frame)
    {
        var paginated = (frame[2] & PaginatedFlag) != 0;
        var header = HeaderLength(frame[2]);
        return new JackeryFrame(
            (byte)(frame[2] & 0x7f),
            frame[3],
            frame[4],
            paginated ? (ushort)(frame[6] << 8 | frame[7]) : null,
            paginated ? (ushort)(frame[8] << 8 | frame[9]) : null,
            frame[header..]);
    }
}
