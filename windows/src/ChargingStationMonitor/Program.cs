// SPDX-License-Identifier: GPL-2.0-or-later
// Entry point. One copy runs at a time; a second start just exits.
// Errors at startup go to crash.log (see CrashLog.cs).

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ChargingStationMonitor;

static class Program
{
    [STAThread]
    static int Main()
    {
        CrashLog.Install();
        using var single = new Mutex(true, @"Local\ChargingStationMonitor", out var first);
        if (!first) return 0;

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new App();
            });
        }
        catch (Exception e)
        {
            CrashLog.Report("Startup error", e);
            return 1;
        }
        return 0;
    }
}
