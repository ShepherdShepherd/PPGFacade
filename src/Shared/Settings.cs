using System;
using System.IO;
using System.Text.Json;

namespace PPGModCompiler.Shared;

/// <summary>
/// Compiler configuration. The first three properties are the contract with
/// People Playground (ModModels.CompilerConfig); the rest are private hardening knobs.
/// </summary>
public sealed class CompilerSettings
{
    public string Hostname { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 32513;
    public bool ShutdownWhenGameNotFound { get; set; } = true;

    public int MaxCompilationSeconds { get; set; } = 25;
    public int MaxMessageBytes { get; set; } = 1024 * 1024;
    public int MaxSourceFiles { get; set; } = 64;
    public long MaxSourceBytes { get; set; } = 8L * 1024 * 1024;
    public long MaxSingleSourceBytes { get; set; } = 2L * 1024 * 1024;
    public long MaxOutputBytes { get; set; } = 8L * 1024 * 1024;
    public bool VerifyFileHashes { get; set; } = true;
    public int MaxParallelCompilations { get; set; } = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static CompilerSettings Load(string path, out string? warning)
    {
        warning = null;
        try
        {
            if (!File.Exists(path))
            {
                warning = "config.json not found; using defaults";
                return new CompilerSettings();
            }

            var settings = JsonSerializer.Deserialize<CompilerSettings>(File.ReadAllText(path), JsonOptions)
                           ?? new CompilerSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception ex)
        {
            warning = "config.json is invalid: " + ex.Message;
            return new CompilerSettings();
        }
    }

    private void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Hostname)) Hostname = "127.0.0.1";
        if (Port is < 1 or > 65535) Port = 32513;
        MaxCompilationSeconds = Math.Clamp(MaxCompilationSeconds, 5, 25);
        MaxMessageBytes = Math.Clamp(MaxMessageBytes, 64 * 1024, 4 * 1024 * 1024);
        MaxSourceFiles = Math.Clamp(MaxSourceFiles, 1, 256);
        MaxSourceBytes = Math.Clamp(MaxSourceBytes, 64 * 1024, 64L * 1024 * 1024);
        MaxSingleSourceBytes = Math.Clamp(MaxSingleSourceBytes, 16 * 1024, MaxSourceBytes);
        MaxOutputBytes = Math.Clamp(MaxOutputBytes, 64 * 1024, 64L * 1024 * 1024);
        MaxParallelCompilations = Math.Clamp(MaxParallelCompilations, 1, 8);
    }

    public bool IsLoopbackHost()
    {
        return Hostname == "127.0.0.1" || Hostname == "::1" || Hostname.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }
}
