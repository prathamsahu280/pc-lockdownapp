using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace DesignerLockdown.Common;

/// <summary>
/// Lists the SIDs of a local group's members (e.g. "Administrators") using NetLocalGroupGetMembers.
/// Used to tell the OWNER's account apart from the restricted user's, so per-user restrictions only ever
/// land on the restricted account.
/// </summary>
[SupportedOSPlatform("windows")]
public static class LocalGroupMembers
{
    private const int MAX_PREFERRED_LENGTH = -1;
    private const int NERR_Success = 0;
    private const int ERROR_MORE_DATA = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct LOCALGROUP_MEMBERS_INFO_0
    {
        public IntPtr lgrmi0_sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(
        string? serverName, string localGroupName, int level, out IntPtr buf,
        int prefMaxLen, out int entriesRead, out int totalEntries, IntPtr resumeHandle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    /// <summary>SID strings of every member of the named local group. Empty on any failure.</summary>
    public static IEnumerable<string> Enumerate(string groupName)
    {
        var results = new List<string>();
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int status = NetLocalGroupGetMembers(null, groupName, 0, out buffer,
                MAX_PREFERRED_LENGTH, out int read, out _, IntPtr.Zero);
            if (status != NERR_Success && status != ERROR_MORE_DATA) return results;

            int size = Marshal.SizeOf<LOCALGROUP_MEMBERS_INFO_0>();
            for (int i = 0; i < read; i++)
            {
                var entry = Marshal.PtrToStructure<LOCALGROUP_MEMBERS_INFO_0>(buffer + i * size);
                if (entry.lgrmi0_sid == IntPtr.Zero) continue;
                try { results.Add(new SecurityIdentifier(entry.lgrmi0_sid).Value); }
                catch { }
            }
        }
        catch { /* group missing / access denied - treat as "no members known" */ }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }

        return results;
    }
}
