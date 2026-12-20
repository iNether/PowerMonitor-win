// SPDX-License-Identifier: GPL-2.0-or-later
// Shutting Windows down for a low battery, forced: open apps are closed even if one would
// hold up a normal shutdown, so unsaved work is lost. Any signed-in user may shut the PC
// down, so no administrator rights are needed: the process only switches on the shutdown
// privilege it already holds. Three ways, each tried if the one before fails, and each
// written to control.log.

using System.ComponentModel;
using System.Runtime.InteropServices;
using Bluetti.Core.LocalApi;

namespace PowerMonitor;

static class SystemShutdown
{
    const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 2;
    const uint EWX_SHUTDOWN = 0x1, EWX_FORCE = 0x4, EWX_POWEROFF = 0x8;
    // Planned, for the power supply: what the event log shows as the reason.
    const uint SHTDN_REASON_MAJOR_POWER = 0x00060000, SHTDN_REASON_MINOR_ENVIRONMENT = 0x0000000C, SHTDN_REASON_FLAG_PLANNED = 0x80000000;
    const uint Reason = SHTDN_REASON_MAJOR_POWER | SHTDN_REASON_MINOR_ENVIRONMENT | SHTDN_REASON_FLAG_PLANNED;

    [StructLayout(LayoutKind.Sequential)]
    struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    struct TOKEN_PRIVILEGES { public uint Count; public LUID Luid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool LookupPrivilegeValueW(string? system, string name, out LUID luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length, IntPtr previous, IntPtr returned);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool InitiateSystemShutdownExW(string? machine, string? message, uint timeout, bool forceAppsClosed, bool reboot, uint reason);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    /// <summary>Shuts Windows down now, closing open apps. False if every way was refused.</summary>
    public static bool Force()
    {
        if (!EnablePrivilege(out var why))
            ControlLog.Note($"Shutdown: couldn't switch on the shutdown privilege ({why}); trying anyway.");
        if (ExitWindowsEx(EWX_SHUTDOWN | EWX_POWEROFF | EWX_FORCE, Reason))
        {
            ControlLog.Note("Shutdown: ExitWindowsEx, forced power off.");
            return true;
        }
        ControlLog.Note($"Shutdown: ExitWindowsEx refused ({Error()}).");
        if (InitiateSystemShutdownExW(null, null, 0, forceAppsClosed: true, reboot: false, Reason))
        {
            ControlLog.Note("Shutdown: InitiateSystemShutdownEx, apps forced closed.");
            return true;
        }
        ControlLog.Note($"Shutdown: InitiateSystemShutdownEx refused ({Error()}).");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/s /f /t 0") { UseShellExecute = false, CreateNoWindow = true });
            ControlLog.Note("Shutdown: shutdown.exe /s /f /t 0.");
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            ControlLog.Note($"Shutdown: shutdown.exe refused ({e.Message}).");
            return false;
        }
    }

    static bool EnablePrivilege(out string why)
    {
        why = "";
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
        {
            why = Error();
            return false;
        }
        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid))
            {
                why = Error();
                return false;
            }
            var state = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            // It succeeds even when the privilege isn't held; the last error says whether it was.
            var ok = AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
            var error = Marshal.GetLastWin32Error();
            if (!ok || error != 0)
            {
                why = new Win32Exception(error).Message;
                return false;
            }
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    static string Error() => new Win32Exception(Marshal.GetLastWin32Error()).Message;
}
