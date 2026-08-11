using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using DesignerLockdown.Common;

namespace DesignerLockdown.Service.Native;

/// <summary>
/// Lets the SYSTEM service start a GUI process on the interactive user's desktop (needed to relaunch the
/// Login Gate if the designer kills it). Uses WTSQueryUserToken + CreateProcessAsUser — the standard,
/// documented way for a service to spawn into a user session.
/// </summary>
[SupportedOSPlatform("windows")]
public static class SessionLauncher
{
    public static uint ActiveConsoleSession => WTSGetActiveConsoleSessionId();

    /// <summary>True if a real interactive user is signed in at the console (not the login screen / 0xFFFFFFFF).</summary>
    public static bool HasActiveUserSession(out uint sessionId)
    {
        sessionId = WTSGetActiveConsoleSessionId();
        return sessionId != 0xFFFFFFFF;
    }

    /// <summary>Is the user in the given session a member of the local Administrators group?</summary>
    public static bool IsSessionUserAdmin(uint sessionId)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!WTSQueryUserToken(sessionId, out token)) return false;
            using var id = new WindowsIdentity(token);
            // Must recognise a non-elevated admin too (deny-only Administrators SID), else the guardian keeps
            // relaunching the gate onto the owner's own desktop.
            return AdminCheck.IsAdministrator(id);
        }
        catch { return false; }
        finally { if (token != IntPtr.Zero) CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTSINFO
    {
        public int State;
        public int SessionId;
        public int IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames;
        public int IncomingCompressedBytes, OutgoingCompressedBytes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string WinStationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string UserName;
        public long ConnectTime, DisconnectTime, LastInputTime, LogonTime, CurrentTime;
    }

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, uint sessionId, int infoClass,
        out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    /// <summary>
    /// Minutes since the user last touched the keyboard/mouse in this session, or null if unavailable.
    /// Lets the service re-lock an unattended machine without anything running in the user's session.
    /// </summary>
    public static double? GetSessionIdleMinutes(uint sessionId)
    {
        IntPtr buf = IntPtr.Zero;
        try
        {
            const int WTSSessionInfo = 24;
            if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, WTSSessionInfo, out buf, out int len)) return null;
            if (len < Marshal.SizeOf<WTSINFO>()) return null;

            var info = Marshal.PtrToStructure<WTSINFO>(buf);
            if (info.LastInputTime <= 0 || info.CurrentTime <= 0) return null;

            double minutes = (info.CurrentTime - info.LastInputTime) / (double)TimeSpan.TicksPerMinute;
            return minutes >= 0 ? minutes : null;
        }
        catch { return null; }
        finally { if (buf != IntPtr.Zero) WTSFreeMemory(buf); }
    }

    /// <summary>Launch <paramref name="exePath"/> as the interactive user in <paramref name="sessionId"/>.</summary>
    public static bool LaunchAsSessionUser(uint sessionId, string exePath, out string error)
    {
        error = "";
        IntPtr userToken = IntPtr.Zero, primaryToken = IntPtr.Zero, envBlock = IntPtr.Zero;
        try
        {
            if (!WTSQueryUserToken(sessionId, out userToken))
            { error = $"WTSQueryUserToken failed ({Marshal.GetLastWin32Error()})"; return false; }

            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>() };
            if (!DuplicateTokenEx(userToken, TOKEN_ALL_ACCESS, ref sa,
                    SecurityImpersonation, TokenPrimary, out primaryToken))
            { error = $"DuplicateTokenEx failed ({Marshal.GetLastWin32Error()})"; return false; }

            CreateEnvironmentBlock(out envBlock, primaryToken, false);

            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            string workDir = Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory;

            bool ok = CreateProcessAsUser(
                primaryToken, exePath, null, IntPtr.Zero, IntPtr.Zero, false,
                CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_CONSOLE, envBlock, workDir,
                ref si, out var pi);

            if (!ok) { error = $"CreateProcessAsUser failed ({Marshal.GetLastWin32Error()})"; return false; }

            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            if (userToken != IntPtr.Zero) CloseHandle(userToken);
        }
    }

    // ---- P/Invoke ----
    private const uint TOKEN_ALL_ACCESS = 0x000F01FF;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NEW_CONSOLE = 0x00000010;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;

    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess,
        ref SECURITY_ATTRIBUTES lpTokenAttributes, int impersonationLevel, int tokenType, out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr hToken, string? appName, string? cmdLine,
        IntPtr procAttrs, IntPtr threadAttrs, bool inheritHandles, uint creationFlags, IntPtr environment,
        string? currentDir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool DestroyEnvironmentBlock(IntPtr env);

    [StructLayout(LayoutKind.Sequential)] private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }
    [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess; public IntPtr hThread; public uint dwProcessId; public uint dwThreadId; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string lpReserved; public string lpDesktop; public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
}
