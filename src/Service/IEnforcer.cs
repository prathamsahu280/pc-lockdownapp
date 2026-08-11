using DesignerLockdown.Common;

namespace DesignerLockdown.Service;

/// <summary>
/// One containment domain (registry, firewall, processes, printing, ...). Every reconcile cycle the
/// engine calls <see cref="Reconcile"/>; the enforcer compares the live system to the desired state,
/// re-asserts anything that drifted, and returns how many corrective actions it took (0 = compliant).
/// When <paramref name="dryRun"/> is true it must only log what it *would* do and change nothing.
/// </summary>
public interface IEnforcer
{
    string Name { get; }
    int Reconcile(PolicyConfig cfg, bool dryRun);
}
