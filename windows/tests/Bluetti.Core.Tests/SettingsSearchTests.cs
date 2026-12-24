// SPDX-License-Identifier: GPL-2.0-or-later
using Xunit;

namespace Bluetti.Core.Tests;

[Collection("Language")]
public class SettingsSearchTests
{
    [Fact]
    public void ASettingIsFoundInTheLanguageInUseOrInEnglish()
    {
        try
        {
            Loc.Use("uk");
            string[] shown = [Loc.T("Allow remote control"), Loc.T("Other apps")];
            Assert.NotEqual("Allow remote control", shown[0]);
            // Typed in Ukrainian, in English, or a bit of each; any case.
            Assert.True(SettingsSearch.Matches("віддалене", shown));
            Assert.True(SettingsSearch.Matches("REMOTE control", shown));
            Assert.True(SettingsSearch.Matches("remote керування", shown));
            Assert.False(SettingsSearch.Matches("bluetooth", shown));
            Assert.True(SettingsSearch.Matches("  ", shown));
        }
        finally
        {
            Loc.Use("en");
        }
    }

    [Fact]
    public void AccentsAndApostrophesDontMatter()
    {
        Assert.True(SettingsSearch.Matches("parametres", ["Paramètres"]));
        Assert.True(SettingsSearch.Matches("don't", ["Don’t ask"]));
        Assert.Equal("cafe", SettingsSearch.Fold("Café"));
    }
}
