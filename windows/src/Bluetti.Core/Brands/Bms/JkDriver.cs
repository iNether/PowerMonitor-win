// SPDX-License-Identifier: GPL-2.0-or-later
// JK (Jikong) battery management boards with Bluetooth, the JK02 protocol. Read only.
//
// Protocol from syssi/esphome-jk-bms (components/jk_bms_ble/jk_bms_ble.cpp),
// Apache License 2.0 (protocol facts only; no code copied).
//
// GATT service FFE0 with one characteristic, FFE1, for writes and notifications.
// Requests are 20 bytes: AA 55 90 EB, command, length, a 4-byte value, zeros, and a
// last byte that is the sum of the 19 before it. Answers are 300 bytes or more,
// starting 55 AA EB 90, with the sum of the first 299 bytes at 299; byte 4 says what
// they hold (3 device info, 2 cell info). After the cell info request the board keeps
// sending cell info by itself.
//
// Firmware 11 and newer moves the cell info fields 32 bytes on (JK02_32S); older JK02
// firmware doesn't (JK02_24S). The older JK04 boards (firmware below 10) use another
// layout and are not supported.

using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Bluetti.Core.Brands;

public sealed class JkDriver : IStationDriver
{
    internal const byte CellInfo = 0x96, DeviceInfo = 0x97;
    internal const int FrameSize = 300;
    static readonly byte[] RequestPreamble = [0xAA, 0x55, 0x90, 0xEB];
    static readonly byte[] AnswerPreamble = [0x55, 0xAA, 0xEB, 0x90];

    public static DetectedStation? Detect(Advertisement ad)
    {
        if (ad.Name is not { } raw) return null;
        // "JK-B2A24S15P", "JK_B2A8S20P", "JK_PB2A16S15P" and the like.
        if (!Regex.IsMatch(raw.Trim(), @"^JK[-_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
        return new DetectedStation(Brand.Jk, "JK BMS", Info: new Dictionary<string, string> { ["name"] = raw });
    }

    public static readonly IReadOnlyList<GattLayout> Gatt = [new("FFE0", "FFE1", "FFE1")];

    public static readonly DriverInfo Info = new(Brand.Jk, Detect, new Dictionary<string, double>(), Gatt, (s, _) => new JkDriver(s));

    internal static byte[] Request(byte command)
    {
        var frame = new byte[20];
        RequestPreamble.CopyTo(frame, 0);
        frame[4] = command;
        frame[19] = Sum(frame.AsSpan(0, 19));
        return frame;
    }

    internal static byte Sum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (var b in bytes) sum += b;
        return sum;
    }

    /// <summary>The board pushes cell info several times a second; the app needs far fewer.</summary>
    internal static readonly TimeSpan ReadingInterval = TimeSpan.FromSeconds(3);
    /// <summary>Asks again when nothing has come for this long.</summary>
    internal static readonly TimeSpan Silence = TimeSpan.FromSeconds(15);

    readonly DetectedStation station;
    readonly List<byte> buffer = [];
    /// <summary>0 for JK02_24S, 32 for JK02_32S; null until the device info came.</summary>
    int? offset;
    string? model;
    DateTimeOffset lastAsked, lastHeard;
    DateTimeOffset? lastReading;
    double? capacityWh;

    public JkDriver(DetectedStation station) => this.station = station;

    public IReadOnlyList<DriverEvent> Start(DateTimeOffset now)
    {
        buffer.Clear();
        offset = null;
        model = null;
        lastReading = null;
        capacityWh = null;
        lastAsked = lastHeard = now;
        return [new DriverEvent.Ready(), new DriverEvent.Send(Request(DeviceInfo), false)];
    }

    public IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now)
    {
        var events = new List<DriverEvent>();
        // The board also sends "AT\r\n" and 20-byte acknowledgements; only bytes from an
        // answer's preamble on are kept, and a new preamble starts a new answer.
        var at = data.AsSpan().IndexOf(AnswerPreamble);
        if (at < 0)
        {
            if (buffer.Count > 0) buffer.AddRange(data);
        }
        else
        {
            if (buffer.Count > 0) buffer.AddRange(data.AsSpan(0, at).ToArray());
            Complete(events, now);
            buffer.Clear();
            buffer.AddRange(data.AsSpan(at).ToArray());
        }
        Complete(events, now);
        return events;
    }

    void Complete(List<DriverEvent> events, DateTimeOffset now)
    {
        if (buffer.Count < FrameSize) return;
        var frame = buffer.ToArray();
        buffer.Clear();
        if (Sum(frame.AsSpan(0, FrameSize - 1)) != frame[FrameSize - 1]) return;
        lastHeard = now;
        switch (frame[4])
        {
            case 0x03:
                var software = Text(frame, 30, 8);
                offset = LayoutOffset(software);
                if (offset is null)
                {
                    events.Add(new DriverEvent.Failed(Loc.T("This JK BMS uses an older protocol the app doesn't read yet.")));
                    return;
                }
                model = Text(frame, 6, 16) is { Length: > 0 } m ? m : null;
                lastAsked = now;
                events.Add(new DriverEvent.Send(Request(CellInfo), false));
                break;
            case 0x02 when offset is { } o:
                if (lastReading is { } last && now - last < ReadingInterval) return;
                if (ParseCellInfo(frame, o) is not { } state) return;
                lastReading = now;
                capacityWh ??= BmsReading.CapacityWh(state);
                events.Add(new DriverEvent.NewReading(BmsReading.Make(Brand.Jk, model ?? station.Model, now, state, capacityWh)));
                break;
        }
    }

    /// <summary>
    /// 0 for firmware 10 (JK02_24S), 32 for 11 and newer (JK02_32S), null for what the
    /// app can't read: JK04 boards (firmware below 10) or a version it can't make out.
    /// </summary>
    internal static int? LayoutOffset(string software)
    {
        var m = Regex.Match(software, @"^\D{0,2}(\d+)", RegexOptions.CultureInvariant);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var major)) return null;
        return major >= 11 ? 32 : major == 10 ? 0 : null;
    }

    /// <summary>
    /// Little-endian fields, moved on by <paramref name="o"/>: voltage at 118 (×0.001 V),
    /// current at 126 (signed, ×0.001 A, + charging), charge at 141 (%), full charge
    /// capacity at 146 (×0.001 Ah).
    /// </summary>
    internal static BmsState? ParseCellInfo(ReadOnlySpan<byte> f, int o)
    {
        if (f.Length < 150 + o) return null;
        var full = BinaryPrimitives.ReadUInt32LittleEndian(f[(146 + o)..]) * 0.001;
        return new BmsState(BinaryPrimitives.ReadUInt32LittleEndian(f[(118 + o)..]) * 0.001,
            BinaryPrimitives.ReadInt32LittleEndian(f[(126 + o)..]) * 0.001, f[141 + o], full > 0 ? full : null);
    }

    static string Text(byte[] frame, int start, int length)
    {
        var bytes = frame.AsSpan(start, length);
        var end = bytes.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }

    public IReadOnlyList<DriverEvent> Poll(DateTimeOffset now)
    {
        if (now - lastHeard < Silence || now - lastAsked < Silence) return [];
        lastAsked = now;
        return [new DriverEvent.Send(Request(offset is null ? DeviceInfo : CellInfo), false)];
    }

    public IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now) =>
        throw new DriverException(Loc.T("The app only reads batteries."));
}
