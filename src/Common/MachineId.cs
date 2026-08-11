using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace DesignerLockdown.Common;

/// <summary>
/// A stable, non-reversible identifier for this workstation, used to stamp audit/print records so
/// a leaked printout traces back to the machine it originated on. Derived from the Windows
/// MachineGuid; falls back to the machine name if unavailable.
/// </summary>
[SupportedOSPlatform("windows")]
public static class MachineId
{
    private static string? _cached;

    public static string Value => _cached ??= Compute();

    private static string Compute()
    {
        string raw;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            raw = key?.GetValue("MachineGuid") as string ?? Environment.MachineName;
        }
        catch
        {
            raw = Environment.MachineName;
        }

        // Short, stable, opaque tag (first 12 hex of SHA-256) — enough to identify, not to reverse.
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("DesignerLockdown|" + raw));
        return Convert.ToHexString(hash)[..12];
    }
}
