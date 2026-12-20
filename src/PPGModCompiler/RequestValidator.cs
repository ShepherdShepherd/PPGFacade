using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ModModels;
using PPGModCompiler.Shared;

namespace PPGModCompiler;

internal sealed class ValidatedRequest
{
    public int Id { get; init; }
    public string OutputPath { get; init; } = string.Empty;
    public string ModDirectory { get; init; } = string.Empty;
    public string AssemblyName { get; init; } = string.Empty;
    public bool RejectShadyCode { get; init; }
    public List<LoadedSource> Sources { get; init; } = new();
    public List<string> References { get; init; } = new();
    public long TotalBytes { get; init; }
}

internal sealed class ValidationException : Exception
{
    public ValidationException(string message) : base(message)
    {
    }
}

internal static class RequestValidator
{
    private static readonly Regex MainClassRegex = new(
        "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool Validate(
        ModCompileInstructions instructions,
        string gameRoot,
        CompilerSettings settings,
        out ValidatedRequest request,
        out string error)
    {
        request = null!;
        error = string.Empty;
        try
        {
            request = ValidateCore(instructions, gameRoot, settings);
            return true;
        }
        catch (ValidationException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = "Could not validate compile request: " + ex.Message;
            return false;
        }
    }

    private static ValidatedRequest ValidateCore(ModCompileInstructions instructions, string gameRoot, CompilerSettings settings)
    {
        var root = Path.GetFullPath(gameRoot);
            var modsRoot = Path.Combine(root, "FacadeMods");
        var compiledRoot = Path.Combine(root, "CompiledMods");
        var managedRoot = Path.Combine(root, "People Playground_Data", "Managed");

            if (!Directory.Exists(modsRoot)) throw new ValidationException("The Facade Mods directory was not found.");
        if (!Directory.Exists(compiledRoot)) throw new ValidationException("The CompiledMods directory was not found.");
        if (!Directory.Exists(managedRoot)) throw new ValidationException("The game Managed directory was not found.");

        // ---- output path -------------------------------------------------
        if (!PathSafety.TryGetFullPath(instructions.OutputFileName, out var output, out var reason))
        {
            throw new ValidationException("Invalid output path: " + reason);
        }

        var outputName = Path.GetFileName(output);
        if (!PathSafety.IsSafeOutputFileName(outputName, out reason))
        {
            throw new ValidationException("Invalid output file name: " + reason);
        }

        if (!PathSafety.IsUnder(output, compiledRoot) ||
            !string.Equals(Path.GetDirectoryName(output), PathSafety.TrimEnd(compiledRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("Output must be directly inside the CompiledMods directory.");
        }

        if (PathSafety.HasReparsePoint(compiledRoot, output, out var offending))
        {
            throw new ValidationException("Output path contains a reparse point (junction/symlink): " + offending);
        }

        if (File.Exists(output) && (File.GetAttributes(output) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ValidationException("Output file is a reparse point and was rejected.");
        }

        // ---- mod directory ----------------------------------------------
        var modDirectory = modsRoot;
        if (!string.IsNullOrWhiteSpace(instructions.Directory))
        {
            if (!PathSafety.TryGetFullPath(instructions.Directory, out modDirectory, out reason))
            {
                throw new ValidationException("Invalid mod directory: " + reason);
            }

            if (!PathSafety.IsUnder(modDirectory, modsRoot))
            {
                throw new ValidationException("The mod directory must be inside Mods.");
            }

            if (PathSafety.HasReparsePoint(modsRoot, modDirectory, out offending))
            {
                throw new ValidationException("Mod directory contains a reparse point: " + offending);
            }

            if (!Directory.Exists(modDirectory))
            {
                throw new ValidationException("The mod directory does not exist.");
            }
        }

        // ---- sources -----------------------------------------------------
        if (instructions.Paths == null || instructions.Paths.Length == 0)
        {
            throw new ValidationException("No source files were supplied.");
        }

        if (instructions.Paths.Length > settings.MaxSourceFiles)
        {
            throw new ValidationException($"Too many source files ({instructions.Paths.Length}; limit {settings.MaxSourceFiles}).");
        }

        var sources = new List<LoadedSource>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        foreach (var path in instructions.Paths)
        {
            if (!PathSafety.TryGetFullPath(path, out var full, out reason))
            {
                throw new ValidationException("Invalid source path: " + reason);
            }

            if (!PathSafety.IsUnder(full, modsRoot))
            {
                throw new ValidationException("Source must be inside Mods: " + full);
            }

            if (!PathSafety.IsUnder(full, modDirectory))
            {
                throw new ValidationException("Source must be inside the mod directory: " + full);
            }

            if (!full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException("Only .cs source is accepted; precompiled assemblies are refused: " + Path.GetFileName(full));
            }

            if (!seenPaths.Add(full))
            {
                throw new ValidationException("Duplicate source file: " + full);
            }

            if (PathSafety.HasReparsePoint(modsRoot, full, out offending))
            {
                throw new ValidationException("Source path contains a reparse point: " + offending);
            }

            if (!File.Exists(full))
            {
                // Old manifests sometimes list files that were removed upstream.
                // Compile the files that still exist; an empty result is rejected below.
                continue;
            }

            if (!SourceLoader.TryLoad(full, settings.MaxSingleSourceBytes, out var loaded, out var loadError))
            {
                throw new ValidationException($"Could not read {Path.GetFileName(full)}: {loadError}");
            }

            totalBytes += Encoding.UTF8.GetByteCount(loaded.Text);
            if (totalBytes > settings.MaxSourceBytes)
            {
                throw new ValidationException($"Total source size exceeds the limit ({settings.MaxSourceBytes} bytes).");
            }

            sources.Add(loaded with { DisplayName = MakeDisplayName(root, full) });
        }

        if (!string.IsNullOrWhiteSpace(instructions.InsertSourceB64))
        {
            try
            {
                var raw = Convert.FromBase64String(instructions.InsertSourceB64);
                if (raw.Length > settings.MaxSingleSourceBytes)
                {
                    throw new ValidationException("Injected source is too large.");
                }

                var text = new UTF8Encoding(false, true).GetString(raw);
                sources.Add(new LoadedSource(
                    Path.Combine(modDirectory, "__injected__.cs"),
                    "<injected>",
                    text,
                    Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(),
                    "utf-8"));
            }
            catch (ValidationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ValidationException("Injected source is invalid: " + ex.Message);
            }
        }

        if (sources.Count == 0)
        {
            throw new ValidationException("There is no source to compile.");
        }

        // ---- references --------------------------------------------------
        if (instructions.AssemblyReferenceLocations == null || instructions.AssemblyReferenceLocations.Length == 0)
        {
            throw new ValidationException("No assembly references were supplied.");
        }

        if (instructions.AssemblyReferenceLocations.Length > 64)
        {
            throw new ValidationException("Too many assembly references.");
        }

        var references = new List<string>();
        var seenReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in instructions.AssemblyReferenceLocations)
        {
            if (!PathSafety.TryGetFullPath(reference, out var full, out reason))
            {
                throw new ValidationException("Invalid reference path: " + reason);
            }

            var facade = Path.GetFullPath(Path.Combine(managedRoot, "..", "..", "ppgModCompiler", "runtime", "PPGNativeRuntime.dll"));
            var uiExtensions = Path.GetFullPath(Path.Combine(managedRoot, "..", "..", "ppgModCompiler", "runtime", "PPGFacade.UIExtensions.dll"));
            var isOwnedRuntimeAssembly = string.Equals(full, facade, StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(full, uiExtensions, StringComparison.OrdinalIgnoreCase);
            if (!isOwnedRuntimeAssembly && (!PathSafety.IsUnder(full, managedRoot) ||
                !string.Equals(Path.GetDirectoryName(full), PathSafety.TrimEnd(managedRoot), StringComparison.OrdinalIgnoreCase)))
            {
                throw new ValidationException("Assembly references must be directly inside the game Managed directory: " + full);
            }

            if (!full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                throw new ValidationException("Assembly references must be .dll files: " + full);
            }

            if (!seenReferences.Add(full)) continue;

            if (PathSafety.HasReparsePoint(managedRoot, full, out offending))
            {
                throw new ValidationException("Reference path contains a reparse point: " + offending);
            }

            if (!File.Exists(full))
            {
                throw new ValidationException("Referenced assembly does not exist: " + full);
            }

            if (new FileInfo(full).Length > 200L * 1024 * 1024)
            {
                throw new ValidationException("Referenced assembly is too large: " + full);
            }

            references.Add(full);
        }

        if (references.Count == 0)
        {
            throw new ValidationException("No valid assembly references were supplied.");
        }

        // ---- main class / assembly name ----------------------------------
        if (!string.IsNullOrWhiteSpace(instructions.MainClass) &&
            (instructions.MainClass.Length > 200 || !MainClassRegex.IsMatch(instructions.MainClass)))
        {
            throw new ValidationException("Invalid entry point class name.");
        }

        var assemblyName = instructions.AssemblyName;
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            var seed = string.Join("|", sources.Select(s => s.Sha256)) + "|" + outputName;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();
            assemblyName = "PPGMod_" + hash.Substring(0, 12);
        }
        else if (!PathSafety.IsValidAssemblyName(assemblyName))
        {
            throw new ValidationException("Invalid assembly name.");
        }
        else if (IsReservedAssemblyName(assemblyName))
        {
            throw new ValidationException("Assembly name conflicts with a game or framework assembly: " + assemblyName);
        }

        if (sources.Any(s => string.Equals(s.OriginalPath, output, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ValidationException("The output file cannot be a source file.");
        }

        return new ValidatedRequest
        {
            Id = instructions.ID,
            OutputPath = output,
            ModDirectory = modDirectory,
            AssemblyName = assemblyName,
            RejectShadyCode = instructions.RejectShadyCode,
            Sources = sources,
            References = references,
            TotalBytes = totalBytes
        };
    }

    private static bool IsReservedAssemblyName(string name)
    {
        var reserved = new[]
        {
            "Assembly-CSharp", "Assembly-CSharp-firstpass", "mscorlib", "netstandard", "ModModels",
            "WatsonTcp", "Newtonsoft.Json", "PPGModCompiler", "PPGCompilerWorker"
        };

        foreach (var item in reserved)
        {
            if (name.Equals(item, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase);
    }

    private static string MakeDisplayName(string root, string full)
    {
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return full.Substring(root.Length).TrimStart('\\');
        }

        return Path.GetFileName(full);
    }
}
