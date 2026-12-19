// SPDX-License-Identifier: GPL-2.0-or-later

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class EfficiencyEstimateTests
{
    const double Capacity = 3072;

    /// <summary>
    /// Minutes of a battery running a steady load with nothing coming in: the charge falls by what
    /// the load took divided by the efficiency, reported in whole percent as the station does.
    /// </summary>
    static List<HistoryPoint> Discharge(double watts, double efficiency, int minutes, double startSoc = 90, double t0 = 0)
    {
        var pts = new List<HistoryPoint>();
        for (var i = 0; i < minutes; i++)
        {
            var lostWh = watts * i / 60.0 / efficiency;
            var soc = Math.Floor(startSoc - lostWh / Capacity * 100);
            pts.Add(new HistoryPoint(t0 + i * 60 + 30, 0, watts, soc));
        }
        return pts;
    }

    [Theory]
    [InlineData(0.90)]
    [InlineData(0.85)]
    [InlineData(0.80)]
    public void LearnsTheEfficiencyOfALongDischarge(double efficiency)
    {
        // 500 W for 3 hours: about 50% of a 3072 Wh battery.
        var found = EfficiencyEstimate.From(Discharge(500, efficiency, 180), Capacity);
        Assert.NotNull(found);
        Assert.InRange(found.Percent, efficiency * 100 - 1, efficiency * 100 + 1);
        Assert.True(found.Drop >= 40);
    }

    [Fact]
    public void ShortDischargesAreNotEnough()
    {
        // 500 W for 40 minutes is about 12%: one stretch, under the 20% needed in all.
        Assert.Null(EfficiencyEstimate.From(Discharge(500, 0.9, 40), Capacity));
        // Two stretches of 12%, apart, add up.
        var two = Discharge(500, 0.9, 45).Concat(Discharge(500, 0.9, 45, startSoc: 70, t0: 7200)).ToList();
        Assert.InRange(EfficiencyEstimate.From(two, Capacity)!.Percent, 88, 92);
        // Stretches under 10% each never count, however many.
        var small = Enumerable.Range(0, 6).SelectMany(k => Discharge(500, 0.9, 25, startSoc: 90 - k * 10, t0: k * 5000)).ToList();
        Assert.Null(EfficiencyEstimate.From(small, Capacity));
    }

    [Fact]
    public void ChargingOrGapsBreakAStretch()
    {
        // 500 W for 2 hours: about 36% in one stretch.
        var whole = EfficiencyEstimate.From(Discharge(500, 0.9, 120), Capacity)!;
        // Solar coming in for a minute halfway: two stretches, the minute and the steps at the ends left out.
        var charged = Discharge(500, 0.9, 120).Select((p, i) => i == 60 ? p with { Input = 400 } : p).ToList();
        var split = EfficiencyEstimate.From(charged, Capacity)!;
        Assert.True(split.Drop < whole.Drop);
        Assert.InRange(split.Percent, 87, 93);
        // The app closed for an hour halfway: the same.
        var gap = Discharge(500, 0.9, 120).Select((p, i) => i >= 60 ? p with { T = p.T + 3600 } : p).ToList();
        Assert.True(EfficiencyEstimate.From(gap, Capacity)!.Drop < whole.Drop);
        // A charge that rises mid-stretch ends it too.
        var rising = Discharge(500, 0.9, 120).Select((p, i) => i == 60 ? p with { Soc = p.Soc + 5 } : p).ToList();
        Assert.True(EfficiencyEstimate.From(rising, Capacity)!.Drop < whole.Drop);
    }

    [Fact]
    public void NonsenseIsDropped()
    {
        // A capacity far off (wrong pack count) gives an efficiency no inverter has.
        Assert.Null(EfficiencyEstimate.From(Discharge(500, 0.9, 180), Capacity * 3));
        Assert.Null(EfficiencyEstimate.From(Discharge(500, 0.9, 180), 0));
        Assert.Null(EfficiencyEstimate.From([], Capacity));
    }

    [Fact]
    public void SettingsUseTheLearnedFigureOnAutomatic()
    {
        var s = new AppSettings();
        Assert.True(s.EfficiencyIsAuto);
        Assert.Equal(90, s.EffectiveEfficiency);
        Assert.Equal(86, (s with { LearnedEfficiency = 86 }).EffectiveEfficiency);
        Assert.Equal(90, (s with { LearnedEfficiency = 86, AutoEfficiency = false }).EffectiveEfficiency);
        // An older settings file with a figure changed by hand stays on that figure.
        var old = AppSettings.FromJson("""{"inverterEfficiency": 85}""")!;
        Assert.False(old.EfficiencyIsAuto);
        Assert.Equal(85, old.EffectiveEfficiency);
        Assert.Null(AppSettings.FromJson("""{"learnedEfficiency": 140}""")!.LearnedEfficiency);
        var roundTrip = AppSettings.FromJson((s with { AutoEfficiency = true, LearnedEfficiency = 87 }).ToJson())!;
        Assert.Equal(87, roundTrip.EffectiveEfficiency);
    }
}
