// SPDX-License-Identifier: GPL-2.0-or-later
// Translated from Sources/BluettiCore/EcoFlowProtobuf.swift.
//
// A minimal protobuf reader and writer for EcoFlow's gen3 messages
// (DisplayPropertyUpload in, ConfigWrite / SysUTCSync out). Only top-level
// scalar fields are needed, so no protobuf package is.
//
// Field numbers come from rabits/ha-ef-ble (https://github.com/rabits/ha-ef-ble),
// proto/{pr705,pd335_sys,mr521,utc_sys}.proto, Apache License 2.0,
// Copyright (c) rabits and the ha-ef-ble contributors. Modified: hand-written codec.

namespace Bluetti.Core.Brands;

internal static class EcoFlowProtobuf
{
    /// <summary>
    /// Reads the top-level scalar fields of a message: varints as integers,
    /// 32-bit fields as floats (every 32-bit field EcoFlow sends here is a float),
    /// 64-bit fields as doubles. Nested messages and strings are skipped.
    /// Stops quietly at a truncated or malformed field and returns what it read.
    /// </summary>
    public static Dictionary<int, double> Scalars(byte[] data)
    {
        var out_ = new Dictionary<int, double>();
        var i = 0;
        while (i < data.Length)
        {
            if (Varint(data, ref i) is not { } key) break;
            var field = (int)(key >> 3);
            switch (key & 7)
            {
                case 0:
                    if (Varint(data, ref i) is not { } v) return out_;
                    // int32 negatives are sent sign-extended to 64 bits.
                    out_[field] = (long)v;
                    break;
                case 1:
                    if (i + 8 > data.Length) return out_;
                    out_[field] = BitConverter.Int64BitsToDouble(BitConverter.ToInt64(LittleEndian(data, i, 8)));
                    i += 8;
                    break;
                case 2:
                    if (Varint(data, ref i) is not { } n || n > (ulong)(data.Length - i)) return out_;
                    i += (int)n;
                    break;
                case 5:
                    if (i + 4 > data.Length) return out_;
                    out_[field] = BitConverter.Int32BitsToSingle(BitConverter.ToInt32(LittleEndian(data, i, 4)));
                    i += 4;
                    break;
                default:
                    return out_;
            }
        }
        return out_;
    }

    static byte[] LittleEndian(byte[] data, int at, int count)
    {
        var b = data[at..(at + count)];
        if (!BitConverter.IsLittleEndian) Array.Reverse(b);
        return b;
    }

    public static ulong? Varint(byte[] data, ref int i)
    {
        ulong result = 0;
        var shift = 0;
        while (i < data.Length && shift < 64)
        {
            var b = data[i];
            i++;
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        return null;
    }

    public static byte[] EncodeVarint(ulong value)
    {
        var v = value;
        var out_ = new List<byte>();
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            out_.Add(b);
        } while (v != 0);
        return [.. out_];
    }

    /// <summary>One varint field (bool, uint32...): tag, then value.</summary>
    public static byte[] Field(int number, ulong value) => [.. EncodeVarint((ulong)number << 3), .. EncodeVarint(value)];
}
