// SPDX-License-Identifier: GPL-2.0-or-later
// Finds where Windows 11's taskbar shows the weather (the Widgets button), so the
// taskbar strip can sit beside it instead of on top of it. The taskbar is drawn
// with XAML, so the button has no window of its own; UI Automation still sees it.
// Asked on a background thread and kept, since the answer comes from Explorer.

using System.Runtime.InteropServices;
using Bluetti.Core;
using Interop.UIAutomationClient;

namespace ChargingStationMonitor;

sealed class TaskbarParts
{
    const int AutomationIdProperty = 30011; // UIA_AutomationIdPropertyId
    const int ControlTypeProperty = 30003, ButtonControlType = 50000; // UIA_ControlTypePropertyId, UIA_ButtonControlTypeId
    const string WidgetsButtonId = "WidgetsButton";

    CUIAutomation? _uia;
    Task? _running;
    DateTimeOffset _askedAt;
    bool _looked;

    /// <summary>The weather button's rectangle in screen pixels, or null if the taskbar shows none.</summary>
    public PixelRect? Weather { get; private set; }

    /// <summary>Raised on a background thread when <see cref="Weather"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Looks again, at most every few seconds and never twice at once.</summary>
    public void Refresh(IntPtr taskbar, bool force = false)
    {
        if (_running is { IsCompleted: false }) return;
        if (!force && DateTimeOffset.Now - _askedAt < TimeSpan.FromSeconds(6)) return;
        _askedAt = DateTimeOffset.Now;
        _running = Task.Run(() =>
        {
            var found = Find(taskbar);
            if (found == Weather && _looked) return;
            _looked = true;
            Weather = found;
            Log(found is { } w
                ? $"weather at {w.Left},{w.Top} to {w.Right},{w.Bottom}"
                : $"no weather on the taskbar; its buttons: {ButtonIds(taskbar)}");
            Changed?.Invoke();
        });
    }

    /// <summary>The taskbar's button ids, so a log shows what to look for if Windows renames the weather's.</summary>
    string ButtonIds(IntPtr taskbar)
    {
        try
        {
            if (_uia is null) return "?";
            var all = _uia.ElementFromHandle(taskbar)?.FindAll(TreeScope.TreeScope_Descendants,
                _uia.CreatePropertyCondition(ControlTypeProperty, ButtonControlType));
            if (all is null) return "none";
            var ids = new List<string>();
            for (var i = 0; i < Math.Min(all.Length, 40); i++)
                if (all.GetElement(i).CurrentAutomationId is { Length: > 0 } id) ids.Add(id);
            return ids.Count == 0 ? "none with an id" : string.Join(", ", ids.Distinct());
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return "?";
        }
    }

    /// <summary>taskbar.log in the data folder, kept short: what the strip found, for when it sits in the wrong place.</summary>
    static void Log(string line)
    {
        try
        {
            var path = Path.Combine(Files.Folder, "taskbar.log");
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    PixelRect? Find(IntPtr taskbar)
    {
        try
        {
            _uia ??= new CUIAutomation();
            var root = _uia.ElementFromHandle(taskbar);
            var condition = _uia.CreatePropertyCondition(AutomationIdProperty, WidgetsButtonId);
            var button = root?.FindFirst(TreeScope.TreeScope_Descendants, condition);
            if (button is null || button.CurrentIsOffscreen != 0) return null;
            var r = button.CurrentBoundingRectangle;
            var rect = new PixelRect(r.left, r.top, r.right, r.bottom);
            return rect.IsEmpty ? null : rect;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
