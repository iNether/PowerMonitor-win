// SPDX-License-Identifier: GPL-2.0-or-later
// Deye hybrid inverters (SUN-...-SG01LP1 single-phase, SG04LP3 and SG01HP3
// three-phase), read through the Solarman Wi-Fi logger. New in the Windows port.
// Register addresses follow Deye's Modbus protocol documents as the ha-solarman
// project's deye_hybrid.yaml and deye_p3.yaml give them (Apache-2.0): every
// value here is a holding register (function 03).
//
// Signs: grid power is positive while buying from the grid; battery power is
// positive while the battery discharges. The app shows battery charging as
// positive, so it turns that one round.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Deye : IInverter
{
    public enum Family { SinglePhase, ThreePhase }

    readonly Family _family;
    readonly int _ampHours;
    double? _capacityWh;

    Deye(Family family, StationInfo station, int ampHours)
    {
        _family = family;
        Station = station;
        _ampHours = ampHours;
    }

    public StationInfo Station { get; }
    public Family Kind => _family;

    /// <summary>
    /// Device type at register 0, as Deye's documents list it; some loggers return the
    /// two bytes swapped. Null for a type this app can't read: a string inverter or a
    /// microinverter has no battery.
    /// </summary>
    public static Family? FamilyOf(ushort type) => type switch
    {
        0x0003 or 0x0300 => Family.SinglePhase,
        0x0005 or 0x0500 or 0x0006 => Family.ThreePhase,
        _ => null,
    };

    public static async Task<Deye> IdentifyAsync(IRegisterBus bus, InverterKind kind, Action<string>? log, CancellationToken ct)
    {
        var info = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 0, 0x17, ct);
        var type = info.U16(0);
        var family = kind switch
        {
            InverterKind.DeyeSinglePhase => Family.SinglePhase,
            InverterKind.DeyeThreePhase => Family.ThreePhase,
            _ => FamilyOf(type) ?? throw new ModbusException(type switch
            {
                0x0002 or 0x0200 => "this is a Deye string inverter; only hybrids with a battery are supported",
                0x0004 or 0x0400 => "this is a Deye microinverter; only hybrids with a battery are supported",
                _ => $"unknown Deye device type {type:X4}; pick the model family in Settings",
            }),
        };
        // Rated power: two registers, the low word first, in tenths of a watt.
        var at = family == Family.SinglePhase ? 0x10 : 0x14;
        var rated = (info.U16(at) | (info.U16(at + 1) << 16)) / 10.0;
        var serial = info.Ascii(3, 5);
        var capacity = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, family == Family.SinglePhase ? 204 : 102, 1, ct);
        var ah = capacity.U16(capacity.Start);
        log?.Invoke($"Deye type {type:X4}, {family}, rated {rated:0} W, battery {ah} Ah.");
        return new Deye(family, new StationInfo(ModelName(rated), serial.Length == 0 ? null : serial), ah);
    }

    /// <summary>"Deye SUN-8K", from the rated power; "Deye hybrid" if it isn't reported.</summary>
    public static string ModelName(double ratedWatts) =>
        ratedWatts is >= 500 and <= 200_000
            ? $"Deye SUN-{(ratedWatts / 1000).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}K"
            : "Deye hybrid";

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct)
    {
        var r = _family == Family.SinglePhase
            ? new Registers(await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 150, 42, ct))
            : new Registers(await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 586, 54, ct),
                await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 672, 37, ct));
        return Parse(r, DateTimeOffset.Now);
    }

    internal Reading Parse(Registers r, DateTimeOffset now)
    {
        double soc, battVolts, batteryOut, grid, load, pv, gridVolts;
        if (_family == Family.SinglePhase)
        {
            gridVolts = r.U16(150) / 10.0;
            grid = r.S16(169);
            load = r.S16(178);
            battVolts = r.U16(183) / 100.0;
            soc = r.U16(184);
            pv = r.U16(186) + r.U16(187) + r.U16(188) + r.U16(189);
            batteryOut = r.S16(190);
        }
        else
        {
            battVolts = r.U16(587) / 100.0;
            soc = r.U16(588);
            batteryOut = r.S16(590);
            gridVolts = r.U16(598) / 10.0;
            grid = r.S32(625, 690);
            // What the house uses: the inverter's output plus what the external CT sees.
            load = r.S32(636, 694) + r.S32(619, 708);
            pv = r.U16(672) + r.U16(673) + r.U16(674) + r.U16(675);
        }
        // The battery's size in Wh, once: low-voltage batteries are 51.2 V nominal.
        if (_capacityWh is null && _ampHours > 0 && battVolts > 0)
            _capacityWh = Math.Round(_ampHours * (battVolts < 80 ? 51.2 : battVolts) / 10) * 10;
        return new Reading
        {
            Brand = Brand.Deye,
            Model = Station.Model,
            Updated = now,
            IsInverter = true,
            Soc = soc is >= 0 and <= 100 ? soc : null,
            AcIn = Math.Max(0, grid),
            DcIn = pv,
            AcOut = Math.Max(0, load),
            GridWatts = grid,
            BatteryWatts = -batteryOut,
            ReportedCapacityWh = _capacityWh,
            GridVoltage = Reading.PlausibleVoltage(gridVolts),
        };
    }
}
