using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using PPGModCompiler.Shared;

namespace PPGModCompiler;

internal sealed class WorkerOutcome
{
    public bool Ok { get; init; }
    public string? Message { get; init; }
    public string? Error { get; init; }
    public bool Suspicious { get; init; }
    public List<PolicyFinding> Findings { get; init; } = new();
    public List<ApiBinding> Bindings { get; init; } = new();
    public string? Sha256 { get; init; }
    public string? AdapterSha256 { get; init; }
    public long Size { get; init; }
}

internal sealed class WorkerRunner
{
    private readonly CompilerSettings _settings;
    private readonly CompilerLogger _log;
    private readonly string _gameRoot;
    private readonly string _workerPath;
    private readonly string _workRoot;

    public WorkerRunner(CompilerSettings settings, CompilerLogger log, string gameRoot)
    {
        _settings = settings;
        _log = log;
        _gameRoot = gameRoot;
        var baseDir = AppContext.BaseDirectory;
        _workerPath = Path.Combine(baseDir, "worker", "PPGCompilerWorker.exe");
        if (!File.Exists(_workerPath)) _workerPath = Path.Combine(baseDir, "PPGCompilerWorker.exe");

        _workRoot = Path.Combine(AppContext.BaseDirectory, "work");
        Directory.CreateDirectory(_workRoot);
    }

    public string WorkerPath => _workerPath;

    public WorkerOutcome Run(ValidatedRequest request)
    {
        var started = Stopwatch.StartNew();
        var jobDir = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
        string? output = null;

        try
        {
            if (!File.Exists(_workerPath))
            {
                return Fail("Compiler worker is missing: " + _workerPath);
            }

            var sourceDir = Path.Combine(jobDir, "src");
            var outputDir = Path.Combine(jobDir, "out");
            Directory.CreateDirectory(sourceDir);
            Directory.CreateDirectory(outputDir);

            var jobSources = new List<JobSource>();
            for (var i = 0; i < request.Sources.Count; i++)
            {
                var source = request.Sources[i];
                var fileName = $"s{i:000}.cs";
                var target = Path.Combine(sourceDir, fileName);
                File.WriteAllText(target, source.Text, new UTF8Encoding(false));
                jobSources.Add(new JobSource { Path = target, OriginalPath = source.OriginalPath });
            }

            output = Path.Combine(outputDir, "mod.dll");
            var resultPath = Path.Combine(jobDir, "result.json");
            var jobPath = Path.Combine(jobDir, "job.json");

            var job = new CompileJob
            {
                OutputPath = output,
                ResultPath = resultPath,
                AssemblyName = request.AssemblyName,
                DisplayRoot = _gameRoot,
                RejectShadyCode = request.RejectShadyCode,
                Sources = jobSources,
                References = request.References
            };

            File.WriteAllText(jobPath, JsonSerializer.Serialize(job, Json.Options), new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = _workerPath,
                Arguments = "--job \"" + jobPath + "\"",
                WorkingDirectory = jobDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            SanitizeEnvironment(psi, jobDir);

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            using var jobObject = WorkerJob.Create(_settings.MaxCompilationSeconds, 1536L * 1024 * 1024, out var jobError);
            if (jobObject == null) _log.Warn("job object unavailable: " + jobError);

            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) => Append(stdout, e.Data);
            process.ErrorDataReceived += (_, e) => Append(stderr, e.Data);

            process.Start();
            string? assignError = null;
            jobObject?.Assign(process, out assignError);
            if (assignError != null) _log.Warn("could not assign worker to job: " + assignError);

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var timeoutMs = _settings.MaxCompilationSeconds * 1000;
            if (!process.WaitForExit(timeoutMs))
            {
                try { jobObject?.Terminate(); } catch { }
                try { process.Kill(entireProcessTree: true); } catch { }
                try { process.WaitForExit(3000); } catch { }
                return Fail("Compilation timed out after " + _settings.MaxCompilationSeconds + " seconds.");
            }

            process.WaitForExit();

            if (!File.Exists(resultPath))
            {
                var detail = Tail(stderr, 800);
                if (string.IsNullOrWhiteSpace(detail)) detail = Tail(stdout, 800);
                return Fail("Compiler process exited abnormally (exit " + process.ExitCode + ")" +
                            (string.IsNullOrWhiteSpace(detail) ? string.Empty : ": " + detail));
            }

            WorkerResult? result;
            try
            {
                var info = new FileInfo(resultPath);
                if (info.Length > 2 * 1024 * 1024) return Fail("Compilation result file is invalid or too large.");
                result = JsonSerializer.Deserialize<WorkerResult>(File.ReadAllText(resultPath), Json.Options);
            }
            catch (Exception ex)
            {
                return Fail("Could not read compilation result: " + ex.Message);
            }

            if (result == null) return Fail("Compilation result was empty.");

            if (!result.Ok)
            {
                return new WorkerOutcome
                {
                    Ok = false,
                    Suspicious = result.Suspicious,
                    Message = result.Message,
                    Error = result.Error,
                    Findings = result.Findings ?? new List<PolicyFinding>()
                };
            }

            if (output == null || !File.Exists(output))
            {
                return Fail("The compiler did not produce an assembly.");
            }

            var check = PeVerifier.Verify(output, request.AssemblyName, _settings.MaxOutputBytes, request.RejectShadyCode);
            if (!check.Ok)
            {
                return new WorkerOutcome
                {
                    Ok = false,
                    Suspicious = check.Findings.Count > 0,
                    Findings = check.Findings,
                    Message = check.Findings.Count > 0 ? FormatFindings(check.Findings) : null,
                    Error = check.Error
                };
            }

            if (!string.IsNullOrEmpty(result.OutputSha256) &&
                !string.Equals(result.OutputSha256, check.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return Fail("Output hash mismatch; the output was rejected.");
            }

            if (check.Size > _settings.MaxOutputBytes)
            {
                return Fail("Output assembly exceeds the size limit.");
            }

            // Copy next to the destination and rename atomically inside CompiledMods.
            var destination = request.OutputPath;
            var destDir = Path.GetDirectoryName(destination)!;
            if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);

            var staging = Path.Combine(destDir, "." + Guid.NewGuid().ToString("N") + ".ppgmc.tmp");
            try
            {
                File.Copy(output, staging, true);
                if (File.Exists(destination))
                {
                    var attributes = File.GetAttributes(destination);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) return Fail("Target file is a reparse point.");
                    File.Delete(destination);
                }

                File.Move(staging, destination);
            }
            finally
            {
                try { if (File.Exists(staging)) File.Delete(staging); } catch { }
            }

            _log.Info($"compiled {Path.GetFileName(destination)} ({check.Size} bytes, sha256 {check.Sha256.Substring(0, 16)}...) in {started.ElapsedMilliseconds} ms");
            return new WorkerOutcome
            {
                Ok = true,
                Sha256 = check.Sha256,
                Size = check.Size,
                AdapterSha256 = result.AdapterSha256,
                Bindings = result.Bindings ?? new List<ApiBinding>()
            };
        }
        catch (Exception ex)
        {
            return Fail("Compilation failed: " + ex.Message);
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("PPGMC_KEEP_WORK") != "1")
            {
                try { if (Directory.Exists(jobDir)) Directory.Delete(jobDir, true); } catch { }
            }
        }
    }

    private static void SanitizeEnvironment(ProcessStartInfo psi, string jobDir)
    {
        psi.Environment.Clear();
        psi.Environment["TEMP"] = jobDir;
        psi.Environment["TMP"] = jobDir;
        psi.Environment["PATH"] = @"C:\Windows\System32";
        psi.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        psi.Environment["windir"] = Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";

        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (string.IsNullOrEmpty(dotnetRoot))
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var candidate = Path.Combine(programFiles, "dotnet");
            if (Directory.Exists(candidate)) dotnetRoot = candidate;
        }

        if (!string.IsNullOrEmpty(dotnetRoot)) psi.Environment["DOTNET_ROOT"] = dotnetRoot;
    }

    private static void Append(StringBuilder builder, string? line)
    {
        if (line == null) return;
        lock (builder)
        {
            if (builder.Length < 4000) builder.AppendLine(line);
        }
    }

    private static string Tail(StringBuilder builder, int max)
    {
        lock (builder)
        {
            var text = builder.ToString().Trim();
            return text.Length <= max ? text : text.Substring(text.Length - max);
        }
    }

    private WorkerOutcome Fail(string message) => new() { Ok = false, Error = message };

    private static string FormatFindings(IReadOnlyList<PolicyFinding> findings)
    {
        var lines = new List<string> { $"Compilation refused: the safety policy rejected {findings.Count} construct(s):" };
        foreach (var finding in findings)
        {
            if (lines.Count > 30) break;
            lines.Add("  " + finding.Symbol);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
