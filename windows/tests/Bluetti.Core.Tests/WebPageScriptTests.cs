// SPDX-License-Identifier: GPL-2.0-or-later
// The web page's script, checked by Node (on GitHub's Windows runners): a syntax error there
// leaves the phone with an empty grey page, and nothing else would catch it.
using System.Diagnostics;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class WebPageScriptTests
{
    [Fact]
    public void ThePagesScriptParses()
    {
        var html = WebPage.Html(new Dictionary<string, string> { ["extra"] = "it's </script> «x»" });
        var start = html.IndexOf("<script>", StringComparison.Ordinal) + "<script>".Length;
        var script = html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
        var node = Node();
        if (node is null)
        {
            // On GitHub's runners Node is always there; on a PC without it, only the build checks the rest.
            Assert.Null(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
            return;
        }
        var file = Path.Combine(Path.GetTempPath(), $"powermonitor-page-{Guid.NewGuid():N}.js");
        File.WriteAllText(file, script);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(node, ["--check", file]) { RedirectStandardError = true, UseShellExecute = false })!;
            var error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, error);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void TheAppsIconOpensTheProjectPage()
    {
        var html = WebPage.Html();
        Assert.Contains("<a class=\"app\" id=\"app\" href=\"https://github.com/iNether/PowerMonitor-win\" target=\"_blank\" rel=\"noopener noreferrer\"><img src=\"/icon.svg?v=" + WebPage.IconTag + "\" alt=\"\"></a>", html);
        Assert.DoesNotContain("__PROJECT__", html);
        Assert.Contains("\"github\":\"Power Monitor on GitHub\"", html);
    }

    [Fact]
    public void TheIconsAddressesChangeWithTheIcons()
    {
        // An iPhone keeps a home screen icon it has fetched: a new address makes it fetch the new one.
        Assert.Matches("^[0-9a-f]{10}$", WebPage.IconTag);
        var html = WebPage.Html();
        Assert.Contains("<link rel=\"apple-touch-icon\" href=\"/apple-touch-icon.png?v=" + WebPage.IconTag + "\">", html);
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest?v=" + WebPage.IconTag + "\">", html);
        Assert.DoesNotContain("__ICONS__", html);
        var manifest = System.Text.Encoding.UTF8.GetString(WebPage.Asset("/manifest.webmanifest")!.Value.Body);
        Assert.Contains("\"/icon-192.png?v=" + WebPage.IconTag + "\"", manifest);
        Assert.DoesNotContain("__ICONS__", manifest);
        // The address with its tag is the same icon.
        Assert.NotNull(WebPage.Asset("/apple-touch-icon.png"));
    }

    static string? Node()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "node.exe" } : ["node"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var name in names)
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, name))) return Path.Combine(dir, name);
        return null;
    }
}
