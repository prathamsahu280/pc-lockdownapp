using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Whitelist-only networking via Windows Firewall: outbound DEFAULT-DENY on all profiles, then a
/// tight set of allow rules — only the service's own process (which hosts the allowlist proxy) may
/// reach 80/443, DNS is permitted so names resolve, and an optional network-printer IP is exempted.
/// Everything else fails closed. Copying to another PC over SMB is blocked implicitly by default-deny.
///
/// All changes are made through netsh with a "DLK-" rule prefix so they're easy to identify and remove.
/// In dry-run it only logs the exact commands it would run.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FirewallManager : IEnforcer
{
    private readonly AppLogger _log;
    public string Name => "Firewall";

    private const string Prefix = "DLK-";
    private bool _defaultPolicyLogged;

    // Caches so we don't rescan Program Files or shell out to netsh every 20s cycle.
    private readonly Dictionary<string, List<string>> _appPathCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _rulesEnsured = new(StringComparer.OrdinalIgnoreCase);
    private int _cycle;

    public FirewallManager(AppLogger log) => _log = log;

    private bool _reverted;

    public int Reconcile(PolicyConfig cfg, bool dryRun)
    {
        var net = cfg.Network;
        // Egress control runs in BOTH modes: whitelist (browser via proxy) and open-web (managed Firefox
        // direct, filtered by its own block list). Either way outbound is default-deny with a tight allowlist,
        // so CLI tools, desktop uploaders, other/portable browsers, SMB, etc. simply can't reach the internet.
        bool wantEgress = cfg.Enforcement && (net.WhitelistOnly || net.OpenWebMode);

        if (!wantEgress)
            return RevertEgress(dryRun);   // protection off / break-glass -> restore normal internet

        _reverted = false;
        int changes = 0;

        // 1. Outbound default-deny (inbound already blocks by default). Idempotent; log/count once.
        if (!_defaultPolicyLogged)
        {
            _log.Info($"[Firewall] set all profiles: block inbound + block outbound{(dryRun ? "  (dry-run)" : "")}");
            _defaultPolicyLogged = true;
            changes++;
            if (!dryRun)
                Proc.Run("netsh", "advfirewall set allprofiles firewallpolicy blockinbound,blockoutbound");
        }
        else if (!dryRun && (_cycle % 15) == 0)
        {
            // Re-assert periodically (not every ~20s cycle) so drift is still corrected without shelling
            // out to netsh constantly.
            Proc.Run("netsh", "advfirewall set allprofiles firewallpolicy blockinbound,blockoutbound");
        }

        // 2. Allow the ONE controlled web path out.
        string self = Environment.ProcessPath ?? "";
        if (net.WhitelistOnly)
        {
            // Whitelist mode: only the service process (hosts the allowlist proxy) reaches the web; the
            // browser is pointed at it. Firefox itself is NOT allowed out directly.
            changes += EnsureProgramAllow($"{Prefix}Proxy-Out", self, "80,443", dryRun);
        }
        else // OpenWebMode
        {
            // Open-web mode: the managed Firefox reaches the web directly (filtered by its WebsiteFilter
            // block list + the extension's share block). No generic proxy, so curl/PowerShell/other apps
            // still can't get out — only this exact firefox.exe by full path.
            string? ffDir = BrowserLockEnforcer.FindFirefoxDir();
            if (ffDir is not null)
                changes += EnsureProgramAllow($"{Prefix}Firefox-Out", Path.Combine(ffDir, "firefox.exe"), "80,443", dryRun);
            else
                _log.Warn("[Firewall] open-web mode: managed Firefox not found; browser has no internet until installed");
        }

        // 3. Allow DNS so names resolve.
        changes += EnsurePortAllow($"{Prefix}DNS-UDP", "UDP", "53", dryRun);
        changes += EnsurePortAllow($"{Prefix}DNS-TCP", "TCP", "53", dryRun);

        // 4. Optional network-printer exemption (so print to a LAN printer still works).
        if (!string.IsNullOrWhiteSpace(net.NetworkPrinterIp))
            changes += EnsureRemoteIpAllow($"{Prefix}Printer", net.NetworkPrinterIp!, dryRun);

        // 5. Allowed native apps (design-tool activators; UltraViewer if listed): direct outbound allow.
        //    These make direct socket connections, so without this they fail closed. This is what lets
        //    Photoshop / CorelDRAW / Affinity license checks (and UltraViewer remote-in) work.
        //    Path resolution is cached; we only re-scan periodically so an app installed later is picked up.
        _cycle++;
        bool rescan = (_cycle % 30) == 1;   // ~ every 30 cycles (10 min at 20s)
        foreach (string app in net.AllowedApps)
        {
            if (rescan || !_appPathCache.ContainsKey(app))
                _appPathCache[app] = ResolveAppPaths(app).ToList();

            int idx = 0;
            foreach (string path in _appPathCache[app])
            {
                string rule = $"{Prefix}App-{SafeName(app)}-{idx++}";
                if (_rulesEnsured.Contains(rule)) continue;   // already added this service lifetime
                changes += EnsureProgramAllow(rule, path, "80,443", dryRun);
                if (!dryRun) _rulesEnsured.Add(rule);
            }
        }

        return changes;
    }

    /// <summary>Undo the egress lockdown so the machine has NORMAL internet again. Called when protection is
    /// turned off or break-glass fires — otherwise the firewall would stay default-deny and leave the PC with
    /// no internet even though the owner "turned it off".</summary>
    private int RevertEgress(bool dryRun)
    {
        if (_reverted) return 0;
        _log.Info($"[Firewall] revert: restore outbound + remove DLK rules{(dryRun ? "  (dry-run)" : "")}");
        if (!dryRun)
        {
            Proc.Run("netsh", "advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound");
            // Delete every rule we might have added (ignore "not found").
            foreach (var name in new[] { $"{Prefix}Proxy-Out", $"{Prefix}Firefox-Out", $"{Prefix}DNS-UDP", $"{Prefix}DNS-TCP", $"{Prefix}Printer" })
                Proc.Run("netsh", $"advfirewall firewall delete rule name=\"{name}\"");
            foreach (var rule in _rulesEnsured)
                Proc.Run("netsh", $"advfirewall firewall delete rule name=\"{rule}\"");
        }
        _rulesEnsured.Clear();
        _defaultPolicyLogged = false;
        _reverted = true;
        return 1;
    }

    /// <summary>Resolve an app's exe name to full path(s): running processes first, then common install dirs.</summary>
    private static IEnumerable<string> ResolveAppPaths(string name)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string bare = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

        // Running processes give the most reliable path.
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(bare))
            {
                try { if (p.MainModule?.FileName is { Length: > 0 } fn) found.Add(fn); } catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        // Common install locations (covers apps that aren't currently running).
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        foreach (var root in roots.Where(r => r.Length > 0))
        {
            try
            {
                foreach (var hit in Directory.EnumerateFiles(root, bare + ".exe", SearchOption.AllDirectories))
                    found.Add(hit);
            }
            catch { /* access denied on some subdirs is fine */ }
        }

        return found;
    }

    private static string SafeName(string s)
    {
        var chars = s.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray();
        return new string(chars);
    }

    private int EnsureProgramAllow(string name, string program, string ports, bool dryRun)
    {
        if (RuleExists(name)) return 0;
        string cmd = $"advfirewall firewall add rule name=\"{name}\" dir=out action=allow " +
                     $"program=\"{program}\" protocol=TCP remoteport={ports} enable=yes";
        return RunAdd(name, cmd, dryRun);
    }

    private int EnsurePortAllow(string name, string protocol, string ports, bool dryRun)
    {
        if (RuleExists(name)) return 0;
        string cmd = $"advfirewall firewall add rule name=\"{name}\" dir=out action=allow " +
                     $"protocol={protocol} remoteport={ports} enable=yes";
        return RunAdd(name, cmd, dryRun);
    }

    private int EnsureRemoteIpAllow(string name, string ip, bool dryRun)
    {
        if (RuleExists(name)) return 0;
        string cmd = $"advfirewall firewall add rule name=\"{name}\" dir=out action=allow " +
                     $"remoteip={ip} enable=yes";
        return RunAdd(name, cmd, dryRun);
    }

    private int RunAdd(string name, string cmd, bool dryRun)
    {
        _log.Info($"[Firewall] add rule {name}{(dryRun ? "  (dry-run)" : "")}");
        if (!dryRun)
        {
            var (code, output) = Proc.Run("netsh", cmd);
            if (code != 0) _log.Warn($"[Firewall] add {name} failed ({code}): {output}");
        }
        return 1;
    }

    private static bool RuleExists(string name)
    {
        var (code, output) = Proc.Run("netsh", $"advfirewall firewall show rule name=\"{name}\"");
        // netsh returns non-zero and "No rules match..." when the rule is absent.
        return code == 0 && output.Contains(name, StringComparison.OrdinalIgnoreCase);
    }
}
