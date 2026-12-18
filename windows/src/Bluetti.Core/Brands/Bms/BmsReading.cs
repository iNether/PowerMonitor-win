// SPDX-License-Identifier: GPL-2.0-or-later
// What the battery drivers (JBD, Daly, JK) share: a battery's own BMS, not a power
// station. It knows the pack's voltage and current, the charge and the capacity in Ah,
// and nothing about AC or DC outputs. The app only reads it; there is nothing to switch.

namespace Bluetti.Core.Brands;

/// <summary>A battery's state as its BMS reports it, before it becomes a <see cref="Reading"/>.</summary>
/// <param name="Volts">Pack voltage.</param>
/// <param name="Amps">Current, positive while charging.</param>
/// <param name="Soc">Charge in percent, null if not reported.</param>
/// <param name="FullAh">The pack's capacity in Ah (full charge or nominal), null if not reported.</param>
internal sealed record BmsState(double Volts, double Amps, double? Soc, double? FullAh);

internal static class BmsReading
{
    /// <summary>The time to read again, for the BMSes that answer requests.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The battery's size in Wh: capacity in Ah times the pack voltage. Taken once per
    /// connection so the chart's top doesn't move with the voltage.
    /// </summary>
    public static double? CapacityWh(BmsState s) =>
        s.FullAh is { } ah and > 0 && s.Volts > 0 ? Math.Round(ah * s.Volts / 10) * 10 : null;

    /// <summary>
    /// Battery power goes to DC in while charging and DC out while discharging, so the
    /// strip and the chart show it as for a station; AC stays unknown ("--").
    /// </summary>
    public static Reading Make(Brand brand, string model, DateTimeOffset now, BmsState s, double? capacityWh)
    {
        var watts = s.Volts * s.Amps;
        return new Reading
        {
            Brand = brand,
            Model = model,
            Updated = now,
            IsBattery = true,
            Soc = s.Soc is { } soc ? Math.Clamp(soc, 0, 100) : null,
            BatteryWatts = watts,
            BatteryVolts = s.Volts,
            BatteryAmps = s.Amps,
            DcIn = Math.Max(0, watts),
            DcOut = Math.Max(0, -watts),
            ReportedCapacityWh = capacityWh,
        };
    }
}
