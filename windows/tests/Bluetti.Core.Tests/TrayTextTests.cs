// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class TrayTextTests
{
    static Reading R(double? soc, double acIn, double acOut, double dcOut = 0) =>
        new() { Model = "AC500", Soc = soc, AcIn = acIn, AcOut = acOut, DcIn = 0, DcOut = dcOut };

    [Fact]
    public void IconShowsPercentChargingAndStale()
    {
        Assert.Equal(TrayIconState.Unknown, TrayText.Icon(null, false));
        Assert.Equal("?", TrayText.Icon(R(null, 0, 0), true).Text);

        var draining = TrayText.Icon(R(61.6, 0, 546), true);
        Assert.Equal(new TrayIconState(62, false, false), draining);
        Assert.Equal("62", draining.Text);

        Assert.True(TrayText.Icon(R(80, 1797, 546), true).Charging);
        Assert.False(TrayText.Icon(R(80, 40, 20), true).Charging); // within the idle threshold
        Assert.True(TrayText.Icon(R(100, 0, 0), false).Stale);
        Assert.Equal(100, TrayText.Icon(R(100.4, 0, 0), true).Percent);
    }

    [Fact]
    public void StripText()
    {
        Assert.Equal("—", TrayText.Strip(null, null));
        Assert.Equal("62% · 3:20", TrayText.Strip(R(62, 0, 546), new Eta.ToEmpty(200)));
        Assert.Equal("80% · ↑0:45", TrayText.Strip(R(80, 1797, 0), new Eta.ToFull(45)));
        Assert.Equal("100%", TrayText.Strip(R(100, 0, 0), new Eta.Charged()));
        Assert.Equal("55%", TrayText.Strip(R(55, 0, 10), null));
    }

    [Fact]
    public void TooltipLines()
    {
        Assert.Equal("Charging station\nConnecting...", TrayText.Tooltip(null, null, null));
        Assert.Equal("AC500 · 62%\nIn 0 W · Out 546 W\nEmpty in 3 h 20 min",
            TrayText.Tooltip(R(62, 0, 546), new Eta.ToEmpty(200), null));
        Assert.Equal("AC500 · 62%\nIn 0 W · Out 546 W\nNot connected",
            TrayText.Tooltip(R(62, 0, 546), new Eta.ToEmpty(200), "Not connected"));
        Assert.Equal("Charging station\nNo Bluetti station found nearby",
            TrayText.Tooltip(null, null, "No Bluetti station found nearby"));

        var longProblem = new string('x', 300);
        var text = TrayText.Tooltip(R(62, 0, 546), null, longProblem);
        Assert.Equal(TrayText.TooltipMax, text.Length);
        Assert.EndsWith("…", text);
    }

    [Fact]
    public void StationShowsItsModelUntilItIsRenamed()
    {
        Assert.Equal("AC500", new StationInfo("AC500", "2308001483712", "AC5002308001483712").DisplayName);
        Assert.Equal("AC500", new StationInfo("AC500", "2308001483712").DisplayName);
        Assert.Equal("Garage", new StationInfo("AC500", "2308001483712", "Garage").DisplayName);
    }
}
