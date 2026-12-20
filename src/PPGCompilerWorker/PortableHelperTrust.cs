using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;

namespace PPGCompilerWorker;

/// <summary>
/// Identifies byte-for-byte canonical portable helper sources. Only these exact
/// files receive the same policy treatment as compiler-generated helpers; edited
/// copies are ordinary mod code and are scanned normally.
/// </summary>
internal static class PortableHelperTrust
{
    private static readonly string[] SourceFiles = { "NativeAccess.cs", "PortableHelpers.cs" };
    private static readonly Dictionary<string, string> CanonicalHashes = LoadHashes();

    internal static bool IsCanonical(SyntaxTree tree)
    {
        var name = Path.GetFileName(tree.FilePath);
        if (name == null || !CanonicalHashes.TryGetValue(name, out var expected)) return false;
        return string.Equals(SHA256(Normalize(tree.GetText().ToString())), expected, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> LoadHashes()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(PortableHelperTrust).Assembly;
        foreach (var file in SourceFiles)
        {
            result[file] = SHA256(Normalize(ReadEmbedded(file)));
        }
        return result;
    }

    internal static string BuildProviderSource()
    {
        var result = new StringBuilder();
        foreach (var file in SourceFiles)
        {
            foreach (var line in Normalize(ReadEmbedded(file)).Split('\n'))
            {
                if (line.StartsWith("using ", StringComparison.Ordinal)) continue;
                result.Append(line).Append('\n');
            }
        }
        return result.ToString();
    }

    private static string ReadEmbedded(string file)
    {
        using var stream = typeof(PortableHelperTrust).Assembly.GetManifestResourceStream("PPGFacade.Portable." + file)
            ?? throw new InvalidOperationException("Missing embedded portable helper source: " + file);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string Normalize(string source) => source.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string SHA256(string source)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(source)));
    }
}
