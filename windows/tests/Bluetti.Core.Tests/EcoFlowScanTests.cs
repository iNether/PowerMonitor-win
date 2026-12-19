// SPDX-License-Identifier: GPL-2.0-or-later

using System.Text;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Xunit;

namespace Bluetti.Core.Tests;

public class EcoFlowScanTests
{
    /// <summary>EcoFlow's manufacturer record as Windows hands it over, with the company ID in front.</summary>
    static Advertisement Ad(string serial) =>
        new(ManufacturerData: [0xB5, 0xB5, 0x01, .. Encoding.ASCII.GetBytes(serial.PadRight(16, '\0'))]);

    [Fact]
    public void KnownModelsAreDetectedAndNotUnrecognised()
    {
        var ad = Ad("R331ZEB4ZE000001");
        Assert.Equal("Delta 2", Drivers.Detect(ad)?.Model);
        Assert.Null(Drivers.Unrecognised(ad));
    }

    [Fact]
    public void UnknownModelsSayWhatTheySaw()
    {
        var ad = Ad("DAEBZ5RA00000001"); // a first Delta Max: not supported
        Assert.Null(Drivers.Detect(ad));
        Assert.Equal("EcoFlow DAEB", Drivers.Unrecognised(ad));
        Assert.Null(Drivers.Unrecognised(new Advertisement(ManufacturerData: [0x4C, 0x00, 0x10, 0x05])));
        Assert.Null(Drivers.Unrecognised(new Advertisement(Name: "AC500")));
    }
}
