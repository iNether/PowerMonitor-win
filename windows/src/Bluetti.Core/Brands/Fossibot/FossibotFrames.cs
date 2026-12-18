// SPDX-License-Identifier: GPL-2.0-or-later
// FOSSiBOT frame reassembly and live-data decoding.
// Translated from Sources/BluettiCore/FossibotDriver.swift (FossibotFrame,
// FossibotFrameAssembler and FossibotLiveData).
//
// Ported from aogden24-byte/brightems_ble (custom_components/brightems_ble/protocol.py),
// MIT License, Copyright (c) 2026 aogden24-byte.
// Register meanings cross-checked against Ylianst/ESP-FBot (Apache-2.0; only facts were
// compared, no code was taken from it) and iamslan/ha-fossibot (MIT License, Copyright (c) 2025 iamslan).

namespace Bluetti.Core.Brands;

/// <summary>One checked Modbus frame from the station.</summary>
internal abstract record FossibotFrame
{
    /// <summary>Function code without the exception bit.</summary>
    public abstract byte Function { get; }

    /// <summary>An answer to a read of registers 0-79.</summary>
    public sealed record Registers(byte Fn, ushort[] Values) : FossibotFrame
    {
        public override byte Function => Fn;
        public bool Equals(Registers? other) => other is not null && Fn == other.Fn && Values.AsSpan().SequenceEqual(other.Values);
        public override int GetHashCode() => HashCode.Combine(Fn, Values.Length);
    }

    /// <summary>The echo of a single-register write.</summary>
    public sealed record Write(ushort Register, ushort Value) : FossibotFrame
    {
        public override byte Function => FossibotDriver.WriteSingle;
    }

    /// <summary>A Modbus exception: the station refused the request.</summary>
    public sealed record Error(byte Fn, byte Code) : FossibotFrame
    {
        public override byte Function => Fn;
    }
}

/// <summary>
/// Rebuilds frames from notifications. A 168-byte answer comes in one notification
/// with a large MTU but in several with a small one. Frames are found by their own
/// header and checked by CRC; a partial frame older than two seconds is dropped.
/// </summary>
internal sealed class FossibotFrameAssembler
{
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(2);
    readonly List<byte> _buffer = [];
    DateTimeOffset? _lastFeed;

    public IReadOnlyList<byte> Buffer => _buffer;
    public int CrcErrors { get; private set; }

    public List<FossibotFrame> Feed(byte[] data, DateTimeOffset now)
    {
        if (_lastFeed is { } last && _buffer.Count > 0 && now - last > StaleAfter) _buffer.Clear();
        _lastFeed = now;
        _buffer.AddRange(data);
        var frames = new List<FossibotFrame>();
        while (Take() is { } frame) frames.Add(frame);
        return frames;
    }

    /// <summary>Total length of the frame at the head of the buffer: 0 = not a frame, null = need more bytes.</summary>
    int? ExpectedLength()
    {
        if (_buffer.Count < 2) return null;
        var function = _buffer[1];
        switch (function)
        {
            case FossibotDriver.ReadHolding or FossibotDriver.ReadInput:
                if (_buffer.Count < 6) return null;
                var start = _buffer[2] << 8 | _buffer[3];
                var count = _buffer[4] << 8 | _buffer[5];
                // Only full reads of 0-79 are ever requested. Anything else is a false
                // header inside data, and waiting for it would stall the real frame.
                if (start != 0 || count != FossibotDriver.RegisterCount) return 0;
                return 8 + 2 * count;
            case FossibotDriver.WriteSingle:
                return 8;
            default:
                return (function & 0x80) != 0 ? 5 : 0;
        }
    }

    FossibotFrame? Take()
    {
        while (true)
        {
            var i = _buffer.IndexOf(FossibotDriver.Address);
            if (i >= 0) _buffer.RemoveRange(0, i);
            else _buffer.Clear();
            if (ExpectedLength() is not { } total) return null;
            if (total == 0)
            {
                _buffer.RemoveAt(0);
                continue;
            }
            if (_buffer.Count < total) return null;
            var raw = _buffer.GetRange(0, total).ToArray();
            var crc = Crc.Crc16(raw.AsSpan(0, total - 2));
            if (crc != (raw[total - 2] << 8 | raw[total - 1]))
            {
                CrcErrors++;
                _buffer.RemoveAt(0);
                continue;
            }
            _buffer.RemoveRange(0, total);
            return Parse(raw);
        }
    }

    internal static FossibotFrame Parse(byte[] raw)
    {
        var function = raw[1];
        if ((function & 0x80) != 0) return new FossibotFrame.Error((byte)(function & 0x7F), raw[2]);
        if (function == FossibotDriver.WriteSingle)
            return new FossibotFrame.Write((ushort)(raw[2] << 8 | raw[3]), (ushort)(raw[4] << 8 | raw[5]));
        var count = raw[4] << 8 | raw[5];
        var values = new ushort[count];
        for (var n = 0; n < count; n++) values[n] = (ushort)(raw[6 + 2 * n] << 8 | raw[7 + 2 * n]);
        return new FossibotFrame.Registers(function, values);
    }
}

/// <summary>
/// The input-register values (0-79) the menu needs, decoded as brightems_ble's
/// <c>decode_input</c> and <c>derive_flows</c> do.
/// </summary>
internal sealed class FossibotLiveData
{
    readonly ushort[] _regs;

    public FossibotLiveData(IReadOnlyList<ushort> regs)
    {
        // A short block would be a firmware oddity; pad so reads never trap.
        _regs = [.. regs, .. new ushort[Math.Max(0, FossibotDriver.RegisterCount - regs.Count)]];
    }

    double R(int i) => _regs[i];

    /// <summary>Input 41 (high word) and 42 (low word) form one 32-bit state field.</summary>
    public uint SystemState => (uint)_regs[41] << 16 | _regs[42];
    bool Bit(int n) => (SystemState >> n & 1) == 1;

    public double Soc => R(56) / 10;
    public double AcChargePower => R(3);
    public double DcInputPower => R(4);
    public double UsbCInputPower => R(5);
    public double TotalInputPower => R(6);
    /// <summary>Includes grid passthrough.</summary>
    public double AcOutputPower => R(20);
    public double TotalOutputPower => R(39);
    /// <summary>
    /// Input 21 is the grid voltage in 0.1 V, but without AC input it carries a small
    /// state code instead (15 = cold-temperature charge protection).
    /// </summary>
    public double? GridVoltage => _regs[21] >= 500 ? R(21) / 10 : null;
    public int TimeToFull => _regs[58];
    public int TimeToEmpty => _regs[59];

    public bool AcOn => Bit(27);
    /// <summary>The 12 V outputs (car socket, 5521, XT60 out).</summary>
    public bool Dc12On => Bit(26);
    public bool UsbOn => Bit(25);
    public bool GridPresent => Bit(19);

    static readonly int[] PortRegisters = [8, 9, 10, 26, 27, 28, 30, 31, 32, 34, 35, 36, 37, 38];

    /// <summary>Light plus every DC and USB port, in watts (ports are in 0.1 W).</summary>
    public double PortOutputPower
    {
        get
        {
            var ports = PortRegisters.Sum(R);
            return Math.Round((R(15) + ports / 10) * 10, MidpointRounding.AwayFromZero) / 10;
        }
    }

    /// <summary>
    /// Grid power passed straight to the AC outlets. Only exists while the grid is
    /// present; input 16 (inverter output) reads 0 on these units, so with grid the
    /// whole AC output is passthrough.
    /// </summary>
    public double BypassPower => GridPresent ? Math.Max(0, R(20) - R(16)) : 0;

    /// <summary>
    /// What the station itself says: inputs 58/59 in minutes. The idle value of 59 can
    /// be garbage (0xABF1 in a published dump), so only the direction the battery is
    /// actually going is used, and only below 99 hours.
    /// </summary>
    public Eta? Eta
    {
        get
        {
            var net = TotalInputPower - TotalOutputPower;
            if (Soc >= 100 && TotalInputPower > 0 && net >= 0) return new Eta.Charged();
            if (net > 0 && TimeToFull is >= 1 and <= 5940) return new Eta.ToFull(TimeToFull);
            if (net < 0 && TimeToEmpty is >= 1 and <= 5940) return new Eta.ToEmpty(TimeToEmpty);
            return null;
        }
    }
}
