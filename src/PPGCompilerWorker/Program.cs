using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

internal static class Program
{
    private static readonly HashSet<string> UnexpectedLoads = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object LoadLock = new();

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.InputEncoding = new System.Text.UTF8Encoding(false);
        }
        catch
        {
        }

        if (args.Length == 1 && args[0] == "--print-safe-api")
        {
            Console.Write(SafeApiSource.Build(true));
            return 0;
        }

        if (args.Length == 1 && args[0] == "--selftest")
        {
            return SelfTest.Run();
        }

        if (args.Length == 1 && args[0] == "--list-facades")
        {
            Console.WriteLine(FacadeCatalog.InventoryJson());
            return 0;
        }

        if ((args.Length == 2 || args.Length == 3) && args[0] == "--probe")
        {
            try
            {
                Console.WriteLine(GameApi.ProbeJson(Path.GetFullPath(args[1]), args.Length == 3 ? Path.GetFullPath(args[2]) : null));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("probe failed: " + ex.Message);
                return 1;
            }
        }

        if (args.Length != 2 || args[0] != "--job")
        {
            Console.Error.WriteLine("usage: PPGCompilerWorker --job <job.json> | --selftest");
            return 2;
        }

        CompileJob? job = null;
        WorkerResult result;
        try
        {
            job = JsonSerializer.Deserialize<CompileJob>(File.ReadAllText(args[1]), Json.Options);
            if (job == null) throw new InvalidDataException("job.json could not be parsed");

            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            result = Compile(job);
        }
        catch (Exception ex)
        {
            result = new WorkerResult { Ok = false, Suspicious = false, Error = ex.GetType().Name + ": " + ex.Message };
        }

        lock (LoadLock)
        {
            if (UnexpectedLoads.Count > 0)
            {
                result.Ok = false;
                result.Suspicious = true;
                result.Error = "The compiler process unexpectedly loaded an assembly: " + string.Join(", ", UnexpectedLoads);
            }
        }

        try
        {
            if (job != null && !string.IsNullOrEmpty(job.ResultPath))
            {
                WriteResult(job, result);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("failed to write result: " + ex.Message);
            return 2;
        }

        return result.Ok ? 0 : 1;
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs e)
    {
        try
        {
            var name = e.LoadedAssembly.GetName().Name ?? string.Empty;
            if (name.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("PPGCompilerWorker", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            lock (LoadLock) UnexpectedLoads.Add(name);
        }
        catch
        {
            // never let the guard break compilation
        }
    }

    private static void WriteResult(CompileJob job, WorkerResult result)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(job.ResultPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = job.ResultPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(result, Json.Options));
        File.Move(tmp, job.ResultPath, true);
    }

    internal static WorkerResult Compile(CompileJob job)
    {
        var jobDir = Path.GetDirectoryName(Path.GetFullPath(job.ResultPath))!;
        var output = Path.GetFullPath(job.OutputPath);
        if (!PathSafety.IsUnder(output, jobDir)) return Error("Output path escapes the job directory.");
        if (!PathSafety.IsUnder(Path.GetFullPath(job.ResultPath), jobDir)) return Error("Result path escapes the job directory.");
        if (job.Sources.Count == 0) return Error("No source code to compile.");
        if (job.Sources.Count > 256) return Error("Too many source files.");
        var hasNativeModification = GameApi.HasType(job.References, "Modification");
        var hasNativeSpawnableModification = GameApi.HasType(job.References, "SpawnableModification");
        var userTrees = new List<SyntaxTree>();
        var parseOptions = new CSharpParseOptions(
            LanguageVersion.Latest,
            DocumentationMode.None,
            SourceCodeKind.Regular);

        foreach (var source in job.Sources)
        {
            var path = Path.GetFullPath(source.Path);
            if (!PathSafety.IsUnder(path, jobDir)) return Error("Source path escapes the job directory.");
            if (!File.Exists(path)) return Error("Source file is missing: " + source.Path);
            if (!PathSafety.TryGetFullPath(source.OriginalPath, out var original, out _)) original = source.Path;
            var text = File.ReadAllText(path);
            var parsed = CSharpSyntaxTree.ParseText(text, parseOptions, path: original);
            userTrees.Add(parsed);
        }

        const string globalUsings = """
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Exception = System.Exception;
""";
        var globalUsingTree = CSharpSyntaxTree.ParseText(globalUsings, parseOptions, path: "<ppg-global-usings>");

        var refs = new List<MetadataReference>();
        string? referenceDirectory = null;
        foreach (var reference in job.References)
        {
            if (!PathSafety.TryGetFullPath(reference, out var full, out var reason)) return Error("Invalid reference path: " + reason);
            if (!File.Exists(full)) return Error("Referenced assembly is missing: " + reference);
            var info = new FileInfo(full);
            if (info.Length > 200L * 1024 * 1024) return Error("Referenced assembly is too large: " + reference);
            referenceDirectory ??= Path.GetDirectoryName(full);
            try
            {
                if (Path.GetFileName(full).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
                {
                    // The generated ModAPI override calls the original implementation
                    // through this alias. Mod sources only see the global reference.
                    refs.Add(MetadataReference.CreateFromFile(full, new MetadataReferenceProperties(
                        MetadataImageKind.Assembly,
                        ImmutableArray.Create("PPGOriginal"),
                        embedInteropTypes: false)));
                }
                refs.Add(MetadataReference.CreateFromFile(full));
            }
            catch (Exception ex)
            {
                return Error($"Could not read referenced assembly {Path.GetFileName(full)}: {ex.Message}");
            }
        }

        if (refs.Count == 0) return Error("No assembly references were supplied.");

        // The stock request omits a few engine modules that older mods use
        // directly. Add them from the same game Managed directory; never from
        // the mod directory.
        var referencePaths = new HashSet<string>(job.References.Select(r => Path.GetFullPath(r)), StringComparer.OrdinalIgnoreCase);
        if (referenceDirectory != null)
        {
            foreach (var module in new[]
            {
                "UnityEngine.AssetBundleModule.dll", "UnityEngine.JsonSerializeModule.dll",
                "Unity.Postprocessing.Runtime.dll", "Ceras.dll"
            })
            {
                var candidate = Path.Combine(referenceDirectory, module);
                if (File.Exists(candidate) && referencePaths.Add(candidate)) refs.Add(MetadataReference.CreateFromFile(candidate));
            }
        }

        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            allowUnsafe: false,
            deterministic: true,
            platform: Platform.AnyCpu,
            nullableContextOptions: NullableContextOptions.Disable,
            concurrentBuild: true);

        var assemblyName = string.IsNullOrWhiteSpace(job.AssemblyName) ? "PPGMod" : job.AssemblyName;
        var rawTrees = new List<SyntaxTree>(userTrees) { globalUsingTree };
        var rawCompilation = CSharpCompilation.Create(assemblyName, rawTrees, refs, options);
        var auditedPortableFiles = new HashSet<string>(
            userTrees.Where(PortableHelperTrust.IsCanonical).Select(tree => tree.FilePath), StringComparer.OrdinalIgnoreCase);
        var targetReference = job.References.FirstOrDefault(r => Path.GetFileName(r).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase));
        var targetHash = targetReference == null ? string.Empty : GameApi.AssemblySha256(targetReference);
        var plan = CompatibilityMatcher.Match(rawCompilation, userTrees, hasNativeModification, hasNativeSpawnableModification, targetHash);
        var finalTrees = new List<SyntaxTree>();
        foreach (var userTree in userTrees)
        {
            if (plan.Rules.Count == 0 && !plan.BridgeSites.ContainsKey(userTree))
            {
                finalTrees.Add(userTree);
                continue;
            }
            var compatibilityRoot = new LegacyApiRewriter(plan.Rules, plan.BridgeSites).Visit(userTree.GetRoot());
            finalTrees.Add(userTree.WithRootAndOptions(compatibilityRoot!, userTree.Options));
        }
        finalTrees.Add(globalUsingTree);
        var providerTree = plan.BuildProviderTree(parseOptions);
        if (providerTree != null && plan.Providers.Contains(FacadeCatalog.PortableHelperProvider))
            providerTree = providerTree.WithRootAndOptions(
                new LegacyApiRewriter(plan.Rules).Visit(providerTree.GetRoot()), parseOptions);
        if (providerTree != null) finalTrees.Add(providerTree);
        var compilation = CSharpCompilation.Create(assemblyName, finalTrees, refs, options);
        var bindings = plan.ToBindings();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        List<Diagnostic> errors;
        try
        {
            errors = compilation.GetDiagnostics(cts.Token)
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Take(200)
                .ToList();
        }
        catch (OperationCanceledException)
        {
            return Error("Compilation analysis timed out.");
        }

        if (errors.Count > 0)
        {
            var diagnosticMessage = FormatDiagnostics(errors);
            if (plan.ProviderFailures.Count > 0)
                diagnosticMessage += "\nCompatibility providers unavailable:\n  " + string.Join("\n  ", plan.ProviderFailures);
            return new WorkerResult
            {
                Ok = false,
                Suspicious = false,
                Message = diagnosticMessage
            };
        }

        List<PolicyFinding> findings = new();
        if (job.RejectShadyCode)
        {
            try
            {
                findings = PolicyScanner.Scan(compilation, job.DisplayRoot, cts.Token, auditedPortableFiles);
            }
            catch (OperationCanceledException)
            {
                return Error("Safety analysis timed out.");
            }

            if (findings.Count > 0)
            {
                return new WorkerResult
                {
                    Ok = false,
                    Suspicious = true,
                    Findings = findings,
                    Message = FormatFindings(findings)
                };
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var tmpOut = output + ".tmp";
        try
        {
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
            using (var fs = new FileStream(tmpOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var emit = compilation.Emit(fs);
                if (!emit.Success)
                {
                    var emitErrors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(50).ToList();
                    return new WorkerResult
                    {
                        Ok = false,
                        Suspicious = false,
                        Message = FormatDiagnostics(emitErrors)
                    };
                }
            }

            var check = PeVerifier.Verify(tmpOut, assemblyName, 8L * 1024 * 1024, job.RejectShadyCode);
            if (!check.Ok)
            {
                return new WorkerResult
                {
                    Ok = false,
                    Suspicious = check.Findings.Count > 0,
                    Findings = check.Findings,
                    Message = check.Findings.Count > 0 ? FormatFindings(check.Findings) : check.Error
                };
            }

            File.Move(tmpOut, output, true);
            return new WorkerResult
            {
                Ok = true,
                Suspicious = false,
                OutputSize = check.Size,
                OutputSha256 = check.Sha256,
                AdapterSha256 = plan.AdapterSha256,
                Bindings = bindings
            };
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
            return Error("Failed to emit the assembly: " + ex.Message);
        }
    }

    private static WorkerResult Error(string message) => new() { Ok = false, Suspicious = false, Error = message };

    private static string FormatDiagnostics(IReadOnlyList<Diagnostic> errors)
    {
        var lines = new List<string>();
        foreach (var diagnostic in errors)
        {
            var span = diagnostic.Location.GetLineSpan();
            var file = span.Path;
            if (string.IsNullOrEmpty(file)) file = "source";
            var line = span.StartLinePosition.Line + 1;
            var column = span.StartLinePosition.Character + 1;
            lines.Add($"{file}({line},{column}): {diagnostic.Id}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
            if (lines.Count >= 50) break;
        }

        if (errors.Count > lines.Count)
        {
            lines.Add($"... and {errors.Count - lines.Count} more errors");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatFindings(IReadOnlyList<PolicyFinding> findings)
    {
        var lines = new List<string> { $"Compilation refused: the safety policy rejected {findings.Count} construct(s):" };
        foreach (var finding in findings.Take(30))
        {
            lines.Add(string.IsNullOrEmpty(finding.File)
                ? "  blocked: " + finding.Symbol
                : $"  {finding.File}({finding.Line},{finding.Column}): blocked {finding.Symbol}");
        }

        if (findings.Count > 30) lines.Add($"  ... and {findings.Count - 30} more");
        lines.Add("Review the source. In the native mod list choose Trust, then Continue in the confirmation dialog. The developer console equivalent is allow <mod>.");
        return string.Join(Environment.NewLine, lines);
    }
}
