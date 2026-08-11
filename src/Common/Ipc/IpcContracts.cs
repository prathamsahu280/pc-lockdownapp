using System.Text;
using System.Text.Json;

namespace DesignerLockdown.Common.Ipc;

/// <summary>
/// Line-delimited JSON request/response over an Administrators-only named pipe
/// (<see cref="AppPaths.PipeName"/>). The Owner Panel is the only client; the service is the server.
/// </summary>
public static class IpcCommands
{
    public const string Ping = "ping";
    public const string GetStatus = "get-status";
    public const string GetConfig = "get-config";
    public const string SetConfig = "set-config";         // payload: PolicyConfig
    public const string ReloadNow = "reload-now";
    public const string BreakGlass = "break-glass";       // disable enforcement (returns machine to normal)
    public const string ResumeEnforcement = "resume";     // re-enable enforcement
    public const string GetRecentAudit = "get-audit";     // payload: { count }
    public const string GetRecentPrints = "get-prints";   // payload: { count }
    public const string NotifyUnlock = "notify-unlock";   // payload: UnlockNotice (gate pipe only)
    public const string EmergencyDisable = "emergency-disable"; // payload: UnlockNotice; owner kill-switch (gate pipe)
    public const string GetGateStatus = "gate-status";    // gate pipe: "should I lock?" - no secrets returned
}

/// <summary>What the Login Gate needs to know, WITHOUT ever seeing a password hash. Returned over the gate
/// pipe so the config file (which holds the hashes) can stay unreadable to the restricted user.</summary>
public sealed class GateStatusInfo
{
    public bool LockRequired { get; set; }
}

/// <summary>Sent by the Login Gate (over the gate pipe) after the user authenticates, asking the SYSTEM
/// service to record this session as unlocked. The service RE-VERIFIES the email+password before honouring
/// it, so a standard user can't send this to forge an unlock without knowing a real password.</summary>
public sealed class UnlockNotice
{
    public uint SessionId { get; set; }
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class IpcRequest
{
    public string Command { get; set; } = "";
    public string? PayloadJson { get; set; }

    public T? Payload<T>() =>
        string.IsNullOrEmpty(PayloadJson) ? default : JsonSerializer.Deserialize<T>(PayloadJson);

    public static IpcRequest Make<T>(string command, T payload) =>
        new() { Command = command, PayloadJson = JsonSerializer.Serialize(payload) };

    public static IpcRequest Make(string command) => new() { Command = command };
}

public sealed class IpcResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? PayloadJson { get; set; }

    public T? Payload<T>() =>
        string.IsNullOrEmpty(PayloadJson) ? default : JsonSerializer.Deserialize<T>(PayloadJson);

    public static IpcResponse Fail(string error) => new() { Ok = false, Error = error };
    public static IpcResponse Success() => new() { Ok = true };
    public static IpcResponse Success<T>(T payload) =>
        new() { Ok = true, PayloadJson = JsonSerializer.Serialize(payload) };
}

/// <summary>Snapshot returned by <see cref="IpcCommands.GetStatus"/>.</summary>
public sealed class ServiceStatus
{
    public string Machine { get; set; } = "";
    public bool EnforcementOn { get; set; }
    public bool DryRun { get; set; }
    public string Version { get; set; } = "";
    public int AuthorizedAccountCount { get; set; }
    public int AllowedDomainCount { get; set; }
    public string LastReconcileUtc { get; set; } = "";
    public int LastCycleActions { get; set; }
}

/// <summary>Framing helpers: one JSON object per line, UTF-8.</summary>
public static class IpcWire
{
    public static async Task WriteMessageAsync(Stream s, object obj, CancellationToken ct = default)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj) + "\n");
        await s.WriteAsync(bytes, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<string?> ReadMessageAsync(StreamReader r, CancellationToken ct = default)
        => await r.ReadLineAsync(ct);
}
