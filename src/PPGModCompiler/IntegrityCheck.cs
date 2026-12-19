using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PPGModCompiler.Shared;

namespace PPGModCompiler;

/// <summary>
/// Optional tamper check. build.ps1 writes manifest.json with the SHA-256 of the
/// worker and its Roslyn dependencies; if any of them changed, the server refuses
/// to compile until the package is reinstalled.
/// </summary>
internal static class IntegrityCheck
{
    public static bool Verify(string baseDir, out string error)
    {
        error = string.Empty;
        var manifestPath = Path.Combine(baseDir, "manifest.json");
        if (!File.Exists(manifestPath)) return true;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!document.RootElement.TryGetProperty("files", out var files) ||
                files.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            foreach (var property in files.EnumerateObject())
            {
                var relative = property.Name.Replace('/', '\\');
                var full = Path.GetFullPath(Path.Combine(baseDir, relative));
                if (!PathSafety.IsUnder(full, Path.GetFullPath(baseDir)))
                {
                    error = "manifest path escape: " + property.Name;
                    return false;
                }

                if (!File.Exists(full))
                {
                    error = "missing file: " + relative;
                    return false;
                }

                var actual = PeVerifier.ComputeSha256(full);
                if (!string.Equals(actual, property.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                {
                    error = "hash mismatch: " + relative;
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = "manifest is invalid: " + ex.Message;
            return false;
        }
    }
}
