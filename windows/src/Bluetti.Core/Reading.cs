// SPDX-License-Identifier: GPL-2.0-or-later
// Power station state built from parsed register values.
// Translated from Sources/BluettiCore/Station.swift (formatting and
// translations come with the UI in a later milestone).

namespace Bluetti.Core;

public abstract record Eta
{
    public sealed record ToFull(int Minutes) : Eta;
    public sealed record ToEmpty(int Minutes) : Eta;
    public sealed record Charged : Eta;
}

public sealed record Reading
{
    /// <summary>Usable battery capacity in Wh, for the rough time-to-full/empty estimate.</summary>
    public static readonly IReadOnlyDictionary<string, double> CapacityWh = new Dictionary<string, double>
    {
        ["AC2A"] = 204, ["AC60"] = 403, ["AC60P"] = 504, ["AC70"] = 768, ["AC70P"] = 864, ["AC180"] = 1152,
        ["AC180P"] = 1440, ["AC200L"] = 2048, ["AC200M"] = 2048, ["AC200PL"] = 2048, ["AC300"] = 3072,
        ["AC500"] = 5120, ["EB3A"] = 268, ["EP500"] = 5100, ["EP500P"] = 5100, ["PR200V2"] = 2073.6,
        ["E200V2"] = 2073.6, ["Elite 200 V2"] = 2073.6,
    };

    /// <summary>
    /// The AC300 and AC500 hold no battery of their own; each B300 or B300S pack adds
    /// 3072 Wh. The stations do not report how many are attached (the AC500's
    /// d_num_battery_packs always reads 6, in every app), so the count comes from the user
    /// and defaults to one. The table above keeps the Mac app's values for the rest.
    /// </summary>
    public static readonly IReadOnlySet<string> PackModels = new HashSet<string> { "AC300", "AC500" };
    public const double PackWh = 3072;

    /// <summary>Usable capacity in Wh: the size set in Settings (Custom), else <see cref="AutoCapacityWh"/>.</summary>
    public double? CapacityWhNow =>
        CustomCapacityWh is > 0 ? CustomCapacityWh
        : AutoCapacityWh;

    /// <summary>
    /// Usable capacity in Wh without a size typed in Settings: the usual size of the model picked
    /// in Settings, else what the station reports, else the usual size of the detected model.
    /// </summary>
    public double? AutoCapacityWh =>
        ChosenModel is { } chosen ? TableCapacityWh(chosen, Packs)
        : ReportedCapacityWh is > 0 ? ReportedCapacityWh
        : TableCapacityWh(Model, Packs);

    /// <summary>A model's usual size: the AC300 and AC500 by their packs, the rest from the tables.</summary>
    public static double? TableCapacityWh(string model, int? packs) =>
        PackModels.Contains(model) ? (packs is > 0 and <= 6 ? packs.Value : 1) * PackWh
        : CapacityWh.TryGetValue(model, out var cap) ? cap : Brands.Drivers.Capacity(model);

    /// <summary>Bluetti unless another brand's driver made the reading.</summary>
    public Brands.Brand Brand { get; init; } = Brands.Brand.Bluetti;
    public required string Model { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.Now;
    public double? Soc { get; init; }
    public double? AcIn { get; init; }
    /// <summary>Grid (AC input) voltage; 0 while the grid is off, null if the source does not report it.</summary>
    public double? GridVoltage { get; init; }
    /// <summary>
    /// The station is on the grid but reports 0 V for it (an AC500 over Wi-Fi does), so
    /// the grid voltage isn't shown at all, not even as "--".
    /// </summary>
    public bool GridVoltageHidden { get; init; }
    public double? DcIn { get; init; }
    public double? AcOut { get; init; }
    /// <summary>DC and USB output; null over Modbus TCP, which does not report it.</summary>
    public double? DcOut { get; init; }
    /// <summary>Battery packs attached to an AC300/AC500, as the user set it; null means one.</summary>
    public int? Packs { get; init; }
    /// <summary>
    /// The inverter's efficiency, 0 to 1, as set in Settings (0.9 by default, BLUETTI's figure
    /// for the AC500). The battery gives out more than the outlets draw, so the time until empty
    /// counts only this share of the stored energy, as BLUETTI's own runtime formula does.
    /// </summary>
    public double Efficiency { get; init; } = 1;
    public bool? AcOn { get; init; }
    public bool? DcOn { get; init; }
    /// <summary>AC output mode (Bluetooth) or inverter status (Modbus TCP).</summary>
    public string? AcMode { get; init; }
    public IReadOnlySet<Output> CanSwitch { get; init; } = new HashSet<Output>();
    /// <summary>The station's own time to full or empty, where it reports one (some other brands); it wins over the estimate.</summary>
    public Eta? ReportedEta { get; init; }

    /// <summary>
    /// A home inverter (Deye and the like), not a power station: AC in is what it buys from
    /// the grid, DC in the solar panels, AC out what the house uses.
    /// </summary>
    public bool IsInverter { get; init; }
    /// <summary>Grid power, positive while buying and negative while selling; null if not reported.</summary>
    public double? GridWatts { get; init; }
    /// <summary>Battery power, positive while charging and negative while discharging; null if not reported.</summary>
    public double? BatteryWatts { get; init; }
    /// <summary>
    /// A battery's own BMS (JBD, Daly, JK), not a power station: it reports the pack's
    /// voltage and current and has no outputs. Battery power shows as DC in or out.
    /// </summary>
    public bool IsBattery { get; init; }
    /// <summary>The battery pack's voltage, where the device reports it.</summary>
    public double? BatteryVolts { get; init; }
    /// <summary>The battery pack's current, positive while charging, where the device reports it.</summary>
    public double? BatteryAmps { get; init; }
    /// <summary>The battery's size in Wh as the device reports it; it wins over the model tables.</summary>
    public double? ReportedCapacityWh { get; init; }
    /// <summary>The battery size typed in Settings (model Custom); null otherwise.</summary>
    public double? CustomCapacityWh { get; init; }
    /// <summary>The model picked in Settings in place of the detected one, for its battery size; null: as detected.</summary>
    public string? ChosenModel { get; init; }

    public double TotalIn => (AcIn ?? 0) + (DcIn ?? 0);
    public double TotalOut => (AcOut ?? 0) + (DcOut ?? 0);

    /// <summary>
    /// Power into the battery (negative: out of it). Measured where the device reports it;
    /// otherwise input minus output, which for a power station is the same thing.
    /// </summary>
    public double Net => BatteryWatts ?? TotalIn - TotalOut;

    /// <summary>Builds a reading from parsed register values (bluetti-registers field name to value).</summary>
    public static Reading From(DeviceProfile profile, IReadOnlyDictionary<string, FieldValue?> values, DateTimeOffset? updated = null, int? packs = null)
    {
        double? Num(string n) => values.GetValueOrDefault(n)?.AsNumber;
        bool? Flag(string n) => values.GetValueOrDefault(n)?.AsFlag;
        string? Text(string n) => values.GetValueOrDefault(n)?.AsText;

        var tcp = profile.Transport == Transport.ModbusTcp;
        var acIn = tcp ? Num(AppFields.GridPower) is { } g ? Math.Max(0, g) : null : Num(AppFields.AcIn);
        var acMode = tcp ? Text(AppFields.InverterStatus) : Text(AppFields.AcMode);
        var gridVoltage = PlausibleVoltage(Num(AppFields.GridVoltage) ?? Num(AppFields.TcpGridVoltage));
        // Over Wi-Fi an AC500 answers 0 V at 50236 even while it takes power from the
        // grid: that 0 means "not reported", so the voltage is left out.
        var hidden = tcp && gridVoltage == 0 && (acIn > 0 || acMode?.StartsWith("GridConnected", StringComparison.Ordinal) == true);
        return new Reading
        {
            Model = profile.Model,
            Updated = updated ?? DateTimeOffset.Now,
            Soc = Num(AppFields.Soc),
            // Over Modbus TCP grid power is signed; the Mac app shows input only.
            AcIn = acIn,
            DcIn = tcp ? Num(AppFields.SolarIn) : Num(AppFields.DcIn),
            AcOut = Num(AppFields.AcOut),
            DcOut = tcp ? null : Num(AppFields.DcOut),
            Packs = packs,
            AcOn = Flag(AppFields.AcSwitch),
            DcOn = Flag(AppFields.DcSwitch),
            AcMode = acMode,
            GridVoltage = hidden ? null : gridVoltage,
            GridVoltageHidden = hidden,
            CanSwitch = profile.Switches.Keys.ToHashSet(),
        };
    }

    public bool? IsOn(Output output) => output == Output.Ac ? AcOn : DcOn;

    /// <summary>Rough time to full or empty from this reading alone. Ignores charge tapering.</summary>
    public Eta? Eta => ReportedEta ?? EtaFor(Net);

    /// <summary>
    /// Time to full or empty at <paramref name="netWatts"/> (input minus output), from this
    /// reading's battery level. The monitor passes the 5-minute average (<see cref="PowerAverage"/>),
    /// so the estimate does not jump with every reading.
    /// </summary>
    public Eta? EtaFor(double netWatts)
    {
        // Without measured battery power, input minus output needs both AC sides.
        if (Soc is not { } soc || CapacityWhNow is not { } cap || BatteryWatts is null && (AcIn is null || AcOut is null)) return null;
        if (soc >= 100 && TotalIn > 0) return new Eta.Charged();
        // Small differences are measurement noise or grid passthrough, where the
        // grid feeds the load and the battery is idle.
        if (netWatts > PowerAverage.IdleWatts && soc < 100)
        {
            var minutes = (100 - soc) / 100 * cap / netWatts * 60;
            return minutes > MaxEtaMinutes ? null : new Eta.ToFull((int)Math.Round(minutes, MidpointRounding.AwayFromZero));
        }
        // With nothing coming in, a small load counts too (PowerAverage.SmallLoadWatts).
        if (PowerAverage.Draining(netWatts, TotalIn) && soc > 0)
        {
            // Measured battery power already counts the inverter's losses.
            var minutes = soc / 100 * cap * (BatteryWatts is null ? Efficiency : 1) / -netWatts * 60;
            return minutes > MaxEtaMinutes ? null : new Eta.ToEmpty((int)Math.Round(minutes, MidpointRounding.AwayFromZero));
        }
        return null;
    }

    /// <summary>Longer estimates are hidden, as in the Mac app.</summary>
    public const int MaxEtaMinutes = 99 * 60;

    /// <summary>Drops values that cannot be a mains voltage (a misread register or a wrong scale).</summary>
    public static double? PlausibleVoltage(double? v) => v is { } x && x >= 0 && x <= 300 ? x : null;
}
