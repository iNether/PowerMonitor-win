// SPDX-License-Identifier: GPL-2.0-or-later
// Gives memory back while the app only sits in the tray. Opening the window or Settings
// builds UI that .NET and Windows keep around afterwards; a few seconds after the last
// one closes (and once after startup) the garbage collector compacts and returns its
// free memory, and Windows is told it may take back the pages the app isn't using.
// Pages the strip still draws with come back on their own.

using System.Runtime;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace PowerMonitor;

sealed class MemoryTrim
{
    static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);
    readonly DispatcherQueueTimer _timer;
    readonly Func<bool> _busy;

    /// <param name="busy">True while a window is open: nothing is trimmed then.</param>
    public MemoryTrim(DispatcherQueue ui, Func<bool> busy)
    {
        _busy = busy;
        _timer = ui.CreateTimer();
        _timer.Interval = Delay;
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => { if (!_busy()) Now(); };
    }

    /// <summary>Trims a few seconds from now, after a window's closing animation.</summary>
    public void Soon()
    {
        _timer.Stop();
        _timer.Start();
    }

    public static void Now()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
