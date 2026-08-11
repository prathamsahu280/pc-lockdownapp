using System.Diagnostics;

namespace DesignerLockdown.Service.Native;

/// <summary>Runs a console tool (netsh, sc, etc.) and captures combined output.</summary>
public static class Proc
{
    public static (int Code, string Output) Run(string file, string args, int timeoutMs = 20000)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, stdout + stderr + "\n[timed out]");
            }
            return (p.ExitCode, (stdout + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
