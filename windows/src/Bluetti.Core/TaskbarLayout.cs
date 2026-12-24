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
    /// The strip's left edge. Left goes at the taskbar's left end, just past the
    /// weather when it's there, and needs the taskbar icons centred (left-aligned,
    /// the Start button is there, so it goes to the right instead). Right goes just
    /// left of the notification area, or of the weather when that sits beside the
    /// tray (left-aligned icons move it there); when the notification area can't be
    /// measured, a guess that leaves room for the tray icons and the clock.
    /// </summary>
    /// <param name="trayRoom">The room left for the tray and the clock when the notification area can't be measured,
    /// in DIPs: less on another screen's taskbar, which has only the clock.</param>
    public static int X(TaskbarText place, PixelRect taskbar, PixelRect? notifyArea, PixelRect? weather, bool iconsCentred,
        int width, double scale, double trayRoom = 320)
    {
        var margin = (int)Math.Round(8 * scale);
        var middle = taskbar.Left + taskbar.Width / 2;
        var weatherLeft = weather is { IsEmpty: false } w && w.Right <= middle ? w : (PixelRect?)null;
        var weatherRight = weather is { IsEmpty: false } v && v.Left >= middle ? v : (PixelRect?)null;

        if (place == TaskbarText.Left && iconsCentred)
            return (weatherLeft?.Right ?? taskbar.Left) + margin;

        var right = notifyArea is { IsEmpty: false } n && n.Left > taskbar.Left
            ? n.Left
            : taskbar.Right - (int)Math.Round(trayRoom * scale);
        if (weatherRight is { } wr && wr.Left < right) right = wr.Left;
        return Math.Max(taskbar.Left + margin, right - width - margin);
    }
}

/// <summary>A screen that has a taskbar: its lasting id (the monitor's device path) and whether it is the main screen.</summary>
public sealed record ScreenTaskbar(string Id, bool Main);

/// <summary>
/// Which taskbars get the strip (Settings' "Taskbar text on"): the main screen's (the default), one other
/// screen's, or every screen's. A chosen screen that isn't plugged in, or whose taskbar Windows doesn't show,
/// gives the main screen's until it's back.
/// </summary>
public static class StripScreens
{
    /// <summary>Settings' value for every screen's taskbar.</summary>
    public const string All = "all";

    public static IReadOnlyList<T> Pick<T>(string? chosen, IReadOnlyList<T> taskbars, Func<T, ScreenTaskbar> screen)
    {
        if (taskbars.Count == 0) return [];
        if (chosen == All) return taskbars;
        if (chosen is not null && taskbars.FirstOrDefault(t => string.Equals(screen(t).Id, chosen, StringComparison.OrdinalIgnoreCase)) is { } one)
            return [one];
        return [taskbars.FirstOrDefault(t => screen(t).Main) ?? taskbars[0]];
    }
}
