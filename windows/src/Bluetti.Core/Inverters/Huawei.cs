// SPDX-License-Identifier: GPL-2.0-or-later
// Huawei SUN2000 inverters with a LUNA2000 battery, read over Modbus TCP through the
// SDongle (or the inverter's own port on newer firmware). New in the Windows port.
// Register addresses follow Huawei's "SUN2000 Modbus interface definitions", checked
// against the list in the huawei-solar-lib project (only addresses are taken from it,
// no code): holding registers (function 03), 32-bit values high word first. The SDongle's Modbus TCP access is
// off by default; it is turned on in the FusionSolar app.
//
// Signs, as the inverter sends them: meter power is positive while selling, battery
// power positive while charging. 0x7FFFFFFF (and 0xFFFF in a 16-bit register) means
// "no value".

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class Huawei : IInverter
{
    /// <summary>The SDongle drops a request sent right after connecting.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    Huawei(StationInfo station) => Station = station;

    public StationInfo Station { get; }

    public static async Task<Huawei> IdentifyAsync(IRegisterBus bus, Action<string>? log, CancellationToken ct)
    {
        var info = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 30000, 25, ct);
        var model = info.Ascii(30000, 15);
        var serial = info.Ascii(30015, 10);
        log?.Invoke($"Huawei {model}.");
        return new Huawei(new StationInfo(model.Length == 0 ? "Huawei SUN2000" : $"Huawei {model}", serial.Length == 0 ? null : serial));
    }

    public async Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct)
    {
        var inverter = await RegisterBlock.ReadAsync(bus, ModbusRtu.ReadHolding, 32064, 18, ct);
        var meter = await InverterRead.TryReadAsync(bus, ModbusRtu.ReadHolding, 37101, 14, ct);
        var battery = await InverterRead.TryReadAsync(bus, ModbusRtu.ReadHolding, 37758, 9, ct);
        return Parse(inverter, meter, battery, DateTimeOffset.Now);
    }

    static double? I32(RegisterBlock? b, int addr) => b is null || b.U32(addr) == 0x7FFFFFFF ? null : b.S32(addr);
    static double? U16(RegisterBlock? b, int addr) => b is null || b.U16(addr) == 0xFFFF ? null : b.U16(addr);

    internal Reading Parse(RegisterBlock inverter, RegisterBlock? meter, RegisterBlock? battery, DateTimeOffset now)
    {
        var output = I32(inverter, 32080);
        // No meter: the grid isn't known, and the house is taken to use what the inverter gives.
        var selling = I32(meter, 37113);
        var grid = -selling;
        var load = output - (selling ?? 0);
        var capacity = battery is null || battery.U32(37758) is 0 or 0xFFFFFFFF ? (double?)null : battery.U32(37758);
        var volts = I32(meter, 37101) is { } mv ? mv / 10 : U16(inverter, 32069) / 10;
        return InverterRead.Inverter(Brand.Huawei, Station, now) with
        {
            Soc = capacity is null ? null : U16(battery, 37760) / 10 is { } soc ? InverterRead.Percent(soc) : null,
            AcIn = grid is { } g ? Math.Max(0, g) : null,
            DcIn = I32(inverter, 32064) is { } pv ? Math.Max(0, pv) : null,
            AcOut = load is { } l ? Math.Max(0, l) : null,
            GridWatts = grid,
            BatteryWatts = capacity is null ? null : I32(battery, 37765),
            ReportedCapacityWh = capacity,
            GridVoltage = Reading.PlausibleVoltage(volts),
        };
    }
}
