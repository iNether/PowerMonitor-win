// SPDX-License-Identifier: GPL-2.0-or-later
// The battery size: what the station reports, the table, or the size set in Settings.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class CapacityTests
{
    [Fact]
    public void AutomaticTakesWhatTheStationReportsThenTheTable()
    {
        Assert.Equal(2048, new Reading { Model = "AC200M" }.CapacityWhNow);
        Assert.Equal(2 * Reading.PackWh, new Reading { Model = "AC500", Packs = 2 }.CapacityWhNow);
        Assert.Equal(5120, new Reading { Model = "Deye", ReportedCapacityWh = 5120 }.CapacityWhNow);
    }

    [Fact]
    public void CustomGoesOverBoth()
    {
        var table = new Reading { Model = "AC500", Packs = 1, CustomCapacityWh = 2800 };
        Assert.Equal(2800, table.CapacityWhNow);
        Assert.Equal(Reading.PackWh, table.AutoCapacityWh);
        Assert.Equal(4000, new Reading { Model = "Deye", ReportedCapacityWh = 5120, CustomCapacityWh = 4000 }.CapacityWhNow);
    }

    [Fact]
    public void SettingsStartOnAutomaticAndDropOddSizes()
    {
        Assert.Null(new AppSettings().CustomCapacityWh);
        Assert.Equal(2800, AppSettings.FromJson("""{"customCapacityWh": 2800}""")!.CustomCapacityWh);
        Assert.Null(AppSettings.FromJson("""{"customCapacityWh": 5}""")!.CustomCapacityWh);
    }
}
