// SPDX-License-Identifier: GPL-2.0-or-later
// Daly smart BMS boards with Bluetooth (the "DL-" names). Read only.
//
// Protocol from syssi/esphome-daly-bms (components/daly_bms_ble/daly_bms_ble.cpp),
// Apache License 2.0 (protocol facts only; no code copied).
//
// GATT service FFF0, notify FFF1, write FFF2. Requests are Modbus-like:
//
//     D2 03 | start register (BE16) | register count (BE16) | CRC-16/MODBUS, low byte first
//
// and answers are D2 03 | byte count N | N bytes | CRC. Answers don't say which request
// they answer, so their length does: 62 or 80 status registers, 41 settings registers.
// The newer "P81" protocol (0x81 frames) is not supported.

using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Bluetti.Core.Brands;

public sealed class DalyDriver : IStationDriver
{
    const byte FrameStart = 0xD2, ReadFunction = 0x03;
    internal const int StatusRegisters = 62, SettingsRegisters = 41;

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.Name is not { } raw) return null;
        // "DL-40D63C214B16" and the like.
        if (!Regex.IsMatch(raw.Trim(), @"^DL-[0-9A-F]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
        return new DetectedStation(Brand.Daly, "Daly BMS", Info: new Dictionary<string, string> { ["name"] = raw });
    }

    public static readonly IReadOnlyList<GattLayout> Gatt = [new("FFF0", "FFF1", "FFF2")];

    public static readonly DriverInfo Info = new(Brand.Daly, Detect, new Dictionary<string, double>(), Gatt, (s, _) => new DalyDriver(s));

    internal static byte[] ReadRequest(ushort start, ushort count)
    {
        byte[] body = [FrameStart, ReadFunction, (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count];
        var crc = Crc.Crc16(body);
        return [.. body, (byte)crc, (byte)(crc >> 8)];
    }

    /// <summary><c>D2 03 00 00 00 3E D7 B9</c>: the 62 status registers.</summary>
    internal static readonly byte[] StatusRequest = ReadRequest(0x0000, StatusRegisters);
    /// <summary><c>D2 03 00 80 00 29</c> and CRC: the settings, for the rated capacity.</summary>
    internal static readonly byte[] SettingsRequest = ReadRequest(0x0080, SettingsRegisters);

    readonly DetectedStation station;
    readonly List<byte> buffer = [];
    DateTimeOffset? lastRequest;
    double? ratedAh;
    double? capacityWh;
    int settingsAsked;

    public DalyDriver(DetectedStation station) => this.station = station;

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        buffer.Clear();
        ratedAh = capacityWh = null;
        lastRequest = now;
        settingsAsked = 1;
        // The settings first, so the first reading already knows the capacity. The board
        // answers one request at a time, so the status follows the settings' answer.
        return [new DriverEvent.Ready(), new DriverEvent.Send(SettingsRequest, false)];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        if (data.Length >= 2 && data[0] == FrameStart && data[1] == ReadFunction) buffer.Clear();
        buffer.AddRange(data);
        if (buffer.Count > 256 || buffer[0] != FrameStart) { buffer.Clear(); return []; }
        if (buffer.Count < 3) return [];
        var length = 3 + buffer[2] + 2;
        if (buffer.Count < length) return [];
        var frame = buffer.ToArray();
        buffer.Clear();
        if (frame.Length != length || frame[1] != ReadFunction) return [];
        if (Crc.Crc16(frame.AsSpan(0, length - 2)) != (frame[^2] | frame[^1] << 8)) return [];
        if (frame[2] == SettingsRegisters * 2)
        {
            ratedAh = (frame[3] << 8 | frame[4]) * 0.1;
            lastRequest = now;
            return [new DriverEvent.Send(StatusRequest, false)];
        }
        if (frame[2] is not (StatusRegisters * 2 or 80 * 2) || ParseStatus(frame, ratedAh) is not { } state) return [];
        capacityWh ??= BmsReading.CapacityWh(state);
        return [new DriverEvent.NewReading(BmsReading.Make(Brand.Daly, station.Model, now, state, capacityWh))];
    }

    /// <summary>
    /// Offsets in the whole answer: total voltage at 83 (×0.1 V), current at 85
    /// (×0.1 A, offset by 30000, + charging), charge at 87 (×0.1 %).
    /// </summary>
    internal static BmsState? ParseStatus(ReadOnlySpan<byte> f, double? ratedAh)
    {
        if (f.Length < 105) return null;
        return new BmsState(U16(f, 83) * 0.1, (U16(f, 85) - 30000) * 0.1, U16(f, 87) * 0.1, ratedAh is > 0 ? ratedAh : null);
    }

    static int U16(ReadOnlySpan<byte> f, int i) => BinaryPrimitives.ReadUInt16BigEndian(f[i..]);

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (lastRequest is { } last && now - last < BmsReading.Interval) return [];
        lastRequest = now;
        // The settings once more if their answer was lost; then the status alone, with
        // the capacity unknown, rather than nothing at all.
        if (ratedAh is null && settingsAsked < 2)
        {
            settingsAsked++;
            return [new DriverEvent.Send(SettingsRequest, false)];
        }
        return [new DriverEvent.Send(StatusRequest, false)];
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now) =>
        throw new DriverException(Loc.T("The app only reads batteries."));
}
