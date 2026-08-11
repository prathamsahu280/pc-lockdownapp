using System.Runtime.Versioning;
using System.Security.Principal;

namespace DesignerLockdown.Common;

/// <summary>
/// Correctly answers "is this user a member of the local Administrators group?" — EVEN when the process is
/// not elevated.
///
/// Why this exists: <see cref="WindowsPrincipal.IsInRole(WindowsBuiltInRole)"/> returns <c>false</c> for an
/// admin running a NON-elevated process, because under UAC the Administrators SID is present in the token but
/// marked "deny-only". The Login Gate used IsInRole to decide whether to skip the owner — so it did NOT skip
/// the owner and locked them out. We instead check group membership directly, which includes the deny-only
/// Administrators SID, so the owner is recognised whether elevated or not.
/// </summary>
[SupportedOSPlatform("windows")]
public static class AdminCheck
{
    public static bool IsAdministrator(WindowsIdentity id)
    {
        try
        {
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            if (id.Groups is { } groups)
            {
                foreach (var g in groups)
                    if (g == adminSid) return true;
            }
            // Elevated processes also satisfy this; harmless as a fallback.
            return new WindowsPrincipal(id).IsInRole(adminSid);
        }
        catch { return false; }
    }

    public static bool CurrentUserIsAdministrator()
    {
        try { using var id = WindowsIdentity.GetCurrent(); return IsAdministrator(id); }
        catch { return false; }
    }
}
