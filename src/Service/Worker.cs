using DesignerLockdown.Common;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>The reconcile loop: every interval, re-assert desired state and record drift.</summary>
public sealed class Worker : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly PolicyEngine _engine;
    private readonly AppLogger _log;

    public Worker(ConfigStore store, PolicyEngine engine, AppLogger log)
    {
        _store = store;
        _engine = engine;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.Info($"service started on machine {MachineId.Value}");
        JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.ServiceStarted, "enforcement service started"));

        while (!stoppingToken.IsCancellationRequested)
        {
            var cfg = _store.Current;
            try
            {
                if (cfg.Enforcement)
                {
                    int n = _engine.ReconcileAll(cfg);
                    if (n > 0 && !cfg.DryRun)
                        JsonlLog.Append(AppPaths.AuditLog,
                            AuditEvent.Create(AuditKind.DriftCorrected, $"re-asserted {n} setting(s)"));
                }
                else
                {
                    _log.Debug("enforcement disabled (break-glass) — skipping cycle");
                }
            }
            catch (Exception ex)
            {
                _log.Error("reconcile cycle failed", ex);
            }

            int seconds = Math.Max(5, cfg.ReconcileIntervalSeconds);
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }

        _log.Info("service stopping");
        JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.ServiceStopped, "enforcement service stopped"));
    }
}
