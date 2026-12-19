using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PPGModCompiler.Shared;

public sealed class PolicyFinding
{
    public string File { get; set; } = string.Empty;
    public int Line { get; set; }
    public int Column { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;

    public override string ToString()
    {
        var location = string.IsNullOrEmpty(File) ? string.Empty : $"{File}({Line},{Column}): ";
        return $"{location}[{Category}] {Symbol} — {Reason}";
    }
}

public sealed class JobSource
{
    public string Path { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;
}

public sealed class CompileJob
{
    public string OutputPath { get; set; } = string.Empty;
    public string ResultPath { get; set; } = string.Empty;
    public string AssemblyName { get; set; } = string.Empty;
    public string DisplayRoot { get; set; } = string.Empty;
    public bool RejectShadyCode { get; set; } = true;
    public List<JobSource> Sources { get; set; } = new();
    public List<string> References { get; set; } = new();
}

public sealed class WorkerResult
{
    public bool Ok { get; set; }
    public bool Suspicious { get; set; }
    public string? Message { get; set; }
    public string? Error { get; set; }
    public long OutputSize { get; set; }
    public string? OutputSha256 { get; set; }
    public string? AdapterSha256 { get; set; }
    public List<PolicyFinding> Findings { get; set; } = new();
    public List<ApiBinding> Bindings { get; set; } = new();
}

public sealed class ApiBinding
{
    public string Contract { get; set; } = string.Empty;
    public string Implementation { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };
}
