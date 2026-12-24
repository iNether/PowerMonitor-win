// SPDX-License-Identifier: GPL-2.0-or-later
// "Start with Windows": the app's entry under HKCU\...\Run, for this user only.
// It is only written when the user ticks it, or to carry it over from the old name.
// In the Store package it's the package's startup task instead (Package.appxmanifest),
// which the user can also turn off in Task Manager or Settings, Apps, Startup.

using Microsoft.Win32;

namespace PowerMonitor;

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "PowerMonitor";
    /// <summary>The entry's names in builds from before the renames, newest first.</summary>
    static readonly string[] OldNames = ["PowerStationMonitor", "ChargingStationMonitor"];

    static string Command => $"\"{Launcher ?? Environment.ProcessPath}\"";

    /// <summary>
    /// The PowerMonitor.exe one folder up, when the app runs from the download's
    /// Resource folder: that's the file the user sees, and the one an older entry names.
    /// </summary>
    static string? Launcher
    {
        get
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            if (dir is null || !string.Equals(Path.GetFileName(dir), "Resource", StringComparison.OrdinalIgnoreCase)) return null;
            var launcher = Path.Combine(Path.GetDirectoryName(dir) ?? dir, "PowerMonitor.exe");
            return File.Exists(launcher) ? launcher : null;
        }
    }

    /// <summary>The startup task's id in Package.appxmanifest.</summary>
    const string TaskId = "PowerMonitorStartup";

    static Windows.ApplicationModel.StartupTask? Task()
    {
        try
        {
            var get = System.Threading.Tasks.Task.Run(async () => await Windows.ApplicationModel.StartupTask.GetAsync(TaskId));
            return get.Wait(TimeSpan.FromSeconds(3)) ? get.Result : null;
        }
        catch (Exception e) when (e is AggregateException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return null;
        }
    }

    public static bool IsOn
    {
        get
        {
            if (Packaged.IsPackaged)
                return Task()?.State is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(Name) is string v && string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    public static void Set(bool on)
    {
        if (Packaged.IsPackaged)
        {
            // Turned off by the user in Task Manager, it can only be turned on there again.
            if (Task() is not { } task) return;
            if (!on) task.Disable();
            else _ = task.RequestEnableAsync();
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(Name, Command);
            else key.DeleteValue(Name, false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    /// <summary>
    /// Carries "Start with Windows" over from a build named Power Station Monitor or
    /// Charging Station Monitor: if such an entry is there, it is removed and this app's
    /// entry takes its place.
    /// </summary>
    public static void MoveOldEntry()
    {
        if (Packaged.IsPackaged) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            var found = false;
            foreach (var old in OldNames)
            {
                if (key.GetValue(old) is null) continue;
                key.DeleteValue(old, false);
                found = true;
            }
            if (found) key.SetValue(Name, Command);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
}
