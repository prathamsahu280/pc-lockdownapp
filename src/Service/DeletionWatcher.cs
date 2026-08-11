using System.Runtime.Versioning;
using DesignerLockdown.Common;
using DesignerLockdown.Service.Enforcers;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// In Log-only mode (deletion allowed but audited), watches the protected folders and records every file
/// the designer deletes to the activity log. Re-syncs the watch set when the protected folders change.
/// (In Block mode this stays idle - the DeletionAuditor logs blocked attempts there instead.)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DeletionWatcher : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly AppLogger _log;
    private readonly List<FileSystemWatcher> _watchers = new();
    private string _signature = "";

    public DeletionWatcher(ConfigStore store, AppLogger log)
    {
        _store = store;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Sync(); } catch (Exception ex) { _log.Error("[DeletionWatch] sync failed", ex); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { break; }
        }
        DisposeWatchers();
    }

    private void Sync()
    {
        var cfg = _store.Current;
        bool on = cfg.Enforcement && cfg.Protection.BlockDeletion && cfg.Protection.LogOnly;
        var folders = on ? FileProtectionEnforcer.ComputeProtectedFolders(cfg.Protection) : new List<string>();

        string sig = string.Join("|", folders.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        if (sig == _signature) return;   // nothing changed
        _signature = sig;

        DisposeWatchers();
        foreach (var f in folders)
        {
            try
            {
                if (!Directory.Exists(f)) continue;
                var w = new FileSystemWatcher(f)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 64 * 1024,
                };
                w.Deleted += OnDeleted;
                w.Renamed += OnRenamed;   // a move OUT of the folder shows up as a rename/delete
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { _log.Warn($"[DeletionWatch] cannot watch {f}: {ex.Message}"); }
        }
        if (folders.Count > 0) _log.Info($"[DeletionWatch] logging deletions across {folders.Count} location(s)");
    }

    private void OnDeleted(object sender, FileSystemEventArgs e)
    {
        _log.Info($"[DeletionWatch] deleted: {e.FullPath}");
        JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.FileDeleted, $"deleted: {e.FullPath}"));
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.FileDeleted, $"moved/renamed: {e.OldFullPath} -> {e.FullPath}"));
    }

    private void DisposeWatchers()
    {
        foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        _watchers.Clear();
    }
}
