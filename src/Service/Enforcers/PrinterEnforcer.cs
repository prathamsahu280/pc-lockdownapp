using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Native;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Keeps printing to PAPER only.
///
/// "Microsoft Print to PDF" and "Microsoft XPS Document Writer" turn a print job into a FILE, which is a
/// direct way to convert protected artwork into something portable — so when the owner asks for it we remove
/// those virtual printers. Optionally we also remove every printer except one approved device, so work can't
/// be sent to some other (e.g. network) printer.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PrinterEnforcer : IEnforcer
{
    private readonly AppLogger _log;
    public string Name => "Printing";

    private static readonly string[] VirtualPrinters =
    {
        "Microsoft Print to PDF",
        "Microsoft XPS Document Writer",
    };

    public PrinterEnforcer(AppLogger log) => _log = log;

    public int Reconcile(PolicyConfig cfg, bool dryRun)
    {
        var p = cfg.Printing;
        if (!p.RemovePdfAndXpsPrinters && !p.RestrictToLocalPrinter) return 0;

        var installed = ListPrinters();
        if (installed.Count == 0) return 0;

        var toRemove = new List<string>();

        if (p.RemovePdfAndXpsPrinters)
            toRemove.AddRange(installed.Where(n => VirtualPrinters.Contains(n, StringComparer.OrdinalIgnoreCase)));

        if (p.RestrictToLocalPrinter && !string.IsNullOrWhiteSpace(p.AllowedPrinterName))
        {
            toRemove.AddRange(installed.Where(n =>
                !string.Equals(n, p.AllowedPrinterName, StringComparison.OrdinalIgnoreCase) &&
                !IsSystemPrinter(n)));
        }

        int changes = 0;
        foreach (var printer in toRemove.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _log.Info($"[Printing] remove printer '{printer}'{(dryRun ? "  (dry-run)" : "")}");
            changes++;
            if (dryRun) continue;

            var (code, output) = Proc.Run("powershell",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"Remove-Printer -Name '{printer.Replace("'", "''")}' -ErrorAction Stop\"");
            if (code != 0)
                _log.Warn($"[Printing] could not remove '{printer}': {output.Trim()}");
            else
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.PolicyApplied, $"removed printer '{printer}'"));
        }

        return changes;
    }

    /// <summary>Printers Windows itself relies on; never remove these.</summary>
    private static bool IsSystemPrinter(string name) =>
        name.Equals("Fax", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("OneNote", StringComparison.OrdinalIgnoreCase);

    private List<string> ListPrinters()
    {
        try
        {
            var (code, output) = Proc.Run("powershell",
                "-NoProfile -ExecutionPolicy Bypass -Command \"Get-Printer | Select-Object -ExpandProperty Name\"");
            if (code != 0) return new List<string>();
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Where(s => s.Length > 0).ToList();
        }
        catch (Exception ex) { _log.Debug($"[Printing] cannot list printers: {ex.Message}"); return new List<string>(); }
    }
}
