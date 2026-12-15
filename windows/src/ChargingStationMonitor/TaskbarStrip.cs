// SPDX-License-Identifier: GPL-2.0-or-later
// The taskbar text strip: two short lines ("40% · ↑1:48", "+1.4 kW  −317 W")
// drawn on the taskbar itself, left (where the weather goes) or next to the tray
// icons. Windows 11 has no API for this, so, like TrafficMonitor, it's a layered
// window made a child of the taskbar: it moves and hides with the taskbar, also
// for full-screen apps and auto-hide. It keeps clear of the weather (TaskbarParts). A timer keeps it in place and builds it
// again after Explorer restarts (which destroys the taskbar and its children).

using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Bluetti.Core;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using static ChargingStationMonitor.Native;

namespace ChargingStationMonitor;

sealed class TaskbarStrip : IDisposable
{
    const string ClassName = "ChargingStationMonitorStrip";
    static readonly WndProc Proc = StaticProc;
    static readonly Dictionary<IntPtr, TaskbarStrip> Strips = [];

    readonly DispatcherQueueTimer _timer;
    readonly TaskbarParts _parts = new();
    IntPtr _hwnd;
    IntPtr _taskbar;
    TaskbarText _place = TaskbarText.Off;
    string _top = "", _bottom = "";
    bool _light;
    (int X, int Y, int W, int H, uint Dpi) _drawn;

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
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => Layout();
        // The weather moved, appeared or went: place the strip again.
        _parts.Changed += () => ui.TryEnqueue(() =>
        {
            _drawn = default;
            Layout();
        });
    }

    /// <summary>Shows, moves or removes the strip, and updates its text.</summary>
    public void Update(TaskbarText place, string top, string bottom, bool lightTaskbar)
    {
        var changed = top != _top || bottom != _bottom || lightTaskbar != _light || place != _place;
        _place = place;
        _top = top;
        _bottom = bottom;
        _light = lightTaskbar;
        if (place == TaskbarText.Off)
        {
            _timer.Stop();
            DestroyStrip();
            return;
        }
        if (!_timer.IsRunning) _timer.Start();
        if (changed) _drawn = default;
        Layout();
    }

    void Layout()
    {
        if (_place == TaskbarText.Off) return;
        var taskbar = FindWindowW("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !GetWindowRect(taskbar, out var bar)) return;
        if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd) || taskbar != _taskbar) Create(taskbar);
        if (_hwnd == IntPtr.Zero) return;

        var dpi = GetDpiForWindow(taskbar) is var d && d > 0 ? d : 96u;
        var scale = dpi / 96.0;
        var width = Measure(scale);
        var height = bar.Bottom - bar.Top;

        PixelRect? notify = null;
        var tray = FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var t)) notify = new PixelRect(t.Left, t.Top, t.Right, t.Bottom);
        _parts.Refresh(taskbar);
        var screenX = TaskbarLayout.X(_place, new PixelRect(bar.Left, bar.Top, bar.Right, bar.Bottom), notify, _parts.Weather,
            IconsCentred(), width, scale);

        var p = new POINT { X = screenX, Y = bar.Top };
        ScreenToClient(taskbar, ref p);
        if (_drawn == (p.X, p.Y, width, height, dpi)) return;
        _drawn = (p.X, p.Y, width, height, dpi);
        SetWindowPos(_hwnd, HWND_TOP, p.X, p.Y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        Draw(width, height, scale);
    }

    static Font MakeFont(double scale, bool bold) =>
        new("Segoe UI", (float)(12 * scale), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);

    int Measure(double scale)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var top = MakeFont(scale, true);
        using var bottom = MakeFont(scale, false);
        var w = Math.Max(g.MeasureString(_top, top).Width, g.MeasureString(_bottom, bottom).Width);
        return (int)Math.Ceiling(w + 8 * scale);
    }

    void Draw(int width, int height, double scale)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            // Alpha 1, not 0: fully clear pixels of a layered window let clicks through.
            g.Clear(Color.FromArgb(1, 0, 0, 0));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var color = _light ? Color.FromArgb(255, 20, 20, 20) : Color.White;
            using var brush = new SolidBrush(color);
            using var top = MakeFont(scale, true);
            using var bottom = MakeFont(scale, false);
            var lineTop = g.MeasureString("0", top).Height;
            var lineBottom = g.MeasureString("0", bottom).Height;
            var y = (height - lineTop - lineBottom) / 2f;
            var x = (float)(4 * scale);
            if (_bottom.Length == 0) y = (height - lineTop) / 2f;
            g.DrawString(_top, top, brush, x, y);
            if (_bottom.Length > 0) g.DrawString(_bottom, bottom, brush, x, y + lineTop);
        }
        Present(bmp);
    }

    void Present(Bitmap bmp)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var info = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = bmp.Width,
            biHeight = -bmp.Height, // top-down rows, as LockBits gives them
            biPlanes = 1,
            biBitCount = 32,
        };
        var dib = CreateDIBSection(mem, ref info, 0, out var bits, IntPtr.Zero, 0);
        var old = IntPtr.Zero;
        try
        {
            if (dib == IntPtr.Zero) return;
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[bmp.Width * 4];
                for (var y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    Marshal.Copy(row, 0, bits + y * row.Length, row.Length);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            old = SelectObject(mem, dib);
            var size = new SIZE { Width = bmp.Width, Height = bmp.Height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    void Create(IntPtr taskbar)
    {
        DestroyStrip();
        var hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "Charging Station Monitor strip",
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
        _drawn = default;
        Strips[hwnd] = this;
    }

    void DestroyStrip()
    {
        if (_hwnd == IntPtr.Zero) return;
        Strips.Remove(_hwnd);
        if (IsWindow(_hwnd)) DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        _taskbar = IntPtr.Zero;
    }

    /// <summary>Taskbar icons centred (Windows 11's default) rather than left-aligned.</summary>
    static bool IconsCentred()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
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
        _timer.Stop();
        DestroyStrip();
    }
}
