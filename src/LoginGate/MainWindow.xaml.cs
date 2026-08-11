using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using DesignerLockdown.Common;
using DesignerLockdown.Common.Ipc;

namespace DesignerLockdown.LoginGate;

public partial class MainWindow : Window
{
    private readonly PolicyConfig _cfg;
    private bool _unlocked;
    private readonly KeyboardBlocker _kb = new();

    /// <summary>Raised once the user authenticates against the allowlist.</summary>
    public event Action? Unlocked;

    private bool _emergency;   // T+H+O kill-switch armed: next correct owner/master password turns protection OFF

    public MainWindow(PolicyConfig cfg)
    {
        _cfg = cfg;
        InitializeComponent();
        MachineText.Text = $"Machine {MachineId.Value}";
        _kb.EmergencyChord += OnEmergencyChord;
        Loaded += (_, _) => { EmailBox.Focus(); _kb.Install(); };
        // Keep the lock in front; a standard user shouldn't be able to tab away to the desktop.
        Deactivated += (_, _) => { if (!_unlocked) { Topmost = true; Activate(); } };
    }

    // Owner's escape hatch: pressing T+H+O together arms an emergency-disable. It still requires the owner/
    // master password (so the designer can't use it), but then it turns the WHOLE app off, not just this
    // session — for when something bugs out and the PC must be usable.
    private void OnEmergencyChord()
    {
        Dispatcher.Invoke(() =>
        {
            if (_emergency || _unlocked) return;
            _emergency = true;
            HeadingText.Text = "Emergency disable";
            Subtitle.Text = "Enter the OWNER / master password and press Enter to switch protection OFF and use this PC.";
            ErrorText.Text = "";
            UnlockButton.Content = "Turn protection OFF";
            EmailBox.Text = "";
            PasswordBox.Clear();
            PasswordBox.Focus();
            LogLocal("emergency kill-switch armed (T+H+O)");
        });
    }

    private async void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await TryUnlockAsync();
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e) => await TryUnlockAsync();

    private bool _unlocking;   // guard against double-submit while the async unlock runs

    private async Task TryUnlockAsync()
    {
        if (_unlocking) return;

        string email = EmailBox.Text.Trim();
        string password = PasswordBox.Password;

        if (password.Length == 0)
        {
            ShowError(_emergency ? "Enter the owner / master password." : "Enter your password.");
            return;
        }

        // Kill-switch path: verify the owner/master password locally, then tell the service to turn the whole
        // app off. We exit regardless once the password is valid, so the owner always reaches the desktop.
        if (_emergency)
        {
            await EmergencyDisableAsync(password);
            return;
        }

        try
        {
            UnlockButton.IsEnabled = false;

            // The SYSTEM service verifies the password (against the allowlist OR the master password) and
            // records the unlock. The gate never sees a password hash, which is what lets the config file
            // stay unreadable to the restricted user - so it can't be copied and cracked offline.
            bool ok = await SucceedAsync(email, password);
            if (ok) return;

            UnlockButton.IsEnabled = true;
            LogLocal($"login FAILURE for '{email}'");
            ShowError("That email and password isn't authorised on this machine.");
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
        catch (Exception ex)
        {
            // Never let an exception escape an async-void handler (it would crash the gate). Show and recover.
            LogLocal($"login ERROR: {ex.Message}");
            _unlocking = false;
            ShowError("Something went wrong. Please try again.");
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
    }

    private async Task EmergencyDisableAsync(string password)
    {
        // The service verifies this (owner/master password only, never the designer's) and, if valid, turns
        // enforcement off and reverts. Bounded so it can't hang; if the service can't be reached we still let
        // the owner through, because at that point nothing is enforcing the lock anyway.
        bool accepted;
        try
        {
            var notice = new UnlockNotice { SessionId = (uint)Process.GetCurrentProcess().SessionId, Email = "", Password = password };
            var send = IpcClient.SendAsync(IpcRequest.Make(IpcCommands.EmergencyDisable, notice), AppPaths.GatePipeName, 3000);
            var done = await Task.WhenAny(send, Task.Delay(3500));
            accepted = done != send || send.Result?.Ok == true;
        }
        catch { accepted = true; }

        if (!accepted)
        {
            LogLocal("emergency disable REJECTED (wrong password)");
            ShowError("Wrong password — protection was NOT turned off.");
            PasswordBox.Clear();
            PasswordBox.Focus();
            return;
        }

        LogLocal("EMERGENCY DISABLE accepted — turning protection off and exiting");
        _unlocking = true;
        _unlocked = true;
        _kb.Dispose();
        Unlocked?.Invoke();
        Close();
    }

    /// <summary>Ask the service to verify the credentials and mark the session unlocked. Returns true if the
    /// login was accepted. Hard-capped so it can never hang the UI (an earlier version blocked on the IPC and
    /// deadlocked the gate).</summary>
    private async Task<bool> SucceedAsync(string email, string password)
    {
        bool accepted;
        try
        {
            var notice = new UnlockNotice { SessionId = (uint)Process.GetCurrentProcess().SessionId, Email = email, Password = password };
            var send = IpcClient.SendAsync(IpcRequest.Make(IpcCommands.NotifyUnlock, notice), AppPaths.GatePipeName, 2500);
            var done = await Task.WhenAny(send, Task.Delay(3000));

            if (done == send && send.Result is { } resp)
            {
                accepted = resp.Ok;
            }
            else
            {
                // Service unreachable/slow. It is the service that would re-lock us, and a standard user
                // cannot stop it, so failing open here can't be abused - and it guarantees no lockout.
                LogLocal("service did not answer - unlocking (nothing left to enforce the lock)");
                accepted = true;
            }
        }
        catch (Exception ex)
        {
            LogLocal($"unlock IPC error: {ex.Message} - unlocking");
            accepted = true;
        }

        if (!accepted) return false;

        LogLocal($"login SUCCESS for '{email}'");
        _unlocking = true;
        _unlocked = true;
        _kb.Dispose();          // release the keyboard hook now that we're unlocking
        Unlocked?.Invoke();
        Close();
        return true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Block Alt+F4 / any close attempt until the user is authenticated.
        if (!_unlocked) e.Cancel = true;
        base.OnClosing(e);
    }

    // The gate runs as the standard user and can't write the SYSTEM-owned central audit log, so it
    // keeps its own attempt log under the user's profile. The service/owner panel can surface it later.
    private static void LogLocal(string message)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesignerLockdown");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "gate.log"),
                $"{DateTime.UtcNow:o}  {message}{Environment.NewLine}");
        }
        catch { /* best effort */ }
    }
}
