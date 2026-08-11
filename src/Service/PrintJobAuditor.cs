using System.Management;
using System.Runtime.Versioning;
using DesignerLockdown.Common;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// Records every print job to the print log for leak-provenance (v1 traceability; covert per-page
/// watermarking is v2). Polls Win32_PrintJob roughly once a second and logs jobs it hasn't seen —
/// timestamp, machine ID, user, printer, document, pages, size. Read-only: it observes, never blocks.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PrintJobAuditor : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly AppLogger _log;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    public PrintJobAuditor(ConfigStore store, AppLogger log)
    {
        _store = store;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var cfg = _store.Current;
                if (cfg.Enforcement && cfg.Printing.AuditPrintJobs)
                    PollOnce();
            }
            catch (Exception ex)
            {
                _log.Error("[PrintAudit] poll failed", ex);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void PollOnce()
    {
        using var searcher = new ManagementObjectSearcher(
            "SELECT JobId,Document,Owner,TotalPages,Size,Name FROM Win32_PrintJob");

        foreach (ManagementBaseObject mo in searcher.Get())
        {
            string name = mo["Name"] as string ?? "";      // "PrinterName, JobId"
            if (string.IsNullOrEmpty(name) || !_seen.Add(name)) continue;

            var rec = PrintJobRecord.Now();
            rec.JobId = ToInt(mo["JobId"]);
            rec.Document = mo["Document"] as string ?? "";
            rec.User = mo["Owner"] as string ?? "";
            rec.Pages = ToInt(mo["TotalPages"]);
            rec.SizeBytes = ToLong(mo["Size"]);
            rec.Printer = name.Contains(',') ? name[..name.LastIndexOf(',')].Trim() : name;

            JsonlLog.Append(AppPaths.PrintLog, rec);
            JsonlLog.Append(AppPaths.AuditLog,
                AuditEvent.Create(AuditKind.PrintJob, $"print: \"{rec.Document}\" ({rec.Pages}p) on {rec.Printer}", user: rec.User));
            _log.Info($"[PrintAudit] job {rec.JobId} \"{rec.Document}\" {rec.Pages}p by {rec.User} on {rec.Printer}");
        }

        if (_seen.Count > 5000) _seen.Clear();  // bound memory; occasional dupes across resets are harmless
    }

    private static int ToInt(object? o) { try { return o is null ? 0 : Convert.ToInt32(o); } catch { return 0; } }
    private static long ToLong(object? o) { try { return o is null ? 0 : Convert.ToInt64(o); } catch { return 0; } }
}
