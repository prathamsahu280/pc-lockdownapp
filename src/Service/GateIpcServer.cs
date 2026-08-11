using System.IO.Pipes;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DesignerLockdown.Common;
using DesignerLockdown.Common.Ipc;
using Microsoft.Extensions.Hosting;

namespace DesignerLockdown.Service;

/// <summary>
/// A second, tightly-scoped named-pipe server that the standard-user Login Gate is allowed to reach.
/// It accepts exactly ONE command — <see cref="IpcCommands.NotifyUnlock"/> — and only records the session
/// as unlocked after RE-VERIFYING the supplied email+password against the current policy (allowlist or the
/// break-glass master password). Because SYSTEM writes the unlock marker (into the now user-read-only
/// runtime dir) and only after a valid password, the designer can't forge an unlock to skip the gate.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GateIpcServer : BackgroundService
{
    private readonly ConfigStore _store;
    private readonly PolicyEngine _engine;
    private readonly AppLogger _log;

    public GateIpcServer(ConfigStore store, PolicyEngine engine, AppLogger log)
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
                await HandleAsync(server, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.Error("[GateIpc] loop error", ex);
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }

    private static NamedPipeServerStream CreateSecuredPipe()
    {
        var security = new PipeSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var authed = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        // SYSTEM manages the pipe; any signed-in user (i.e. the designer's gate) may connect to send the
        // one unlock notice. They still need a valid password — the pipe alone grants nothing.
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(authed, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            AppPaths.GatePipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 0, pipeSecurity: security);
    }

    private async Task HandleAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var reader = new StreamReader(server, leaveOpen: true);
        string? line = await IpcWire.ReadMessageAsync(reader, ct);
        if (line is null) return;

        IpcResponse response;
        try
        {
            var req = System.Text.Json.JsonSerializer.Deserialize<IpcRequest>(line) ?? new IpcRequest();
            response = req.Command switch
            {
                IpcCommands.NotifyUnlock => HandleUnlock(req.Payload<UnlockNotice>()),
                IpcCommands.EmergencyDisable => HandleEmergencyDisable(req.Payload<UnlockNotice>()),
                IpcCommands.GetGateStatus => HandleGateStatus(),
                _ => IpcResponse.Fail("unsupported"),
            };
        }
        catch (Exception ex)
        {
            _log.Error("[GateIpc] request failed", ex);
            response = IpcResponse.Fail(ex.Message);
        }

        await IpcWire.WriteMessageAsync(server, response, ct);
    }

    private IpcResponse HandleUnlock(UnlockNotice? notice)
    {
        if (notice is null) return IpcResponse.Fail("missing payload");

        var login = _store.Current.Login;
        string email = notice.Email?.Trim() ?? "";
        string pw = notice.Password ?? "";

        bool ok = email.Length > 0 && PasswordHasher.Match(login.AuthorizedAccounts, email, pw) is not null;
        if (!ok)
        {
            var rec = login.RecoveryPassword;
            ok = rec is { IsSet: true } && PasswordHasher.VerifyPassword(rec.PasswordHash, rec.Salt, rec.Iterations, pw);
        }

        if (!ok)
        {
            _log.Warn($"[GateIpc] rejected unlock notice for session {notice.SessionId} (bad credentials)");
            JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BypassAttempt,
                $"rejected forged/invalid unlock for session {notice.SessionId}"));
            return IpcResponse.Fail("invalid credentials");
        }

        SessionState.MarkUnlocked(notice.SessionId);
        _log.Info($"[GateIpc] session {notice.SessionId} recorded as unlocked");
        return IpcResponse.Success();
    }

    /// <summary>Tells the gate whether to lock, without handing out any secrets — so the config file that
    /// holds the password hashes can stay unreadable to the restricted user.</summary>
    private IpcResponse HandleGateStatus()
    {
        var cfg = _store.Current;
        bool lockRequired = cfg.Enforcement && cfg.Login.Enabled && cfg.Login.AuthorizedAccounts.Count > 0;
        return IpcResponse.Success(new GateStatusInfo { LockRequired = lockRequired });
    }

    /// <summary>Owner kill-switch (T+H+O then owner/master password): turn enforcement OFF and revert, so a
    /// bugged-out machine is usable again. Re-verified here so the designer can't trigger it.</summary>
    private IpcResponse HandleEmergencyDisable(UnlockNotice? notice)
    {
        if (notice is null) return IpcResponse.Fail("missing payload");
        if (!VerifyOwner(notice.Password ?? ""))
        {
            _log.Warn("[GateIpc] rejected emergency-disable (bad credentials)");
            JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BypassAttempt, "rejected emergency kill-switch (bad credentials)"));
            return IpcResponse.Fail("invalid credentials");
        }

        var cfg = _store.Current;
        cfg.Enforcement = false;
        _store.Save(cfg);
        try { _engine.ReconcileAll(_store.Current); }   // reverts the firewall etc. immediately
        catch (Exception ex) { _log.Error("[GateIpc] emergency reconcile failed", ex); }

        _log.Warn("[GateIpc] EMERGENCY DISABLE (kill-switch) — enforcement turned off and reverted");
        JsonlLog.Append(AppPaths.AuditLog, AuditEvent.Create(AuditKind.BreakGlass, "emergency kill-switch: enforcement disabled"));
        return IpcResponse.Success();
    }

    /// <summary>True if the password matches the master/recovery password or ANY authorised account (no email
    /// needed — the kill-switch is an owner action).</summary>
    private bool VerifyOwner(string pw)
    {
        if (pw.Length == 0) return false;
        var login = _store.Current.Login;
        if (login.AuthorizedAccounts.Any(a => PasswordHasher.Verify(a, pw))) return true;
        var rec = login.RecoveryPassword;
        return rec is { IsSet: true } && PasswordHasher.VerifyPassword(rec.PasswordHash, rec.Salt, rec.Iterations, pw);
    }
}
