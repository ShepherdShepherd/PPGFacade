using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ModModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WatsonTcp;

namespace PPGNativeRuntime
{
    internal sealed class CompilerClient
    {
        internal static readonly string[] ReferenceNames =
        {
            "netstandard.dll", "mscorlib.dll", "UnityEngine.ParticleSystemModule.dll", "UnityEngine.AudioModule.dll",
            "UnityEngine.InputLegacyModule.dll", "UnityEngine.CoreModule.dll", "UnityEngine.TextRenderingModule.dll",
            "Unity.TextMeshPro.dll", "UnityEngine.UI.dll", "UnityEngine.VideoModule.dll", "UnityEngine.UIModule.dll",
            "UnityEngine.Physics2DModule.dll", "Newtonsoft.Json.dll", "UnityEngine.PhysicsModule.dll", "Assembly-CSharp.dll",
            "UnityEngine.SpriteMaskModule.dll", "UnityEngine.AnimationModule.dll", "System.Core.dll", "System.dll"
        };

        private readonly string _gameRoot;
        private readonly string _compilerDirectory;
        private readonly string _compilerExe;
        private readonly string _managedDirectory;
        private readonly int _port;
        private readonly bool _rejectShadyCode;
        internal static bool RejectShadyCodeEnabled { get; private set; }
        internal int MaxParallelCompilations { get; }
        private readonly object _serviceGate = new object();
        private Process _service;

        public CompilerClient(string gameRoot)
        {
            _gameRoot = gameRoot;
            _compilerDirectory = Path.Combine(gameRoot, "ppgModCompiler");
            _compilerExe = Path.Combine(_compilerDirectory, "PPGModCompiler.exe");
            _managedDirectory = Path.Combine(gameRoot, "People Playground_Data", "Managed");
            _port = ReadPort(Path.Combine(_compilerDirectory, "config.json"));
            _rejectShadyCode = ReadRejectShadyCode(Path.Combine(_compilerDirectory, "runtime.json"));
            RejectShadyCodeEnabled = _rejectShadyCode;
            MaxParallelCompilations = ReadMaxParallel(Path.Combine(_compilerDirectory, "runtime.json"));
        }

        public string Compile(ManagedMod mod, out string error, IEnumerable<string> extraReferences = null) =>
            Compile(mod, out error, extraReferences, out _, false);

        public string Compile(ManagedMod mod, out string error, IEnumerable<string> extraReferences, out bool suspicious, bool policyApproved)
            => Compile(mod, out error, extraReferences, out suspicious, out _, policyApproved);

        public string Compile(ManagedMod mod, out string error, IEnumerable<string> extraReferences, out bool suspicious, out string adapterSha256, bool policyApproved)
        {
            suspicious = false;
            adapterSha256 = null;
            try
            {
                EnsureService();
                var request = BuildRequest(mod, extraReferences, policyApproved);
                var reply = Send(request, 35000);
                if (reply.State != CompilationState.Success)
                {
                    error = string.IsNullOrWhiteSpace(reply.Message) ? "Compilation failed." : reply.Message;
                    suspicious = reply.Suspicious;
                    return null;
                }
                if (!File.Exists(request.OutputFileName)) { error = "Compiler reported success but produced no DLL."; return null; }
                const string identityPrefix = "adapter-sha256:";
                if (string.IsNullOrEmpty(reply.Message) || !reply.Message.StartsWith(identityPrefix, StringComparison.Ordinal) ||
                    reply.Message.Length != identityPrefix.Length + 64)
                {
                    error = "Compiler reported success without a valid adapter identity.";
                    return null;
                }
                adapterSha256 = reply.Message.Substring(identityPrefix.Length);
                error = null;
                return request.OutputFileName;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        private ModCompileInstructions BuildRequest(ManagedMod mod, IEnumerable<string> extraReferences, bool policyApproved)
        {
            var meta = mod.Manifest;
            var scripts = (meta.Scripts ?? Array.Empty<string>())
                .Select(s => Path.GetFullPath(Path.Combine(mod.Directory.FullName, s)))
                .ToArray();
            var identity = string.IsNullOrWhiteSpace(meta.CreatorUGCIdentity) ? "local" : meta.CreatorUGCIdentity;
            var unique = Regex.Replace((meta.Author ?? "") + "-" + (meta.Name ?? mod.Directory.Name) + "-" + identity, "[^a-zA-Z0-9 -]", "") + "-" + DirectoryTag(mod.Directory.FullName);
            var output = Path.GetFullPath(Path.Combine(_gameRoot, "CompiledMods", unique + ".dll"));
            return new ModCompileInstructions
            {
                ID = scripts.Aggregate(17, (current, path) => unchecked(current * 31 + path.GetHashCode())),
                OutputFileName = output,
                Paths = scripts,
                AssemblyReferenceLocations = ReferenceNames.Select(n => Path.Combine(_managedDirectory, n))
                .Concat(extraReferences ?? Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)
#if !LEGACY127
                .Concat(new[] { Path.Combine(_compilerDirectory, "runtime", "PPGFacade.UIExtensions.dll") })
#endif
                .Concat(new[] { Path.Combine(_compilerDirectory, "runtime", "PPGNativeRuntime.dll") }).ToArray(),
                MainClass = meta.EntryPoint,
                Directory = mod.Directory.FullName,
                RejectShadyCode = _rejectShadyCode && !policyApproved,
                FromWorkshop = false,
                AssemblyName = null
            };
        }

        private CompilerReply Send(ModCompileInstructions instructions, int timeoutMs)
        {
            var replies = new Dictionary<int, CompilerReply>();
            var gate = new object();
            using (var done = new ManualResetEventSlim(false))
            {
                var client = new WatsonTcpClient("127.0.0.1", _port);
                try
                {
                    client.Callbacks.SyncRequestReceived = request => new SyncResponse(request, "snapt");
                    client.Events.MessageReceived += (sender, args) =>
                    {
                        try
                        {
                            var reply = JsonConvert.DeserializeObject<CompilerReply>(Encoding.UTF8.GetString(args.Data));
                            lock (gate) { replies[reply.ID] = reply; done.Set(); }
                        }
                        catch { }
                    };
                    client.Connect();
                    client.SendAndWait(1500, "hoe is het nou deel 1");
                    client.Send(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(instructions)));
                    if (!done.Wait(timeoutMs)) throw new TimeoutException("Compiler protocol timed out after " + timeoutMs + " ms.");
                    lock (gate) return replies[instructions.ID];
                }
                finally
                {
                    try { client.Disconnect(); } catch { }
                }
            }
        }

        private void EnsureService()
        {
            lock (_serviceGate)
            {
                if (!File.Exists(_compilerExe)) throw new FileNotFoundException("Installed compiler executable is missing.", _compilerExe);
                if (_service != null)
                {
                    try { if (!_service.HasExited) return; } catch { }
                }
                _service = Process.Start(new ProcessStartInfo
                {
                    FileName = _compilerExe,
                    Arguments = Process.GetCurrentProcess().Id.ToString(),
                    WorkingDirectory = _compilerDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                Thread.Sleep(900);
            }
        }

        private static int ReadPort(string path)
        {
            try
            {
                var value = JObject.Parse(File.ReadAllText(path)).Value<int?>("Port");
                if (value is >= 1 and <= 65535) return value.Value;
            }
            catch { }
            return 32513;
        }

        private static string DirectoryTag(string path)
        {
            uint hash = 2166136261;
            foreach (var value in path.ToUpperInvariant())
            {
                hash ^= value;
                hash *= 16777619;
            }
            return hash.ToString("x8");
        }

        private static bool ReadRejectShadyCode(string path)
        {
            try
            {
                var value = JObject.Parse(File.ReadAllText(path)).Value<bool?>("RejectShadyCode");
                if (value.HasValue) return value.Value;
            }
            catch { }
            return true;
        }

        private static int ReadMaxParallel(string path)
        {
            try
            {
                var value = JObject.Parse(File.ReadAllText(path)).Value<int?>("MaxParallelCompilations");
                if (value.HasValue) return Math.Max(1, Math.Min(8, value.Value));
            }
            catch { }
            return 4;
        }

        internal static bool TryPersistRejectShadyCode(bool enabled)
        {
            var path = Path.Combine(ModRuntime.GameRoot, "ppgModCompiler", "runtime.json");
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var settings = File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : new JObject();
                settings["RejectShadyCode"] = enabled;
                File.WriteAllText(temporary, settings.ToString(Formatting.Indented), new UTF8Encoding(false));
                File.Copy(temporary, path, true);
                RuntimeLog.Write("settings UI saved RejectShadyCode=" + (enabled ? "true" : "false") + " (applies after restart)");
                return true;
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("settings UI failed to persist RejectShadyCode: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            }
        }

        internal static bool ReadConfiguredRejectShadyCode() =>
            ReadRejectShadyCode(Path.Combine(ModRuntime.GameRoot, "ppgModCompiler", "runtime.json"));
    }
}
