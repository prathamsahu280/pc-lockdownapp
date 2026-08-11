using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesignerLockdown.Common;
using Microsoft.Win32;

namespace DesignerLockdown.Service.Enforcers;

/// <summary>
/// Locks the machine onto Firefox with a forced, unremovable extension. Firefox's enterprise policy
/// engine works on Windows Home with NO domain / cloud enrollment: we write a single policies.json into
/// the Firefox install's distribution folder that (a) force-installs our (Mozilla-signed) extension from
/// a local file, (b) blocks all other extensions, (c) disables DevTools/private browsing, and (d) pushes
/// the owner's settings to the extension via the "3rdparty" policy (read as browser.storage.managed).
/// Blocking of other browsers is handled by ProcessGuard.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BrowserLockEnforcer : IEnforcer
{
    private readonly AppLogger _log;
    private bool _missingXpiWarned;
    public string Name => "BrowserLock";

    /// <summary>Options for writing policies.json. Uses the reflection-backed default resolver explicitly so
    /// JsonNode.ToJsonString never throws about a missing TypeInfoResolver (see the call site).</summary>
    private static readonly JsonSerializerOptions JsonIndented = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    public BrowserLockEnforcer(AppLogger log) => _log = log;

    public int Reconcile(PolicyConfig cfg, bool dryRun)
    {
        var b = cfg.BrowserLock;
        if (!b.Enabled) return 0;

        string? ffDir = FindFirefoxDir();
        if (ffDir is null) { _log.Warn("[BrowserLock] Firefox install not found"); return 0; }

        string xpi = Path.Combine(AppContext.BaseDirectory, "extension", "guard.xpi");
        string installUrl = "file:///" + xpi.Replace('\\', '/');

        // If the signed extension isn't deployed, Firefox silently ignores the force-install — the designer
        // would be corralled onto Firefox with NO upload/share blocking at all, while believing (and the
        // console reporting) that browser lock is on. Surface it loudly instead of failing silently.
        if (!File.Exists(xpi))
        {
            if (!_missingXpiWarned)
            {
                _missingXpiWarned = true;
                _log.Error($"[BrowserLock] SIGNED EXTENSION MISSING at {xpi} — file upload/share blocking is NOT active. " +
                           "Sign guard-unsigned.xpi at addons.mozilla.org, save it as deploy\\guard.xpi and redeploy.", null);
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.PolicyApplied,
                    "WARNING: browser lock enabled but guard.xpi is missing — in-browser file blocking is NOT active"));
            }
        }
        else if (_missingXpiWarned)
        {
            _missingXpiWarned = false;   // it showed up; allow a fresh warning if it ever disappears again
        }

        var uploadAllowed = new JsonArray();
        foreach (var h in b.UploadAllowedHosts) uploadAllowed.Add(h);

        var inner = new JsonObject
        {
            ["DisableDeveloperTools"] = b.DisableDevTools,
            ["DisablePrivateBrowsing"] = true,
            ["DisableTelemetry"] = true,
            ["ExtensionSettings"] = new JsonObject
            {
                ["*"] = new JsonObject { ["installation_mode"] = "blocked" },
                [BrowserLockPolicy.ExtensionId] = new JsonObject
                {
                    ["installation_mode"] = "force_installed",
                    ["install_url"] = installUrl,
                },
            },
            ["3rdparty"] = new JsonObject
            {
                ["Extensions"] = new JsonObject
                {
                    [BrowserLockPolicy.ExtensionId] = new JsonObject
                    {
                        ["whatsAppBlockFileUpload"] = b.WhatsAppBlockFileUpload,
                        ["whatsAppBlockAccountSwitch"] = b.WhatsAppBlockAccountSwitch,
                        ["canvaHideShare"] = b.CanvaHideShare,
                        ["canvaBlockAccountSwitch"] = b.CanvaBlockAccountSwitch,
                        ["blockAllUploads"] = b.BlockAllUploads,
                        ["uploadAllowedHosts"] = uploadAllowed,
                        ["googleAccountLock"] = b.GoogleAccountLock,
                        ["googleAllowedAccount"] = b.GoogleAllowedAccount,
                    },
                },
            },
        };

        // Stop the designer signing Firefox into a personal account and syncing data out.
        inner["DisableFirefoxAccounts"] = true;

        var net = cfg.Network;
        if (net.WhitelistOnly)
        {
            // Whitelist mode: pin Firefox to the local allowlist proxy and lock it so he can't switch to
            // "no proxy" and walk past the filter.
            string hostPort = $"127.0.0.1:{net.ProxyPort}";
            inner["Proxy"] = new JsonObject
            {
                ["Mode"] = "manual",
                ["Locked"] = true,
                ["HTTPProxy"] = hostPort,
                ["SSLProxy"] = hostPort,
                ["UseHTTPProxyForAllProtocols"] = true,
                ["Passthrough"] = "127.0.0.1, localhost",
            };
        }
        else if (net.OpenWebMode)
        {
            // Open-web mode: no proxy (Firefox is allowed out directly by the firewall). Block the
            // file-transfer / cloud-storage hosts with Firefox's own URL filter so they simply won't load.
            var blocked = new JsonArray();
            foreach (var d in net.BlockedDomains)
            {
                string dom = d.Trim();
                if (dom.Length == 0) continue;
                blocked.Add($"*://{dom}/*");
                blocked.Add($"*://*.{dom}/*");
            }
            if (blocked.Count > 0)
                inner["WebsiteFilter"] = new JsonObject { ["Blocked"] = blocked };
        }

        var policies = new JsonObject { ["policies"] = inner };

        // NOTE: do NOT pass a bare `new JsonSerializerOptions { WriteIndented = true }` here — on this host
        // JsonNode.ToJsonString(options) throws "JsonSerializerOptions instance must specify a TypeInfoResolver"
        // (reflection-based serialization isn't wired up for that path), which made this enforcer crash every
        // cycle and silently never write policies.json — i.e. browser lock did nothing at all.
        string desired = policies.ToJsonString(JsonIndented);
        string distDir = Path.Combine(ffDir, "distribution");
        string policyPath = Path.Combine(distDir, "policies.json");

        string current = "";
        try { if (File.Exists(policyPath)) current = File.ReadAllText(policyPath); } catch { }
        if (current.Trim() == desired.Trim()) return 0;

        _log.Info($"[BrowserLock] write {policyPath}{(dryRun ? "  (dry-run)" : "")}");
        if (!dryRun)
        {
            try { Directory.CreateDirectory(distDir); File.WriteAllText(policyPath, desired); }
            catch (Exception ex) { _log.Warn($"[BrowserLock] failed to write policies.json: {ex.Message}"); return 0; }
        }
        return 1;
    }

    /// <summary>
    /// Locate the Firefox install. Usually %ProgramFiles%\Mozilla Firefox, but Firefox can also be installed
    /// per-user (no admin needed) under %LOCALAPPDATA%, and the registry knows where it really is — check all
    /// of them, else the policy file lands nowhere and the extension silently never installs.
    /// </summary>
    public static string? FindFirefoxDir()
    {
        // 1) The registry is authoritative when present (covers custom install paths).
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                try
                {
                    using var b = RegistryKey.OpenBaseKey(hive, view);
                    using var k = b.OpenSubKey(@"SOFTWARE\Mozilla\Mozilla Firefox");
                    string? ver = k?.GetValue("CurrentVersion") as string;
                    if (ver is null) continue;
                    using var main = k!.OpenSubKey(ver + @"\Main");
                    if (main?.GetValue("Install Directory") is string dir &&
                        File.Exists(Path.Combine(dir, "firefox.exe")))
                        return dir;
                }
                catch { }
            }
        }

        // 2) Common fixed locations, including a per-user install.
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        })
        {
            if (string.IsNullOrEmpty(root)) continue;
            string dir = Path.Combine(root, "Mozilla Firefox");
            if (File.Exists(Path.Combine(dir, "firefox.exe"))) return dir;
        }

        // 3) Per-user installs under OTHER users' profiles (the service runs as SYSTEM, so its own
        //    LOCALAPPDATA is not the designer's).
        try
        {
            string usersRoot = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users";
            foreach (var profile in Directory.EnumerateDirectories(usersRoot))
            {
                string dir = Path.Combine(profile, @"AppData\Local\Mozilla Firefox");
                if (File.Exists(Path.Combine(dir, "firefox.exe"))) return dir;
            }
        }
        catch { }

        return null;
    }
}
