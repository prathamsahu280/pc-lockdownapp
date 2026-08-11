using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesignerLockdown.Common;

/// <summary>
/// The full desired-state for the workstation. The service reads this every reconcile
/// cycle and re-asserts it; the Owner Panel edits it. Stored (ACL-protected) at
/// <see cref="AppPaths.ConfigFile"/>.
///
/// SAFETY: <see cref="DryRun"/> defaults to true. While true, every enforcer LOGS what it
/// would do but changes nothing. The installer flips this to false on the real target PC.
/// </summary>
public sealed class PolicyConfig
{
    public int Version { get; set; } = 1;

    /// <summary>Master switch. False = break-glass: enforcement paused, machine returns to normal.</summary>
    public bool Enforcement { get; set; } = true;

    /// <summary>When true, enforcers only log intended actions and never modify the system.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>How often the service re-asserts desired state.</summary>
    public int ReconcileIntervalSeconds { get; set; } = 20;

    public LoginPolicy Login { get; set; } = new();
    public OwnerAccessPolicy OwnerAccess { get; set; } = new();
    public RemovableMediaPolicy RemovableMedia { get; set; } = new();
    public BluetoothPolicy Bluetooth { get; set; } = new();
    public AccountsPolicy Accounts { get; set; } = new();
    public CloudSyncPolicy CloudSync { get; set; } = new();
    public NetworkPolicy Network { get; set; } = new();
    public RemoteToolsPolicy RemoteTools { get; set; } = new();
    public PrintingPolicy Printing { get; set; } = new();
    public ProtectionPolicy Protection { get; set; } = new();
    public BrowserLockPolicy BrowserLock { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    public static PolicyConfig FromJson(string json) =>
        JsonSerializer.Deserialize<PolicyConfig>(json, JsonOpts)
        ?? throw new InvalidDataException("policy.json deserialized to null");

    /// <summary>A conservative default used when no config exists yet (dry-run, everything off).</summary>
    public static PolicyConfig SafeDefault() => new() { DryRun = true, Enforcement = false };
}

/// <summary>Password that gates the Owner Console itself, so the designer can't open it. Hash only.</summary>
public sealed class OwnerAccessPolicy
{
    public string PasswordHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; } = PasswordHasher.DefaultIterations;
    public bool IsSet => PasswordHash.Length > 0;
}

public sealed class LoginPolicy
{
    public bool Enabled { get; set; } = true;
    /// <summary>The allowlist of accounts permitted to unlock the machine (one or more).</summary>
    public List<EmailCredential> AuthorizedAccounts { get; set; } = new();
    public bool DisableTaskManager { get; set; } = true;
    /// <summary>Idle minutes before the gate re-locks the session. 0 = never auto-lock.</summary>
    public int AutoLockMinutes { get; set; } = 0;
    /// <summary>Break-glass master password. Set from the Owner Console; unlocks the gate even when the
    /// designer's own email/password is forgotten. Hash only — no plaintext stored.</summary>
    public RecoveryPasswordPolicy RecoveryPassword { get; set; } = new();
}

/// <summary>A single owner-set master password used to unlock the Login Gate if the normal login is
/// forgotten. Works with any (or no) email. Stored as a salted PBKDF2 hash; blank = disabled.</summary>
public sealed class RecoveryPasswordPolicy
{
    public string PasswordHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; } = PasswordHasher.DefaultIterations;
    public bool IsSet => PasswordHash.Length > 0;
}

/// <summary>An authorised login: email + a salted PBKDF2 hash of its password. No plaintext ever stored.</summary>
public sealed class EmailCredential
{
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";   // base64
    public string Salt { get; set; } = "";           // base64
    public int Iterations { get; set; } = PasswordHasher.DefaultIterations;
    public string DisplayName { get; set; } = "";
}

public sealed class RemovableMediaPolicy
{
    /// <summary>USB/external disks: allow read, block write.</summary>
    public bool RemovableDiskReadOnly { get; set; } = true;
    /// <summary>Phones/cameras over USB (WPD/MTP/PTP): block writing files to them.</summary>
    public bool BlockPhoneAndCameraWrite { get; set; } = true;
    /// <summary>Disable burning files to CD/DVD.</summary>
    public bool BlockOpticalBurning { get; set; } = true;
}

public sealed class BluetoothPolicy
{
    /// <summary>Block the Bluetooth "send/receive file" (OBEX) path. Paired devices keep working.</summary>
    public bool BlockFileTransfer { get; set; } = true;
    /// <summary>Windows "Nearby Sharing".</summary>
    public bool BlockNearbySharing { get; set; } = true;
    /// <summary>Casting / Miracast to a wireless display.</summary>
    public bool BlockWirelessDisplayCasting { get; set; } = true;
}

public sealed class AccountsPolicy
{
    /// <summary>Prevent adding personal Microsoft accounts to Windows.</summary>
    public bool BlockMicrosoftAccountSignIn { get; set; } = true;
    /// <summary>Disable cross-device (cloud) clipboard sync.</summary>
    public bool BlockCloudClipboard { get; set; } = true;
    /// <summary>Disable Phone Link / "Link to Windows".</summary>
    public bool BlockPhoneLink { get; set; } = true;
}

public sealed class CloudSyncPolicy
{
    public bool DisableOneDrive { get; set; } = true;
    public bool DisableAdobeCreativeCloudSync { get; set; } = true;
}

public sealed class NetworkPolicy
{
    /// <summary>Whitelist-only internet: outbound default-deny, only allowed domains reachable via the proxy.</summary>
    public bool WhitelistOnly { get; set; } = false;
    /// <summary>
    /// Open-web mode: the designer may browse ANY site, but the proxy still DENIES the BlockedDomains
    /// (file-transfer / cloud-storage hosts) and the browser extension blocks file uploads everywhere.
    /// This is the "use ChatGPT/Gmail/bank sites but files can't leave" model. Mutually exclusive with
    /// WhitelistOnly (the Owner Console keeps them exclusive); if both are off there is no web filtering.
    /// </summary>
    public bool OpenWebMode { get; set; } = true;
    /// <summary>Domains permitted through the SNI proxy (design-tool activation, fonts, UltraViewer, etc.).</summary>
    public List<string> AllowedDomains { get; set; } = DefaultAllowedDomains();
    /// <summary>Local port the SNI-filtering forward proxy listens on.</summary>
    public int ProxyPort { get; set; } = 8443;
    /// <summary>Disable DNS-over-HTTPS so DNS can't tunnel around the allowlist.</summary>
    public bool DisableDoh { get; set; } = true;
    /// <summary>Block copying to other PCs over SMB (outbound 445/139).</summary>
    public bool BlockOutboundSmb { get; set; } = true;
    /// <summary>If set, this network-printer IP is exempted from the SMB/network block.</summary>
    public string? NetworkPrinterIp { get; set; }

    /// <summary>
    /// Hosts the proxy ALWAYS denies, even if they'd otherwise be allowed. Deny wins over allow. In open-web
    /// mode this is the main line of defence — it blocks cloud-storage / file-transfer sites so files can't be
    /// uploaded there. Seeded with the common ones; Google is deliberately NOT here (Drive is allowed but
    /// locked to one account by the extension).
    /// </summary>
    public List<string> BlockedDomains { get; set; } = DefaultBlockedFileHosts();

    /// <summary>Cloud-storage / file-transfer / paste-bin hosts denied by default in open-web mode. Google is
    /// intentionally excluded (Drive is permitted, but the extension locks it to one account).</summary>
    public static List<string> DefaultBlockedFileHosts() => new()
    {
        "dropbox.com", "www.dropbox.com", "dropboxusercontent.com",
        "wetransfer.com", "we.tl",
        "mega.nz", "mega.io", "mega.co.nz",
        "mediafire.com", "gofile.io", "anonfiles.com", "file.io", "filemail.com",
        "send-anywhere.com", "sendanywhere.com", "smash.com", "fromsmash.com",
        "pcloud.com", "sync.com", "box.com", "app.box.com",
        "icloud.com", "onedrive.live.com", "1drv.ms",
        "transfernow.net", "swisstransfer.com", "glomex.com",
        "pastebin.com", "privatebin.net", "controlc.com", "0bin.net",
        "terabox.com", "4shared.com", "zippyshare.com", "uploadthing.com",
    };

    /// <summary>
    /// Allow WhatsApp Web CHAT while blocking file send/receive. Adds WhatsApp's chat hosts to the allowlist
    /// and its media-gateway hosts to the deny list. Web only — the desktop app stays fully blocked (its
    /// traffic can't be split). Text works; photos/documents/videos are blocked both directions.
    /// </summary>
    public bool AllowWhatsAppChatBlockFiles { get; set; } = false;

    /// <summary>
    /// WhatsApp Web needs many subdomains (websocket, sync, service-worker, static, CDN). When WhatsApp is
    /// allowed we permit the whole domains so it fully works; file uploads are blocked in the extension.
    /// </summary>
    public static readonly string[] WhatsAppChatHosts =
    {
        "whatsapp.com", "whatsapp.net",
    };

    /// <summary>
    /// Native apps (by exe name, no path) allowed DIRECT outbound access in whitelist mode. The whitelist
    /// proxy only helps browsers; native apps like UltraViewer and the design-tool activators make direct
    /// socket connections that the default-deny firewall would otherwise block. The service resolves each
    /// name to its full path and adds a firewall program-allow rule.
    /// </summary>
    public List<string> AllowedApps { get; set; } = new()
    {
        "UltraViewer_Desktop", "UltraViewer",           // owner remote-in
        "Adobe Desktop Service", "AdobeIPCBroker", "Creative Cloud", "CCLibrary", "CCXProcess",
        "Photoshop", "Illustrator", "InDesign",         // Adobe activation/licensing
        "CorelDRAW", "corel_update_helper",             // Corel
        "Affinity Photo", "Affinity Designer", "Affinity Publisher",
    };

    public static List<string> DefaultAllowedDomains() => new()
    {
        // Adobe activation / licensing
        "activate.adobe.com", "practivate.adobe.com", "lm.licenses.adobe.com",
        "lcs-mobile-cops.adobe.io", "ims-na1.adobelogin.com", "adobe-dns.adobe.com",
        // Corel / Affinity licensing
        "iws.corel.com", "apps.corel.com", "store.serif.com", "affinity.serif.com",
        // Fonts commonly needed by design tools
        "fonts.googleapis.com", "fonts.gstatic.com",
        // UltraViewer (owner remote-in for testing) — remove before unattended use
        "ultraviewer.net", "www.ultraviewer.net",
    };
}

public sealed class RemoteToolsPolicy
{
    public bool BlockRemoteControlApps { get; set; } = true;
    /// <summary>Process names (without .exe) that are terminated on sight when blocking is on.</summary>
    public List<string> BlockedBinaries { get; set; } = new()
    {
        "AnyDesk", "TeamViewer", "TeamViewer_Service", "tv_w32", "tv_x64",
        "rustdesk", "remotepc", "GoToAssist", "ScreenConnect",
        // Chrome Remote Desktop host
        "remoting_host", "remote_assistance_host",
        // Microsoft Remote Desktop client
        "mstsc",
    };
    /// <summary>Explicitly allowed remote tools (owner's choice). Never terminated.</summary>
    public List<string> AllowedBinaries { get; set; } = new() { "UltraViewer_Desktop", "UltraViewer" };
}

/// <summary>
/// Locks the machine onto Google Chrome with a forced, unremovable extension that (a) allows only one
/// WhatsApp Web contact and blocks account-switching, and (b) hides Canva's Share button and blocks
/// account-switching. DevTools disabled and other browsers blocked so the extension can't be bypassed.
/// The owner sets these values in the console; the service pushes them to Chrome via managed policy.
/// </summary>
public sealed class BrowserLockPolicy
{
    /// <summary>The Firefox add-on id (matches manifest browser_specific_settings.gecko.id). Do not change.</summary>
    public const string ExtensionId = "workstation-guard@cerebrotech";

    public bool Enabled { get; set; } = false;
    public bool ForceFirefoxOnly { get; set; } = true;   // block other browsers
    public bool DisableDevTools { get; set; } = true;

    public bool WhatsAppBlockFileUpload { get; set; } = true;   // block sending/uploading; downloads still work
    public bool WhatsAppBlockAccountSwitch { get; set; } = true; // lock to one number (no logout / relink)
    public bool CanvaHideShare { get; set; } = true;
    public bool CanvaBlockAccountSwitch { get; set; } = true;

    /// <summary>Global upload block: on EVERY website, block attaching/uploading files (file inputs,
    /// drag-drop, paste of files, and the File System Access pickers). Downloads still work. This is what
    /// lets the designer use Gmail/ChatGPT/etc. while being unable to attach a design file.</summary>
    public bool BlockAllUploads { get; set; } = true;

    /// <summary>Sites where uploads ARE allowed (exceptions to BlockAllUploads). Default: Google Drive, so the
    /// owner's single Drive account can still receive files. Match is by host suffix.</summary>
    public List<string> UploadAllowedHosts { get; set; } = new() { "drive.google.com" };

    /// <summary>Lock Google (sign-in + Drive) to one account: block "add account" / account switching, and
    /// only allow Drive uploads when the signed-in account matches GoogleAllowedAccount.</summary>
    public bool GoogleAccountLock { get; set; } = false;

    /// <summary>The single approved Google account email (e.g. owner@gmail.com) uploads are tied to.</summary>
    public string GoogleAllowedAccount { get; set; } = "";

    /// <summary>Browser exe names (no .exe) blocked when ForceFirefoxOnly is on. firefox is intentionally absent.</summary>
    public List<string> BlockedBrowsers { get; set; } = new()
    {
        "chrome", "msedge", "brave", "opera", "vivaldi", "iexplore", "chromium", "librewolf",
    };
}

/// <summary>Protects files from deletion by the designer (NTFS deny-delete), with audit logging.</summary>
public sealed class ProtectionPolicy
{
    /// <summary>Master switch for the deletion feature (either Block mode or Log-only mode below).</summary>
    public bool BlockDeletion { get; set; } = false;
    /// <summary>
    /// Log-only mode: DON'T deny deletion, but record every file the designer deletes in the protected
    /// areas. Toggle this off to go back to hard blocking. (Block mode logs blocked *attempts* instead.)
    /// </summary>
    public bool LogOnly { get; set; } = false;
    /// <summary>Protect ALL drives: every fixed data drive's root + the designer's user folders on C: (Desktop,
    /// Documents, Downloads, Pictures, Videos, Music). System/Windows/AppData/Temp are left alone so Windows works.</summary>
    public bool ProtectAllDrives { get; set; } = false;
    /// <summary>The restricted user's Windows account name (e.g. "Designer"). Only that account is restricted; the owner/admin is never affected.</summary>
    public string DesignerAccount { get; set; } = "";
    /// <summary>Extra explicit folders to protect (in addition to ProtectAllDrives, if on).</summary>
    public List<string> ProtectedFolders { get; set; } = new();
}

public sealed class PrintingPolicy
{
    public bool RestrictToLocalPrinter { get; set; } = true;
    public bool BlockAddingPrinters { get; set; } = true;
    public bool RemovePdfAndXpsPrinters { get; set; } = true;
    /// <summary>Log every print job (time, user, machine, document, pages) for traceability.</summary>
    public bool AuditPrintJobs { get; set; } = true;
    /// <summary>Optional: the single local printer that is allowed. Empty = allow the current default only.</summary>
    public string AllowedPrinterName { get; set; } = "";
}
