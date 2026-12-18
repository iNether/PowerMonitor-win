// SPDX-License-Identifier: GPL-2.0-or-later
// Entry point. One copy runs at a time; a second start just exits, unless it's the
// restart after a language change, which waits for the old copy to go.
// Errors at startup go to crash.log (see CrashLog.cs).

using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PowerMonitor;

static class Program
{
    /// <summary>Passed by the app to the copy it starts when it restarts itself.</summary>
    public const string RestartArgument = "--restart";

    [STAThread]
    static int Main(string[] args)
    {
        CrashLog.Install();
        // Numbers and dates are formatted the same everywhere (the texts choose their own
        // culture); the UI culture stays Windows' display language, which picks the language.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var single = new Mutex(true, @"Local\PowerMonitor", out var first);
        if (!first && !(args.Contains(RestartArgument) && WaitFor(single))) return 0;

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

    /// <summary>Waits up to 15 seconds for the old copy to quit and let go of the mutex.</summary>
    static bool WaitFor(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(15)); }
        catch (AbandonedMutexException) { return true; }
    }
}
