using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using DesignerLockdown.Common;
using DesignerLockdown.Common.Ipc;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// Administrators-only named-pipe server. The Owner Panel connects to read status/logs and push
/// config or break-glass. The pipe ACL grants access only to LocalSystem + Administrators, so the
/// standard designer account cannot talk to (or spoof) the service.
/// </summary>
public sealed class IpcServer : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly PolicyEngine _engine;
    private readonly AppLogger _log;

    public IpcServer(ConfigStore store, PolicyEngine engine, AppLogger log)
    {
        _store = store;
        _engine = engine;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = CreateSecuredPipe();
                await server.WaitForConnectionAsync(ct);
                await HandleClientAsync(server, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.Error("IPC loop error", ex);
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }

    private static NamedPipeServerStream CreateSecuredPipe()
    {
        var security = new PipeSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            AppPaths.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 0, pipeSecurity: security);
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var reader = new StreamReader(server, leaveOpen: true);
        string? line = await IpcWire.ReadMessageAsync(reader, ct);
        if (line is null) return;

        IpcResponse response;
        try
        {
            var req = System.Text.Json.JsonSerializer.Deserialize<IpcRequest>(line) ?? new IpcRequest();
            response = Dispatch(req);
        }
        catch (Exception ex)
        {
            _log.Error("IPC request handling failed", ex);
            response = IpcResponse.Fail(ex.Message);
        }

        await IpcWire.WriteMessageAsync(server, response, ct);
    }

    private IpcResponse Dispatch(IpcRequest req)
    {
        switch (req.Command)
        {
            case IpcCommands.Ping:
                return IpcResponse.Success(new { pong = true });

            case IpcCommands.GetStatus:
                return IpcResponse.Success(BuildStatus());

            case IpcCommands.GetConfig:
                return IpcResponse.Success(_store.Current);

            case IpcCommands.SetConfig:
            {
                var cfg = req.Payload<PolicyConfig>();
                if (cfg is null) return IpcResponse.Fail("missing config payload");
                _store.Save(cfg);
                _engine.ReconcileAll(_store.Current);
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.ConfigChanged, "config updated via owner panel"));
                return IpcResponse.Success(BuildStatus());
            }

            case IpcCommands.ReloadNow:
                _store.Reload();
                _engine.ReconcileAll(_store.Current);
                return IpcResponse.Success(BuildStatus());

            case IpcCommands.BreakGlass:
            {
                var cfg = _store.Current;
                cfg.Enforcement = false;
                _store.Save(cfg);
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BreakGlass, "enforcement disabled by owner"));
                _log.Warn("BREAK-GLASS: enforcement disabled by owner");
                return IpcResponse.Success(BuildStatus());
            }

            case IpcCommands.ResumeEnforcement:
            {
                var cfg = _store.Current;
                cfg.Enforcement = true;
                _store.Save(cfg);
                _engine.ReconcileAll(_store.Current);
                JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.ConfigChanged, "enforcement resumed by owner"));
                return IpcResponse.Success(BuildStatus());
            }

            case IpcCommands.GetRecentAudit:
                return IpcResponse.Success(Tail<AuditEvent>(AppPaths.AuditLog, CountOf(req, 200)));

            case IpcCommands.GetRecentPrints:
                return IpcResponse.Success(Tail<PrintJobRecord>(AppPaths.PrintLog, CountOf(req, 200)));

            default:
                return IpcResponse.Fail($"unknown command '{req.Command}'");
        }
    }

    private static int CountOf(IpcRequest req, int fallback)
    {
        try { var p = req.Payload<Dictionary<string, int>>(); if (p != null && p.TryGetValue("count", out int c)) return c; }
        catch { }
        return fallback;
    }

    private static List<T> Tail<T>(string path, int count)
    {
        var all = JsonlLog.Read<T>(path).ToList();
        return all.Count <= count ? all : all.GetRange(all.Count - count, count);
    }

    private ServiceStatus BuildStatus()
    {
        var cfg = _store.Current;
        return new ServiceStatus
        {
            Machine = MachineId.Value,
            EnforcementOn = cfg.Enforcement,
            DryRun = cfg.DryRun,
            Version = cfg.Version.ToString(),
            AuthorizedAccountCount = cfg.Login.AuthorizedAccounts.Count,
            AllowedDomainCount = cfg.Network.AllowedDomains.Count,
            LastReconcileUtc = _engine.LastReconcileUtc.ToString("o"),
            LastCycleActions = _engine.LastCycleActions,
        };
    }
}
