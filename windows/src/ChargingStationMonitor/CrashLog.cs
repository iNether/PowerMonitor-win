// SPDX-License-Identifier: GPL-2.0-or-later
// Writes startup and crash errors to crash.log in the app's data folder and
// shows them in a message box, since the tray app has no window to show them in.

using System.Runtime.InteropServices;
using Bluetti.Core;

namespace ChargingStationMonitor;

static partial class CrashLog
{
    public static string Path
    {
        get
        {
            try { return System.IO.Path.Combine(Files.Folder, "crash.log"); }
            catch { return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ChargingStationMonitor-crash.log"); }
        }
    }

    /// Hooks the .NET handler for exceptions no code caught.
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Report("Unhandled error", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("Unobserved task error", e.Exception);
            e.SetObserved();
        };
    }

    /// Logs the error and tells the user where the log is.
    public static void Report(string what, Exception error)
    {
        var path = Write(what, error);
        try
        {
            MessageBoxW(IntPtr.Zero,
                $"Charging Station Monitor stopped: {error.GetType().Name}: {error.Message}\n\nThe details are in {path}",
                "Charging Station Monitor", MB_OK | MB_ICONERROR);
        }
        catch { }
    }

    public static string Write(string what, Exception error)
    {
        var path = Path;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {what}, version {typeof(CrashLog).Assembly.GetName().Version}, " +
                $"Windows {Environment.OSVersion.Version}, {RuntimeInformation.ProcessArchitecture}\n{error}\n\n");
        }
        catch { }
        return path;
    }

    const uint MB_OK = 0, MB_ICONERROR = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
