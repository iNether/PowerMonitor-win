// SPDX-License-Identifier: GPL-2.0-or-later
// The notification-area icon through Shell_NotifyIcon, owned by a hidden window
// on the UI thread (WinUI's message loop dispatches its messages). Re-adds the
// icon when Explorer restarts, and reports clicks and the context menu.

using System.Runtime.InteropServices;
using static ChargingStationMonitor.Native;

namespace ChargingStationMonitor;

sealed class TrayIcon : IDisposable
{
    const uint CallbackMessage = WM_APP + 1;
    const string ClassName = "ChargingStationMonitorTray";

    static readonly WndProc Proc = StaticProc; // kept alive for the window's lifetime
    static readonly Dictionary<IntPtr, TrayIcon> Windows = [];
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    readonly IntPtr _hwnd;
    IntPtr _icon;
    string _tip = "Charging Station Monitor";
    bool _added;

    /// <summary>Left click or Enter on the icon; the point is where to anchor a flyout, in physical pixels.</summary>
    public event Action<POINT>? Clicked;

    /// <summary>Right click or the menu key; the point is where to open the menu.</summary>
    public event Action<POINT>? MenuRequested;

    /// <summary>The DPI or the taskbar theme changed, so the icon should be drawn again.</summary>
    public event Action? AppearanceChanged;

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
        _hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, ClassName, "Charging Station Monitor", WS_POPUP, 0, 0, 0, 0,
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

    /// <summary>Shows a popup menu at the point and returns the chosen item's id, or 0.</summary>
    public int ShowMenu(POINT at, (int Id, string? Text, bool Enabled, bool Checked)[] items)
    {
        var menu = CreatePopupMenu();
        try
        {
            foreach (var (id, text, enabled, check) in items)
                AppendMenuW(menu, text is null ? MF_SEPARATOR : MF_STRING | (enabled ? 0 : MF_GRAYED) | (check ? MF_CHECKED : 0),
                    (UIntPtr)id, text);
            // Without this the menu doesn't close when the user clicks elsewhere.
            SetForegroundWindow(_hwnd);
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_RIGHTALIGN,
                at.X, at.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            return chosen;
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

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
            }
            return IntPtr.Zero;
        }
        if (msg == TaskbarCreated && TaskbarCreated != 0)
        {
            _added = false;
            Apply();
            return IntPtr.Zero;
        }
        if (msg is WM_DPICHANGED or WM_SETTINGCHANGE) AppearanceChanged?.Invoke();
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
