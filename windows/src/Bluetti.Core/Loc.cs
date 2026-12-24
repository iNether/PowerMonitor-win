// SPDX-License-Identifier: GPL-2.0-or-later
// The app's translations. The English text is the key, as in the Mac app's
// Localizable.strings: Loc.T("Settings") gives "Параметри" in Ukrainian, and the
// English text itself when a language has no entry for it. The tables are JSON files
// in Strings/, embedded in the assembly: <lang>.json, plus <lang>.<part>.json for a
// part of the app kept in a file of its own.
//
// It starts in English, so tests see the English text; the app calls Use() at startup.

using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Bluetti.Core;

public static class Loc
{
    /// <summary>The languages the app speaks, English first; the Settings picker lists them.</summary>
    public static readonly IReadOnlyList<string> Languages = ["en", "uk", "de", "fr", "es", "it", "pl", "pt-BR", "ja", "zh-Hans"];

    /// <summary>Each language's name in itself, for the picker.</summary>
    public static readonly IReadOnlyDictionary<string, string> NativeNames = new Dictionary<string, string>
    {
        ["en"] = "English",
        ["uk"] = "Українська",
        ["de"] = "Deutsch",
        ["fr"] = "Français",
        ["es"] = "Español",
        ["it"] = "Italiano",
        ["pl"] = "Polski",
        ["pt-BR"] = "Português (Brasil)",
        ["ja"] = "日本語",
        ["zh-Hans"] = "简体中文",
    };

    const string Prefix = "Bluetti.Core.Strings.";

    static Dictionary<string, string> _table = [];
    static Dictionary<string, string>? _english;

    /// <summary>The language in use, one of <see cref="Languages"/>.</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>The culture of the language in use, for dates and day names.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    /// <summary>The text in the language in use.</summary>
    public static string T(string english) =>
        _table.TryGetValue(english, out var text) ? text : english;

    /// <summary>
    /// The English of a text shown in the language in use, or null when it isn't one of the app's texts
    /// (or the app is in English). Settings' search uses it, so English words find a setting too.
    /// </summary>
    public static string? English(string shown)
    {
        var table = _english ??= _table.GroupBy(kv => kv.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);
        return table.TryGetValue(shown, out var english) ? english : null;
    }

    /// <summary>
    /// Marks English text that's translated later, where it's shown (an error kept in
    /// English for the logs, a name in a table). Returns it unchanged.
    /// </summary>
    public static string Key(string english) => english;

    /// <summary>The text with its {0}, {1}... filled in.</summary>
    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(english), args);

    /// <summary>
    /// Switches to a language from Settings: one of <see cref="Languages"/>, or empty or
    /// null for the Windows display language. Returns the language now in use.
    /// </summary>
    public static string Use(string? setting) => Use(setting, CultureInfo.CurrentUICulture);

    public static string Use(string? setting, CultureInfo windows)
    {
        var lang = Resolve(setting, windows);
        _table = lang == "en" ? [] : Load(lang);
        _english = null;
        Current = lang;
        Culture = CultureInfo.GetCultureInfo(lang == "en" ? "en-US" : lang == "zh-Hans" ? "zh-CN" : lang);
        return lang;
    }

    /// <summary>The language to use: the one chosen, else the nearest to Windows', else English.</summary>
    public static string Resolve(string? setting, CultureInfo windows)
    {
        if (!string.IsNullOrWhiteSpace(setting) && Languages.Contains(setting)) return setting;
        for (var c = windows; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            var name = c.Name;
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return name is "zh-TW" or "zh-HK" or "zh-MO" or "zh-Hant" ? "en" : "zh-Hans";
            if (name.StartsWith("pt", StringComparison.OrdinalIgnoreCase)) return "pt-BR";
            foreach (var l in Languages)
                if (string.Equals(l, name, StringComparison.OrdinalIgnoreCase)) return l;
        }
        return "en";
    }

    /// <summary>A language's whole table, every embedded file for it merged.</summary>
    public static Dictionary<string, string> Load(string lang)
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        var asm = typeof(Loc).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal)) continue;
            var file = name[Prefix.Length..^".json".Length];
            if (file != lang && !file.StartsWith(lang + ".", StringComparison.Ordinal)) continue;
            using var stream = asm.GetManifestResourceStream(name)!;
            var entries = JsonSerializer.Deserialize(stream, LocJson.Default.DictionaryStringString) ?? [];
            foreach (var (key, value) in entries)
                if (!string.IsNullOrEmpty(value)) table[key] = value;
        }
        return table;
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
partial class LocJson : System.Text.Json.Serialization.JsonSerializerContext;
