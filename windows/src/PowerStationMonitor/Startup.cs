// SPDX-License-Identifier: GPL-2.0-or-later
// "Start with Windows": the app's entry under HKCU\...\Run, for this user only.
// It is only written when the user ticks it, or to carry it over from the old name.

using Microsoft.Win32;

namespace PowerStationMonitor;

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "PowerStationMonitor";
    /// <summary>The entry's name in builds from before the rename.</summary>
    const string OldName = "ChargingStationMonitor";

    static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsOn
    {
        get
        {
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
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(Name, Command);
            else key.DeleteValue(Name, false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    /// <summary>
    /// Carries "Start with Windows" over from a build named Charging Station Monitor:
    /// if its entry is there, it is removed and this app's entry takes its place.
    /// </summary>
    public static void MoveOldEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(OldName) is null) return;
            key.DeleteValue(OldName, false);
            key.SetValue(Name, Command);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
}
