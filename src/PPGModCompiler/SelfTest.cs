using System;
using System.Diagnostics;
using System.IO;
using PPGModCompiler.Shared;

namespace PPGModCompiler;

internal static class SelfTest
{
    public static int Run()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\');
        var gameRoot = Path.GetFullPath(Path.Combine(baseDir, ".."));
        var failures = 0;

        void Ok(string message) => Console.WriteLine("  [OK]   " + message);
        void Bad(string message)
        {
            failures++;
            Console.WriteLine("  [FAIL] " + message);
        }

        Console.WriteLine("PPGModCompiler self-test");
        Console.WriteLine("  base: " + baseDir);
        Console.WriteLine("  game: " + gameRoot);

        if (!File.Exists(Path.Combine(gameRoot, "People Playground.exe")))
        {
            Bad("People Playground.exe not found (is the compiler in <game>\\ppgModCompiler?)");
        }
        else
        {
            Ok("game executable found");
        }

        var settings = CompilerSettings.Load(Path.Combine(baseDir, "config.json"), out var warning);
        if (!string.IsNullOrEmpty(warning)) Console.WriteLine("  [WARN] " + warning);
        if (!settings.IsLoopbackHost()) Bad("Hostname is not loopback: " + settings.Hostname);
        else Ok($"config OK (127.0.0.1:{settings.Port})");

        if (!Directory.Exists(Path.Combine(gameRoot, "CompiledMods")))
        {
            Bad("CompiledMods directory missing");
        }
        else
        {
            var probe = Path.Combine(gameRoot, "CompiledMods", ".ppgmc-selftest-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(probe, "probe");
                File.Delete(probe);
                Ok("CompiledMods is writable");
            }
            catch (Exception ex)
            {
                Bad("CompiledMods is not writable: " + ex.Message);
            }
        }

        using (var job = WorkerJob.Create(5, 256L * 1024 * 1024, out var jobError))
        {
            if (job == null) Bad("job object unavailable: " + jobError);
            else Ok("job object limits available");
        }

        var worker = Path.Combine(baseDir, "worker", "PPGCompilerWorker.exe");
        if (!File.Exists(worker)) worker = Path.Combine(baseDir, "PPGCompilerWorker.exe");
        if (!File.Exists(worker))
        {
            Bad("worker executable missing");
        }
        else
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = worker,
                    Arguments = "--selftest",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(worker)!
                };
                using var process = Process.Start(psi)!;
                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(true); } catch { }
                    Bad("worker self-test timed out");
                }
                else if (process.ExitCode != 0)
                {
                    Bad("worker self-test failed: " + (stderr + stdout).Trim());
                }
                else
                {
                    Ok("worker self-test passed (Roslyn compiles a probe assembly)");
                }
            }
            catch (Exception ex)
            {
                Bad("could not run worker self-test: " + ex.Message);
            }
        }

        var selfDll = Path.Combine(baseDir, "PPGModCompiler.dll");
        if (File.Exists(selfDll))
        {
            var loads = PeVerifier.FindAssemblyLoadReferences(selfDll);
            if (loads.Count > 0)
            {
                Bad("compiler references Assembly.Load*: " + string.Join(", ", loads));
            }
            else
            {
                Ok("compiler metadata contains no Assembly.Load* references");
            }
        }
        else
        {
            Console.WriteLine("  [WARN] PPGModCompiler.dll not found; skipped assembly-load metadata check");
        }

        if (!IntegrityCheck.Verify(baseDir, out var integrityError))
        {
            Bad("integrity: " + integrityError);
        }
        else
        {
            Ok("integrity manifest verified (or absent)");
        }

        Console.WriteLine(failures == 0 ? "SELF-TEST PASSED" : $"SELF-TEST FAILED ({failures} problem(s))");
        return failures == 0 ? 0 : 1;
    }
}

