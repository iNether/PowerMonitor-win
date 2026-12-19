// SPDX-License-Identifier: GPL-2.0-or-later
// The inverter's efficiency, worked out from the gathered history: while the battery
// runs down with nothing charging it, what went out of the outlets against what the
// battery lost (its charge drop times its capacity). Used for the time until empty in
// place of the figure in Settings when Settings says Automatic.

namespace Bluetti.Core;

/// <summary>A learned efficiency, with how much discharge it rests on.</summary>
public sealed record EfficiencyResult(int Percent, double Drop, double OutWh);

public static class EfficiencyEstimate
{
    /// <summary>The charge one stretch has to lose, in percent: below this the 1% steps decide too much.</summary>
    public const double MinStretchDrop = 10;
    /// <summary>The charge all stretches together have to lose, in percent.</summary>
    public const double MinTotalDrop = 20;
    /// <summary>Two minutes apart at most: a longer gap means the app was closed or the link was lost.</summary>
    const double MaxGap = 150;
    // Outside this the capacity or the readings are off, not the inverter.
    const double Lowest = 0.4, Highest = 1.2;

    /// <summary>
    /// The efficiency from the history's minutes (oldest first), or null while they hold less than
    /// <see cref="MinTotalDrop"/> percent of discharge in stretches of <see cref="MinStretchDrop"/> or more.
    /// </summary>
    public static EfficiencyResult? From(IReadOnlyList<HistoryPoint> minutes, double capacityWh)
    {
        if (capacityWh <= 0) return null;
        double outWh = 0, drop = 0;
        var i = 0;
        while (i < minutes.Count)
        {
            if (!Discharging(minutes[i]))
            {
                i++;
                continue;
            }
            // A stretch: discharging minutes in a row, the charge never rising.
            var start = i;
            var end = i;
            while (end + 1 < minutes.Count && Discharging(minutes[end + 1])
                && minutes[end + 1].T - minutes[end].T <= MaxGap && minutes[end + 1].Soc <= minutes[end].Soc)
                end++;
            i = end + 1;
            // From the first step down to the last, so both ends sit just after the charge
            // ticked down a percent: the 1% steps then cancel out instead of adding up.
            int first = -1, last = -1;
            for (var k = start + 1; k <= end; k++)
                if (minutes[k].Soc < minutes[k - 1].Soc)
                {
                    if (first < 0) first = k;
                    last = k;
                }
            if (first < 0 || minutes[first].Soc - minutes[last].Soc < MinStretchDrop) continue;
            for (var k = first + 1; k <= last; k++)
                outWh += minutes[k].Output * (minutes[k].T - minutes[k - 1].T) / 3600;
            drop += minutes[first].Soc - minutes[last].Soc;
        }
        if (drop < MinTotalDrop) return null;
        var efficiency = outWh / (drop / 100 * capacityWh);
        if (efficiency is < Lowest or > Highest) return null;
        var percent = (int)Math.Round(Math.Clamp(efficiency * 100, AppSettings.MinEfficiency, AppSettings.MaxEfficiency));
        return new EfficiencyResult(percent, drop, outWh);
    }

    // Power going out and nothing coming in: the battery alone feeds the outlets.
    static bool Discharging(HistoryPoint p) => p.Input <= PowerAverage.IdleWatts && p.Output > PowerAverage.IdleWatts;
}
