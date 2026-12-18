// SPDX-License-Identifier: GPL-2.0-or-later
// Finds where Windows 11's taskbar shows the weather (the Widgets button), so the
// taskbar strip can sit beside it instead of on top of it. The taskbar is drawn
// with XAML, so the button has no window of its own; UI Automation still sees it.
// Asked on a background thread and kept, since the answer comes from Explorer.
// Kept relative to the taskbar's left edge, and looked up only when the strip is
// placed (at launch, after Save, or when the taskbar itself changes): an
// auto-hiding taskbar reports the button in odd places while it slides.

using System.Runtime.InteropServices;
using Bluetti.Core;
using Interop.UIAutomationClient;

namespace PowerMonitor;

sealed class TaskbarParts
{
    const int AutomationIdProperty = 30011; // UIA_AutomationIdPropertyId
    const int ControlTypeProperty = 30003, ButtonControlType = 50000; // UIA_ControlTypePropertyId, UIA_ButtonControlTypeId
    const string WidgetsButtonId = "WidgetsButton";

    CUIAutomation? _uia;
    Task? _running;
    DateTimeOffset _askedAt;
    bool _looked;

    /// <summary>The weather button's left and right edges from the taskbar's left edge, or null if the taskbar shows none.</summary>
    (int Left, int Right)? _weather;

    /// <summary>The weather button's rectangle in screen pixels on a taskbar at <paramref name="bar"/>, or null if there is none.</summary>
    public PixelRect? Weather(PixelRect bar) =>
        _weather is { } w ? new PixelRect(bar.Left + w.Left, bar.Top, bar.Left + w.Right, bar.Bottom) : null;

    /// <summary>Raised on a background thread when <see cref="Weather"/> changed.</summary>
    public event Action? Changed;

    /// <summary>A look has finished: the weather was found, or the taskbar has none.</summary>
    public bool Known => _looked;

    /// <summary>A look was started since the last <see cref="Forget"/>.</summary>
    public bool Asked => _askedAt != default;

    /// <summary>The weather was found on the taskbar.</summary>
    public bool Found => _weather is not null;

    /// <summary>Forgets the weather's place, so the next <see cref="Refresh"/> looks again at once.</summary>
    public void Forget()
    {
        _weather = null;
        _looked = false;
        _askedAt = default;
    }

    enum Seen { There, Hidden, Missing }

    /// <summary>Looks again, at most every few seconds and never twice at once.</summary>
    public void Refresh(IntPtr taskbar, PixelRect bar, bool force = false)
    {
        if (_running is { IsCompleted: false }) return;
        if (!force && DateTimeOffset.Now - _askedAt < TimeSpan.FromSeconds(6)) return;
        _askedAt = DateTimeOffset.Now;
        _running = Task.Run(() =>
        {
            var (seen, rect) = Find(taskbar);
            if (seen == Seen.Hidden) return; // the taskbar is hidden: keep the last place
            (int, int)? found = rect is { } r ? (r.Left - bar.Left, r.Right - bar.Left) : null;
            if (found == _weather && _looked) return;
            _looked = true;
            _weather = found;
            Log(rect is { } w
                ? $"weather at {w.Left},{w.Top} to {w.Right},{w.Bottom} on a taskbar from {bar.Left},{bar.Top}"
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
        if (!ConnectionLog.Enabled) return;
        try
        {
            var path = Path.Combine(Files.Folder, "taskbar.log");
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    (Seen, PixelRect?) Find(IntPtr taskbar)
    {
        try
        {
            _uia ??= new CUIAutomation();
            var root = _uia.ElementFromHandle(taskbar);
            var condition = _uia.CreatePropertyCondition(AutomationIdProperty, WidgetsButtonId);
            var button = root?.FindFirst(TreeScope.TreeScope_Descendants, condition);
            if (button is null) return (Seen.Missing, null);
            var r = button.CurrentBoundingRectangle;
            var rect = new PixelRect(r.left, r.top, r.right, r.bottom);
            return button.CurrentIsOffscreen != 0 || rect.IsEmpty ? (Seen.Hidden, null) : (Seen.There, rect);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            return (Seen.Hidden, null);
        }
    }
}
