// SPDX-License-Identifier: GPL-2.0-or-later
// Where the taskbar text strip goes, in screen pixels. Windows 11 has no API for
// putting anything on the taskbar, so this works from what can be measured: the
// taskbar's rectangle, the notification area's, and the taskbar settings.

namespace Bluetti.Core;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public static class TaskbarLayout
{
    /// <summary>
    /// The strip's left edge. Left goes at the taskbar's left end, where the weather
    /// sits when Widgets is on, and needs the taskbar icons centred (left-aligned,
    /// the Start button is there, so it goes to the right instead). Right goes just
    /// left of the notification area; when that can't be measured, a guess that
    /// leaves room for the tray icons and the clock.
    /// </summary>
    public static int X(TaskbarText place, PixelRect taskbar, PixelRect? notifyArea, bool iconsCentred, int width, double scale)
    {
        var margin = (int)Math.Round(8 * scale);
        if (place == TaskbarText.Left && iconsCentred) return taskbar.Left + margin;
        var right = notifyArea is { IsEmpty: false } n && n.Left > taskbar.Left
            ? n.Left
            : taskbar.Right - (int)Math.Round(320 * scale);
        return Math.Max(taskbar.Left + margin, right - width - margin);
    }
}
