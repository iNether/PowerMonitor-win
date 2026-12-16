// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class SettingsRulesTests
{
    [Theory]
    [InlineData("192.168.1.150")]
    [InlineData(" 192.168.1.150 ")]
    [InlineData("bluetti.local")]
    [InlineData("station")]
    [InlineData("fe80::1")]
    public void AcceptsAddressesAndNames(string host) => Assert.Null(SettingsRules.CheckHost(host));

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.300")]
    [InlineData("http://192.168.1.150")]
    [InlineData("my station")]
    public void RejectsTheRest(string host) => Assert.NotNull(SettingsRules.CheckHost(host));

    [Fact]
    public void PacksOnlyForModularStations()
    {
        Assert.True(SettingsRules.HasPacks("AC500"));
        Assert.True(SettingsRules.HasPacks("AC300"));
        Assert.False(SettingsRules.HasPacks("AC180"));
    }
}
