// SPDX-License-Identifier: GPL-2.0-or-later
// Shutting the PC down for a low battery: only when on, only while nothing charges it, once.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class AutoShutdownTests
{
    static Reading R(double soc, double acIn = 0, double acOut = 200) => new() { Model = "AC500", Soc = soc, AcIn = acIn, AcOut = acOut, Packs = 1 };

    [Fact]
    public void OffByDefaultAtTenPercent()
    {
        var s = new AppSettings();
        Assert.False(s.ShutdownOnLow);
        Assert.Equal(10, s.ShutdownPercent);
        Assert.False(new AutoShutdown(() => s).Check(R(5), connected: true));
        Assert.Equal(10, AppSettings.FromJson("""{"shutdownPercent": 0}""")!.ShutdownPercent);
    }

    [Fact]
    public void StartsOnceAtTheLevelWhileDischarging()
    {
        var s = new AppSettings { ShutdownOnLow = true };
        var d = new AutoShutdown(() => s);
        Assert.False(d.Check(R(11), true));
        Assert.False(d.Check(R(10, acIn: 500), true)); // charging from the grid
        Assert.False(d.Check(R(9), connected: false)); // no fresh reading
        Assert.True(d.Check(R(10), true));
        Assert.True(d.StillLow(R(10), true));
        Assert.False(d.StillLow(R(10, acIn: 500), true));
        // Cancelled: not again until the charge is 5 points above the level.
        Assert.False(d.Check(R(9), true));
        Assert.False(d.Check(R(14), true));
        Assert.False(d.Check(R(10), true));
        Assert.False(d.Check(R(15), true));
        Assert.True(d.Check(R(10), true));
    }

    [Fact]
    public void FollowsTheLevelInSettings()
    {
        var s = new AppSettings { ShutdownOnLow = true, ShutdownPercent = 25 };
        Assert.True(new AutoShutdown(() => s).Check(R(24), true));
    }
}
