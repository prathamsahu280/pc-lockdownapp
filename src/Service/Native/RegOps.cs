using System.Runtime.Versioning;
using DesignerLockdown.Common;
using Microsoft.Win32;

namespace DesignerLockdown.Service.Native;

/// <summary>Shared registry primitives used by the enforcers (read-then-write-on-drift, per-user hives).</summary>
[SupportedOSPlatform("windows")]
public static class RegOps
{
    /// <summary>SIDs of real interactive users with a loaded hive under HKEY_USERS.</summary>
    public static IEnumerable<string> RealUserSids()
    {
        string[] names;
        try { names = Registry.Users.GetSubKeyNames(); }
        catch { yield break; }

        foreach (var n in names)
            if (n.StartsWith("S-1-5-21-", StringComparison.Ordinal) &&
                !n.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase) &&
                !AdminCheck.SidIsAdministrator(n))   // never restrict the OWNER's own account
                yield return n;
    }

    public static int? ReadDword(RegistryKey baseKey, string path, string name)
    {
        try
        {
            using var k = baseKey.OpenSubKey(path);
            object? v = k?.GetValue(name);
            return v is null ? null : Convert.ToInt32(v);
        }
        catch { return null; }
    }

    public static string? ReadString(RegistryKey baseKey, string path, string name)
    {
        try
        {
            using var k = baseKey.OpenSubKey(path);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }

    public static bool SetDword(RegistryKey baseKey, string path, string name, int value)
    {
        try
        {
            using var k = baseKey.CreateSubKey(path, writable: true);
            k!.SetValue(name, value, RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }

    public static bool SetString(RegistryKey baseKey, string path, string name, string value)
    {
        try
        {
            using var k = baseKey.CreateSubKey(path, writable: true);
            k!.SetValue(name, value, RegistryValueKind.String);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Delete a value if present. Returns true if a value was actually removed.</summary>
    public static bool DeleteValue(RegistryKey baseKey, string path, string name)
    {
        try
        {
            using var k = baseKey.OpenSubKey(path, writable: true);
            if (k?.GetValue(name) is null) return false;
            k.DeleteValue(name, throwOnMissingValue: false);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Delete a subkey tree if present. Returns true if it existed.</summary>
    public static bool DeleteKey(RegistryKey baseKey, string path)
    {
        try
        {
            using (var probe = baseKey.OpenSubKey(path)) { if (probe is null) return false; }
            baseKey.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            return true;
        }
        catch { return false; }
    }
}
