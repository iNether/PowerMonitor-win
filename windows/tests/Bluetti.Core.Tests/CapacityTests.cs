// SPDX-License-Identifier: GPL-2.0-or-later
// The battery size: what the station reports, the model's usual size, a model picked in
// Settings, or a size typed there (Custom).

using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class CapacityTests
{
    [Fact]
    public void AutodetectedTakesWhatTheStationReportsThenTheTable()
    {
        Assert.Equal(2048, new Reading { Model = "AC200M" }.CapacityWhNow);
        Assert.Equal(2 * Reading.PackWh, new Reading { Model = "AC500", Packs = 2 }.CapacityWhNow);
        Assert.Equal(5120, new Reading { Model = "Deye", ReportedCapacityWh = 5120 }.CapacityWhNow);
    }

    [Fact]
    public void APickedModelUsesItsUsualSize()
    {
        Assert.Equal(1152, new Reading { Model = "AC200M", ChosenModel = "AC180" }.CapacityWhNow);
        Assert.Equal(1152, new Reading { Model = "Deye", ReportedCapacityWh = 5120, ChosenModel = "AC180" }.CapacityWhNow);
        Assert.Equal(2 * Reading.PackWh, new Reading { Model = "AC200M", Packs = 2, ChosenModel = "AC300" }.CapacityWhNow);
    }

    [Fact]
    public void CustomGoesOverEverything()
    {
        var r = new Reading { Model = "AC500", Packs = 1, CustomCapacityWh = 2800, ChosenModel = "AC180" };
        Assert.Equal(2800, r.CapacityWhNow);
        Assert.Equal(1152, r.AutoCapacityWh);
    }

    [Fact]
    public void SettingsKeepThePickBySerialNumber()
    {
        var s = new AppSettings();
        Assert.Null(s.ModelFor("2300000000001"));
        var picked = s.WithModel("2300000000001", "AC180", null);
        Assert.Equal("AC180", picked.ModelFor("2300000000001"));
        Assert.Null(picked.CapacityFor("2300000000001"));
        Assert.Null(picked.ModelFor("2300000000002"));
        var custom = picked.WithModel("2300000000001", AppSettings.CustomModel, 2800);
        Assert.Equal(2800, custom.CapacityFor("2300000000001"));
        var back = AppSettings.FromJson(custom.ToJson())!;
        Assert.Equal(AppSettings.CustomModel, back.ModelFor("2300000000001"));
        Assert.Equal(2800, back.CapacityFor("2300000000001"));
        Assert.Null(custom.WithModel("2300000000001", null, null).ModelFor("2300000000001"));
        Assert.Null(custom.WithModel("2300000000001", AppSettings.CustomModel, 5).CapacityFor("2300000000001"));
    }

    [Fact]
    public void TheListOffersTheBrandsModels()
    {
        var bluetti = ModelCatalog.For(Brand.Bluetti);
        Assert.Contains("AC500", bluetti);
        Assert.Contains("AC180", bluetti);
        Assert.Equal(bluetti.Count, bluetti.Distinct().Count());
        Assert.DoesNotContain("AC500", ModelCatalog.For(Brand.EcoFlow));
    }
}
