// SPDX-License-Identifier: GPL-2.0-or-later
// Settings' search box (1.4): a setting matches when every word typed is found in its
// texts, as shown in the language in use or in English, whatever the case and accents.

using System.Globalization;
using System.Text;

namespace Bluetti.Core;

public static class SettingsSearch
{
    /// <summary>
    /// Every word of <paramref name="query"/> is in one of <paramref name="texts"/>, or in its English.
    /// An empty query matches everything.
    /// </summary>
    public static bool Matches(string query, IEnumerable<string> texts)
    {
        var words = Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var all = new StringBuilder();
        foreach (var t in texts)
        {
            if (string.IsNullOrWhiteSpace(t)) continue;
            all.Append(Fold(t)).Append('\n');
            if (Loc.English(t) is { } english) all.Append(Fold(english)).Append('\n');
        }
        var haystack = all.ToString();
        return words.All(w => haystack.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>Lower case, without accents, and with the apostrophe Windows' keyboard types matching the one in the texts.</summary>
    public static string Fold(string text)
    {
        var decomposed = text.ToLower(CultureInfo.InvariantCulture).Replace('’', '\'').Normalize(NormalizationForm.FormD);
        var output = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) output.Append(c);
        return output.ToString().Normalize(NormalizationForm.FormC);
    }
}
