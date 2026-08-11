using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;
using Microsoft.Win32;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Blocks known remote-control tools from launching via the per-user Explorer "DisallowRun" policy
/// (works on Home, re-asserted every cycle). The live process-kill sweep in ProcessGuard is the
/// enforcement backstop for anything that slips past. UltraViewer (owner's remote-in for testing) is
/// in AllowedBinaries and therefore never listed here.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RemoteToolBlocker : IEnforcer
{
    private readonly AppLogger _log;
    public string Name => "RemoteTools";

    private const string ExplorerPol = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string DisallowRunKey = ExplorerPol + @"\DisallowRun";

    public RemoteToolBlocker(AppLogger log) => _log = log;

    public int Reconcile(PolicyConfig cfg, bool dryRun)
    {
        if (!cfg.RemoteTools.BlockRemoteControlApps) return 0;

        var allowed = new HashSet<string>(cfg.RemoteTools.AllowedBinaries, StringComparer.OrdinalIgnoreCase);
        var blocked = cfg.RemoteTools.BlockedBinaries
            .Where(b => !allowed.Contains(b) && !allowed.Contains(StripExe(b)))
            .Select(b => b.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? b : b + ".exe")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (blocked.Count == 0) return 0;

        int changes = 0;
        foreach (string sid in RegOps.RealUserSids())
            changes += ApplyForUser(sid, blocked, dryRun);
        return changes;
    }

    private int ApplyForUser(string sid, List<string> blocked, bool dryRun)
    {
        int changes = 0;

        // Enable the DisallowRun policy.
        int? enabled = RegOps.ReadDword(Registry.Users, sid + "\\" + ExplorerPol, "DisallowRun");
        if (enabled != 1)
        {
            _log.Info($"[RemoteTools] HKU\\{sid}\\...\\Explorer\\DisallowRun = 1{(dryRun ? "  (dry-run)" : "")}");
            if (!dryRun) RegOps.SetDword(Registry.Users, sid + "\\" + ExplorerPol, "DisallowRun", 1);
            changes++;
        }

        // Populate the disallowed-executable list (values "1","2",...).
        string listPath = sid + "\\" + DisallowRunKey;
        for (int i = 0; i < blocked.Count; i++)
        {
            string valueName = (i + 1).ToString();
            string current = RegOps.ReadString(Registry.Users, listPath, valueName) ?? "";
            if (!string.Equals(current, blocked[i], StringComparison.OrdinalIgnoreCase))
            {
                _log.Info($"[RemoteTools] disallow {blocked[i]} for {sid}{(dryRun ? "  (dry-run)" : "")}");
                if (!dryRun) RegOps.SetString(Registry.Users, listPath, valueName, blocked[i]);
                changes++;
            }
        }

        return changes;
    }

    private static string StripExe(string s) =>
        s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
}
