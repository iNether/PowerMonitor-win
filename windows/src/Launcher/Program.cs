// SPDX-License-Identifier: GPL-2.0-or-later
// Starts Resource\PowerMonitor.exe, passing on any arguments, and exits.

using System.Diagnostics;
using System.Runtime.InteropServices;

static partial class Program
{
    const string Folder = "Resource";

    static int Main(string[] args)
    {
        var here = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var app = Path.Combine(here, Folder, "PowerMonitor.exe");
        if (!File.Exists(app))
        {
            Tell($"Power Monitor can't find {Path.Combine(Folder, "PowerMonitor.exe")} next to this file.\n\n" +
                 "Keep PowerMonitor.exe and the Resource folder together, as they come in the download.");
            return 1;
        }
        try
        {
            var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app)! };
            foreach (var a in args) start.ArgumentList.Add(a);
            Process.Start(start)?.Dispose();
            return 0;
        }
        catch (Exception e)
        {
            Tell($"Power Monitor couldn't start:\n\n{e.Message}");
            return 1;
        }
    }

    static void Tell(string text) => MessageBoxW(IntPtr.Zero, text, "Power Monitor", 0x10 /* MB_ICONERROR */);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
