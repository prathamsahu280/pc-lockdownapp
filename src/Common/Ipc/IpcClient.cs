using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text.Json;

namespace DesignerLockdown.Common.Ipc;

/// <summary>Client side of the owner↔service pipe. Used by the Owner Panel (which runs elevated).</summary>
[SupportedOSPlatform("windows")]
public static class IpcClient
{
    public static Task<IpcResponse> SendAsync(IpcRequest req, int timeoutMs = 4000)
        => SendAsync(req, AppPaths.PipeName, timeoutMs);

    public static async Task<IpcResponse> SendAsync(IpcRequest req, string pipeName, int timeoutMs = 4000)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeoutMs);
            await IpcWire.WriteMessageAsync(pipe, req);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            string? line = await IpcWire.ReadMessageAsync(reader);
            return line is null
                ? IpcResponse.Fail("no response from service")
                : JsonSerializer.Deserialize<IpcResponse>(line) ?? IpcResponse.Fail("unreadable response");
        }
        catch (Exception ex)
        {
            return IpcResponse.Fail($"service not reachable: {ex.Message}");
        }
    }

    /// <summary>True if the service answers a ping.</summary>
    public static async Task<bool> IsServiceUpAsync()
    {
        var r = await SendAsync(IpcRequest.Make(IpcCommands.Ping), 1500);
        return r.Ok;
    }
}
