using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using DesignerLockdown.Common;
using DesignerLockdown.Common.Ipc;

namespace DesignerLockdown.OwnerPanel;

public partial class MainWindow : Window
{
    private PolicyConfig _cfg = PolicyConfig.SafeDefault();
    private bool _serviceUp;
    private readonly ObservableCollection<EmailCredential> _accounts = new();
    private readonly ObservableCollection<string> _domains = new();
    private readonly ObservableCollection<string> _protectedFolders = new();

    public MainWindow()
    {
        InitializeComponent();
        AccountsList.ItemsSource = _accounts;
        AccountsList.DisplayMemberPath = "Email";
        DomainsList.ItemsSource = _domains;
        FoldersList.ItemsSource = _protectedFolders;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _serviceUp = await IpcClient.IsServiceUpAsync();
        if (_serviceUp)
        {
            var r = await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.GetConfig));
            if (r.Ok && r.Payload<PolicyConfig>() is { } cfg) _cfg = cfg;
            else _cfg = LoadFromFile();   // transient IPC failure: use the real file, don't keep blank defaults
        }
        else
        {
            _cfg = LoadFromFile();
        }

        LoadIntoUi();
        UpdateChips();
        await RefreshActivityAsync();
        StatusText.Text = _serviceUp ? "Connected to service." : "Service not reachable — editing the local config file.";
    }

    private static PolicyConfig LoadFromFile()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
                return PolicyConfig.FromJson(File.ReadAllText(AppPaths.ConfigFile));
        }
        catch { }
        return PolicyConfig.SafeDefault();
    }

    private void LoadIntoUi()
    {
        _accounts.Clear();
        foreach (var a in _cfg.Login.AuthorizedAccounts) _accounts.Add(a);
        _domains.Clear();
        foreach (var d in _cfg.Network.AllowedDomains) _domains.Add(d);

        WhitelistOnlyChk.IsChecked = _cfg.Network.WhitelistOnly;
        OpenWebChk.IsChecked = _cfg.Network.OpenWebMode;
        DisableDohChk.IsChecked = _cfg.Network.DisableDoh;
        BlockSmbChk.IsChecked = _cfg.Network.BlockOutboundSmb;
        WhatsAppChatChk.IsChecked = _cfg.Network.AllowWhatsAppChatBlockFiles;
        ProxyPortBox.Text = _cfg.Network.ProxyPort.ToString();
        PrinterIpBox.Text = _cfg.Network.NetworkPrinterIp ?? "";

        UsbRoChk.IsChecked = _cfg.RemovableMedia.RemovableDiskReadOnly;
        MtpChk.IsChecked = _cfg.RemovableMedia.BlockPhoneAndCameraWrite;
        OpticalChk.IsChecked = _cfg.RemovableMedia.BlockOpticalBurning;

        BtChk.IsChecked = _cfg.Bluetooth.BlockFileTransfer;
        NearbyChk.IsChecked = _cfg.Bluetooth.BlockNearbySharing;
        CastChk.IsChecked = _cfg.Bluetooth.BlockWirelessDisplayCasting;

        MsAcctChk.IsChecked = _cfg.Accounts.BlockMicrosoftAccountSignIn;
        ClipChk.IsChecked = _cfg.Accounts.BlockCloudClipboard;
        PhoneLinkChk.IsChecked = _cfg.Accounts.BlockPhoneLink;

        OneDriveChk.IsChecked = _cfg.CloudSync.DisableOneDrive;
        AdobeChk.IsChecked = _cfg.CloudSync.DisableAdobeCreativeCloudSync;

        RemoteChk.IsChecked = _cfg.RemoteTools.BlockRemoteControlApps;

        NoAddPrinterChk.IsChecked = _cfg.Printing.BlockAddingPrinters;
        RemovePdfChk.IsChecked = _cfg.Printing.RemovePdfAndXpsPrinters;
        AuditPrintChk.IsChecked = _cfg.Printing.AuditPrintJobs;

        LoginEnabledChk.IsChecked = _cfg.Login.Enabled;
        TaskMgrChk.IsChecked = _cfg.Login.DisableTaskManager;
        AutoLockBox.Text = _cfg.Login.AutoLockMinutes.ToString();
        UpdateRecoveryStatus();

        BlockDeletionChk.IsChecked = _cfg.Protection.BlockDeletion;
        LogOnlyChk.IsChecked = _cfg.Protection.LogOnly;
        ProtectAllDrivesChk.IsChecked = _cfg.Protection.ProtectAllDrives;
        DesignerAccountBox.Text = _cfg.Protection.DesignerAccount;
        _protectedFolders.Clear();
        foreach (var f in _cfg.Protection.ProtectedFolders) _protectedFolders.Add(f);

        BrowserLockChk.IsChecked = _cfg.BrowserLock.Enabled;
        ForceChromeChk.IsChecked = _cfg.BrowserLock.ForceFirefoxOnly;
        DisableDevToolsChk.IsChecked = _cfg.BrowserLock.DisableDevTools;
        WaBlockUploadChk.IsChecked = _cfg.BrowserLock.WhatsAppBlockFileUpload;
        WaBlockSwitchChk.IsChecked = _cfg.BrowserLock.WhatsAppBlockAccountSwitch;
        CanvaHideShareChk.IsChecked = _cfg.BrowserLock.CanvaHideShare;
        CanvaBlockSwitchChk.IsChecked = _cfg.BrowserLock.CanvaBlockAccountSwitch;
        BlockSharingChk.IsChecked = _cfg.BrowserLock.BlockAllUploads;
        UploadAllowedBox.Text = string.Join(", ", _cfg.BrowserLock.UploadAllowedHosts);
        GoogleLockChk.IsChecked = _cfg.BrowserLock.GoogleAccountLock;
        GoogleAccountBox.Text = _cfg.BrowserLock.GoogleAllowedAccount;
    }

    // Keep the two web-mode checkboxes mutually exclusive (open web XOR whitelist).
    private bool _webModeGuard;
    private void WebMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_webModeGuard) return;
        _webModeGuard = true;
        if (sender == OpenWebChk && OpenWebChk.IsChecked == true) WhitelistOnlyChk.IsChecked = false;
        else if (sender == WhitelistOnlyChk && WhitelistOnlyChk.IsChecked == true) OpenWebChk.IsChecked = false;
        _webModeGuard = false;
    }

    private void ReadFromUi()
    {
        _cfg.Login.AuthorizedAccounts = _accounts.ToList();
        _cfg.Network.AllowedDomains = _domains.ToList();

        _cfg.Network.WhitelistOnly = WhitelistOnlyChk.IsChecked == true;
        _cfg.Network.OpenWebMode = OpenWebChk.IsChecked == true;
        _cfg.Network.DisableDoh = DisableDohChk.IsChecked == true;
        _cfg.Network.BlockOutboundSmb = BlockSmbChk.IsChecked == true;
        _cfg.Network.AllowWhatsAppChatBlockFiles = WhatsAppChatChk.IsChecked == true;
        if (int.TryParse(ProxyPortBox.Text.Trim(), out int port) && port is > 0 and < 65536) _cfg.Network.ProxyPort = port;
        _cfg.Network.NetworkPrinterIp = string.IsNullOrWhiteSpace(PrinterIpBox.Text) ? null : PrinterIpBox.Text.Trim();

        _cfg.RemovableMedia.RemovableDiskReadOnly = UsbRoChk.IsChecked == true;
        _cfg.RemovableMedia.BlockPhoneAndCameraWrite = MtpChk.IsChecked == true;
        _cfg.RemovableMedia.BlockOpticalBurning = OpticalChk.IsChecked == true;

        _cfg.Bluetooth.BlockFileTransfer = BtChk.IsChecked == true;
        _cfg.Bluetooth.BlockNearbySharing = NearbyChk.IsChecked == true;
        _cfg.Bluetooth.BlockWirelessDisplayCasting = CastChk.IsChecked == true;

        _cfg.Accounts.BlockMicrosoftAccountSignIn = MsAcctChk.IsChecked == true;
        _cfg.Accounts.BlockCloudClipboard = ClipChk.IsChecked == true;
        _cfg.Accounts.BlockPhoneLink = PhoneLinkChk.IsChecked == true;

        _cfg.CloudSync.DisableOneDrive = OneDriveChk.IsChecked == true;
        _cfg.CloudSync.DisableAdobeCreativeCloudSync = AdobeChk.IsChecked == true;

        _cfg.RemoteTools.BlockRemoteControlApps = RemoteChk.IsChecked == true;

        _cfg.Printing.BlockAddingPrinters = NoAddPrinterChk.IsChecked == true;
        _cfg.Printing.RemovePdfAndXpsPrinters = RemovePdfChk.IsChecked == true;
        _cfg.Printing.AuditPrintJobs = AuditPrintChk.IsChecked == true;

        _cfg.Login.Enabled = LoginEnabledChk.IsChecked == true;
        _cfg.Login.DisableTaskManager = TaskMgrChk.IsChecked == true;
        if (int.TryParse(AutoLockBox.Text.Trim(), out int idleMin) && idleMin >= 0)
            _cfg.Login.AutoLockMinutes = idleMin;

        _cfg.Protection.BlockDeletion = BlockDeletionChk.IsChecked == true;
        _cfg.Protection.LogOnly = LogOnlyChk.IsChecked == true;
        _cfg.Protection.ProtectAllDrives = ProtectAllDrivesChk.IsChecked == true;
        _cfg.Protection.DesignerAccount = DesignerAccountBox.Text.Trim();
        _cfg.Protection.ProtectedFolders = _protectedFolders.ToList();

        _cfg.BrowserLock.Enabled = BrowserLockChk.IsChecked == true;
        _cfg.BrowserLock.ForceFirefoxOnly = ForceChromeChk.IsChecked == true;
        _cfg.BrowserLock.DisableDevTools = DisableDevToolsChk.IsChecked == true;
        _cfg.BrowserLock.WhatsAppBlockFileUpload = WaBlockUploadChk.IsChecked == true;
        _cfg.BrowserLock.WhatsAppBlockAccountSwitch = WaBlockSwitchChk.IsChecked == true;
        _cfg.BrowserLock.CanvaHideShare = CanvaHideShareChk.IsChecked == true;
        _cfg.BrowserLock.CanvaBlockAccountSwitch = CanvaBlockSwitchChk.IsChecked == true;
        _cfg.BrowserLock.BlockAllUploads = BlockSharingChk.IsChecked == true;
        _cfg.BrowserLock.UploadAllowedHosts = UploadAllowedBox.Text
            .Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _cfg.BrowserLock.GoogleAccountLock = GoogleLockChk.IsChecked == true;
        _cfg.BrowserLock.GoogleAllowedAccount = GoogleAccountBox.Text.Trim();
    }

    private void UpdateChips()
    {
        string build = "";
        try { build = File.GetLastWriteTime(Environment.ProcessPath!).ToString("MMM d, HH:mm"); } catch { }
        MachineLine.Text = $"machine {MachineId.Value}   ·   build {build}";
        SetChip(ServiceChip, ServiceChipText, _serviceUp ? "Service: Up" : "Service: Down", _serviceUp);
        SetChip(EnforceChip, EnforceChipText, _cfg.Enforcement ? "Enforcement: On" : "Enforcement: Off", _cfg.Enforcement);
        DryChipText.Text = _cfg.DryRun ? "DRY-RUN" : "LIVE";
        DryChip.Background = new SolidColorBrush(_cfg.DryRun ? Color.FromRgb(0x7A, 0x5A, 0x1E) : Color.FromRgb(0x1E, 0x5A, 0x35));

        BreakGlassButton.Content = _cfg.Enforcement ? "Break-glass (disable)" : "Resume enforcement";

        OverviewText.Text =
            $"Machine: {MachineId.Value}\n" +
            $"Service: {(_serviceUp ? "running" : "not reachable")}\n" +
            $"Enforcement: {(_cfg.Enforcement ? "ON" : "OFF (break-glass)")}\n" +
            $"Mode: {(_cfg.DryRun ? "DRY-RUN (logs only, no changes)" : "LIVE (changes applied)")}\n" +
            $"Authorised accounts: {_accounts.Count}\n" +
            $"Allowed websites: {_domains.Count}\n" +
            $"Reconcile interval: {_cfg.ReconcileIntervalSeconds}s";

        UpdateHome();
    }

    // ---- plain-language Home tab (for a non-technical owner) ----

    private void UpdateHome()
    {
        bool live = _cfg.Enforcement && !_cfg.DryRun;
        bool testMode = _cfg.Enforcement && _cfg.DryRun;

        if (live)
        {
            HomeStatusText.Text = "This PC is PROTECTED";
            HomeStatusSub.Text = "Design files can't leave this PC, and only approved people can sign in.";
            HomeStatusBorder.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0x35)); // green
            HomeProtectButton.Content = "Turn protection OFF";
        }
        else if (testMode)
        {
            HomeStatusText.Text = "TEST MODE — not blocking yet";
            HomeStatusSub.Text = "The app is only watching and writing logs; nothing is being blocked. Press the button to turn real protection on.";
            HomeStatusBorder.Background = new SolidColorBrush(Color.FromRgb(0x7A, 0x5A, 0x1E)); // amber
            HomeProtectButton.Content = "Turn protection ON";
        }
        else
        {
            HomeStatusText.Text = "Protection is OFF";
            HomeStatusSub.Text = "This PC is NOT locked down right now — files can be copied or deleted and there's no login screen. Press the button to turn protection on.";
            HomeStatusBorder.Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x2A, 0x2A)); // red
            HomeProtectButton.Content = "Turn protection ON";
        }

        HomeChecklist.Children.Clear();
        void Item(bool on, string text) => HomeChecklist.Children.Add(MakeCheckLine(live && on, text));

        Item(_cfg.Login.Enabled && _cfg.Login.AuthorizedAccounts.Count > 0, "Only approved people can sign in");
        Item(_cfg.RemovableMedia.RemovableDiskReadOnly, "Files can't be copied onto USB sticks / external drives");
        Item(_cfg.Protection.BlockDeletion,
            _cfg.Protection.LogOnly ? "Every deleted file is written to the log" : "Design files can't be deleted");
        Item(_cfg.Network.WhitelistOnly || _cfg.Network.OpenWebMode,
            "Only the browser and design tools can reach the internet");
        Item((_cfg.Network.WhitelistOnly || _cfg.Network.OpenWebMode) && _cfg.Network.BlockedDomains.Count > 0,
            "File-sharing sites (WeTransfer, Dropbox…) are blocked");
        // Only claim in-browser blocking works if the signed extension is actually deployed AND Firefox is
        // installed — otherwise the protection silently doesn't exist and the owner must know.
        bool extPresent = File.Exists(Path.Combine(
            Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "", "..", "extension", "guard.xpi"));
        Item(_cfg.BrowserLock.Enabled && _cfg.BrowserLock.BlockAllUploads && extPresent,
            extPresent
                ? "Sending / attaching files in the browser is blocked"
                : "Sending files in the browser — NEEDS the signed extension (guard.xpi) installed");
        Item(_cfg.CloudSync.DisableOneDrive, "OneDrive and cloud sync are turned off");
        Item(_cfg.RemoteTools.BlockRemoteControlApps, "Remote-control apps are blocked");
        Item(_cfg.Printing.AuditPrintJobs, "Every printout is logged");
    }

    private static System.Windows.Controls.TextBlock MakeCheckLine(bool on, string text) => new()
    {
        Text = (on ? "✔   " : "–   ") + text,
        FontSize = 13,
        Margin = new Thickness(0, 3, 0, 3),
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(on ? Color.FromRgb(0x8F, 0xE0, 0xA9) : Color.FromRgb(0x8A, 0x99, 0xAD)),
    };

    private void GoAccounts_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = AccountsTab;
    private void GoWebsites_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = WebsitesTab;
    private void GoActivity_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = ActivityTab;

    private async void HomeProtect_Click(object sender, RoutedEventArgs e)
    {
        bool live = _cfg.Enforcement && !_cfg.DryRun;
        if (live)
        {
            if (MessageBox.Show(
                    "Turn protection OFF?\n\nThe PC goes back to normal — files can be copied or deleted and the login screen is switched off. Use this only while you make changes or help the designer, then turn it back ON.",
                    "Turn protection off", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            _cfg.Enforcement = false;
        }
        else
        {
            _cfg.Enforcement = true;
            _cfg.DryRun = false;   // "on" means really enforcing, not just watching
        }

        ReadFromUi();   // keep any other edits the owner made
        if (_serviceUp)
        {
            var r = await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.SetConfig, _cfg));
            StatusText.Text = r.Ok ? "Protection updated." : $"Failed: {r.Error}";
        }
        else
        {
            try { SaveToFile(_cfg); StatusText.Text = "Protection updated (saved locally)."; }
            catch (Exception ex) { StatusText.Text = $"Failed: {ex.Message}"; }
        }
        UpdateChips();
    }

    private static void SetChip(System.Windows.Controls.Border chip, System.Windows.Controls.TextBlock text, string label, bool ok)
    {
        text.Text = label;
        chip.Background = new SolidColorBrush(ok ? Color.FromRgb(0x1E, 0x5A, 0x35) : Color.FromRgb(0x5A, 0x2A, 0x2A));
    }

    // ---- actions ----

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        ReadFromUi();
        if (_serviceUp)
        {
            var r = await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.SetConfig, _cfg));
            StatusText.Text = r.Ok ? "Saved and applied by the service." : $"Save failed: {r.Error}";
        }
        else
        {
            try
            {
                SaveToFile(_cfg);
                StatusText.Text = "Saved to local config file (service will apply it when it next starts).";
            }
            catch (Exception ex) { StatusText.Text = $"Save failed: {ex.Message}"; }
        }
        UpdateChips();
    }

    private static void SaveToFile(PolicyConfig cfg)
    {
        Directory.CreateDirectory(AppPaths.ConfigDir);
        string tmp = AppPaths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, cfg.ToJson());
        File.Move(tmp, AppPaths.ConfigFile, overwrite: true);   // atomic swap (no truncated file on crash)
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void BreakGlass_Click(object sender, RoutedEventArgs e)
    {
        bool disabling = _cfg.Enforcement;
        if (_serviceUp)
        {
            var cmd = disabling ? IpcCommands.BreakGlass : IpcCommands.ResumeEnforcement;
            var r = await IpcClient.SendAsync(IpcRequest.Make(cmd));
            if (r.Ok && r.Payload<ServiceStatus>() is { } s) _cfg.Enforcement = s.EnforcementOn;
            StatusText.Text = r.Ok ? (disabling ? "Enforcement disabled." : "Enforcement resumed.") : $"Failed: {r.Error}";
        }
        else
        {
            _cfg.Enforcement = !disabling;
            try { SaveToFile(_cfg); StatusText.Text = disabling ? "Enforcement disabled (local)." : "Enforcement resumed (local)."; }
            catch (Exception ex) { StatusText.Text = $"Failed: {ex.Message}"; }
        }
        UpdateChips();
    }

    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        string email = NewEmail.Text.Trim();
        string pw = NewPassword.Password;
        if (email.Length == 0 || pw.Length == 0) { StatusText.Text = "Enter an email and password."; return; }
        if (_accounts.Any(a => string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase)))
        { StatusText.Text = "That email is already on the list."; return; }

        _accounts.Add(PasswordHasher.CreateCredential(email, pw, NewDisplay.Text.Trim()));
        NewEmail.Clear(); NewPassword.Clear(); NewDisplay.Clear();
        StatusText.Text = "Account added. Click Save & Apply to activate.";
        UpdateChips();
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is EmailCredential c) { _accounts.Remove(c); UpdateChips(); }
    }

    private void UpdateRecoveryStatus()
    {
        RecoveryStatusText.Text = _cfg.Login.RecoveryPassword.IsSet
            ? "Status: a master password is set."
            : "Status: not set.";
    }

    private void SetRecovery_Click(object sender, RoutedEventArgs e)
    {
        string pw = RecoveryPasswordBox.Password;
        if (pw.Length < 6) { StatusText.Text = "Master password must be at least 6 characters."; return; }

        var (hash, salt, iters) = PasswordHasher.HashPassword(pw);
        _cfg.Login.RecoveryPassword = new RecoveryPasswordPolicy { PasswordHash = hash, Salt = salt, Iterations = iters };
        RecoveryPasswordBox.Clear();
        UpdateRecoveryStatus();
        StatusText.Text = "Master password set. Click Save & Apply to activate it.";
    }

    private void ClearRecovery_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Login.RecoveryPassword = new RecoveryPasswordPolicy();
        RecoveryPasswordBox.Clear();
        UpdateRecoveryStatus();
        StatusText.Text = "Master password cleared. Click Save & Apply to remove it.";
    }

    private void AddDomain_Click(object sender, RoutedEventArgs e)
    {
        string d = NewDomain.Text.Trim().ToLowerInvariant();
        if (d.Length == 0) return;
        if (!_domains.Contains(d)) _domains.Add(d);
        NewDomain.Clear();
    }

    private void RemoveDomain_Click(object sender, RoutedEventArgs e)
    {
        if (DomainsList.SelectedItem is string d) _domains.Remove(d);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        string f = NewFolder.Text.Trim().TrimEnd('\\');
        if (f.Length == 0) return;
        if (!_protectedFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) _protectedFolders.Add(f);
        NewFolder.Clear();
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FoldersList.SelectedItem is string f) _protectedFolders.Remove(f);
    }

    private async void RefreshActivity_Click(object sender, RoutedEventArgs e) => await RefreshActivityAsync();

    private async Task RefreshActivityAsync()
    {
        var lines = new List<string>();
        try
        {
            if (_serviceUp)
            {
                var a = await IpcClient.SendAsync(IpcRequest.Make(IpcCommands.GetRecentAudit, new { count = 100 }));
                foreach (var ev in a.Payload<List<AuditEvent>>() ?? new())
                    lines.Add($"{ev.TimestampUtc}  {ev.Kind,-14} {ev.Message}");
            }
            else
            {
                foreach (var ev in JsonlLog.Read<AuditEvent>(AppPaths.AuditLog).TakeLast(100))
                    lines.Add($"{ev.TimestampUtc}  {ev.Kind,-14} {ev.Message}");
            }
        }
        catch (Exception ex) { lines.Add($"(could not load activity: {ex.Message})"); }

        ActivityBox.Text = lines.Count == 0 ? "(no activity recorded yet)" : string.Join(Environment.NewLine, lines);
    }
}
