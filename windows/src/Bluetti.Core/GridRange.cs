// SPDX-License-Identifier: GPL-2.0-or-later
// The grid voltage range the app treats as fine. Outside the yellow limits the
// voltage shows yellow, outside the red limits red.
//
// Defaults, for 230 V grids:
//   red below 176 V or above 253 V: Bluetti's AC500 user manual gives 176-253 VAC
//     as the AC input range, so outside it the station won't charge from the grid;
//   yellow below 207 V: the European supply standard EN 50160 allows 230 V ± 10 %,
//     which is 207-253 V. Its upper limit is the same as Bluetti's, so by default
//     nothing is yellow on the high side.

namespace Bluetti.Core;

public enum VoltageLevel { Normal, Warning, Danger }

public sealed record GridRange
{
    public double RedLow { get; set; } = 176;
    public double YellowLow { get; set; } = 207;
    public double YellowHigh { get; set; } = 253;
    public double RedHigh { get; set; } = 253;

    public static GridRange Default { get; } = new();

    public VoltageLevel Level(double volts) =>
        volts < RedLow || volts > RedHigh ? VoltageLevel.Danger
        : volts < YellowLow || volts > YellowHigh ? VoltageLevel.Warning
        : VoltageLevel.Normal;

    /// <summary>null if the limits make sense, otherwise what's wrong.</summary>
    public string? Check()
    {
        double[] all = [RedLow, YellowLow, YellowHigh, RedHigh];
        if (all.Any(v => double.IsNaN(v) || v < 50 || v > 400))
            return Loc.T("Grid voltage limits must be between 50 and 400 V.");
        if (RedLow > YellowLow) return Loc.T("The red lower limit can't be above the yellow lower limit.");
        if (YellowLow >= YellowHigh) return Loc.T("The yellow lower limit must be below the yellow upper limit.");
        if (YellowHigh > RedHigh) return Loc.T("The yellow upper limit can't be above the red upper limit.");
        return null;
    }
}
