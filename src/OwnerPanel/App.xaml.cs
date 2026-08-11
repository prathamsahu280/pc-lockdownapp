using System.IO;
using System.Windows;
using DesignerLockdown.Common;
using DesignerLockdown.Common.Ipc;

namespace DesignerLockdown.OwnerPanel;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        PolicyConfig cfg = await LoadConfigAsync();

        // Gate the console: first run sets a password; afterwards it's required to open.
        var gate = new PasswordWindow(cfg);
        bool ok = gate.ShowDialog() == true;
        if (!ok)
        {
            Shutdown();
            return;
        }

        // If this was first-run set, persist the new owner-password hash.
        if (gate.WasSet)
            await SaveConfigAsync(cfg);

        var main = new MainWindow();
        main.Closed += (_, _) => Shutdown();
        MainWindow = main;
        main.Show();
    }

    private static async Task<PolicyConfig> LoadConfigAsync()
    {
        if (await IpcClient.IsServiceUpAsync())
        {
            var r = await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.GetConfig));
            if (r.Ok && r.Payload<PolicyConfig>() is { } cfg) return cfg;
        }
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return PolicyConfig.FromJson(File.ReadAllText(AppPaths.ConfigFile));
        }
        catch { }
        return PolicyConfig.SafeDefault();
    }

    private static async Task SaveConfigAsync(PolicyConfig cfg)
    {
        if (await IpcClient.IsServiceUpAsync())
        {
            await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.SetConfig, cfg));
            return;
        }
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            string tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, cfg.ToJson());
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);   // atomic swap
        }
        catch { }
    }
}
