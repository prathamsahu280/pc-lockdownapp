using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesignerLockdown.Common;

/// <summary>Categories of security-relevant events the service records to the audit log (JSONL).</summary>
public enum AuditKind
{
    ServiceStarted,
    ServiceStopped,
    PolicyApplied,
    DriftCorrected,       // desired-state had been changed and was re-asserted
    BypassAttempt,        // e.g. a blocked remote-tool process was seen/killed
    LoginSuccess,
    LoginFailure,
    BreakGlass,           // owner disabled enforcement
    ConfigChanged,
    PrintJob,
    FileDeleted,
    Error,
}

/// <summary>One line in the append-only audit log. Stamped with the machine ID for traceability.</summary>
public sealed class AuditEvent
{
    public string TimestampUtc { get; set; } = "";
    public string Machine { get; set; } = "";
    public AuditKind Kind { get; set; }
    public string Message { get; set; } = "";
    public string? Detail { get; set; }
    public string? User { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public static AuditEvent Create(AuditKind kind, string message, string? detail = null, string? user = null) => new()
    {
        TimestampUtc = DateTime.UtcNow.ToString("o"),
        Machine = MachineId.Value,
        Kind = kind,
        Message = message,
        Detail = detail,
        User = user,
    };
}

/// <summary>A single captured print job, appended to the print log for leak-provenance.</summary>
public sealed class PrintJobRecord
{
    public string TimestampUtc { get; set; } = "";
    public string Machine { get; set; } = "";
    public string User { get; set; } = "";
    public string Printer { get; set; } = "";
    public string Document { get; set; } = "";
    public int Pages { get; set; }
    public long SizeBytes { get; set; }
    public int JobId { get; set; }

    public static PrintJobRecord Now() => new()
    {
        TimestampUtc = DateTime.UtcNow.ToString("o"),
        Machine = MachineId.Value,
    };
}

/// <summary>Shared JSONL append helpers so the service and tools serialize records identically.</summary>
public static class JsonlLog
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly object Gate = new();

    public static void Append<T>(string path, T record)
    {
        string line = JsonSerializer.Serialize(record, Opts);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch { /* never throw into enforcement */ }
        }
    }

    public static IEnumerable<T> Read<T>(string path)
    {
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            T? item = default;
            try { item = JsonSerializer.Deserialize<T>(line, Opts); } catch { }
            if (item is not null) yield return item;
        }
    }
}
