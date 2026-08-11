using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Stops the designer deleting or moving files out of protected folders, using an NTFS Deny-Delete ACE
/// on his account only (the owner is never affected). Also installs an audit (SACL) rule and turns on
/// file-system failure auditing so blocked delete attempts land in the Windows Security log, which the
/// DeletionAuditor mirrors into our own activity log. Idempotent and dry-run aware.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FileProtectionEnforcer : IEnforcer
{
    private readonly AppLogger _log;
    public string Name => "FileProtection";

    private const FileSystemRights DeleteRights = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;
    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
    private bool _auditPolicyOn;

    public FileProtectionEnforcer(AppLogger log) => _log = log;

    public int Reconcile(PolicyConfig cfg, bool dryRun)
    {
        var p = cfg.Protection;
        if (!p.BlockDeletion || string.IsNullOrWhiteSpace(p.DesignerAccount)) return 0;

        var folders = ComputeProtectedFolders(p);
        if (folders.Count == 0) return 0;

        // Log-only mode: don't deny anything here; the DeletionWatcher records deletions instead.
        if (p.LogOnly) return 0;

        var sid = ResolveSid(p.DesignerAccount);
        if (sid is null) { _log.Warn($"[FileProtection] could not resolve account '{p.DesignerAccount}'"); return 0; }

        int changes = 0;

        // Turn on failure auditing for the File System subcategory (once), so denied deletes are recorded.
        if (!_auditPolicyOn)
        {
            _log.Info($"[FileProtection] enable file-system failure auditing{(dryRun ? "  (dry-run)" : "")}");
            if (!dryRun) Proc.Run("auditpol", "/set /subcategory:\"File System\" /failure:enable");
            _auditPolicyOn = true;
            changes++;
        }

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) { _log.Warn($"[FileProtection] folder not found: {folder}"); continue; }
            changes += EnsureDenyDelete(folder, sid, dryRun) ? 1 : 0;
            changes += EnsureAuditRule(folder, sid, dryRun) ? 1 : 0;
        }

        return changes;
    }

    /// <summary>
    /// The full set of folders to protect: the explicit list, plus (if ProtectAllDrives) every fixed data
    /// drive root and the designer's document folders on C:. System/Windows/AppData/Temp are deliberately
    /// excluded so Windows and apps keep working.
    /// </summary>
    public static List<string> ComputeProtectedFolders(ProtectionPolicy p)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in p.ProtectedFolders)
            if (!string.IsNullOrWhiteSpace(f)) set.Add(f.TrimEnd('\\'));

        if (p.ProtectAllDrives)
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady &&
                        !string.Equals(d.RootDirectory.FullName, sysRoot, StringComparison.OrdinalIgnoreCase))
                        set.Add(d.RootDirectory.FullName);   // e.g. "D:\" (keep the root slash)
                }
                catch { }
            }
            string userDir = Path.Combine(sysRoot, "Users", p.DesignerAccount);
            foreach (var sub in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music" })
            {
                string fp = Path.Combine(userDir, sub);
                if (Directory.Exists(fp)) set.Add(fp);
            }
            string pub = Path.Combine(sysRoot, "Users", "Public");
            if (Directory.Exists(pub)) set.Add(pub);
        }

        return set.ToList();
    }

    private bool EnsureDenyDelete(string folder, SecurityIdentifier sid, bool dryRun)
    {
        try
        {
            var di = new DirectoryInfo(folder);
            var sec = di.GetAccessControl(AccessControlSections.Access);
            bool present = sec.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.IdentityReference.Equals(sid)
                          && r.AccessControlType == AccessControlType.Deny
                          && (r.FileSystemRights & FileSystemRights.Delete) != 0);
            if (present) return false;

            _log.Info($"[FileProtection] deny-delete for account on {folder}{(dryRun ? "  (dry-run)" : "")}");
            if (!dryRun)
            {
                sec.AddAccessRule(new FileSystemAccessRule(sid, DeleteRights, Inherit, PropagationFlags.None, AccessControlType.Deny));
                di.SetAccessControl(sec);
            }
            return true;
        }
        catch (Exception ex) { _log.Warn($"[FileProtection] deny-delete failed on {folder}: {ex.Message}"); return false; }
    }

    private bool EnsureAuditRule(string folder, SecurityIdentifier sid, bool dryRun)
    {
        try
        {
            var di = new DirectoryInfo(folder);
            var sec = di.GetAccessControl(AccessControlSections.Audit);
            bool present = sec.GetAuditRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAuditRule>()
                .Any(r => r.IdentityReference.Equals(sid)
                          && (r.AuditFlags & AuditFlags.Failure) != 0
                          && (r.FileSystemRights & FileSystemRights.Delete) != 0);
            if (present) return false;

            _log.Info($"[FileProtection] audit deny-delete on {folder}{(dryRun ? "  (dry-run)" : "")}");
            if (!dryRun)
            {
                sec.AddAuditRule(new FileSystemAuditRule(sid, DeleteRights, Inherit, PropagationFlags.None, AuditFlags.Failure));
                di.SetAccessControl(sec);   // needs SeSecurityPrivilege (SYSTEM has it)
            }
            return true;
        }
        catch (Exception ex) { _log.Warn($"[FileProtection] audit rule failed on {folder}: {ex.Message}"); return false; }
    }

    private static SecurityIdentifier? ResolveSid(string account)
    {
        try { return (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier)); }
        catch { }
        try { return (SecurityIdentifier)new NTAccount(Environment.MachineName, account).Translate(typeof(SecurityIdentifier)); }
        catch { return null; }
    }
}
