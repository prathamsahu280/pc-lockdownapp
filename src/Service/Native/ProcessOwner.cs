using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace DesignerLockdown.Service.Native;

/// <summary>
/// Resolves which user account a process belongs to (by SID), so enforcement can target the restricted
/// user and leave the owner's own processes alone.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ProcessOwner
{
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
        IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_USER
    {
        public SID_AND_ATTRIBUTES User;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    /// <summary>The SID string of the process owner, or null if it can't be determined.</summary>
    public static string? GetSid(Process process)
    {
        IntPtr token = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process.Handle, TOKEN_QUERY, out token)) return null;

            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int len);
            if (len <= 0) return null;

            buffer = Marshal.AllocHGlobal(len);
            if (!GetTokenInformation(token, TokenUser, buffer, len, out _)) return null;

            var tu = Marshal.PtrToStructure<TOKEN_USER>(buffer);
            if (tu.User.Sid == IntPtr.Zero) return null;
            return new SecurityIdentifier(tu.User.Sid).Value;
        }
        catch { return null; }   // access denied on SYSTEM/protected processes is expected
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }
}
