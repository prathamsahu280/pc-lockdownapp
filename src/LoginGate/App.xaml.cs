using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using DesignerLockdown.Common;

namespace DesignerLockdown.LoginGate;

public partial class App : Application
{
    // Held for the life of the process; "Local\" scopes it per-session so only one gate shows per user.
    private static Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single-instance per session: if a gate is already up (Run key + guardian could both fire), exit.
        _single = new Mutex(initiallyOwned: true, @"Local\DesignerLockdownGate", out bool isNew);
        if (!isNew)
        {
            Environment.Exit(0);
            return;
        }

        // Administrators (the owner) are trusted and never gated — this is what makes it safe to register
        // the gate machine-wide: only the standard designer account ever sees the lock.
        if (IsCurrentUserAdmin())
        {
            Shell.EnsureExplorerRunning();
            Environment.Exit(0);
            return;
        }

        PolicyConfig cfg = LoadConfig();

        // Only lock when enforcement is on, the gate is enabled, and at least one account exists.
        // Otherwise (e.g. dev box, break-glass, or not yet configured) do NOT trap the machine.
        bool lockRequired = cfg.Enforcement && cfg.Login.Enabled && cfg.Login.AuthorizedAccounts.Count > 0;

        if (!lockRequired)
        {
            Shell.EnsureExplorerRunning();
            Environment.Exit(0);   // hard exit — reliable from within OnStartup
            return;
        }

        var window = new MainWindow(cfg);
        window.Unlocked += () =>
        {
            // The gate already told the SYSTEM service to mark this session unlocked (see MainWindow.Succeed).
            // The service writes the marker as SYSTEM so it can't be forged; we just resume the desktop.
            Shell.EnsureExplorerRunning();
            Environment.Exit(0);
        };
        window.Show();
    }

    // Recognises the owner whether or not their process is elevated (a non-elevated admin's token reports the
    // Administrators SID as deny-only, which the naive IsInRole check missed — and that locked the owner out).
    private static bool IsCurrentUserAdmin() => AdminCheck.CurrentUserIsAdministrator();

    private static PolicyConfig LoadConfig()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return PolicyConfig.FromJson(File.ReadAllText(AppPaths.ConfigFile));
        }
        catch { /* fall through to safe default */ }
        return PolicyConfig.SafeDefault();
    }
}
