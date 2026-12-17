// SPDX-License-Identifier: GPL-2.0-or-later
// The right-click menu of the tray icon and the taskbar strip, drawn by WinUI so
// it looks like Windows 11's own menus (rounded, acrylic, light or dark with the
// system). A MenuFlyout needs a WinUI window to open from, so it opens from a
// see-through window placed under the pointer and pops out of it as its own window.

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

namespace PowerMonitor;

/// <summary>One line of the menu: a command, a check box, one of a group of choices, or a separator (no text).</summary>
sealed record MenuEntry(string? Text, Action? Run = null, string? Glyph = null, bool Enabled = true,
    bool? Checked = null, string? Group = null)
{
    public static readonly MenuEntry Separator = new((string?)null);
}

sealed class MenuWindow : Window
{
    readonly Grid _root = new();
    readonly IntPtr _hwnd;
    // Quit closes this window, and the menu's Closed event can come after that, when the
    // window has no AppWindow any more.
    bool _closed;
    MenuFlyout? _menu;

    public MenuWindow()
    {
        Content = _root;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        // Windows won't make a window this small (it keeps a minimum size), and an
        // empty WinUI window paints black: make it fully see-through instead. The
        // menu itself is a window of its own, so it still shows.
        var style = (long)Native.GetWindowLongPtrW(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtrW(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(style | Native.WS_EX_LAYERED));
        Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Native.LWA_ALPHA);
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            HideWindow();
        };
        Closed += (_, _) => _closed = true;
        // Clicking anywhere else takes focus away: close the menu, as Windows' own do.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) _menu?.Hide();
        };
    }

    /// <summary>Opens the menu at the point (physical pixels), as the shell opens tray menus.</summary>
    public void Show(Native.POINT at, MenuEntry[] entries)
    {
        _menu?.Hide();
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        foreach (var entry in entries) menu.Items.Add(Item(entry));
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_menu, menu)) HideWindow();
        };
        _menu = menu;

        // Open away from the screen edge the point is near: above and to the left of
        // a pointer on a bottom-right taskbar, and so on for the other corners.
        var area = DisplayArea.GetFromPoint(new PointInt32(at.X, at.Y), DisplayAreaFallback.Nearest).OuterBounds;
        var below = at.Y < area.Y + area.Height / 2;
        var right = at.X < area.X + area.Width / 2;
        var placement = (below, right) switch
        {
            (true, true) => FlyoutPlacementMode.BottomEdgeAlignedLeft,
            (true, false) => FlyoutPlacementMode.BottomEdgeAlignedRight,
            (false, true) => FlyoutPlacementMode.TopEdgeAlignedLeft,
            (false, false) => FlyoutPlacementMode.TopEdgeAlignedRight,
        };

        AppWindow.MoveAndResize(new RectInt32(at.X, at.Y, 1, 1));
        AppWindow.Show(true);
        Activate();
        // The click was ours, so Windows lets this window come to the front; without
        // it the menu wouldn't close when the user clicks elsewhere.
        Native.SetForegroundWindow(_hwnd);
        void Open()
        {
            if (!ReferenceEquals(_menu, menu)) return;
            menu.ShowAt(_root, new FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(0, 0),
                Placement = placement,
                ShowMode = FlyoutShowMode.Standard,
            });
        }
        // The window's content needs a layout pass before anything can open from it.
        if (_root.XamlRoot is null)
        {
            void Loaded(object sender, RoutedEventArgs e)
            {
                _root.Loaded -= Loaded;
                Open();
            }
            _root.Loaded += Loaded;
        }
        else Open();
    }

    /// <summary>Hides the window under the menu.</summary>
    void HideWindow()
    {
        _menu = null;
        if (_closed || AppWindow is not { } window) return;
        if (window.IsVisible) window.Hide();
    }

    static MenuFlyoutItemBase Item(MenuEntry entry)
    {
        if (entry.Text is null) return new MenuFlyoutSeparator();
        MenuFlyoutItem item = entry switch
        {
            { Group: { } group } => new RadioMenuFlyoutItem { GroupName = group, IsChecked = entry.Checked == true },
            { Checked: { } on } => new ToggleMenuFlyoutItem { IsChecked = on },
            _ => new MenuFlyoutItem(),
        };
        item.Text = entry.Text;
        item.IsEnabled = entry.Enabled;
        if (entry.Glyph is { } glyph) item.Icon = new FontIcon { Glyph = glyph };
        if (entry.Run is { } run) item.Click += (_, _) => run();
        return item;
    }
}
