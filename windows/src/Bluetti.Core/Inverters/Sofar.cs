// SPDX-License-Identifier: GPL-2.0-or-later
// Sofar hybrid inverters on the G3 protocol (HYD 3000-6000-EP, HYD-KTL-3PH and the
// ZCS Azzurro twins), read through the Solarman Wi-Fi logger. New in the Windows
// port. Register addresses follow Sofar's G3 Modbus protocol as the ha-solarman
// project's sofar_g3.yaml gives them (Apache-2.0): all holding registers (function 03).
//
// Signs, as the inverter sends them: grid power is positive while selling, battery
// power positive while charging. Powers are in tens of watts.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Sofar : IInverter
{
    Sofar(StationInfo station) => Station = station;

    public StationInfo Station { get; }

    public static async Task<Sofar> IdentifyAsync(IRegisterBus bus, Action<string>? log, CancellationToken ct)
    {
        // The battery block answers on every hybrid; a string inverter refuses it.
        var battery = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 1540, 5, ct);
        log?.Invoke($"Sofar battery at {battery.U16(1544)}%.");
        return new Sofar(new StationInfo("Sofar HYD", null));
    }

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct) =>
        Parse(new Registers(
            await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 1157, 43, ct),
            await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 1414, 4, ct),
            await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 1540, 5, ct)), DateTimeOffset.Now);

    internal Reading Parse(Registers r, DateTimeOffset now)
    {
        var grid = -r.S16(1160) * 10.0;
        var load = r.S16(1199) * 10.0;
        return InverterRead.Inverter(Brand.Sofar, Station, now) with
        {
            Soc = InverterRead.Percent(r.U16(1544)),
            AcIn = Math.Max(0, grid),
            DcIn = (r.U16(1414) + r.U16(1417)) * 10.0,
            AcOut = Math.Max(0, load),
            GridWatts = grid,
            BatteryWatts = r.S16(1542) * 10.0,
            GridVoltage = Reading.PlausibleVoltage(r.U16(1165) / 10.0),
        };
    }
}
