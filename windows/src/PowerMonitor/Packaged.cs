// SPDX-License-Identifier: GPL-2.0-or-later
// The Microsoft Store package (MSIX) of the outages build: what changes when the app runs
// from it. The Store updates it, so there's no update check; "Start with Windows" is the
// package's startup task, since Windows ignores a packaged app's Run key; and what the
// app writes to %LOCALAPPDATA% Windows keeps inside the package's own storage.

using System.Runtime.InteropServices;

namespace PowerMonitor;

static class Packaged
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref uint length, [Out] char[]? name);

    const int AppModelErrorNoPackage = 15700;

    /// <summary>Running from an installed package (the Store's), not from the zip.</summary>
    public static bool IsPackaged { get; } = Check();

    static bool Check()
    {
        try
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Where a folder under %LOCALAPPDATA% really is, for Explorer: in the package, Windows keeps
    /// the app's writes there in the package's LocalCache\Local folder. Unchanged outside a package,
    /// or when the redirected folder isn't there.
    /// </summary>
    public static string RealPath(string path)
    {
        if (!IsPackaged) return path;
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!path.StartsWith(local, StringComparison.OrdinalIgnoreCase)) return path;
            var cache = Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
            var real = Path.Join(cache, "Local", path[local.Length..].TrimStart('\\'));
            return Directory.Exists(real) ? real : path;
        }
        catch (Exception e) when (e is InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}
