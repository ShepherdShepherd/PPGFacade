using System;
using System.Collections.Generic;
using System.IO;

namespace PPGModCompiler.Shared;

/// <summary>
/// All path handling used by the compiler. Everything is deny-by-default:
/// only absolute local drive paths inside an explicitly supplied root are accepted,
/// and reparse points (junctions/symlinks) anywhere below that root are rejected.
/// </summary>
public static class PathSafety
{
    public static bool TryGetFullPath(string? input, out string fullPath, out string reason)
    {
        fullPath = string.Empty;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            reason = "path is empty";
            return false;
        }

        if (input.Length > 1024)
        {
            reason = "path is too long";
            return false;
        }

        if (input.IndexOf('\0') >= 0)
        {
            reason = "path contains a NUL character";
            return false;
        }

        // Reject device paths and UNC paths outright. The game always uses local drive paths.
        if (input.StartsWith(@"\\", StringComparison.Ordinal) || input.StartsWith("//", StringComparison.Ordinal))
        {
            reason = "UNC and device paths are not allowed";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(input);
        }
        catch (Exception ex)
        {
            reason = "invalid path: " + ex.Message;
            return false;
        }

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "UNC and device paths are not allowed";
            return false;
        }

        if (fullPath.Length < 3 || !char.IsLetter(fullPath[0]) || fullPath[1] != ':' || fullPath[2] != '\\')
        {
            reason = "only local absolute paths are accepted (for example C:\\...)";
            return false;
        }

        // Alternate data streams ("file.cs:stream") are never legitimate here.
        if (fullPath.IndexOf(':', 2) >= 0)
        {
            reason = "alternate data stream paths are not allowed";
            return false;
        }

        return true;
    }

    public static bool IsUnder(string fullPath, string rootFullPath)
    {
        var root = TrimEnd(rootFullPath);
        if (!fullPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static string TrimEnd(string path)
    {
        return path.TrimEnd('\\', '/');
    }

    /// <summary>
    /// Walks every component between root and path and rejects reparse points.
    /// This blocks junction/symlink escapes such as Mods\evil -> C:\Windows.
    /// </summary>
    public static bool HasReparsePoint(string rootFullPath, string fullPath, out string offending)
    {
        offending = string.Empty;
        var root = TrimEnd(rootFullPath);
        var remainder = fullPath.Length > root.Length ? fullPath.Substring(root.Length).TrimStart('\\') : string.Empty;
        var current = root;

        if (IsReparsePoint(root))
        {
            offending = root;
            return true;
        }

        if (remainder.Length == 0)
        {
            return false;
        }

        foreach (var segment in remainder.Split('\\'))
        {
            if (segment.Length == 0) continue;
            current = Path.Combine(current, segment);
            if (IsReparsePoint(current))
            {
                offending = current;
                return true;
            }
        }

        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            // If we cannot inspect it, do not trust it.
            return true;
        }
    }

    public static bool IsSafeOutputFileName(string fileName, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 160)
        {
            reason = "invalid output file name";
            return false;
        }

        foreach (var c in fileName)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                     c == ' ' || c == '-' || c == '_' || c == '.';
            if (!ok)
            {
                reason = "output file name contains forbidden characters";
                return false;
            }
        }

        if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || fileName.Length <= 4)
        {
            reason = "output file must be a .dll";
            return false;
        }

        if (fileName.StartsWith(".", StringComparison.Ordinal) || fileName.Contains("..", StringComparison.Ordinal))
        {
            reason = "output file name cannot start with a dot or contain ..";
            return false;
        }

        return true;
    }

    public static bool IsValidAssemblyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120) return false;
        foreach (var c in name)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                     c == '_' || c == '.' || c == '-';
            if (!ok) return false;
        }
        return true;
    }
}

