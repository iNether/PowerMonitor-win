// SPDX-License-Identifier: GPL-2.0-or-later
// The taskbar strip on the screens Settings chose (1.4): the main screen's taskbar, another
// screen's, or every screen's, one TaskbarStrip on each. Which taskbars is worked out at
// launch, after Save, and when screens or Explorer change; a chosen screen that isn't
// plugged in, or has no taskbar, gives the main screen's until it's back.

using Bluetti.Core;
using Microsoft.UI.Dispatching;
using static PowerMonitor.Native;

namespace PowerMonitor;

sealed class TaskbarStrips : IDisposable
{
    readonly DispatcherQueue _ui;
    readonly Func<string?> _screen;
    readonly Dictionary<IntPtr, TaskbarStrip> _strips = [];
    // Windows adds another screen's taskbar a moment after the screen arrives: look again then.
    readonly DispatcherQueueTimer _again;
    int _looksLeft;
    bool _picked;
    // What each strip was told last, so a strip put on another taskbar gets the same.
    readonly Dictionary<string, Action<TaskbarStrip>> _state = [];
    TaskbarText? _place;

    public event Action<POINT>? Clicked;
    public event Action<POINT>? MenuRequested;

    public TaskbarStrips(DispatcherQueue ui, Func<string?> screen)
    {
        _ui = ui;
        _screen = screen;
        _again = ui.CreateTimer();
        _again.Interval = TimeSpan.FromSeconds(3);
        _again.Tick += (_, _) =>
        {
            if (--_looksLeft <= 0) _again.Stop();
            Pick();
            Apply();
        };
    }

    /// <summary>Picks the taskbars again and places the strip on each, as at launch (after Save in Settings, or Explorer restarted).</summary>
    public void Resnap()
    {
        Pick();
        foreach (var strip in _strips.Values) strip.Resnap();
        Apply();
    }

    /// <summary>Screens changed: picks again now and twice more over the next seconds, while Windows sets up the taskbars.</summary>
    public void ScreensChanged()
    {
        Resnap();
        _looksLeft = 2;
        _again.Start();
    }

    void Set(string what, Action<TaskbarStrip> tell)
    {
        _state[what] = tell;
        foreach (var strip in _strips.Values) tell(strip);
    }

    public void SetBattery(TrayIconState? battery, bool low) => Set("battery", s => s.SetBattery(battery, low));

    public void SetBolt(StripBolt? bolt) => Set("bolt", s => s.SetBolt(bolt));

    public void SetInlineBolt(StripBolt? bolt) => Set("inline", s => s.SetInlineBolt(bolt));

    public void SetTimerOnly(bool timerOnly) => Set("timerOnly", s => s.SetTimerOnly(timerOnly));

    public void Update(TaskbarText place, string top, string bottom, StripPart? topTail, StripPart? bottomTail, bool lightTaskbar)
    {
        _place = place;
        _state["update"] = s => s.Update(place, top, bottom, topTail, bottomTail, lightTaskbar);
        // Turned on or off, or a taskbar gone (Explorer restarted, a screen unplugged): pick again.
        if (place == TaskbarText.Off ? _strips.Count > 0 : !_picked || _strips.Keys.Any(t => !IsWindow(t))) Pick();
        Apply();
    }

    void Pick()
    {
        // Off (or before the first update): no strip anywhere.
        if (_place is null or TaskbarText.Off)
        {
            Clear();
            _picked = false;
            return;
        }
        _picked = true;
        var chosen = Screens.Taskbars();
        var keep = StripScreens.Pick(_screen(), chosen, t => t.Screen).Select(t => t.Taskbar).ToHashSet();
        foreach (var gone in _strips.Keys.Where(t => !keep.Contains(t)).ToList())
        {
            _strips[gone].Dispose();
            _strips.Remove(gone);
        }
        foreach (var taskbar in keep)
        {
            if (_strips.ContainsKey(taskbar)) continue;
            var strip = new TaskbarStrip(_ui) { Target = taskbar };
            strip.Clicked += at => Clicked?.Invoke(at);
            strip.MenuRequested += at => MenuRequested?.Invoke(at);
            foreach (var (what, tell) in _state)
                if (what != "update") tell(strip);
            _strips[taskbar] = strip;
        }
    }

    void Apply()
    {
        if (!_state.TryGetValue("update", out var update)) return;
        foreach (var strip in _strips.Values) update(strip);
    }

    void Clear()
    {
        foreach (var strip in _strips.Values) strip.Dispose();
        _strips.Clear();
    }

    public void Dispose()
    {
        _again.Stop();
        Clear();
    }
}
