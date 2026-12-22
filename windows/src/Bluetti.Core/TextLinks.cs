// SPDX-License-Identifier: GPL-2.0-or-later
// Splits a sentence into plain text and the web addresses in it that should open when clicked.

namespace Bluetti.Core;

public static class TextLinks
{
    /// <summary>
    /// The pieces of <paramref name="text"/> in order: plain text with Url null, and each of the
    /// given <paramref name="hosts"/> where it appears, with its https address. Only those hosts
    /// become links, so a translated sentence keeps its links as long as it keeps the address.
    /// </summary>
    public static List<(string Text, string? Url)> Split(string text, params string[] hosts)
    {
        var parts = new List<(string, string?)>();
        var at = 0;
        while (at < text.Length)
        {
            var (index, host) = hosts
                .Select(h => (Index: text.IndexOf(h, at, StringComparison.OrdinalIgnoreCase), Host: h))
                .Where(x => x.Index >= 0)
                .OrderBy(x => x.Index).ThenByDescending(x => x.Host.Length)
                .FirstOrDefault((-1, ""));
            if (index < 0) break;
            if (index > at) parts.Add((text[at..index], null));
            parts.Add((text.Substring(index, host.Length), "https://" + host));
            at = index + host.Length;
        }
        if (at < text.Length) parts.Add((text[at..], null));
        return parts;
    }
}
