// SPDX-License-Identifier: GPL-2.0-or-later
// The addresses in a sentence that open when clicked.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

[Collection("Language")]
public class TextLinksTests
{
    [Fact]
    public void TheGivenAddressesBecomeLinksAndTheRestStaysText()
    {
        var parts = TextLinks.Split("Make them on developer.ecoflow.com, or developer-eu.ecoflow.com in Europe.",
            "developer.ecoflow.com", "developer-eu.ecoflow.com");
        Assert.Equal(new (string, string?)[]
        {
            ("Make them on ", null),
            ("developer.ecoflow.com", "https://developer.ecoflow.com"),
            (", or ", null),
            ("developer-eu.ecoflow.com", "https://developer-eu.ecoflow.com"),
            (" in Europe.", null),
        }, parts);
    }

    [Fact]
    public void ATranslationWithoutTheAddressIsPlainText()
    {
        Assert.Equal(new (string, string?)[] { ("Nothing here", null) }, TextLinks.Split("Nothing here", "developer.ecoflow.com"));
        Assert.Equal(new (string, string?)[] { ("developer.ecoflow.com", "https://developer.ecoflow.com") }, TextLinks.Split("developer.ecoflow.com", "developer.ecoflow.com"));
    }

    [Fact]
    public void EveryLanguageKeepsTheEcoFlowAddresses()
    {
        try
        {
            foreach (var lang in Loc.Languages)
            {
                Loc.Use(lang);
                var note = Loc.T("Make the access key and secret key on EcoFlow's developer site (developer.ecoflow.com, or developer-eu.ecoflow.com in Europe), signed in with the account your station is in; EcoFlow may take a few days to approve them. Readings come every 10 seconds at most, and the outputs can't be switched this way.");
                Assert.Equal(2, TextLinks.Split(note, "developer.ecoflow.com", "developer-eu.ecoflow.com").Count(p => p.Url is not null));
            }
        }
        finally { Loc.Use("en"); }
    }
}
