// SPDX-License-Identifier: GPL-2.0-or-later
// The taskbar text strip: two short lines ("40% · ↑1:48", "+1.4 kW  −317 W")
// drawn on the taskbar itself, left (where the weather goes) or next to the tray
// icons. Windows 11 has no API for this, so, like TrafficMonitor, it's a layered
// window made a child of the taskbar: it moves and hides with the taskbar, also
// for full-screen apps and auto-hide. It keeps clear of the weather (TaskbarParts). Its place is
// found once at start, then again only when Windows says something changed: Explorer restarted
// (TaskbarCreated, which destroys the taskbar and its children), screens, scaling or taskbar
// settings changed, or the taskbar or its tray area moved or resized (a window event from Explorer).
// No timer asks over and over.

using System.Numerics;
using System.Runtime.InteropServices;
using Bluetti.Core;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using DWriteFactoryType = Vortice.DirectWrite.FactoryType;
using DWriteFontStyle = Vortice.DirectWrite.FontStyle;
using static PowerMonitor.Native;

namespace PowerMonitor;

sealed class TaskbarStrip : IDisposable
{
    const string ClassName = "PowerMonitorStrip";
    static readonly WndProc Proc = StaticProc;
    static readonly Dictionary<IntPtr, TaskbarStrip> Strips = [];

    readonly DispatcherQueue _ui;
    // Looks for the weather again for up to a minute after the strip is placed, while it isn't
    // found yet (at sign-in Explorer adds it late); stops by itself.
    readonly DispatcherQueueTimer _lookAgain;
    // Explorer's window events: the taskbar sliding away when it auto-hides, or the taskbar
    // and its tray area moving or resizing. Hidden, the taskbar keeps a sliver at the screen
    // edge, and the strip, as its child, would sit on that sliver and take the mouse, so
    // hovering there didn't bring the taskbar back.
    static readonly WinEventProc HookProc = OnWinEvent;
    // One strip for each taskbar it's on (Settings can put it on every screen's).
    static readonly List<TaskbarStrip> Hooked = [];
    IntPtr _hook;
    IntPtr _trayArea;
    bool _movePending;
    bool _barHidden;
    readonly TaskbarParts _parts = new();
    IntPtr _hwnd;
    IntPtr _taskbar;
    bool _secondary;

    /// <summary>The taskbar to sit on: the main screen's (Shell_TrayWnd) or another screen's (Shell_SecondaryTrayWnd).</summary>
    public IntPtr Target { get; set; }
    TaskbarText _place = TaskbarText.Off;
    string _top = "", _bottom = "", _grid = "";
    VoltageLevel _gridLevel;
    bool _light;
    ID2D1Factory? _d2d;
    IDWriteFactory? _dwrite;
    string? _family;
    (int X, int Y, int W, int H, uint Dpi) _drawn;
    // The place is chosen once, then kept: at launch, after Save in Settings, and when
    // the taskbar itself changes (Explorer restarted, another DPI or size). Looking
    // for the weather on every tick made the strip jump while an auto-hiding taskbar
    // slid back in.
    (IntPtr Taskbar, uint Dpi, int Width, TaskbarText Place) _snappedFor;
    DateTimeOffset _snapStarted;
    static readonly TimeSpan KeepLookingFor = TimeSpan.FromSeconds(60);

    /// <summary>Left click; the point is where to anchor the flyout, in physical pixels.</summary>
    public event Action<POINT>? Clicked;

    /// <summary>Right click: the tray menu.</summary>
    public event Action<POINT>? MenuRequested;

    public TaskbarStrip(DispatcherQueue ui)
    {
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = instance,
            lpszClassName = ClassName,
        };
        RegisterClassExW(ref wc);
        _ui = ui;
        _lookAgain = ui.CreateTimer();
        _lookAgain.Interval = TimeSpan.FromSeconds(6);
        _lookAgain.Tick += (_, _) => Layout();
        // The weather moved, appeared or went: place the strip again.
        _parts.Changed += () => ui.TryEnqueue(() =>
        {
            _drawn = default;
            Layout(explorer: true);
        });
        // Taskbar icons centred or left-aligned: read again only when Windows changes the setting.
        _alignment = new RegistryWatch(AdvancedKey, () => ui.TryEnqueue(() =>
        {
            if (ReadIconsCentred() == _centred) return;
            _centred = null;
            Resnap();
        }));
    }

    /// <summary>Chooses the strip's place again, as at launch (after Save in Settings).</summary>
    public void Resnap()
    {
        _snappedFor = default;
        _centred = null;
        _drawn = default;
        Layout();
    }

    TrayIconState? _battery;
    bool _batteryLow;

    /// <summary>
    /// The battery icon left of the text, like the weather's icon (null for none): an
    /// upright battery filled to the charge, with a bolt at its top-right corner while
    /// charging, in the critical colour when <paramref name="low"/>.
    /// Takes effect with the next <see cref="Update"/>.
    /// </summary>
    public void SetBattery(TrayIconState? battery, bool low)
    {
        if (battery == _battery && low == _batteryLow) return;
        _battery = battery;
        _batteryLow = low;
        _drawn = default;
    }

    /// <summary>Shows, moves or removes the strip, and updates its text.</summary>
    /// <param name="grid">The grid voltage at the end of <paramref name="bottom"/>, drawn in its level's colour; null for none.</param>
    public void Update(TaskbarText place, string top, string bottom, string? grid, VoltageLevel gridLevel, bool lightTaskbar)
    {
        grid ??= "";
        var changed = top != _top || bottom != _bottom || grid != _grid || gridLevel != _gridLevel || lightTaskbar != _light
            || place != _place;
        _place = place;
        _top = top;
        _bottom = bottom;
        _grid = grid;
        _gridLevel = gridLevel;
        _light = lightTaskbar;
        if (place == TaskbarText.Off)
        {
            _lookAgain.Stop();
            DestroyStrip();
            return;
        }
        if (changed) _drawn = default;
        Layout();
    }

    /// <param name="explorer">Explorer moved the taskbar or its tray area, or the weather changed.</param>
    void Layout(bool explorer = false)
    {
        if (_place == TaskbarText.Off) return;
        var taskbar = Target;
        if (taskbar == IntPtr.Zero || !IsWindow(taskbar) || !GetWindowRect(taskbar, out var bar)) return;
        if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd) || taskbar != _taskbar) Create(taskbar);
        if (_hwnd == IntPtr.Zero) return;

        var dpi = GetDpiForWindow(taskbar) is var d && d > 0 ? d : 96u;
        var scale = dpi / 96.0;
        var width = Measure(scale);
        var height = bar.Bottom - bar.Top;

        PixelRect? notify = null;
        var tray = _trayArea = FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var t)) notify = new PixelRect(t.Left, t.Top, t.Right, t.Bottom);
        var barRect = new PixelRect(bar.Left, bar.Top, bar.Right, bar.Bottom);
        var snapKey = (taskbar, dpi, barRect.Width, _place);
        if (snapKey != _snappedFor)
        {
            _snappedFor = snapKey;
            _snapStarted = DateTimeOffset.Now;
            _parts.Forget();
        }
        // Once placed, nothing is looked up again until Windows reports a change. Right after
        // placing, look for the weather for up to a minute until it's found (at sign-in
        // Explorer adds it late), then stop. If no look could see the taskbar in that minute
        // (an auto-hidden taskbar), look again only when Explorer moves it.
        var looking = DateTimeOffset.Now - _snapStarted < KeepLookingFor && (!_parts.Known || !_parts.Found);
        if (looking || (explorer && !_parts.Known)) _parts.Refresh(taskbar, barRect, force: !_parts.Asked);
        if (looking && !_lookAgain.IsRunning) _lookAgain.Start();
        else if (!looking) _lookAgain.Stop();
        // Another screen's taskbar has no notification area of its own to measure, only the clock.
        var screenX = TaskbarLayout.X(_place, barRect, notify, _parts.Weather(barRect),
            _centred ??= ReadIconsCentred(), width, scale, _secondary ? 200 : 320);

        var p = new POINT { X = screenX, Y = bar.Top };
        ScreenToClient(taskbar, ref p);
        if (_drawn == (p.X, p.Y, width, height, dpi)) return;
        _drawn = (p.X, p.Y, width, height, dpi);
        SetWindowPos(_hwnd, HWND_TOP, p.X, p.Y, width, height, SWP_NOACTIVATE | (_barHidden ? 0 : SWP_SHOWWINDOW));
        Draw(width, height, scale);
    }

    // Like the taskbar clock: DirectWrite, Segoe UI Variable at 12 px (scaled), regular
    // weight, grayscale anti-aliasing (ClearType can't be used on a see-through window),
    // and the Fluent primary text colour for the taskbar's theme.
    const float FontSize = 12f, PercentSize = 9f;
    const float Padding = 6f;

    IDWriteFactory DWriteFactory => _dwrite ??= DWrite.DWriteCreateFactory<IDWriteFactory>(DWriteFactoryType.Shared);

    string FontFamily()
    {
        if (_family is not null) return _family;
        using var fonts = DWriteFactory.GetSystemFontCollection(false);
        _family = "Segoe UI";
        foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI Variable" })
        {
            if (fonts.FindFamilyName(name, out _))
            {
                _family = name;
                break;
            }
        }
        return _family;
    }

    IDWriteTextLayout MakeLayout(double scale, float width, float height)
    {
        using var format = DWriteFactory.CreateTextFormat(FontFamily(), null, FontWeight.Normal, DWriteFontStyle.Normal,
            FontStretch.Normal, (float)(FontSize * scale), "en-us");
        // Next to the battery icon the text starts at the icon. Without one it lines up on
        // the right beside the tray icons, and on the left elsewhere.
        format.TextAlignment = _place == TaskbarText.Right && _battery is null ? TextAlignment.Trailing : TextAlignment.Leading;
        format.ParagraphAlignment = ParagraphAlignment.Center;
        format.WordWrapping = WordWrapping.NoWrap;
        var layout = DWriteFactory.CreateTextLayout(Text(), format, width, height);
        // The % after the charge is smaller than the number, as in the window's ring.
        var percent = _top.IndexOf('%');
        if (percent > 0) layout.SetFontSize((float)(PercentSize * scale), new TextRange((uint)percent, 1));
        return layout;
    }

    /// <summary>Both lines. The grid voltage, if any, ends the second (TrayText.StripPower puts it there).</summary>
    string Text()
    {
        return _bottom.Length > 0 ? _top + "\n" + _bottom : _top;
    }

    // The icon box: as wide as the weather's icon, with a gap before the text.
    const float IconBox = 24f, IconGap = 2f;

    float IconWidth(double scale) => _battery is null ? 0 : (float)((IconBox + IconGap) * scale);

    /// <summary>
    /// The battery in the icon box, in DIPs scaled to pixels: a 10 × 17 body with a
    /// 1.25 outline and rounded corners like Fluent icons, a cap on top, and the charge
    /// filling it from the bottom. While charging, a gap is cut at the top-right corner for
    /// a bolt, the way Windows draws badges on icons, the same bolt as on the tray icon.
    /// Returns the battery, for the caller to dispose, and where the bolt goes (null when not charging).
    /// </summary>
    (ID2D1Geometry Battery, Vector2? Badge) BatteryArt(ID2D1Factory d2d, TrayIconState s, float x, float height, double scale)
    {
        float k = (float)scale;
        RoundedRectangle Box(float l, float t, float w, float h, float radius) =>
            new(new System.Drawing.RectangleF(x + l * k, t * k, w * k, h * k), radius * k, radius * k);
        ID2D1Geometry Combine(ID2D1Geometry a, ID2D1Geometry b, CombineMode mode)
        {
            var path = d2d.CreatePathGeometry();
            using (var sink = path.Open())
            {
                a.CombineWithGeometry(b, mode, sink);
                sink.Close();
            }
            return path;
        }

        const float W = 10, H = 17, Stroke = 1.25f, CapW = 4, CapH = 2;
        float left = (IconBox - W) / 2, top = (height / k - (H + CapH)) / 2, bodyTop = top + CapH;
        var parts = new List<ID2D1Geometry>();
        try
        {
            using (var outer = d2d.CreateRoundedRectangleGeometry(Box(left, bodyTop, W, H, 2.5f)))
            using (var inner = d2d.CreateRoundedRectangleGeometry(Box(left + Stroke, bodyTop + Stroke, W - 2 * Stroke, H - 2 * Stroke, 1.5f)))
                parts.Add(Combine(outer, inner, CombineMode.Exclude));
            parts.Add(d2d.CreateRoundedRectangleGeometry(Box(left + (W - CapW) / 2, top, CapW, CapH + 0.5f, 1f)));
            if (s.Percent is { } pct)
            {
                const float Gap = 2.5f;
                float full = H - 2 * Gap, level = full * (float)Math.Clamp(pct / 100.0, 0, 1);
                if (level * k >= 0.5f)
                    parts.Add(d2d.CreateRoundedRectangleGeometry(Box(left + Gap, bodyTop + Gap + full - level, W - 2 * Gap, level, 1f)));
            }
            ID2D1Geometry battery = d2d.CreateGeometryGroup(FillMode.Winding, parts.ToArray(), (uint)parts.Count);
            if (!s.Charging) return (battery, null);

            // The bolt's place, centred on the corner.
            float cx = left + W + 1.5f, py = top - 1.5f;
            using var gap = d2d.CreateRoundedRectangleGeometry(Box(cx - 4.5f, py - 1.5f, 9, 11.5f, 3f));
            var cut = Combine(battery, gap, CombineMode.Exclude);
            battery.Dispose();
            return (cut, new Vector2(x + cx * k, (py + 4.25f) * k));
        }
        finally
        {
            foreach (var g in parts) g.Dispose();
        }
    }

    // The charging bolt is Windows' own LightningBolt glyph, as on the tray icon.
    const string BoltGlyph = "\uE945";
    const float BadgeSize = 11f;
    string? _iconFamily;

    /// <summary>Segoe Fluent Icons (Windows 11), or Segoe MDL2 Assets where it's missing.</summary>
    string IconFamily()
    {
        if (_iconFamily is not null) return _iconFamily;
        using var fonts = DWriteFactory.GetSystemFontCollection(false);
        _iconFamily = fonts.FindFamilyName("Segoe Fluent Icons", out _) ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        return _iconFamily;
    }

    int Measure(double scale)
    {
        using var layout = MakeLayout(scale, 10000, 1000);
        return (int)Math.Ceiling(layout.Metrics.WidthIncludingTrailingWhitespace + IconWidth(scale) + 2 * Padding * scale);
    }

    void Draw(int width, int height, double scale)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var info = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };
        var dib = CreateDIBSection(mem, ref info, 0, out _, IntPtr.Zero, 0);
        var old = IntPtr.Zero;
        try
        {
            if (dib == IntPtr.Zero) return;
            old = SelectObject(mem, dib);
            _d2d ??= D2D1.D2D1CreateFactory<ID2D1Factory>();
            var props = new RenderTargetProperties(RenderTargetType.Software,
                new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96,
                RenderTargetUsage.None, FeatureLevel.Default);
            using var target = _d2d.CreateDCRenderTarget(props);
            target.BindDC(mem, new RawRect(0, 0, width, height));
            target.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
            var pad = (float)(Padding * scale);
            var iconWidth = IconWidth(scale);
            using var layout = MakeLayout(scale, Math.Max(1, width - 2 * pad - iconWidth), height);
            // TextFillColorPrimary: white on a dark taskbar, black at 89.6% on a light one.
            using var brush = target.CreateSolidColorBrush(_light ? new Color4(0, 0, 0, 0.896f) : new Color4(1, 1, 1, 1));
            // The second line is secondary, like the weather's: TextFillColorSecondary, white at
            // 78.6% on a dark taskbar, black at 60.6% on a light one. A status colour still wins.
            ID2D1SolidColorBrush? secondary = null;
            if (_bottom.Length > 0)
            {
                secondary = target.CreateSolidColorBrush(_light ? new Color4(0, 0, 0, 0.606f) : new Color4(1, 1, 1, 0.786f));
                layout.SetDrawingEffect(secondary, new TextRange((uint)_top.Length + 1, (uint)_bottom.Length));
            }
            using var secondaryOwner = secondary;
            ID2D1SolidColorBrush? gridBrush = null;
            if (_grid.Length > 0 && _gridLevel != VoltageLevel.Normal && Text().EndsWith(_grid, StringComparison.Ordinal))
            {
                // The Fluent caution and critical colours for the taskbar's theme.
                var color = (_gridLevel, _light) switch
                {
                    (VoltageLevel.Warning, false) => new Color4(0xFC / 255f, 0xE1 / 255f, 0, 1),
                    (VoltageLevel.Warning, true) => new Color4(0x9D / 255f, 0x5D / 255f, 0, 1),
                    (_, false) => new Color4(0xFF / 255f, 0x99 / 255f, 0xA4 / 255f, 1),
                    (_, true) => new Color4(0xC4 / 255f, 0x2B / 255f, 0x1C / 255f, 1),
                };
                gridBrush = target.CreateSolidColorBrush(color);
                // The voltage is at the end of the text.
                var length = (uint)_grid.Length;
                layout.SetDrawingEffect(gridBrush, new TextRange((uint)Text().Length - length, length));
            }
            using var gridBrushOwner = gridBrush;
            target.BeginDraw();
            // Alpha 1, not 0: fully clear pixels of a layered window let clicks through.
            target.Clear(new Color4(0, 0, 0, 1 / 255f));
            if (_battery is { } battery)
            {
                var (art, badge) = BatteryArt(_d2d, battery, pad, height, scale);
                using var artOwner = art;
                // The Fluent critical colour when the battery is low and not charging.
                using var low = _batteryLow
                    ? target.CreateSolidColorBrush(_light ? new Color4(0xC4 / 255f, 0x2B / 255f, 0x1C / 255f, 1) : new Color4(0xFF / 255f, 0x99 / 255f, 0xA4 / 255f, 1))
                    : null;
                target.FillGeometry(art, low ?? brush);
                if (badge is { } at)
                {
                    using var format = DWriteFactory.CreateTextFormat(IconFamily(), null, FontWeight.Normal, DWriteFontStyle.Normal,
                        FontStretch.Normal, BadgeSize * (float)scale, "en-us");
                    format.TextAlignment = TextAlignment.Center;
                    format.ParagraphAlignment = ParagraphAlignment.Center;
                    float box = 2 * BadgeSize * (float)scale;
                    using var bolt = DWriteFactory.CreateTextLayout(BoltGlyph, format, box, box);
                    target.DrawTextLayout(at - new Vector2(box / 2, box / 2), bolt, brush, DrawTextOptions.None);
                }
            }
            target.DrawTextLayout(new Vector2(pad + iconWidth, 0), layout, brush, DrawTextOptions.None);
            if (target.EndDraw().Failure) return;

            var size = new SIZE { Width = width, Height = height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        catch (SharpGen.Runtime.SharpGenException e)
        {
            CrashLog.Write("Drawing the taskbar text", e);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>
    /// Hides the strip while the taskbar has slid off the screen, so the sliver it leaves
    /// at the edge gets the mouse and brings it back, and shows it again as it returns.
    /// </summary>
    void WatchEdge()
    {
        if (_hwnd == IntPtr.Zero || _taskbar == IntPtr.Zero || !GetWindowRect(_taskbar, out var bar)) return;
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(MonitorFromWindow(_taskbar, MONITOR_DEFAULTTONEAREST), ref info)) return;
        var m = info.rcMonitor;
        // Windows 11 keeps the taskbar at the bottom; the side checks cover older layouts.
        var shownHeight = Math.Min(bar.Bottom, m.Bottom) - Math.Max(bar.Top, m.Top);
        var shownWidth = Math.Min(bar.Right, m.Right) - Math.Max(bar.Left, m.Left);
        var hidden = shownHeight < (bar.Bottom - bar.Top) / 2 || shownWidth < (bar.Right - bar.Left) / 2;
        if (hidden == _barHidden) return;
        _barHidden = hidden;
        ShowWindow(_hwnd, hidden ? SW_HIDE : SW_SHOWNA);
    }

    void Create(IntPtr taskbar)
    {
        DestroyStrip();
        var hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "Power Monitor strip",
            WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return;
        // A child of the taskbar, so it stays on it, in its z-order, and hides with it.
        SetWindowLongPtrW(hwnd, GWL_STYLE, (IntPtr)(WS_CHILD | WS_CLIPSIBLINGS));
        if (SetParent(hwnd, taskbar) == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
        {
            DestroyWindow(hwnd);
            return;
        }
        _hwnd = hwnd;
        _taskbar = taskbar;
        _secondary = FindWindowW("Shell_TrayWnd", null) != taskbar;
        _drawn = default;
        _barHidden = false;
        Strips[hwnd] = this;
        Hook(taskbar);
    }

    /// <summary>Listens to Explorer's windows moving or resizing (out of context: nothing is loaded into Explorer).</summary>
    void Hook(IntPtr taskbar)
    {
        Unhook();
        GetWindowThreadProcessId(taskbar, out var explorer);
        if (explorer == 0) return;
        _hook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, HookProc,
            explorer, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook != IntPtr.Zero) Hooked.Add(this);
    }

    void Unhook()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        Hooked.Remove(this);
    }

    // Arrives on the UI thread (the one that set the hook), for every window Explorer moves:
    // only the taskbar and its tray area count. A slide comes as many events: one look per batch.
    static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || idChild != 0) return;
        foreach (var strip in Hooked)
        {
            if (strip._hook != hook) continue;
            if (hwnd != strip._taskbar && (hwnd != strip._trayArea || strip._trayArea == IntPtr.Zero)) return;
            if (strip._movePending) return;
            strip._movePending = true;
            strip._ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                strip._movePending = false;
                strip.WatchEdge();
                strip.Layout(explorer: true);
            });
            return;
        }
    }

    void DestroyStrip()
    {
        Unhook();
        if (_hwnd == IntPtr.Zero) return;
        Strips.Remove(_hwnd);
        if (IsWindow(_hwnd)) DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        _taskbar = IntPtr.Zero;
    }

    const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    readonly RegistryWatch _alignment;
    bool? _centred;

    /// <summary>Taskbar icons centred (Windows 11's default) rather than left-aligned.</summary>
    static bool ReadIconsCentred()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
            return key?.GetValue("TaskbarAl") is not int v || v != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    static IntPtr StaticProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Strips.TryGetValue(hWnd, out var strip))
        {
            switch ((int)msg)
            {
                case WM_MOUSEACTIVATE:
                    return MA_NOACTIVATE;
                case WM_LBUTTONUP:
                case WM_RBUTTONUP:
                    if (GetWindowRect(hWnd, out var r))
                    {
                        // Anchor at the strip's top centre, as the tray icon anchors at itself.
                        var at = new POINT { X = (r.Left + r.Right) / 2, Y = r.Top };
                        if (msg == WM_LBUTTONUP) strip.Clicked?.Invoke(at);
                        else
                        {
                            GetCursorPos(out var cursor);
                            strip.MenuRequested?.Invoke(cursor);
                        }
                    }
                    return IntPtr.Zero;
                case WM_DESTROY:
                    Strips.Remove(hWnd);
                    if (strip._hwnd == hWnd)
                    {
                        strip._hwnd = IntPtr.Zero;
                        strip._taskbar = IntPtr.Zero;
                    }
                    break;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        _lookAgain.Stop();
        _alignment.Dispose();
        DestroyStrip();
        _d2d?.Dispose();
        _dwrite?.Dispose();
    }
}
