// The app's own icon (Assets/PowerMonitor.svg, rendered to PowerMonitor.ico at
// 16 to 256 px): on the .exe, the window title bars and the taskbar buttons. The tray
// icon is drawn live (battery or bolt) and doesn't use it.

using Microsoft.UI.Windowing;

namespace PowerMonitor;

static class AppIcon
{
    static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "PowerMonitor.ico");

    /// <summary>Gives <paramref name="window"/> the app's icon; leaves it as it is if the file is missing.</summary>
    public static void Apply(AppWindow window)
    {
        if (File.Exists(Path)) window.SetIcon(Path);
    }
}
