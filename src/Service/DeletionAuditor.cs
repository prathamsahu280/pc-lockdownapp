using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Xml.Linq;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Enforcers;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// Mirrors BLOCKED file-delete attempts into our activity log. The FileProtectionEnforcer sets an audit
/// (SACL) rule, so Windows records a failed access (event 4656) in the Security log when the designer
/// tries to delete a protected file; this reads those and writes a friendly line to our audit log.
/// Best-effort: if the Security log isn't readable it backs off quietly (the deny still holds regardless).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DeletionAuditor : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly AppLogger _log;
    private readonly HashSet<long> _seen = new();

    public DeletionAuditor(ConfigStore store, AppLogger log)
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
                // Gate on the COMPUTED folder set, not the explicit list — with "Protect all drives" the
                // explicit list is empty, and this used to silently never run (no blocked-attempt logging).
                if (cfg.Enforcement && cfg.Protection.BlockDeletion && !cfg.Protection.LogOnly &&
                    FileProtectionEnforcer.ComputeProtectedFolders(cfg.Protection).Count > 0)
                    Poll(cfg);
            }
            catch (Exception ex) { _log.Debug($"[DeletionAudit] {ex.Message}"); }

            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Poll(PolicyConfig cfg)
    {
        var folders = FileProtectionEnforcer.ComputeProtectedFolders(cfg.Protection)
            .Select(f => f.TrimEnd('\\').ToLowerInvariant()).ToList();

        // Failed object-access events in the last minute (we poll every 20s; dedupe by record id).
        var query = new EventLogQuery("Security", PathType.LogName,
            "*[System[(EventID=4656) and TimeCreated[timediff(@SystemTime) <= 70000]]]");
        using var reader = new EventLogReader(query);

        for (EventRecord? rec = reader.ReadEvent(); rec is not null; rec = reader.ReadEvent())
        {
            using (rec)
            {
                if (rec.RecordId is not long id || !_seen.Add(id)) continue;
                try { Handle(rec, folders); } catch { }
            }
        }

        if (_seen.Count > 5000) _seen.Clear();
    }

    private void Handle(EventRecord rec, List<string> folders)
    {
        // Only failures (denied) matter here.
        var kws = rec.KeywordsDisplayNames?.ToList() ?? new List<string>();
        if (!kws.Any(k => k.Contains("Failure", StringComparison.OrdinalIgnoreCase))) return;

        var data = ParseEventData(rec);
        if (!data.TryGetValue("ObjectName", out string? obj) || string.IsNullOrEmpty(obj)) return;

        string lower = obj.ToLowerInvariant();
        if (!folders.Any(f => lower.StartsWith(f, StringComparison.Ordinal))) return;

        // Was DELETE among the requested accesses?
        string access = (data.TryGetValue("AccessList", out var al) ? al : "") + " " +
                        (data.TryGetValue("AccessMask", out var am) ? am : "");
        bool isDelete = access.Contains("%%1913") || access.Contains("0x10000", StringComparison.OrdinalIgnoreCase);
        if (!isDelete) return;

        string user = data.TryGetValue("SubjectUserName", out var u) ? u : "?";
        _log.Warn($"[DeletionAudit] BLOCKED delete attempt: \"{obj}\" by {user}");
        JsonlLog.Append(AppPaths.AuditLog,
            AuditEvent.Create(AuditKind.BypassAttempt, $"blocked delete attempt: {obj}", user: user));
    }

    private static Dictionary<string, string> ParseEventData(EventRecord rec)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var doc = XDocument.Parse(rec.ToXml());
        XNamespace ns = doc.Root!.Name.Namespace;
        foreach (var d in doc.Descendants(ns + "Data"))
        {
            string? name = d.Attribute("Name")?.Value;
            if (name != null) result[name] = d.Value;
        }
        return result;
    }
}
