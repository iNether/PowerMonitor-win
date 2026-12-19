// SPDX-License-Identifier: GPL-2.0-or-later
// Victron GX devices (Cerbo GX, Venus GX, Ekrano), read over Modbus TCP. New in the
// Windows port. Register addresses are the GX's com.victronenergy.system service as
// Victron's own CCGX-Modbus-TCP-register-list and dbus-modbustcp's attributes.csv
// give them: unit 100, holding registers (function 03). Modbus TCP is off on a new
// GX device; it is turned on in Settings, Services, Modbus TCP.
//
// Signs, as the GX sends them: grid power is positive while buying, battery power
// positive while charging. A value the GX doesn't have is refused, so each block
// that can be missing is read on its own.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Victron : IInverter
{
    /// <summary>The GX's own unit id for com.victronenergy.system.</summary>
    public const byte Unit = 100;

    Victron(StationInfo station) => Station = station;

    public StationInfo Station { get; }

    public static async Task<Victron> IdentifyAsync(IRegisterBus bus, Action<string>? log, CancellationToken ct)
    {
        var battery = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 840, 7, ct);
        var serial = (await InverterRead.TryReadAsync(bus, ModbusRtu.ReadHolding, 800, 6, ct))?.Ascii(800, 6);
        log?.Invoke($"Victron GX, battery at {battery.U16(843)}%.");
        return new Victron(new StationInfo("Victron GX", string.IsNullOrEmpty(serial) ? null : serial));
    }

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct)
    {
        var battery = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 840, 7, ct);
        var ac = await InverterRead.TryReadAsync(bus, ModbusRtu.ReadHolding, 808, 15, ct);
        var pv = await InverterRead.TryReadAsync(bus, ModbusRtu.ReadHolding, 850, 1, ct);
        return Parse(battery, ac, pv, DateTimeOffset.Now);
    }

    internal Reading Parse(RegisterBlock battery, RegisterBlock? ac, RegisterBlock? pv, DateTimeOffset now)
    {
        double? grid = ac is null ? null : ac.S16(820) + ac.S16(821) + ac.S16(822);
        double? solar = ac is null && pv is null ? null
            : (ac is null ? 0 : ac.U16(808) + ac.U16(809) + ac.U16(810) + ac.U16(811) + ac.U16(812) + ac.U16(813))
              + (pv?.U16(850) ?? 0);
        // Time to go, sent in hundreds of seconds.
        var toGo = battery.U16(846) * 100 / 60;
        var discharging = battery.U16(844) == 2;
        return InverterRead.Inverter(Brand.Victron, Station, now) with
        {
            Soc = InverterRead.Percent(battery.U16(843)),
            AcIn = grid is { } g ? Math.Max(0, g) : null,
            DcIn = solar,
            AcOut = ac is null ? null : ac.U16(817) + ac.U16(818) + ac.U16(819),
            GridWatts = grid,
            BatteryWatts = battery.S16(842),
            ReportedEta = discharging && toGo is > 0 and <= Reading.MaxEtaMinutes ? new Eta.ToEmpty(toGo) : null,
        };
    }
}
