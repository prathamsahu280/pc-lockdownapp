using DesignerLockdown.Common;

namespace DesignerLockdown.Service;

/// <summary>Runs every enforcer once per cycle and aggregates the results.</summary>
public sealed class PolicyEngine
{
    private readonly AppLogger _log;
    private readonly IReadOnlyList<IEnforcer> _enforcers;

    public DateTime LastReconcileUtc { get; private set; }
    public int LastCycleActions { get; private set; }

    public PolicyEngine(AppLogger log, IEnumerable<IEnforcer> enforcers)
    {
        _log = log;
        _enforcers = enforcers.ToList();
    }

    /// <summary>Reconcile all domains. Honors <see cref="PolicyConfig.DryRun"/>. Returns total actions taken.</summary>
    public int ReconcileAll(PolicyConfig cfg)
    {
        bool dry = cfg.DryRun;
        int total = 0;

        foreach (var e in _enforcers)
        {
            try
            {
                int n = e.Reconcile(cfg, dry);
                total += n;
                if (n > 0)
                    _log.Info($"[{e.Name}] {(dry ? "would apply" : "applied")} {n} change(s)");
            }
            catch (Exception ex)
            {
                _log.Error($"[{e.Name}] reconcile failed", ex);
            }
        }

        LastReconcileUtc = DateTime.UtcNow;
        LastCycleActions = total;
        return total;
    }
}
