using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PPGModCompiler.Shared;

/// <summary>One canonical file inventory for compiler cache and Trust toolchain identities.</summary>
public static class ToolchainInventory
{
    public static IReadOnlyList<string> RelativeFiles(string compilerRoot)
    {
        var files = new List<string>();
        if (Directory.Exists(compilerRoot))
        {
            foreach (var file in Directory.EnumerateFiles(compilerRoot, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                    files.Add(Normalize(compilerRoot, file));
            }
            foreach (var directory in new[] { "worker", "runtime" })
            {
                var root = Path.Combine(compilerRoot, directory);
                if (!Directory.Exists(root)) continue;
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) files.Add(Normalize(compilerRoot, file));
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    public static string Digest(string compilerRoot)
    {
        using var sha = SHA256.Create();
        foreach (var relative in RelativeFiles(compilerRoot))
        {
            var bytes = File.ReadAllBytes(Path.Combine(compilerRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            var header = System.Text.Encoding.UTF8.GetBytes(relative + "\0" + bytes.Length + "\0");
            sha.TransformBlock(header, 0, header.Length, null, 0);
            if (bytes.Length > 0) sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return BitConverter.ToString(sha.Hash).Replace("-", string.Empty);
    }

    private static string Normalize(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/') + "\\";
        var fullPath = Path.GetFullPath(path);
        var relative = fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ? fullPath.Substring(fullRoot.Length) : Path.GetFileName(fullPath);
        return relative.Replace('\\', '/');
    }
}
