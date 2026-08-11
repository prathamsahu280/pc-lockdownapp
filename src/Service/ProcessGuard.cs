using System.Diagnostics;
using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// The enforcement backstop for remote-control tools: a fast sweep that terminates any running process
/// whose name is on the blocklist (and not on the allowlist). Runs as SYSTEM so it can kill the
/// designer's user processes. Every kill is recorded as a bypass attempt. Skips while dry-run.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessGuard : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly AppLogger _log;

    public ProcessGuard(ConfigStore store, AppLogger log)
    {
        _store = store;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var cfg = _store.Current;
                bool remote = cfg.RemoteTools.BlockRemoteControlApps;
                bool browsers = cfg.BrowserLock.Enabled && cfg.BrowserLock.ForceFirefoxOnly;
                if (cfg.Enforcement && (remote || browsers))
                    Sweep(cfg);
            }
            catch (Exception ex)
            {
                _log.Error("[ProcessGuard] sweep failed", ex);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Sweep(PolicyConfig cfg)
    {
        var allowed = new HashSet<string>(cfg.RemoteTools.AllowedBinaries.Select(StripExe), StringComparer.OrdinalIgnoreCase);
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (cfg.RemoteTools.BlockRemoteControlApps)
            foreach (var b in cfg.RemoteTools.BlockedBinaries.Select(StripExe))
                if (!allowed.Contains(b)) blocked.Add(b);

        // Block other browsers so the locked Firefox (with our extension) can't be sidestepped.
        if (cfg.BrowserLock.Enabled && cfg.BrowserLock.ForceFirefoxOnly)
            foreach (var br in cfg.BrowserLock.BlockedBrowsers.Select(StripExe))
                if (!allowed.Contains(br)) blocked.Add(br);

        if (blocked.Count == 0) return;

        foreach (var p in Process.GetProcesses())
        {
            string name;
            try { name = p.ProcessName; }
            catch { p.Dispose(); continue; }

            if (blocked.Contains(name))
            {
                // Never kill the OWNER's processes - only the restricted user's. Otherwise the admin can't
                // run Chrome/RDP on their own session either.
                if (IsOwnerProcess(p)) { p.Dispose(); continue; }

                if (cfg.DryRun)
                {
                    _log.Info($"[ProcessGuard] would terminate {name} (pid {p.Id})  (dry-run)");
                }
                else
                {
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        _log.Warn($"[ProcessGuard] terminated blocked remote tool {name} (pid {p.Id})");
                        JsonlLog.Append(AppPaths.AuditLog,
                            AuditEvent.Create(AuditKind.BypassAttempt, $"terminated blocked remote tool {name}"));
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"[ProcessGuard] failed to kill {name} (pid {p.Id}): {ex.Message}");
                    }
                }
            }

            p.Dispose();
        }
    }

    /// <summary>True if this process belongs to an account in the local Administrators group (the owner).
    /// Resolved via the process token; on any failure we return false so enforcement still applies.</summary>
    private static bool IsOwnerProcess(Process p)
    {
        try
        {
            string? sid = ProcessOwner.GetSid(p);
            return sid is not null && AdminCheck.SidIsAdministrator(sid);
        }
        catch { return false; }
    }

    private static string StripExe(string s) =>
        s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
}
