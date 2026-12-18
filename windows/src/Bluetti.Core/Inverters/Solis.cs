// SPDX-License-Identifier: GPL-2.0-or-later
// Solis hybrid inverters (RHI-...-ES, RHI-3P), read through a Solarman-made Wi-Fi
// logger. New in the Windows port. Register addresses follow Solis's "RS485 MODBUS
// communication protocol" for hybrids, as the ha-solarman project's
// solis_hybrid.yaml (Apache-2.0) also uses them: all input registers (function 04).
//
// Signs, as the inverter sends them: meter power is positive while selling. Battery
// power comes as a size, with its direction in a register of its own.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Solis : IInverter
{
    Solis(StationInfo station) => Station = station;

    public StationInfo Station { get; }

    public static async Task<Solis> IdentifyAsync(IRegisterBus bus, Action<string>? log, CancellationToken ct)
    {
        var battery = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadInput, 33139, 1, ct);
        log?.Invoke($"Solis battery at {battery.U16(33139)}%.");
        return new Solis(new StationInfo("Solis RHI", null));
    }

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct)
    {
        var blocks = new List<RegisterBlock>
        {
            await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadInput, 33057, 2, ct),
            await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadInput, 33130, 21, ct),
        };
        // The meter's voltage, where a meter is fitted.
        if (await InverterRead.TryReadAsync(bus, ModbusRtu.ReadInput, 33251, 1, ct) is { } meter) blocks.Add(meter);
        return Parse(new Registers([.. blocks]), DateTimeOffset.Now);
    }

    internal Reading Parse(Registers r, DateTimeOffset now)
    {
        var grid = -(double)r.S32(33131, 33130);
        // 0 charging, 1 discharging.
        var battery = Math.Abs((double)r.S32(33150, 33149)) * (r.U16(33135) == 1 ? -1 : 1);
        double? volts = null;
        try { volts = r.U16(33251) / 10.0; } catch (ArgumentOutOfRangeException) { }
        return InverterRead.Inverter(Brand.Solis, Station, now) with
        {
            Soc = InverterRead.Percent(r.U16(33139)),
            AcIn = Math.Max(0, grid),
            DcIn = ((uint)r.U16(33057) << 16) | r.U16(33058),
            AcOut = r.U16(33147),
            GridWatts = grid,
            BatteryWatts = battery,
            GridVoltage = Reading.PlausibleVoltage(volts),
        };
    }
}
