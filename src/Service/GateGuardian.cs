using System.Diagnostics;
using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// Keeps the Login Gate alive and un-killable for the standard designer. Runs as SYSTEM, so it can
/// (re)launch the gate into the interactive desktop. If enforcement + login are on and accounts exist,
/// and the console user is NOT an admin, it makes sure the gate is running - relaunching it within
/// seconds if the designer manages to close it (Task Manager is already disabled for them anyway).
/// Admins (the owner) are skipped, so this can never trap you.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GateGuardian : BackgroundService
{
    private const string GateProcName = "DesignerLockdown.LoginGate";

    private readonly ConfigStore _store;
    private readonly AppLogger _log;
    private DateTime _lastLaunch = DateTime.MinValue;

    public GateGuardian(ConfigStore store, AppLogger log)
    {
        _store = store;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Tick(); } catch (Exception ex) { _log.Error("[GateGuardian] tick failed", ex); }
            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Tick()
    {
        var cfg = _store.Current;
        if (!cfg.Enforcement || !cfg.Login.Enabled || cfg.Login.AuthorizedAccounts.Count == 0)
            return;

        if (!SessionLauncher.HasActiveUserSession(out uint session))
            return;                                   // at the Windows login screen; nothing to guard yet

        if (SessionLauncher.IsSessionUserAdmin(session))
            return;                                   // owner/admin session - never gate

        if (SessionState.IsUnlocked(session))
        {
            // Auto-lock: if the machine has been left unattended for the configured number of minutes,
            // forget the unlock so the gate comes back on the next tick.
            int idleLimit = cfg.Login.AutoLockMinutes;
            if (idleLimit > 0 &&
                SessionLauncher.GetSessionIdleMinutes(session) is { } idle && idle >= idleLimit)
            {
                _log.Info($"[GateGuardian] session {session} idle {idle:F0} min (limit {idleLimit}) - re-locking");
                SessionState.ClearUnlocked(session);
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.PolicyApplied,
                    $"auto-locked idle session after {idle:F0} minutes"));
                return;   // next tick sees it as locked and relaunches the gate
            }
            return;                                   // designer already signed in this boot
        }

        if (GateRunningInSession(session))
            return;                                   // gate is up and waiting

        string gate = GatePath();
        if (!File.Exists(gate)) { _log.Warn($"[GateGuardian] gate exe not found at {gate}"); return; }

        if (cfg.DryRun)
        {
            _log.Info($"[GateGuardian] would (re)launch gate in session {session}  (dry-run)");
            return;
        }

        // Debounce so a crash-looping gate can't be spawned dozens of times a second.
        if ((DateTime.UtcNow - _lastLaunch).TotalSeconds < 2) return;
        _lastLaunch = DateTime.UtcNow;

        if (SessionLauncher.LaunchAsSessionUser(session, gate, out string err))
        {
            _log.Info($"[GateGuardian] launched gate in session {session}");
            JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.PolicyApplied, "relaunched login gate"));
        }
        else
        {
            _log.Warn($"[GateGuardian] launch failed: {err}");
        }
    }

    private static bool GateRunningInSession(uint session)
    {
        string expected = GatePath();
        foreach (var p in Process.GetProcessesByName(GateProcName))
        {
            try
            {
                if ((uint)p.SessionId != session) continue;
                // Only trust a process that IS our installed gate exe. Otherwise the designer could run a
                // decoy renamed "DesignerLockdown.LoginGate.exe" to make us think the gate is already up
                // and skip relaunching it. If we can't read the path, don't trust it (we'll relaunch; the
                // gate's per-session single-instance mutex prevents duplicates).
                string? path = p.MainModule?.FileName;
                if (path != null && string.Equals(path, expected, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return false;
    }

    private static string GatePath() =>
        Path.Combine(AppContext.BaseDirectory, "LoginGate", "DesignerLockdown.LoginGate.exe");
}
