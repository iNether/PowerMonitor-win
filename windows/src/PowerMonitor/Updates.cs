// SPDX-License-Identifier: GPL-2.0-or-later
// Which build this is, for the update check (UpdateCheck in Bluetti.Core): the main
// build's releases are tagged win-v1.2.3, the outages build's (ukraine branch)
// win-v1.2.3-ua. The app only opens the release's page; the user downloads it.

using System.ComponentModel;
using System.Diagnostics;

namespace PowerMonitor;

static class Channel
{
    /// <summary>The end of this build's release tags.</summary>
    public const string Suffix = "-ua";

    /// <summary>This copy's version, such as 1.0.0.</summary>
    public static Version Current => typeof(Channel).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Opens a release's page in the default browser.</summary>
    public static void Open(Uri page)
    {
        // Only ever this repository's release pages (UpdateCheck builds them from the tag).
        if (page.Scheme != Uri.UriSchemeHttps || page.Host != "github.com") return;
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { CrashLog.Write("Opening the release page", e); }
    }
}
