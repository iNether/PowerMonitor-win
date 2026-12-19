// SPDX-License-Identifier: GPL-2.0-or-later
// connection.log in the data folder: each connection attempt, step by step, and each
// error, for when the station can't be reached. Serial numbers and Bluetooth
// addresses are masked, so the file can be shared as it is. Kept under 256 KB:
// the older half moves to connection.old.log. Written only while Settings' Debug log is on.

using System.Text.RegularExpressions;
using Bluetti.Core;

namespace PowerMonitor;

static partial class ConnectionLog
{
    const long Limit = 256 * 1024;
    static readonly object Gate = new();

    public static string Path => System.IO.Path.Combine(Files.Folder, "connection.log");

    /// <summary>Settings' Debug log. Off: nothing is written here or to taskbar.log.</summary>
    public static volatile bool Enabled;

    public static void Write(string line)
    {
        if (!Enabled) return;
        try
        {
            line = Mask(line);
            lock (Gate)
            {
                var path = Path;
                if (File.Exists(path) && new FileInfo(path).Length > Limit)
                    File.Move(path, System.IO.Path.Combine(Files.Folder, "connection.old.log"), overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {line}\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never stop the app.
        }
    }

    /// <summary>Hides Bluetooth addresses (also inside device ids) and serial numbers.</summary>
    public static string Mask(string line) => Serial().Replace(Mac().Replace(line, "xx:xx:xx:xx:xx:xx"), "[serial]");

    [GeneratedRegex("(?i)[0-9a-f]{2}([:-][0-9a-f]{2}){5}")]
    private static partial Regex Mac();

    // Ten digits or more in a row: a serial number (also after the model, as in AC500 followed by digits).
    [GeneratedRegex("\\d{10,}")]
    private static partial Regex Serial();
}
