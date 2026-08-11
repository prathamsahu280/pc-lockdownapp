using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using DesignerLockdown.Common;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service.Proxy;

/// <summary>
/// A loopback HTTP proxy that only lets traffic through to whitelisted domains. Clients (browsers,
/// design apps) are pointed at 127.0.0.1:&lt;ProxyPort&gt; by the per-user proxy settings the
/// RegistryEnforcer applies. Because the firewall is outbound default-deny, an app that ignores the
/// proxy simply can't reach the internet — so this is the single controlled gate.
///
/// It reads the requested host from the CONNECT line (HTTPS) or the request URL/Host header (HTTP),
/// matches it against the current allowlist, and tunnels raw bytes if allowed — no TLS interception,
/// so cert-pinned apps like Adobe keep working. Only runs when enforcement is on, whitelist mode is
/// on, and DryRun is off.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AllowlistProxy : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly AppLogger _log;

    private TcpListener? _listener;
    private CancellationTokenSource? _serveCts;
    private int _boundPort = -1;

    public AllowlistProxy(ConfigStore store, AppLogger log)
    {
        _store = store;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = _store.Current;
            // The proxy is the WHITELIST-mode gate. In open-web mode we do NOT run it — otherwise a CLI tool
            // (curl -x 127.0.0.1:port) could funnel an upload straight through it. Open mode instead lets the
            // managed Firefox out directly (firewall, by path) and filters via Firefox's WebsiteFilter.
            bool shouldRun = cfg.Enforcement && !cfg.DryRun && cfg.Network.WhitelistOnly;

            if (shouldRun && (_listener is null || _boundPort != cfg.Network.ProxyPort))
                StartListener(cfg.Network.ProxyPort, ct);
            else if (!shouldRun && _listener is not null)
                StopListener();

            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
        }
        StopListener();
    }

    private void StartListener(int port, CancellationToken parentCt)
    {
        StopListener();
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _boundPort = port;
            _serveCts = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
            _log.Info($"[Proxy] listening on 127.0.0.1:{port} (whitelist-only)");
            _ = AcceptLoopAsync(_listener, _serveCts.Token);
        }
        catch (Exception ex)
        {
            _log.Error($"[Proxy] failed to bind 127.0.0.1:{port}", ex);
            _listener = null;
            _boundPort = -1;
        }
    }

    private void StopListener()
    {
        try { _serveCts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _boundPort = -1;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }   // listener stopped on purpose
            catch (Exception ex)
            {
                // A transient accept error must NOT kill the proxy for the rest of the process — in
                // whitelist mode that silently costs the machine all internet while still looking healthy.
                // Log, back off briefly, and keep serving; only give up (and force a rebind) if it persists.
                if (++consecutiveFailures >= 10)
                {
                    _log.Error($"[Proxy] accept loop failing repeatedly, forcing rebind: {ex.Message}", null);
                    _listener = null;      // supervisor (ExecuteAsync) recreates the listener within ~3s
                    _boundPort = -1;
                    break;
                }
                _log.Warn($"[Proxy] transient accept error ({consecutiveFailures}/10): {ex.Message}");
                try { await Task.Delay(250, ct); } catch { break; }
                continue;
            }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var (firstLine, headerBytes) = await ReadHeaderBlockAsync(stream, ct);
                if (firstLine is null) return;

                string[] parts = firstLine.Split(' ');
                if (parts.Length < 2) { await WriteStatusAsync(stream, "400 Bad Request", ct); return; }

                string method = parts[0].ToUpperInvariant();
                if (method == "CONNECT")
                    await HandleConnectAsync(stream, parts[1], ct);
                else
                    await HandleHttpAsync(stream, parts[1], headerBytes, ct);
            }
            catch { /* drop the connection quietly */ }
        }
    }

    private async Task HandleConnectAsync(NetworkStream client, string authority, CancellationToken ct)
    {
        var (host, port) = SplitHostPort(authority, 443);
        if (!IsAllowed(host))
        {
            _log.Info($"[Proxy] BLOCKED CONNECT {host}:{port}");
            JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BypassAttempt, $"blocked CONNECT to {host}:{port}"));
            await WriteStatusAsync(client, "403 Forbidden", ct);
            return;
        }

        LogAllowedOnce(host);

        using var upstream = new TcpClient();
        try { await upstream.ConnectAsync(host, port, ct); }
        catch { await WriteStatusAsync(client, "502 Bad Gateway", ct); return; }

        await WriteStatusAsync(client, "200 Connection Established", ct);
        await PumpAsync(client, upstream.GetStream(), ct);
    }

    private async Task HandleHttpAsync(NetworkStream client, string target, byte[] headerBytes, CancellationToken ct)
    {
        string host = ExtractHttpHost(target, headerBytes);
        if (string.IsNullOrEmpty(host) || !IsAllowed(host))
        {
            _log.Info($"[Proxy] BLOCKED HTTP {host}");
            JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BypassAttempt, $"blocked HTTP to {host}"));
            await WriteBlockPageAsync(client, host, ct);
            return;
        }

        using var upstream = new TcpClient();
        try { await upstream.ConnectAsync(host, 80, ct); }
        catch { await WriteStatusAsync(client, "502 Bad Gateway", ct); return; }

        var up = upstream.GetStream();
        await up.WriteAsync(headerBytes, ct);   // replay the original request line + headers
        await PumpAsync(client, up, ct);
    }

    // ---- helpers ----

    private bool IsAllowed(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        var net = _store.Current.Network;

        // 1) DENY-FIRST: explicit block list always wins (in open-web mode this blocks the file-host sites).
        if (MatchesAny(host, net.BlockedDomains)) return false;

        // 2) OPEN-WEB MODE: everything not on the block list is allowed. Files still can't leave because the
        //    browser extension blocks uploads on every site and the block list covers the file-transfer hosts.
        if (net.OpenWebMode) return true;

        // 3) WHITELIST MODE: only the configured allowlist (plus WhatsApp when enabled) gets through.
        if (MatchesAny(host, net.AllowedDomains)) return true;
        if (net.AllowWhatsAppChatBlockFiles && MatchesAny(host, NetworkPolicy.WhatsAppChatHosts)) return true;

        return false;
    }

    // Log each ALLOWED host once per 5 min so the log shows exactly what apps reach (e.g. which host
    // WhatsApp uses for media) without spamming a line per request.
    private readonly Dictionary<string, DateTime> _allowedSeen = new(StringComparer.OrdinalIgnoreCase);
    private void LogAllowedOnce(string host)
    {
        var now = DateTime.UtcNow;
        lock (_allowedSeen)
        {
            if (_allowedSeen.TryGetValue(host, out var t) && (now - t).TotalMinutes < 5) return;
            _allowedSeen[host] = now;
        }
        _log.Info($"[Proxy] ALLOWED {host}");
    }

    /// <summary>Host matches a domain if it equals it or is a subdomain of it (suffix match).</summary>
    private static bool MatchesAny(string host, IEnumerable<string> domains)
    {
        foreach (var d in domains)
        {
            string dom = d.Trim().TrimEnd('.').ToLowerInvariant();
            if (dom.Length == 0) continue;
            if (host == dom || host.EndsWith("." + dom, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static (string Host, int Port) SplitHostPort(string authority, int defaultPort)
    {
        int i = authority.LastIndexOf(':');
        if (i > 0 && int.TryParse(authority[(i + 1)..], out int p))
            return (authority[..i], p);
        return (authority, defaultPort);
    }

    private static string ExtractHttpHost(string target, byte[] headerBytes)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            return uri.Host;

        // relative target — find the Host: header
        string headers = Encoding.ASCII.GetString(headerBytes);
        foreach (var line in headers.Split("\r\n"))
        {
            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
            {
                string v = line[5..].Trim();
                return SplitHostPort(v, 80).Host;
            }
        }
        return "";
    }

    private static async Task<(string? FirstLine, byte[] Bytes)> ReadHeaderBlockAsync(NetworkStream s, CancellationToken ct)
    {
        var buffer = new List<byte>(1024);
        var one = new byte[1];
        int matched = 0; // counts progress through \r\n\r\n
        while (buffer.Count < 16 * 1024)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) break;
            buffer.Add(one[0]);
            char c = (char)one[0];
            matched = (matched, c) switch
            {
                (0, '\r') => 1,
                (1, '\n') => 2,
                (2, '\r') => 3,
                (3, '\n') => 4,
                _ => (c == '\r') ? 1 : 0,
            };
            if (matched == 4) break;
        }

        byte[] bytes = buffer.ToArray();
        string text = Encoding.ASCII.GetString(bytes);
        int eol = text.IndexOf("\r\n", StringComparison.Ordinal);
        string? first = eol >= 0 ? text[..eol] : (text.Length > 0 ? text : null);
        return (first, bytes);
    }

    private static async Task WriteStatusAsync(NetworkStream s, string status, CancellationToken ct)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n\r\n");
        try { await s.WriteAsync(bytes, ct); await s.FlushAsync(ct); } catch { }
    }

    /// <summary>A friendly "blocked" page with a Reload button (shown for plain-HTTP blocked requests).</summary>
    private static async Task WriteBlockPageAsync(NetworkStream s, string host, CancellationToken ct)
    {
        string safe = System.Net.WebUtility.HtmlEncode(host);
        string html =
            "<!doctype html><html><head><meta charset='utf-8'><title>Blocked</title></head>" +
            "<body style='font-family:Segoe UI,Arial,sans-serif;background:#0e1726;color:#e7ecf3;text-align:center;padding:70px 20px'>" +
            "<div style='font-size:46px'>&#128274;</div>" +
            "<h2 style='margin:14px 0 6px'>Blocked by workstation policy</h2>" +
            $"<p style='color:#9fb0c6'>{safe} is not on the allowed list.</p>" +
            "<button onclick='location.reload()' style='margin-top:18px;background:#c6a24c;color:#0e1726;border:0;" +
            "border-radius:8px;padding:12px 26px;font-size:15px;font-weight:600;cursor:pointer'>Reload</button>" +
            "</body></html>";
        byte[] body = Encoding.UTF8.GetBytes(html);
        string header = $"HTTP/1.1 403 Forbidden\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        try { await s.WriteAsync(Encoding.ASCII.GetBytes(header), ct); await s.WriteAsync(body, ct); await s.FlushAsync(ct); } catch { }
    }

    private static async Task PumpAsync(NetworkStream a, NetworkStream b, CancellationToken ct)
    {
        var t1 = CopyAsync(a, b, ct);
        var t2 = CopyAsync(b, a, ct);
        await Task.WhenAny(t1, t2);
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, CancellationToken ct)
    {
        var buf = new byte[16 * 1024];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buf, ct)) > 0)
                await to.WriteAsync(buf.AsMemory(0, n), ct);
        }
        catch { /* connection ended */ }
    }
}
