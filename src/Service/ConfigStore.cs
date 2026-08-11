using DesignerLockdown.Common;

namespace DesignerLockdown.Service;

/// <summary>
/// Owns the on-disk <c>policy.json</c>. Loads it at startup (creating a safe default if missing),
/// serves the current desired-state to the engine, and writes updates atomically (temp file + move)
/// when the Owner Panel pushes a new config over IPC.
/// </summary>
public sealed class ConfigStore
{
    private readonly AppLogger _log;
    private readonly object _gate = new();
    private PolicyConfig _current;

    public ConfigStore(AppLogger log)
    {
        _log = log;
        _current = LoadOrCreate();
    }

    public PolicyConfig Current
    {
        get { lock (_gate) return _current; }
    }

    public PolicyConfig LoadOrCreate()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
            {
                var cfg = PolicyConfig.FromJson(File.ReadAllText(AppPaths.ConfigFile));
                _log.Info($"loaded policy.json (v{cfg.Version}, enforcement={cfg.Enforcement}, dryRun={cfg.DryRun})");
                return cfg;
            }
        }
        catch (Exception ex)
        {
            _log.Error("failed to read policy.json; falling back to safe default", ex);
        }

        var def = PolicyConfig.SafeDefault();
        try { Save(def); } catch (Exception ex) { _log.Error("failed to write default policy.json", ex); }
        _log.Warn("no policy.json found — created a safe default (enforcement OFF, dry-run ON)");
        return def;
    }

    public PolicyConfig Reload()
    {
        var cfg = LoadOrCreate();
        lock (_gate) _current = cfg;
        return cfg;
    }

    public void Save(PolicyConfig cfg)
    {
        Directory.CreateDirectory(AppPaths.ConfigDir);
        string tmp = AppPaths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, cfg.ToJson());
        // Atomic swap: File.Move(overwrite) replaces in one step, so a crash/power-loss can't leave a
        // half-written policy.json (which would fail to parse and silently drop to SafeDefault = unprotected).
        File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        lock (_gate) _current = cfg;
        _log.Info("policy.json saved");
    }
}
