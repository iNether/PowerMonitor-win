// SPDX-License-Identifier: GPL-2.0-or-later
using System.Xml.Linq;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>The Microsoft Store package's manifest (outages build): Partner Center's identity and the app's version.</summary>
public class StorePackageTests
{
    static string Windows()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("windows/Directory.Build.props not found above the tests");
    }

    static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";

    static XElement Manifest() => XElement.Load(Path.Combine(Windows(), "src", "PowerMonitor", "Store", "Package.appxmanifest"));

    [Fact]
    public void TheVersionIsTheAppsWithAFourthPartOfZero()
    {
        var props = XElement.Load(Path.Combine(Windows(), "Directory.Build.props"));
        var version = props.Descendants("Version").First().Value;
        // The Store takes only 0 as the fourth part.
        Assert.Equal(version + ".0", Manifest().Element(Foundation + "Identity")!.Attribute("Version")!.Value);
    }

    [Fact]
    public void ThePackageListsEveryLanguageOfTheApp()
    {
        // Partner Center shows the languages the manifest lists: English first, then one for each Strings/<lang>.json.
        var listed = Manifest().Element(Foundation + "Resources")!.Elements(Foundation + "Resource")
            .Select(r => r.Attribute("Language")!.Value).ToList();
        var strings = Directory.GetFiles(Path.Combine(Windows(), "src", "Bluetti.Core", "Strings"), "*.json")
            .Select(Path.GetFileNameWithoutExtension).Where(n => !n!.Contains('.')).ToList();
        Assert.Equal("en-US", listed[0]);
        Assert.Equal(strings.Count + 1, listed.Count);
        Assert.All(strings, lang => Assert.Contains(listed, l => l == lang || l.StartsWith(lang + "-", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheIdentityIsPartnerCentersOwn()
    {
        var manifest = Manifest();
        var identity = manifest.Element(Foundation + "Identity")!;
        Assert.Equal("nthr.PowerMonitor", identity.Attribute("Name")!.Value);
        Assert.Equal("CN=CF2160AA-B1F9-446F-9D33-665ED2B3C1A3", identity.Attribute("Publisher")!.Value);
        Assert.Equal("nthr", manifest.Element(Foundation + "Properties")!.Element(Foundation + "PublisherDisplayName")!.Value);
        // The name reserved in Partner Center, with no space; every display name in the package is it.
        Assert.Equal("PowerMonitor", manifest.Element(Foundation + "Properties")!.Element(Foundation + "DisplayName")!.Value);
        Assert.All(manifest.Descendants().Attributes().Where(a => a.Name.LocalName == "DisplayName"), a => Assert.Equal("PowerMonitor", a.Value));
    }

    [Fact]
    public void EveryLogoTheManifestNamesIsThere()
    {
        var images = Path.Combine(Windows(), "src", "PowerMonitor", "Store", "Images");
        var names = Manifest().DescendantsAndSelf().Attributes()
            .Where(a => a.Name.LocalName.EndsWith("Logo", StringComparison.Ordinal)).Select(a => a.Value)
            .Append(Manifest().Element(Foundation + "Properties")!.Element(Foundation + "Logo")!.Value);
        foreach (var name in names)
        {
            var stem = Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));
            Assert.True(File.Exists(Path.Combine(images, stem + ".scale-100.png")), $"No {stem}.scale-100.png");
            Assert.True(File.Exists(Path.Combine(images, stem + ".scale-200.png")), $"No {stem}.scale-200.png");
        }
    }
}
