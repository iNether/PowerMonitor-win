// SPDX-License-Identifier: GPL-2.0-or-later
// Small loads: with nothing coming in, anything over 5 W gets a time until empty, and a
// station that shows no load while its charge falls gets one from the fall itself.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class SmallLoadTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    static Reading R(double soc, double acIn, double acOut, double minutes = 0) =>
        new() { Model = "AC200M", Soc = soc, AcIn = acIn, AcOut = acOut, DcIn = 0, DcOut = 0, Updated = T0.AddMinutes(minutes) };

    [Fact]
    public void TwentyWattsWithNothingComingInDrains()
    {
        // 2048 Wh at 50% and 90%: 921.6 Wh over 20 W is 2765 minutes.
        var eta = Assert.IsType<Eta.ToEmpty>((R(50, 0, 20) with { Efficiency = 0.9 }).EtaFor(-20));
        Assert.Equal(2765, eta.Minutes);
        Assert.Null(R(50, 0, 4).EtaFor(-4));
    }

    [Fact]
    public void WithTheGridOnSmallDifferencesStayIdle()
    {
        // 200 W in, 220 W out: passthrough, not a drain.
        Assert.Null(R(50, 200, 220).EtaFor(-20));
        Assert.True(PowerAverage.Draining(-20, 0));
        Assert.False(PowerAverage.Draining(-20, 200));
        Assert.True(PowerAverage.Draining(-40, 200));
    }

    [Fact]
    public void NoLoadShownButTheChargeFalls()
    {
        var a = new PowerAverage();
        Assert.Null(a.Estimate(R(60, 0, 0)));
        for (var m = 0; m <= 60; m += 5) a.Add(R(60 - m / 20.0, 0, 0, m)); // 3 points an hour
        var last = R(57, 0, 0, 60);
        var eta = Assert.IsType<Eta.ToEmpty>(a.Estimate(last));
        Assert.Equal(57 * 20, eta.Minutes);
    }

    [Fact]
    public void ChargingForgetsTheFall()
    {
        var a = new PowerAverage();
        for (var m = 0; m <= 60; m += 5) a.Add(R(60 - m / 20.0, 0, 0, m));
        a.Add(R(57, 300, 0, 65));
        Assert.IsNotType<Eta.ToEmpty>(a.Estimate(R(57, 0, 0, 66)));
    }
}
