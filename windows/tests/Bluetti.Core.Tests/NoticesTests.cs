// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.RegularExpressions;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>
/// Every copyright line that a source file credits (code ported under MIT or Apache-2.0) is in
/// THIRD-PARTY-NOTICES.md, which ships with the app, so a new port can't leave its notice out.
/// </summary>
public class NoticesTests
{
    static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "THIRD-PARTY-NOTICES.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("THIRD-PARTY-NOTICES.md not found above the tests");
    }

    [Fact]
    public void EveryCreditedCopyrightIsInTheNotices()
    {
        var root = Root();
        var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES.md"));
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "windows", "src"), "*.cs", SearchOption.AllDirectories))
        {
            // The header comment, joined, so a credit split over two lines still reads whole.
            var header = string.Join(" ", File.ReadLines(file).TakeWhile(l => l.StartsWith("//", StringComparison.Ordinal))
                .Select(l => l.TrimStart('/').Trim()));
            foreach (Match m in Regex.Matches(header, @"Copyright (?:\(c\) )?(\d{4} )?([A-Z][\w-]*(?: [A-Z][\w-]*)*|[a-z][\w-]*\d*[\w-]*)"))
            {
                var holder = m.Groups[2].Value;
                if (!notices.Contains(holder, StringComparison.Ordinal)) missing.Add($"{Path.GetFileName(file)}: {m.Value}");
            }
        }
        Assert.True(missing.Count == 0, "Not in THIRD-PARTY-NOTICES.md: " + string.Join("; ", missing.Distinct()));
    }

    [Fact]
    public void TheNoticesHaveTheLicenceTexts()
    {
        var notices = File.ReadAllText(Path.Combine(Root(), "THIRD-PARTY-NOTICES.md"));
        Assert.Contains("Permission is hereby granted, free of charge", notices);
        Assert.Contains("Apache License", notices);
        Assert.Contains("Version 2.0, January 2004", notices);
        Assert.Contains("not affiliated with", notices);
    }
}
