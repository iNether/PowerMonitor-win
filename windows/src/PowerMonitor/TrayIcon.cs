// SPDX-License-Identifier: GPL-2.0-or-later
// The notification-area icon through Shell_NotifyIcon, owned by a hidden window
// on the UI thread (WinUI's message loop dispatches its messages). Re-adds the
// icon when Explorer restarts, and reports clicks and requests for the menu
// (MenuWindow draws it).

using System.Runtime.InteropServices;
using static PowerMonitor.Native;

namespace PowerMonitor;

sealed class TrayIcon : IDisposable
{
    const uint CallbackMessage = WM_APP + 1;
    const string ClassName = "PowerMonitorTray";

    static readonly WndProc Proc = StaticProc; // kept alive for the window's lifetime
    static readonly Dictionary<IntPtr, TrayIcon> Windows = [];
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    readonly IntPtr _hwnd;
    IntPtr _icon;
    string _tip = "Power Monitor";
    bool _added;

    /// <summary>Left click or Enter on the icon; the point is where to anchor a flyout, in physical pixels.</summary>
    public event Action<POINT>? Clicked;

    /// <summary>Right click or the menu key; the point is where to open the menu.</summary>
    public event Action<POINT>? MenuRequested;

    /// <summary>The DPI or the taskbar theme changed, so the icon should be drawn again.</summary>
    public event Action? AppearanceChanged;
    /// <summary>Explorer restarted, so the taskbar is a new window.</summary>
    public event Action? TaskbarCreatedAgain;
    /// <summary>Screens, resolution, scaling or taskbar settings changed: the taskbar may have moved.</summary>
    public event Action? DisplayChanged;
    /// <summary>Windows is signing out or shutting down.</summary>
    public event Action? SessionEnding;
    /// <summary>The user clicked the notification shown by <see cref="Notify"/>.</summary>
    public event Action? NotificationClicked;

    public TrayIcon()
    {
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = instance,
            lpszClassName = ClassName,
        };
        RegisterClassExW(ref wc); // fails harmlessly if already registered
        // A hidden top-level window rather than a message-only one: only top-level
        // windows get the TaskbarCreated broadcast after Explorer restarts.
        _hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, ClassName, "Power Monitor", WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException($"Could not create the tray window ({Marshal.GetLastWin32Error()})");
        Windows[_hwnd] = this;
    }

    public IntPtr Handle => _hwnd;

    /// <summary>DPI of the screen the taskbar is on, for drawing the icon at its real size.</summary>
    public uint Dpi => GetDpiForWindow(_hwnd) is var d && d > 0 ? d : 96;

    /// <summary>Icon size in pixels: 16 at 100 % scaling, 20 at 125 %, 24 at 150 %, 32 at 200 %.</summary>
    public int IconSize => GetSystemMetricsForDpi(SM_CXSMICON, Dpi);

    /// <summary>Shows or updates the icon. Takes ownership of the icon handle.</summary>
    public void Update(IntPtr icon, string tip)
    {
        var old = _icon;
        _icon = icon;
        _tip = tip;
        Apply();
        if (old != IntPtr.Zero && old != icon) DestroyIcon(old);
    }

    void Apply()
    {
        var data = Data(NIF_ICON | NIF_TIP | NIF_SHOWTIP | NIF_MESSAGE);
        if (_added)
        {
            if (Shell_NotifyIconW(NIM_MODIFY, ref data)) return;
            _added = false; // Explorer may have dropped it; add it again
        }
        if (Shell_NotifyIconW(NIM_ADD, ref data))
        {
            _added = true;
            data.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, ref data);
        }
    }

    /// <summary>Shows a Windows notification from the icon; it waits while focus or quiet hours are on.</summary>
    public void Notify(string title, string text)
    {
        if (!_added) return;
        var data = Data(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_INFO | NIIF_RESPECT_QUIET_TIME;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    static IntPtr StaticProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Windows.TryGetValue(hWnd, out var tray)) return tray.OnMessage(msg, wParam, lParam);
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            // NOTIFYICON_VERSION_4: the event is in the low word of lParam, the
            // anchor point in wParam.
            var at = new POINT { X = LowWord(wParam), Y = HighWord(wParam) };
            switch (LowWord(lParam))
            {
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    Clicked?.Invoke(at);
                    break;
                case WM_CONTEXTMENU:
                    MenuRequested?.Invoke(at);
                    break;
                case NIN_BALLOONUSERCLICK:
                    NotificationClicked?.Invoke();
                    break;
            }
            return IntPtr.Zero;
        }
        if (msg == TaskbarCreated && TaskbarCreated != 0)
        {
            _added = false;
            Apply();
            TaskbarCreatedAgain?.Invoke();
            return IntPtr.Zero;
        }
        if (msg is WM_DPICHANGED or WM_SETTINGCHANGE) AppearanceChanged?.Invoke();
        if (msg is WM_DPICHANGED or WM_SETTINGCHANGE or WM_DISPLAYCHANGE) DisplayChanged?.Invoke();
        if (msg == WM_QUERYENDSESSION || (msg == WM_ENDSESSION && wParam != IntPtr.Zero))
        {
            SessionEnding?.Invoke();
            if (msg == WM_QUERYENDSESSION) return 1; // fine to end
        }
        return DefWindowProcW(_hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        Windows.Remove(_hwnd);
        DestroyWindow(_hwnd);
    }
}
