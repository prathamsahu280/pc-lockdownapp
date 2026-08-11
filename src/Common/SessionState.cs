using System.Runtime.Versioning;

namespace DesignerLockdown.Common;

/// <summary>
/// Tracks which Windows sessions have already passed the Login Gate, so the guardian doesn't relock a
/// session the moment the gate exits after a successful sign-in. A marker is valid only for the current
/// boot (anchored to the approximate boot time), so after a reboot or a fresh login every session must
/// authenticate again.
/// </summary>
[SupportedOSPlatform("windows")]
public static class SessionState
{
    private static string Dir => Path.Combine(AppPaths.Root, "runtime");

    private static string MarkerPath(uint sessionId) => Path.Combine(Dir, $"unlocked-{sessionId}.flag");

    /// <summary>A stable per-boot token. Cached on first use so an NTP/manual clock correction mid-session
    /// can't shift the value and make an already-authenticated session look "locked" again. Both the write
    /// (mark) and read (check) now happen in the SYSTEM service, so one cached value per process is stable.
    /// Rounded to the minute to absorb any small skew.</summary>
    private static string? _bootId;
    public static string BootId()
    {
        if (_bootId is not null) return _bootId;
        DateTime boot = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        long rounded = boot.Ticks / TimeSpan.TicksPerMinute;
        return _bootId = rounded.ToString();
    }

    /// <summary>Called by the gate after a valid sign-in to mark this session unlocked for this boot.</summary>
    public static void MarkUnlocked(uint sessionId)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(MarkerPath(sessionId), BootId());
        }
        catch { /* non-fatal: worst case the guardian relaunches once more */ }
    }

    /// <summary>Forget that a session authenticated, so the gate is shown again (used by auto-lock on idle).</summary>
    public static void ClearUnlocked(uint sessionId)
    {
        try { File.Delete(MarkerPath(sessionId)); } catch { }
    }

    /// <summary>True if the session already authenticated during the current boot.</summary>
    public static bool IsUnlocked(uint sessionId)
    {
        try
        {
            string p = MarkerPath(sessionId);
            return File.Exists(p) && File.ReadAllText(p).Trim() == BootId();
        }
        catch { return false; }
    }
}
