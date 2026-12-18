// SPDX-License-Identifier: GPL-2.0-or-later
// Tells when a registry key's values change (RegNotifyChangeKeyValue), so the app reads
// a setting again only when Windows says it changed, instead of on every update.

using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PowerMonitor;

sealed class RegistryWatch : IDisposable
{
    const uint REG_NOTIFY_CHANGE_LAST_SET = 0x4;
    // The notice isn't tied to the thread that asked, so a thread pool thread can re-arm it.
    const uint REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    readonly RegistryKey? _key;
    readonly AutoResetEvent _signal = new(false);
    readonly RegisteredWaitHandle? _wait;
    readonly Action _changed;
    bool _disposed;

    /// <summary>Watches HKEY_CURRENT_USER\<paramref name="path"/>; <paramref name="changed"/> runs on a thread pool thread.</summary>
    public RegistryWatch(string path, Action changed)
    {
        _changed = changed;
        try { _key = Registry.CurrentUser.OpenSubKey(path); }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (_key is null || !Arm()) return;
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) =>
        {
            if (_disposed || !Arm()) return;
            _changed();
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    bool Arm() => _key is not null && RegNotifyChangeKeyValue(_key.Handle, false,
        REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, _signal.SafeWaitHandle, true) == 0;

    public void Dispose()
    {
        _disposed = true;
        _wait?.Unregister(null);
        _key?.Dispose();
        _signal.Dispose();
    }

    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
        uint filter, SafeWaitHandle eventHandle, [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
