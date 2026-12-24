// SPDX-License-Identifier: GPL-2.0-or-later
// The screens that have a taskbar, for the strip's screen setting (1.4). Windows puts
// the main screen's taskbar in Shell_TrayWnd and every other screen's, when "Show my
// taskbar on all displays" is on, in a Shell_SecondaryTrayWnd. A screen is known by
// its monitor's device path, which stays the same when screens are renumbered.

using System.Runtime.InteropServices;
using Bluetti.Core;
using static PowerMonitor.Native;

namespace PowerMonitor;

/// <param name="Taskbar">The taskbar's window.</param>
/// <param name="Device">Windows' name for the screen now, like \\.\DISPLAY2 (changes when screens are renumbered).</param>
/// <param name="Name">The monitor's name as Windows' Device Manager gives it, often "Generic PnP Monitor".</param>
sealed record TaskbarOnScreen(IntPtr Taskbar, ScreenTaskbar Screen, string Device, string Name, RECT Bounds);

static class Screens
{
    /// <summary>The taskbars on the screens now, the main screen's first, then left to right.</summary>
    public static List<TaskbarOnScreen> Taskbars()
    {
        var list = new List<TaskbarOnScreen>();
        if (FindWindowW("Shell_TrayWnd", null) is var main && main != IntPtr.Zero && About(main) is { } m) list.Add(m);
        var other = IntPtr.Zero;
        // At most 16, in case the list of windows changes while it's read.
        for (var i = 0; i < 16; i++)
        {
            other = FindWindowExW(IntPtr.Zero, other, "Shell_SecondaryTrayWnd", null);
            if (other == IntPtr.Zero) break;
            if (About(other) is { } s && list.All(x => x.Screen.Id != s.Screen.Id)) list.Add(s);
        }
        return [.. list.Take(1), .. list.Skip(1).OrderBy(x => x.Bounds.Left).ThenBy(x => x.Bounds.Top)];
    }

    static TaskbarOnScreen? About(IntPtr taskbar)
    {
        var monitor = MonitorFromWindow(taskbar, MONITOR_DEFAULTTONULL);
        if (monitor == IntPtr.Zero) return null;
        var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfoEx(monitor, ref info)) return null;
        var main = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
        var dd = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
        var id = EnumDisplayDevicesW(info.szDevice, 0, ref dd, EDD_GET_DEVICE_INTERFACE_NAME) && dd.DeviceID is { Length: > 0 } path
            ? path : info.szDevice;
        var name = dd.DeviceString is { Length: > 0 } n ? n : info.szDevice;
        return new TaskbarOnScreen(taskbar, new ScreenTaskbar(id, main), info.szDevice, name, info.rcMonitor);
    }

    /// <summary>
    /// The monitor's own name ("DELL U2720Q"), as Windows' display settings show it, or null where Windows
    /// doesn't say. Asked of Windows.Devices.Display, which reads it from the monitor.
    /// </summary>
    public static async Task<string?> FriendlyNameAsync(string id)
    {
        try
        {
            var monitor = await Windows.Devices.Display.DisplayMonitor.FromInterfaceIdAsync(id);
            return monitor?.DisplayName is { Length: > 0 } name ? name : null;
        }
        catch (Exception e) when (e is COMException or ArgumentException or UnauthorizedAccessException or InvalidCastException)
        {
            return null;
        }
    }
}
