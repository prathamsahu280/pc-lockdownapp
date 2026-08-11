using System.Runtime.Versioning;
using DesignerLockdown.Common;
using Microsoft.Win32;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Applies every registry-based control: removable/USB read-only, phone/MTP + optical write blocks,
/// cloud-sync off, cloud clipboard / Nearby / Phone Link off, block Microsoft-account sign-in,
/// printer-add lockdown, DoH off, and (per logged-on user) Task Manager + add-printer lockdown.
/// Idempotent — each cycle it reads the live value and only writes (and logs) genuine drift.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryEnforcer : IEnforcer
{
    private readonly AppLogger _log;
    public string Name => "Registry";

    public RegistryEnforcer(AppLogger log) => _log = log;

    // Removable Storage Device policy classes (Deny_Write DWORD under each GUID).
    private const string RSD = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\";
    private const string RemovableDisksGuid = "{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";
    private const string CdDvdGuid          = "{53f56308-b6bf-11d0-94f2-00a0c91efb8b}";
    private const string WpdGuid1           = "{6AC27878-A6FA-4155-BA85-F98F491D4F33}";
    private const string WpdGuid2           = "{F33FDC04-D1AC-4E8E-9A30-19BBD4B108AE}";

    private const string ExplorerPolicies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string SystemPolicies   = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string WinSystemGp      = @"SOFTWARE\Policies\Microsoft\Windows\System";

    private readonly record struct Dw(string Path, string Name, int Value);
    private readonly record struct St(string Path, string Name, string Value);

    public int Reconcile(PolicyConfig cfg, bool dryRun)
        => ApplyMachine(cfg, dryRun) + ApplyPerUser(cfg, dryRun);

    private int ApplyMachine(PolicyConfig cfg, bool dryRun)
    {
        var dwords = new List<Dw>();
        var strings = new List<St>();

        var rm = cfg.RemovableMedia;
        if (rm.RemovableDiskReadOnly) dwords.Add(new(RSD + RemovableDisksGuid, "Deny_Write", 1));
        if (rm.BlockOpticalBurning)
        {
            dwords.Add(new(RSD + CdDvdGuid, "Deny_Write", 1));
            dwords.Add(new(ExplorerPolicies, "NoCDBurning", 1));
        }
        if (rm.BlockPhoneAndCameraWrite)
        {
            dwords.Add(new(RSD + WpdGuid1, "Deny_Write", 1));
            dwords.Add(new(RSD + WpdGuid2, "Deny_Write", 1));
        }

        var acc = cfg.Accounts;
        if (acc.BlockMicrosoftAccountSignIn) dwords.Add(new(SystemPolicies, "NoConnectedUser", 3));
        if (acc.BlockCloudClipboard) dwords.Add(new(WinSystemGp, "AllowCrossDeviceClipboard", 0));
        if (acc.BlockCloudClipboard || cfg.Bluetooth.BlockNearbySharing) dwords.Add(new(WinSystemGp, "EnableCdp", 0));
        if (acc.BlockPhoneLink) dwords.Add(new(WinSystemGp, "EnableMmx", 0));

        if (cfg.CloudSync.DisableOneDrive)
            dwords.Add(new(@"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC", 1));

        if (cfg.Printing.BlockAddingPrinters)
            dwords.Add(new(ExplorerPolicies, "NoAddPrinter", 1));

        // Wireless display / Miracast projection.
        if (cfg.Bluetooth.BlockWirelessDisplayCasting)
        {
            dwords.Add(new(@"SOFTWARE\Policies\Microsoft\Windows\Connect", "AllowProjectionToPC", 0));
            dwords.Add(new(@"SOFTWARE\Policies\Microsoft\Windows\Connect", "RequirePinForPairing", 2));
        }

        // Adobe Creative Cloud file sync (best-effort: CC honours this per-machine switch; activation and
        // licensing traffic share hostnames with sync, so it can't be split at the network layer).
        if (cfg.CloudSync.DisableAdobeCreativeCloudSync)
            dwords.Add(new(@"SOFTWARE\Policies\Adobe\CreativeCloud", "DisableFileSync", 1));

        if (cfg.Network.DisableDoh)
        {
            dwords.Add(new(@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "DoHPolicy", 1)); // 1 = prohibit DoH
            strings.Add(new(@"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode", "off"));
            strings.Add(new(@"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", "off"));
        }

        int changes = 0;
        foreach (var d in dwords.Distinct()) changes += ApplyDwordHklm(d, dryRun) ? 1 : 0;
        foreach (var s in strings.Distinct()) changes += ApplyStringHklm(s, dryRun) ? 1 : 0;
        return changes;
    }

    private int ApplyPerUser(PolicyConfig cfg, bool dryRun)
    {
        var userDwords = new List<Dw>();
        var userStrings = new List<St>();

        if (cfg.Login.DisableTaskManager)
            userDwords.Add(new(@"Software\Microsoft\Windows\CurrentVersion\Policies\System", "DisableTaskMgr", 1));
        if (cfg.Printing.BlockAddingPrinters)
            userDwords.Add(new(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAddPrinter", 1));

        // Close the "switch virtual desktop to escape the login gate" bypass. The keyboard hook handles
        // Win+Tab etc.; these kill the TOUCHPAD equivalent (3/4-finger slide switches desktops) and hide the
        // Task View button so a new desktop can't be spun up from the taskbar either.
        if (cfg.Login.Enabled)
        {
            const string ptp = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
            userDwords.Add(new(ptp, "FourFingerSlideEnabled", 0));
            userDwords.Add(new(ptp, "ThreeFingerSlideEnabled", 0));
            userDwords.Add(new(ptp, "FourFingerTapEnabled", 0));
            userDwords.Add(new(ptp, "ThreeFingerTapEnabled", 0));
            userDwords.Add(new(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowTaskViewButton", 0));
        }

        // Point the user's apps at the local allowlist proxy (WinINET) in whitelist mode. In open-web mode
        // there's no proxy (Firefox goes out directly), so we must set ProxyEnable=0 — otherwise turning
        // whitelist off would leave the browser pointing at a dead proxy port with no internet.
        const string inet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        if (cfg.Network.WhitelistOnly)
        {
            userDwords.Add(new(inet, "ProxyEnable", 1));
            userStrings.Add(new(inet, "ProxyServer", $"127.0.0.1:{cfg.Network.ProxyPort}"));
            // Reach loopback DIRECTLY (not through the proxy) so the local extension host + proxy itself work.
            userStrings.Add(new(inet, "ProxyOverride", "127.0.0.1;localhost"));
        }
        else
        {
            userDwords.Add(new(inet, "ProxyEnable", 0));
        }

        if (userDwords.Count == 0 && userStrings.Count == 0) return 0;

        int changes = 0;
        foreach (string sid in RealUserSids())
        {
            foreach (var d in userDwords)
                changes += ApplyDwordUser(sid, d, dryRun) ? 1 : 0;
            foreach (var s in userStrings)
                changes += ApplyStringUser(sid, s, dryRun) ? 1 : 0;
        }
        return changes;
    }

    private static IEnumerable<string> RealUserSids()
    {
        string[] names;
        try { names = Registry.Users.GetSubKeyNames(); }
        catch { yield break; }

        // Skip accounts in the local Administrators group: those belong to the OWNER. Without this the owner
        // also loses Task Manager, gets forced through the proxy and has touchpad gestures disabled.
        foreach (var n in names)
            if (n.StartsWith("S-1-5-21-", StringComparison.Ordinal) &&
                !n.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase) &&
                !AdminCheck.SidIsAdministrator(n))
                yield return n;
    }

    // ---- primitives ----

    private bool ApplyDwordHklm(Dw d, bool dryRun)
    {
        int? current = ReadDword(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), d.Path, d.Name);
        if (current == d.Value) return false;
        _log.Info($"[Registry] HKLM\\{d.Path}\\{d.Name}: {(current?.ToString() ?? "unset")} -> {d.Value}{(dryRun ? "  (dry-run)" : "")}");
        if (dryRun) return true;
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(d.Path, writable: true);
            k!.SetValue(d.Name, d.Value, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) { _log.Warn($"[Registry] set failed HKLM\\{d.Path}\\{d.Name}: {ex.Message}"); return false; }
    }

    private bool ApplyStringHklm(St s, bool dryRun)
    {
        string? current = ReadString(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), s.Path, s.Name);
        if (string.Equals(current, s.Value, StringComparison.OrdinalIgnoreCase)) return false;
        _log.Info($"[Registry] HKLM\\{s.Path}\\{s.Name}: {(current ?? "unset")} -> {s.Value}{(dryRun ? "  (dry-run)" : "")}");
        if (dryRun) return true;
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(s.Path, writable: true);
            k!.SetValue(s.Name, s.Value, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) { _log.Warn($"[Registry] set failed HKLM\\{s.Path}\\{s.Name}: {ex.Message}"); return false; }
    }

    private bool ApplyDwordUser(string sid, Dw d, bool dryRun)
    {
        string full = sid + "\\" + d.Path;
        int? current = ReadDword(Registry.Users, full, d.Name);
        if (current == d.Value) return false;
        _log.Info($"[Registry] HKU\\{full}\\{d.Name}: {(current?.ToString() ?? "unset")} -> {d.Value}{(dryRun ? "  (dry-run)" : "")}");
        if (dryRun) return true;
        try
        {
            using var k = Registry.Users.CreateSubKey(full, writable: true);
            k!.SetValue(d.Name, d.Value, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex) { _log.Warn($"[Registry] set failed HKU\\{full}\\{d.Name}: {ex.Message}"); return false; }
    }

    private bool ApplyStringUser(string sid, St s, bool dryRun)
    {
        string full = sid + "\\" + s.Path;
        string? current = ReadString(Registry.Users, full, s.Name);
        if (string.Equals(current, s.Value, StringComparison.OrdinalIgnoreCase)) return false;
        _log.Info($"[Registry] HKU\\{full}\\{s.Name}: {(current ?? "unset")} -> {s.Value}{(dryRun ? "  (dry-run)" : "")}");
        if (dryRun) return true;
        try
        {
            using var k = Registry.Users.CreateSubKey(full, writable: true);
            k!.SetValue(s.Name, s.Value, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) { _log.Warn($"[Registry] set failed HKU\\{full}\\{s.Name}: {ex.Message}"); return false; }
    }

    private static int? ReadDword(RegistryKey baseKey, string path, string name)
    {
        try
        {
            using var k = baseKey.OpenSubKey(path);
            object? v = k?.GetValue(name);
            return v is null ? null : Convert.ToInt32(v);
        }
        catch { return null; }
    }

    private static string? ReadString(RegistryKey baseKey, string path, string name)
    {
        try
        {
            using var k = baseKey.OpenSubKey(path);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }
}
