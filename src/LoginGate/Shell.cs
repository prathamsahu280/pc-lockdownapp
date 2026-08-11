using System.Diagnostics;
using System.Runtime.Versioning;

namespace DesignerLockdown.LoginGate;

/// <summary>
/// When the gate is registered as the user's shell (Winlogon\Shell = gate.exe), Windows starts it
/// INSTEAD of explorer.exe. So on a successful unlock — or when no lock is required — we must launch
/// explorer ourselves to give the user a desktop. If explorer is already running (gate used as a
/// startup app rather than the shell), this is a no-op.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Shell
{
    public static void EnsureExplorerRunning()
    {
        try
        {
            if (Process.GetProcessesByName("explorer").Length > 0) return;
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        catch { /* best effort */ }
    }
}
