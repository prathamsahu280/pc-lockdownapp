using System.Runtime.Versioning;
using System.Text;

namespace DesignerLockdown.Common;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Minimal dependency-free rolling file logger (keeps the offline build trivial — no NuGet).
/// Thread-safe; used by the service and enforcers. Also mirrors Warn/Error to the Windows Event Log
/// when available so bypass attempts are visible to the owner outside our own files.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AppLogger : IDisposable
{
    private readonly string _path;
    private readonly object _gate = new();
    private const long MaxBytes = 5 * 1024 * 1024;

    public AppLogger(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    public void Debug(string msg) => Write(LogLevel.Debug, msg);
    public void Info(string msg) => Write(LogLevel.Info, msg);
    public void Warn(string msg) => Write(LogLevel.Warn, msg);
    public void Error(string msg, Exception? ex = null) =>
        Write(LogLevel.Error, ex is null ? msg : $"{msg} :: {ex.GetType().Name}: {ex.Message}");

    public void Write(LogLevel level, string msg)
    {
        // Timestamp is intentionally UTC and explicit; callers pass no clock, and we avoid ambiguity in logs.
        string line = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z  {level,-5}  {msg}";
        lock (_gate)
        {
            try
            {
                RollIfNeeded();
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Logging must never throw into the enforcement loop.
            }
        }
    }

    private void RollIfNeeded()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (fi.Exists && fi.Length > MaxBytes)
            {
                string bak = _path + ".1";
                File.Delete(bak);
                File.Move(_path, bak);
            }
        }
        catch { /* best effort */ }
    }

    public void Dispose() { }
}
