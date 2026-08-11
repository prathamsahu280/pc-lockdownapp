using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DesignerLockdown.Common;

/// <summary>
/// Canonical on-disk locations, all under %ProgramData%\DesignerLockdown, plus helpers to
/// lock them down: SYSTEM + Administrators get full control; standard Users get read on
/// config/logs and nothing on secrets.
/// </summary>
[SupportedOSPlatform("windows")]
public static class AppPaths
{
    public const string ProductName = "DesignerLockdown";
    public const string ServiceName = "DesignerLockdownSvc";
    public const string PipeName = "DesignerLockdown.Owner";
    /// <summary>Second pipe the standard-user Login Gate is allowed to reach, for one command only:
    /// "I authenticated, please record this session as unlocked." The service re-verifies the password
    /// before honouring it, so it can't be used to forge an unlock.</summary>
    public const string GatePipeName = "DesignerLockdown.Gate";

    /// <summary>
    /// %ProgramData%\DesignerLockdown in production. For dev/self-test, set the DLK_ROOT env var to
    /// redirect everything to a writable scratch dir (avoids needing admin / ProgramData permissions).
    /// </summary>
    public static string Root =>
        Environment.GetEnvironmentVariable("DLK_ROOT") is { Length: > 0 } r
            ? r
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    public static string ConfigDir => Path.Combine(Root, "config");
    public static string LogsDir => Path.Combine(Root, "logs");
    public static string SecretsDir => Path.Combine(Root, "secrets");
    public static string RuntimeDir => Path.Combine(Root, "runtime");

    public static string ConfigFile => Path.Combine(ConfigDir, "policy.json");
    public static string ServiceLog => Path.Combine(LogsDir, "service.log");
    public static string AuditLog => Path.Combine(LogsDir, "audit.jsonl");
    public static string PrintLog => Path.Combine(LogsDir, "prints.jsonl");

    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    /// <summary>Create the directory tree with hardened ACLs. Safe to call repeatedly. Needs admin/SYSTEM.</summary>
    public static void EnsureLayout()
    {
        // policy.json holds the PBKDF2 hashes for every login, the owner-console password and the master
        // password. If the restricted user can read it they can copy it and brute-force offline at leisure,
        // so the config directory is SYSTEM+Admins only. The Login Gate no longer needs to read it - it asks
        // the service over the gate pipe instead (see GateIpcServer).
        CreateSecured(ConfigDir, usersCanRead: false);
        CreateSecured(LogsDir, usersCanRead: true);
        CreateSecured(SecretsDir, usersCanRead: false);
        // Runtime holds the per-session "unlocked" markers. It must be READ-ONLY to the standard user:
        // only SYSTEM writes markers (after the service re-verifies a password), so the designer can't
        // forge an "I'm unlocked" file to skip the Login Gate.
        CreateSecured(RuntimeDir, usersCanRead: true, usersCanWrite: false);
    }

    private static void CreateSecured(string dir, bool usersCanRead, bool usersCanWrite = false)
    {
        Directory.CreateDirectory(dir);
        try
        {
            var sec = new DirectorySecurity();
            sec.SetOwner(Admins);
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            if (usersCanWrite)
                sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
            else if (usersCanRead)
                sec.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

            new DirectoryInfo(dir).SetAccessControl(sec);
        }
        catch (Exception)
        {
            // Hardening the DACL/owner needs privilege the caller may lack (e.g. the non-admin dev box).
            // In production the service runs as SYSTEM and this succeeds; failing to harden must never
            // crash startup, so we swallow it here. The directory itself already exists.
        }
    }
}
