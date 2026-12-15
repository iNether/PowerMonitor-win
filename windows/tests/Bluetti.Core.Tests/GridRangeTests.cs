// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class GridRangeTests
{
    [Theory]
    [InlineData(230, VoltageLevel.Normal)]
    [InlineData(207, VoltageLevel.Normal)]
    [InlineData(253, VoltageLevel.Normal)]
    [InlineData(206, VoltageLevel.Warning)]
    [InlineData(176, VoltageLevel.Warning)]
    [InlineData(175, VoltageLevel.Danger)]
    [InlineData(254, VoltageLevel.Danger)]
    public void DefaultsFollowBluettiAndEn50160(double volts, VoltageLevel level) =>
        Assert.Equal(level, GridRange.Default.Level(volts));

    [Fact]
    public void UserRangeAddsAHighWarning()
    {
        var r = new GridRange { YellowHigh = 245 };
        Assert.Equal(VoltageLevel.Warning, r.Level(248));
        Assert.Equal(VoltageLevel.Normal, r.Level(240));
    }

    [Fact]
    public void ChecksTheOrderOfTheLimits()
    {
        Assert.Null(GridRange.Default.Check());
        Assert.NotNull(new GridRange { RedLow = 210 }.Check());
        Assert.NotNull(new GridRange { YellowLow = 260 }.Check());
        Assert.NotNull(new GridRange { YellowHigh = 260 }.Check());
        Assert.NotNull(new GridRange { RedHigh = 500 }.Check());
    }

    [Fact]
    public void SettingsWithoutARangeGetTheDefaults()
    {
        // Settings saved by an older version lack the new fields: they keep their defaults.
        var old = AppSettings.FromJson("{\"connection\":\"Bluetooth\"}");
        Assert.Equal(3, old!.Interval);
        Assert.Equal(ModbusTcpClient.DefaultPort, old.WifiPort);
        Assert.True(old.KeepConnected);
        Assert.Equal(GridRange.Default, old.GridRange);
        Assert.True(old.TaskbarGridVoltage);
        var bad = AppSettings.FromJson("{\"gridRange\":{\"redLow\":300}}");
        Assert.Equal(GridRange.Default, bad!.GridRange);
        var mine = new AppSettings { GridRange = new GridRange { YellowHigh = 245 } };
        Assert.Equal(245, AppSettings.FromJson(mine.ToJson())!.GridRange.YellowHigh);
    }

    [Fact]
    public void StripShowsTheGridOnlyWhileChargingFromIt()
    {
        var charging = new Reading { Model = "AC500", AcIn = 1400, GridVoltage = 229.4 };
        Assert.Equal("229 V", TrayText.StripGrid(charging));
        Assert.Null(TrayText.StripGrid(charging with { AcIn = 0 }));
        Assert.Null(TrayText.StripGrid(charging with { GridVoltage = null }));
        Assert.Null(TrayText.StripGrid(null));

        var r = charging with { AcOut = 317, DcIn = 0, DcOut = 0 };
        Assert.Equal("+1.4 kW  229 V", TrayText.StripPower(r, TrayText.StripGrid(r)));
        Assert.Equal("+1.4 kW  −317 W", TrayText.StripPower(r));
    }
}
