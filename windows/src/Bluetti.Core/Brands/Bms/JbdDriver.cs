// SPDX-License-Identifier: GPL-2.0-or-later
// JBD (Jiabaida) battery management boards, the "xiaoxiang" app's BMS. Read only.
//
// Protocol from syssi/esphome-jbd-bms (components/jbd_bms_ble/jbd_bms_ble.cpp),
// Apache License 2.0 (protocol facts only; no code copied).
//
// GATT service FF00, notify FF01, write FF02 (the service number Bluetti uses too; the
// two are told apart by name). Frames are
//
//     DD | function or status | length N | N data bytes | checksum (BE16) | 77
//
// where the checksum is 0x10000 minus the sum of the status, length and data bytes.
// Boards with a password (the 0xFF 0xAA login) are not supported.

using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Bluetti.Core.Brands;

public sealed class JbdDriver : IStationDriver
{
    const byte FrameStart = 0xDD, End = 0x77, Read = 0xA5, BasicInfo = 0x03;

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.Name is not { } raw) return null;
        var name = raw.Trim();
        // "JBD-SP04S034...", "xiaoxiang BMS", and the board names the JBD app shows.
        if (!Regex.IsMatch(name, @"^(?:JBD|xiaoxiang|(?:SP|DP|UP|AP)\d{2}S\d{3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return null;
        return new DetectedStation(Brand.Jbd, "JBD BMS", Info: new Dictionary<string, string> { ["name"] = raw });
    }

    public static readonly IReadOnlyList<GattLayout> Gatt = [new("FF00", "FF01", "FF02")];

    public static readonly DriverInfo Info = new(Brand.Jbd, Detect, new Dictionary<string, double>(), Gatt, (s, _) => new JbdDriver(s));

    /// <summary><c>DD A5 03 00 FF FD 77</c>: read the basic information.</summary>
    internal static readonly byte[] BasicInfoRequest = Frame(Read, BasicInfo, []);

    internal static byte[] Frame(byte command, byte address, byte[] data)
    {
        var sum = Checksum([address, (byte)data.Length, .. data]);
        return [FrameStart, command, address, (byte)data.Length, .. data, (byte)(sum >> 8), (byte)sum, End];
    }

    internal static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        var sum = 0;
        foreach (var b in bytes) sum += b;
        return (ushort)(0x10000 - sum);
    }

    readonly DetectedStation station;
    readonly List<byte> buffer = [];
    DateTimeOffset? lastRequest;
    double? capacityWh;

    public JbdDriver(DetectedStation station) => this.station = station;

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        buffer.Clear();
        capacityWh = null;
        lastRequest = now;
        return [new DriverEvent.Ready(), new DriverEvent.Send(BasicInfoRequest, false)];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        // A notification that starts a frame (DD, function, status 00) drops what came before.
        if (data.Length >= 3 && data[0] == FrameStart && data[2] == 0) buffer.Clear();
        buffer.AddRange(data);
        if (buffer.Count > 512) buffer.Clear();
        if (buffer.Count < 7 || buffer[0] != FrameStart) return [];
        var length = 4 + buffer[3] + 3;
        // The data may hold 0x77, so the length from the header decides where the frame ends.
        if (buffer.Count < length) return [];
        var frame = buffer.ToArray();
        buffer.Clear();
        if (frame.Length != length || frame[^1] != End) return [];
        var sum = (ushort)(frame[^3] << 8 | frame[^2]);
        if (Checksum(frame.AsSpan(2, frame[3] + 2)) != sum || frame[2] != 0 || frame[1] != BasicInfo) return [];
        if (Parse(frame.AsSpan(4, frame[3])) is not { } state) return [];
        capacityWh ??= BmsReading.CapacityWh(state);
        return [new DriverEvent.NewReading(BmsReading.Make(Brand.Jbd, station.Model, now, state, capacityWh))];
    }

    /// <summary>
    /// The basic information: total voltage (×0.01 V), current (signed, + charging),
    /// remaining and full capacity, then at 19 the charge in percent. Bit 7 of byte 20
    /// says current and capacity are in 0.1 rather than 0.01 units.
    /// </summary>
    internal static BmsState? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 22) return null;
        var scale = (d[20] & 0x80) != 0 ? 0.1 : 0.01;
        var full = BinaryPrimitives.ReadUInt16BigEndian(d[6..]) * scale;
        return new BmsState(BinaryPrimitives.ReadUInt16BigEndian(d) * 0.01, BinaryPrimitives.ReadInt16BigEndian(d[2..]) * scale,
            d[19], full > 0 ? full : null);
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (lastRequest is { } last && now - last < BmsReading.Interval) return [];
        lastRequest = now;
        return [new DriverEvent.Send(BasicInfoRequest, false)];
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now) =>
        throw new DriverException(Loc.T("The app only reads batteries."));
}
