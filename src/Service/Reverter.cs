using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Enforcers;
using DesignerLockdown.Service.Native;
using Microsoft.Win32;

namespace DesignerLockdown.Service;

/// <summary>
/// Undoes everything the enforcers apply, so uninstalling truly returns the machine to normal
/// (otherwise the USB block, firewall default-deny, proxy, etc. would persist after the service is
/// gone). Run via the "revert" CLI command from the elevated uninstaller before the service is deleted.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Reverter
{
    public static int RevertAll(AppLogger log)
    {
        int n = 0;
        n += RevertMachineRegistry(log);
        n += RevertPerUserRegistry(log);
        n += RevertFirewall(log);
        n += RevertFileProtection(log);
        n += RevertBrowserLock(log);
        log.Info($"[Revert] removed {n} enforced setting(s)");
        return n;
    }

    private static int RevertBrowserLock(AppLogger log)
    {
        // We own the Firefox distribution\policies.json entirely, so remove it to restore normal Firefox.
        var ffDir = DesignerLockdown.Service.Enforcers.BrowserLockEnforcer.FindFirefoxDir();
        if (ffDir is null) return 0;
        string policyPath = Path.Combine(ffDir, "distribution", "policies.json");
        try
        {
            if (File.Exists(policyPath)) { File.Delete(policyPath); log.Info($"[Revert] removed {policyPath}"); return 1; }
        }
        catch (Exception ex) { log.Warn($"[Revert] firefox policy revert failed: {ex.Message}"); }
        return 0;
    }

    private static int RevertFileProtection(AppLogger log)
    {
        int n = 0;
        try
        {
            if (!File.Exists(AppPaths.ConfigFile)) return 0;
            var cfg = PolicyConfig.FromJson(File.ReadAllText(AppPaths.ConfigFile));
            var p = cfg.Protection;
            if (string.IsNullOrWhiteSpace(p.DesignerAccount)) return 0;

            SecurityIdentifier sid;
            try { sid = (SecurityIdentifier)new NTAccount(p.DesignerAccount).Translate(typeof(SecurityIdentifier)); }
            catch { return 0; }

            // Use the SAME set the enforcer protected. Previously this only walked the explicit list, so with
            // "Protect all drives" (explicit list empty) NOTHING was reverted and the user was left permanently
            // unable to delete their own files after the app was removed.
            var folders = FileProtectionEnforcer.ComputeProtectedFolders(p);
            foreach (var folder in folders)
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    var di = new DirectoryInfo(folder);

                    // Remove ONLY our deny-delete ACE, never PurgeAccessRules(sid) — that would also strip
                    // legitimate permissions the user has on their own folders.
                    var sec = di.GetAccessControl(AccessControlSections.Access);
                    bool changed = false;
                    foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                    {
                        if (rule.AccessControlType != AccessControlType.Deny) continue;
                        if (!sid.Equals(rule.IdentityReference)) continue;
                        if ((rule.FileSystemRights & (FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles)) == 0) continue;
                        sec.RemoveAccessRuleSpecific(rule);
                        changed = true;
                    }
                    if (!changed) continue;

                    di.SetAccessControl(sec);
                    n++;
                    log.Info($"[Revert] cleared deny-delete on {folder}");
                }
                catch (Exception ex) { log.Warn($"[Revert] file-protection revert failed on {folder}: {ex.Message}"); }
            }

            // Also drop the audit (SACL) entries we added, and turn our auditpol subcategory back off.
            foreach (var folder in folders)
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    var di = new DirectoryInfo(folder);
                    var asec = di.GetAccessControl(AccessControlSections.Audit);
                    bool changed = false;
                    foreach (FileSystemAuditRule ar in asec.GetAuditRules(true, false, typeof(SecurityIdentifier)))
                    {
                        if (!sid.Equals(ar.IdentityReference)) continue;
                        asec.RemoveAuditRule(ar);
                        changed = true;
                    }
                    if (changed) { di.SetAccessControl(asec); log.Info($"[Revert] cleared audit rules on {folder}"); }
                }
                catch { /* auditing may not have been applied here */ }
            }
            try { Proc.Run("auditpol", "/set /subcategory:\"File System\" /failure:disable"); } catch { }
        }
        catch (Exception ex) { log.Warn($"[Revert] file-protection revert error: {ex.Message}"); }
        return n;
    }

    private static int RevertMachineRegistry(AppLogger log)
    {
        var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        int n = 0;

        // Removable storage policy classes.
        n += Del(hklm, @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices", key: true, log);

        // Individual policy values.
        (string path, string name)[] values =
        {
            (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoCDBurning"),
            (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAddPrinter"),
            (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "NoConnectedUser"),
            (@"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard"),
            (@"SOFTWARE\Policies\Microsoft\Windows\System", "EnableCdp"),
            (@"SOFTWARE\Policies\Microsoft\Windows\System", "EnableMmx"),
            (@"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC"),
            (@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "DoHPolicy"),
            (@"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode"),
            (@"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode"),
        };
        foreach (var (path, name) in values)
            if (RegOps.DeleteValue(hklm, path, name)) { n++; log.Info($"[Revert] HKLM\\{path}\\{name}"); }

        return n;
    }

    private static int RevertPerUserRegistry(AppLogger log)
    {
        int n = 0;
        foreach (string sid in RegOps.RealUserSids())
        {
            n += Del(Registry.Users, $"{sid}\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\Explorer\\DisallowRun", key: true, log);
            foreach (var (path, name) in new[]
            {
                (@"Software\Microsoft\Windows\CurrentVersion\Policies\System", "DisableTaskMgr"),
                (@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAddPrinter"),
                (@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "DisallowRun"),
                (@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyServer"),
                (@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyOverride"),
            })
                if (RegOps.DeleteValue(Registry.Users, $"{sid}\\{path}", name)) { n++; log.Info($"[Revert] HKU\\{sid}\\{path}\\{name}"); }

            // Turn the proxy back off rather than pointing at a now-dead local proxy.
            if (RegOps.SetDword(Registry.Users, $"{sid}\\Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings", "ProxyEnable", 0)) n++;
        }
        return n;
    }

    private static int RevertFirewall(AppLogger log)
    {
        int n = 0;
        foreach (var rule in new[] { "DLK-Proxy-Out", "DLK-DNS-UDP", "DLK-DNS-TCP", "DLK-Printer" })
        {
            var (code, _) = Proc.Run("netsh", $"advfirewall firewall delete rule name=\"{rule}\"");
            if (code == 0) { n++; log.Info($"[Revert] firewall rule {rule}"); }
        }
        // Restore the default: allow outbound again (inbound stays blocked, the Windows default).
        Proc.Run("netsh", "advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound");
        log.Info("[Revert] restored default outbound = allow");
        n++;
        return n;
    }

    private static int Del(RegistryKey baseKey, string path, bool key, AppLogger log)
        => (key ? RegOps.DeleteKey(baseKey, path) : false) ? 1 : 0;
}
