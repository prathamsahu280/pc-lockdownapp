using System.Runtime.Versioning;
using System.Security.Principal;

namespace DesignerLockdown.Common;

/// <summary>
/// Answers "is this the OWNER (an administrator) rather than the restricted user?" — reliably, even when
/// the calling process is NOT elevated.
///
/// Why this is subtle: under UAC an administrator's normal (unelevated) process gets a FILTERED token. The
/// Administrators SID is marked deny-only, and both <see cref="WindowsPrincipal.IsInRole(WindowsBuiltInRole)"/>
/// and <see cref="WindowsIdentity.Groups"/> then report the user as NOT an admin. The Login Gate runs
/// unelevated, so relying on either would gate the owner out of their own machine. The dependable answer is
/// actual membership of the local Administrators group, resolved by SID.
/// </summary>
[SupportedOSPlatform("windows")]
public static class AdminCheck
{
    private static readonly Dictionary<string, bool> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True if the identity belongs to the local Administrators group (elevated or not).</summary>
    public static bool IsAdministrator(WindowsIdentity id)
    {
        try
        {
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            // 1) Elevated process, or admin rights held directly — cheapest and definitive when true.
            if (new WindowsPrincipal(id).IsInRole(adminSid)) return true;

            // 2) Token groups (covers some non-filtered cases).
            if (id.Groups is { } groups)
                foreach (var g in groups)
                    if (g == adminSid) return true;

            // 3) The reliable path for an UNELEVATED administrator: real local-group membership.
            if (id.User is { } user) return SidIsAdministrator(user.Value);
        }
        catch { }
        return false;
    }

    public static bool CurrentUserIsAdministrator()
    {
        try { using var id = WindowsIdentity.GetCurrent(); return IsAdministrator(id); }
        catch { return false; }
    }

    /// <summary>
    /// True if the account behind this SID is in the local Administrators group — i.e. the OWNER, not the
    /// restricted user. Per-user restrictions (Task Manager off, forced proxy, disabled touchpad gestures,
    /// blocked RDP, killed browsers) must skip these accounts. Cached: the lookup runs every reconcile cycle.
    /// </summary>
    public static bool SidIsAdministrator(string sid)
    {
        if (string.IsNullOrWhiteSpace(sid)) return false;
        lock (_cache)
        {
            if (_cache.TryGetValue(sid, out bool hit)) return hit;
        }

        bool isAdmin = false;
        try
        {
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            string group = adminSid.Translate(typeof(NTAccount)).Value;          // e.g. BUILTIN\Administrators
            string plain = group.Contains('\\') ? group[(group.IndexOf('\\') + 1)..] : group;

            foreach (var member in LocalGroupMembers.Enumerate(plain))
            {
                if (string.Equals(member, sid, StringComparison.OrdinalIgnoreCase)) { isAdmin = true; break; }
            }
        }
        catch { isAdmin = false; }

        lock (_cache) { _cache[sid] = isAdmin; }
        return isAdmin;
    }

    /// <summary>Drop cached verdicts (e.g. after an account's group membership is changed).</summary>
    public static void ClearCache() { lock (_cache) { _cache.Clear(); } }
}
