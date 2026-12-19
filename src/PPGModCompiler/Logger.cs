using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PPGModCompiler;

internal sealed class CompilerLogger
{
    private readonly object _gate = new();
    private readonly string _logDir;
    private readonly string _baseName;

    public CompilerLogger(string baseDirectory)
    {
        _logDir = Path.Combine(baseDirectory, "logs");
        _baseName = "compiler";
        try { Directory.CreateDirectory(_logDir); } catch { }
    }

    public string LogDirectory => _logDir;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        lock (_gate)
        {
            try
            {
                var file = Path.Combine(_logDir, $"{_baseName}-{DateTime.Now:yyyyMMdd}.log");
                if (File.Exists(file) && new FileInfo(file).Length > 4 * 1024 * 1024)
                {
                    var backup = file + ".1";
                    try { if (File.Exists(backup)) File.Delete(backup); File.Move(file, backup); } catch { }
                }

                File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // Logging must never take the compiler down.
            }
        }
    }

    public void Audit(object entry)
    {
        lock (_gate)
        {
            try
            {
                var file = Path.Combine(_logDir, $"audit-{DateTime.Now:yyyyMM}.jsonl");
                File.AppendAllText(file, JsonSerializer.Serialize(entry, Shared.Json.Options) + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
