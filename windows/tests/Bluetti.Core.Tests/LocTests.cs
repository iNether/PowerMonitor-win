// SPDX-License-Identifier: GPL-2.0-or-later
// The translations: every language has every text the app shows, with the same
// placeholders, and the app picks the right language for Windows' display language.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

// Switching the language changes it for the whole process, so these run on their own.
[CollectionDefinition("Language", DisableParallelization = true)]
public sealed class LanguageCollection;

[Collection("Language")]
public sealed partial class LocTests
{
    /// <summary>Every English text passed to Loc.T, Loc.F or Loc.Key in the app's sources.</summary>
    static SortedSet<string> SourceKeys()
    {
        var core = Path.GetDirectoryName(RepoFile("src/Bluetti.Core/Loc.cs"))!;
        var src = Path.GetDirectoryName(core)!;
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            foreach (Match m in Call().Matches(File.ReadAllText(file)))
                keys.Add(JsonSerializer.Deserialize<string>("\"" + m.Groups[1].Value + "\"")!);
        }
        return keys;
    }

    [GeneratedRegex(@"Loc\.(?:T|F|Key)\(\s*""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Call();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    static string RepoFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"{relative} not found above {AppContext.BaseDirectory}");
    }

    public static TheoryData<string> Translations()
    {
        var data = new TheoryData<string>();
        foreach (var l in Loc.Languages.Skip(1)) data.Add(l);
        return data;
    }

    /// <summary>
    /// The planned outage texts (Ukrainian build): translated to Ukrainian only, like the
    /// Mac app's outage strings; the other languages show them in English.
    /// </summary>
    static HashSet<string> UkrainianOnly()
    {
        var core = Path.GetDirectoryName(RepoFile("src/Bluetti.Core/Loc.cs"))!;
        var path = Path.Combine(core, "Strings", "uk.outages.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!.Keys.ToHashSet()
            : [];
    }

    [Fact]
    public void TheSourcesHaveTexts() => Assert.True(SourceKeys().Count > 150);

    [Theory, MemberData(nameof(Translations))]
    public void EveryTextIsTranslated(string lang)
    {
        var table = Loc.Load(lang);
        var only = lang == "uk" ? [] : UkrainianOnly();
        var missing = SourceKeys().Where(k => !table.ContainsKey(k) && !only.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"{lang} lacks: {string.Join(" | ", missing)}");
    }

    [Theory, MemberData(nameof(Translations))]
    public void NoTextIsLeftOver(string lang)
    {
        var keys = SourceKeys();
        var stale = Loc.Load(lang).Keys.Where(k => !keys.Contains(k)).ToList();
        Assert.True(stale.Count == 0, $"{lang} has texts the app no longer shows: {string.Join(" | ", stale)}");
    }

    [Theory, MemberData(nameof(Translations))]
    public void PlaceholdersMatch(string lang)
    {
        foreach (var (key, text) in Loc.Load(lang))
        {
            var want = Placeholder().Matches(key).Select(m => m.Value).ToHashSet();
            var got = Placeholder().Matches(text).Select(m => m.Value).ToHashSet();
            Assert.True(want.SetEquals(got), $"{lang}: \"{key}\" -> \"{text}\"");
        }
    }

    [Theory]
    [InlineData("", "uk-UA", "uk")]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "fr-CA", "fr")]
    [InlineData("", "pt-PT", "pt-BR")]
    [InlineData("", "pt-BR", "pt-BR")]
    [InlineData("", "zh-CN", "zh-Hans")]
    [InlineData("", "zh-SG", "zh-Hans")]
    [InlineData("", "zh-TW", "en")]
    [InlineData("", "ja-JP", "ja")]
    [InlineData("", "en-GB", "en")]
    [InlineData("", "nl-NL", "en")]
    [InlineData("pl", "uk-UA", "pl")]
    [InlineData("xx", "uk-UA", "uk")]
    public void PicksTheLanguage(string setting, string windows, string expected) =>
        Assert.Equal(expected, Loc.Resolve(setting, CultureInfo.GetCultureInfo(windows)));

    [Fact]
    public void SpeaksUkrainian()
    {
        try
        {
            Loc.Use("uk");
            Assert.Equal("uk", Loc.Current);
            Assert.Equal("3 год 20 хв", Format.Minutes(200));
            Assert.Equal("546 Вт", Format.Power(546));
            Assert.Equal("1.8 кВт", Format.Power(1800));
            Assert.Equal("Параметри", Loc.T("Settings"));
            Assert.Equal("a text with no translation", Loc.T("a text with no translation"));
        }
        finally { Loc.Use("en"); }
    }

    /// <summary>
    /// With invariant globalization the app couldn't read Windows' display language, and
    /// making any culture would throw at startup.
    /// </summary>
    [Fact]
    public void TheAppHasCultures() =>
        Assert.Contains("<InvariantGlobalization>false</InvariantGlobalization>", File.ReadAllText(RepoFile("src/PowerMonitor/PowerMonitor.csproj")));

    [Fact]
    public void OutagesInUkrainian()
    {
        try
        {
            Loc.Use("uk");
            Assert.Equal("Черга 4.2", Loc.F("Queue {0}", "4.2"));
            Assert.Equal("3 год 30 хв", OutageCard.Length(TimeSpan.FromMinutes(210)));
            Assert.Equal("Світло є", Loc.T("Power on"));
            // The outage table only adds texts; it doesn't translate a text twice.
            var main = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RepoFile("src/Bluetti.Core/Strings/uk.json")))!;
            foreach (var k in UkrainianOnly()) Assert.DoesNotContain(k, main.Keys);
            Loc.Use("de");
            Assert.Equal("Queue 4.2", Loc.F("Queue {0}", "4.2"));
        }
        finally { Loc.Use("en"); }
    }

    [Fact]
    public void EnglishIsTheKey()
    {
        Loc.Use("en");
        Assert.Equal("3 h 20 min", Format.Minutes(200));
        Assert.Equal("full in 45 min", Loc.F("full in {0}", Format.Minutes(45)));
    }
}
