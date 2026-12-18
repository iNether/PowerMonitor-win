// SPDX-License-Identifier: GPL-2.0-or-later
// Growatt SPF off-grid inverters (SPF 3000-6000 ES and the like), read over their
// USB or RS485 port with Modbus RTU. New in the Windows port. Register addresses
// follow Growatt's "SPF5000 Modbus RTU Protocol" (v0.14): input registers
// (function 04), slave 1, 9600 baud, 8N1. Growatt's ShineWiFi stick only talks to
// Growatt's cloud, so a cable is the only local way in.
//
// Signs, as the inverter sends them: battery power is positive while discharging.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Growatt : IInverter
{
    public const byte Slave = 1;
    public const int Baud = 9600;

    Growatt(StationInfo station) => Station = station;

    public StationInfo Station { get; }

    public static async Task<Growatt> IdentifyAsync(IRegisterBus bus, Action<string>? log, CancellationToken ct)
    {
        var main = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadInput, 0, 41, ct);
        log?.Invoke($"Growatt SPF, status {main.U16(0)}, battery at {main.U16(18)}%.");
        return new Growatt(new StationInfo("Growatt SPF", null));
    }

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct)
    {
        var main = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadInput, 0, 41, ct);
        // Battery power, which older firmware may not have.
        var battery = await InverterRead.TryReadAsync(bus, ModbusRtu.ReadInput, 69, 10, ct);
        return Parse(main, battery, DateTimeOffset.Now);
    }

    internal Reading Parse(RegisterBlock main, RegisterBlock? battery, DateTimeOffset now)
    {
        double Tenths32(RegisterBlock b, int addr) => b.U32(addr) / 10.0;
        var volts = main.U16(17) / 100.0;
        var grid = Tenths32(main, 36);
        double? batteryWatts = battery is null ? null : -battery.S32(77) / 10.0;
        return InverterRead.Inverter(Brand.Growatt, Station, now) with
        {
            Soc = InverterRead.Percent(main.U16(18)),
            AcIn = grid,
            DcIn = Tenths32(main, 3) + Tenths32(main, 5),
            AcOut = Tenths32(main, 9),
            GridWatts = grid,
            BatteryWatts = batteryWatts,
            BatteryVolts = volts > 0 ? volts : null,
            BatteryAmps = batteryWatts is { } w && volts > 0 ? w / volts : null,
            GridVoltage = Reading.PlausibleVoltage(main.U16(20) / 10.0),
        };
    }
}
