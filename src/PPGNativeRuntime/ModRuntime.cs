using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGNativeRuntime
{
    internal sealed class ModRuntime : MonoBehaviour
    {
        private static readonly List<ManagedMod> Mods = new List<ManagedMod>();
        private readonly CompilerClient _compiler = new CompilerClient(GameRoot);
        internal static CompilerClient SharedCompiler => _instance?._compiler;
        private readonly CompilationCache _cache = new CompilationCache(GameRoot);
        private readonly Queue<ManagedMod> _pending = new Queue<ManagedMod>();
        private bool _pumping;
        private readonly Dictionary<ManagedMod, Task<CompileOutcome>> _compiles = new Dictionary<ManagedMod, Task<CompileOutcome>>();
        private bool _attachedInitially;
        private bool _mainsRanForCatalog;
        private static bool _initialLoadComplete;
        private static ModRuntime _instance;
        private RuntimeControlServer _controlServer;
        private RuntimeCommands _commands;
        private RuntimeConsoleOverlay _overlay;
        private DevModWatcher _devWatcher;
        private ModTrustStore _trust;

        internal static IReadOnlyList<ManagedMod> Snapshot => Mods;
        internal static bool Ready { get; private set; }
        internal static string GameRoot => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(ModRuntime).Assembly.Location), "..", ".."));
        internal static string ModsDirectory => Path.Combine(GameRoot, "FacadeMods");
        internal static string DevModsDirectory => Path.Combine(ModsDirectory, "dev");

        internal static void EnsureStarted()
        {
            if (Ready) return;
            Ready = true;
            var host = new GameObject("PPG Native Runtime");
            DontDestroyOnLoad(host);
            host.AddComponent<ModRuntime>();
        }

        private void Awake()
        {
            _instance = this;
            RuntimeLog.Write("game build profile " + GameBuildProfile.Id);
            LogCapabilities();
            _commands = new RuntimeCommands();
            var token = Guid.NewGuid().ToString("N");
            var controlDirectory = Path.Combine(GameRoot, "ppgModCompiler");
            File.WriteAllText(Path.Combine(controlDirectory, "runtime.token"), token);
            _controlServer = new RuntimeControlServer(ReadControlPort(Path.Combine(controlDirectory, "runtime.json")), token, _commands);
            _controlServer.Start();
            _overlay = gameObject.AddComponent<RuntimeConsoleOverlay>();
            _overlay.Initialise(_commands);
            Directory.CreateDirectory(ModsDirectory);
            Directory.CreateDirectory(DevModsDirectory);
            _trust = new ModTrustStore(Path.Combine(ModsDirectory, "trusted-mods.json"));
            RuntimeLog.Write("trust store " + _trust.PathForLog + " (" + _trust.Snapshot.Count + " trusted content fingerprint(s))");
            RuntimeLog.Write("scanning our mod directory " + ModsDirectory + " (game-native Mods is not used)");
            Scan();
            _devWatcher = new DevModWatcher(DevModsDirectory, Mods.Where(m => m.IsDevelopment));
            foreach (var mod in Mods.Where(m => m.Phase != ModPhase.Failed))
            {
                if (!mod.SchemaSupported) continue;
                mod.Phase = ModPhase.Queued;
                _pending.Enqueue(mod);
            }
            RuntimeLog.Write($"queued {_pending.Count} mod(s) for compilation.");
            _pumping = _pending.Count > 0;
        }

        private static void LogCapabilities()
        {
            var apiType = GameReflection.FindType("ModAPI");
            var api = apiType == null ? null : GameReflection.FindField(apiType, new[] { "metaDataIsValid" });
            var catalog = LegacyRegistrationBridge.Probe();
            RuntimeLog.Write("capability modapi.context=" + (api == null ? "missing" : "present") + "; legacy.catalog=" + (catalog ? "ready" : "unavailable") + "; loading-widget=" + (NativeLoadingStatus.Available ? "ready" : "lazy") + "; rejection=" + (CompilerClient.RejectShadyCodeEnabled ? "enabled" : "disabled(temporary)"));
        }

        internal static void RequestEnable(ManagedMod mod)
        {
            if (_instance == null || mod.Phase is not (ModPhase.Disabled or ModPhase.Failed)) return;
            mod.Manifest.Active = true;
            PersistActive(mod);
            if (mod.Phase == ModPhase.Disabled && mod.EntryType != null)
            {
                AttachExisting(mod);
                return;
            }
            if (mod.Phase == ModPhase.Disabled && !CompilerClient.RejectShadyCodeEnabled &&
                _instance._cache.TryUse(mod, _instance._cache.Fingerprint(mod), out var cached, out var cachedAdapter))
            {
                RuntimeLog.Write("cache hit " + mod.Manifest.Name + " on enable -> " + Path.GetFileName(cached) + " adapters=" + ShortFingerprint(cachedAdapter));
                mod.Phase = ModPhase.Loading;
                CompleteCompile(mod, new CompileOutcome(cached, null, true, adapterSha256: cachedAdapter));
                return;
            }
            _instance.Queue(mod);
        }

        private static void AttachExisting(ManagedMod mod)
        {
            try
            {
                using (LegacyActivationContext.Enter(mod))
                {
                    if (typeof(MonoBehaviour).IsAssignableFrom(mod.EntryType))
                    {
                        var host = new GameObject("PPGMod:" + mod.Manifest.Name);
                        DontDestroyOnLoad(host);
                        mod.Instance = host;
                        host.AddComponent(mod.EntryType);
                    }
                }
                mod.Phase = ModPhase.Loaded;
                mod.Message = "Loaded";
                RuntimeLog.Write("re-enabled " + mod.Manifest.Name + " from loaded assembly.");
                ExecuteOnLoad(mod);
            }
            catch (Exception ex)
            {
                if (mod.Instance != null) Destroy(mod.Instance);
                mod.Instance = null;
                mod.Phase = ModPhase.Failed;
                var cause = Unwrap(ex);
                mod.Message = cause.GetType().Name + ": " + cause.Message;
                RuntimeLog.Write("enable failed " + mod.Manifest.Name + ": " + cause.Message);
            }
            NativeModsPanel.RefreshAll();
        }

        internal static void RequestDisable(ManagedMod mod)
        {
            if (_instance == null || mod.Phase == ModPhase.Disabled) return;
            if (mod.OnLoadExecuted) ExecuteOnUnload(mod);
            if (mod.Instance != null) Destroy(mod.Instance);
            mod.Instance = null;
            mod.Manifest.Active = false;
            PersistActive(mod);
            if (mod.Phase != ModPhase.Failed)
            {
                mod.Phase = ModPhase.Disabled;
                mod.Message = "Disabled";
            }
            RuntimeLog.Write("disabled " + mod.Manifest.Name);
            NativeModsPanel.RefreshAll();
        }

        internal static void RequestReload(ManagedMod mod)
        {
            if (_instance == null || mod.Phase is ModPhase.Queued or ModPhase.Compiling or ModPhase.Loading) return;
            if (mod.Manifest.Active)
            {
                mod.PendingReload = true;
                _instance.Queue(mod);
                RuntimeLog.Write("reload requested for " + mod.Manifest.Name);
                return;
            }
            ReleaseLiveGeneration(mod);
            mod.PendingReload = false;
            _instance.Queue(mod);
        }

        internal static bool RequestHotReload(ManagedMod mod)
        {
            if (_instance == null || !mod.Manifest.Active || mod.Phase is ModPhase.Queued or ModPhase.Compiling or ModPhase.Loading) return false;
            mod.PendingReload = true;
            _instance.Queue(mod);
            RuntimeLog.Write("hot reload requested for " + mod.Manifest.Name);
            return true;
        }

        internal static ManagedMod DiscoverDevelopmentMod(string directory)
        {
            if (_instance == null) return null;
            var full = Path.GetFullPath(directory).TrimEnd(new[] { '\\', '/' });
            var devRoot = Path.GetFullPath(DevModsDirectory).TrimEnd(new[] { '\\', '/' }) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(devRoot, StringComparison.OrdinalIgnoreCase)) return null;
            if (Mods.Any(m => string.Equals(Path.GetFullPath(m.Directory.FullName).TrimEnd(new[] { '\\', '/' }), full, StringComparison.OrdinalIgnoreCase))) return null;
            var mod = ReadModDirectory(full, true);
            if (mod == null) return null;
            Mods.Add(mod);
            NativeModsPanel.RefreshAll();
            return mod;
        }

        internal static void QueueDevelopmentMod(ManagedMod mod)
        {
            if (_instance == null || mod == null || !mod.IsDevelopment) return;
            if (mod.Phase == ModPhase.Failed && !mod.SchemaSupported) return;
            _instance.Queue(mod);
            RuntimeLog.Write("queued development mod " + mod.Manifest.Name);
        }

        internal static bool RequestDevelopmentReload(string directory)
        {
            if (_instance == null) return false;
            var full = Path.GetFullPath(directory).TrimEnd(new[] { '\\', '/' });
            var mod = Mods.FirstOrDefault(m => m.IsDevelopment &&
                string.Equals(Path.GetFullPath(m.Directory.FullName).TrimEnd(new[] { '\\', '/' }), full, StringComparison.OrdinalIgnoreCase));
            if (mod == null || mod.Phase is ModPhase.Queued or ModPhase.Compiling or ModPhase.Loading) return false;
            RuntimeLog.Write("dev change detected for " + mod.Manifest.Name);
            if (!RefreshDevelopmentManifest(mod)) return true;
            if (mod.Manifest.Active)
            {
                mod.PendingReload = true;
                _instance.Queue(mod);
                RuntimeLog.Write("dev reload queued for " + mod.Manifest.Name + " (active generation " + mod.Generation + ")");
                return true;
            }
            ReleaseLiveGeneration(mod);
            mod.PendingReload = false;
            _instance.Queue(mod);
            RuntimeLog.Write("dev rebuild queued for inactive " + mod.Manifest.Name);
            return true;
        }

        internal static void RemoveDevelopmentMod(string directory)
        {
            if (_instance == null) return;
            var full = Path.GetFullPath(directory).TrimEnd(new[] { '\\', '/' });
            var mod = Mods.FirstOrDefault(m => m.IsDevelopment &&
                string.Equals(Path.GetFullPath(m.Directory.FullName).TrimEnd(new[] { '\\', '/' }), full, StringComparison.OrdinalIgnoreCase));
            if (mod == null) return;
            mod.Phase = ModPhase.Disabled;
            mod.Manifest.Active = false;
            mod.PendingReload = false;
            ReleaseLiveGeneration(mod);
            Mods.Remove(mod);
            RuntimeLog.Write("dev watcher removed " + mod.Manifest.Name + " from the runtime list");
            NativeModsPanel.RefreshAll();
        }

        private static bool RefreshDevelopmentManifest(ManagedMod mod)
        {
            var fresh = ReadModDirectory(mod.Directory.FullName, true);
            if (fresh == null || !fresh.SchemaSupported)
            {
                mod.Phase = ModPhase.Failed;
                mod.Message = fresh?.Message ?? "mod.json missing";
                RuntimeLog.Write("dev reload rejected for " + mod.Manifest.Name + ": " + mod.Message);
                NativeModsPanel.RefreshAll();
                return false;
            }
            mod.Manifest = fresh.Manifest;
            mod.Schema = fresh.Schema;
            mod.SchemaEvidence = fresh.SchemaEvidence;
            return true;
        }

        private static void ReleaseLiveGeneration(ManagedMod mod)
        {
            var hadGeneration = mod.Instance != null || mod.EntryType != null || mod.OnLoadExecuted || mod.MainExecuted;
            if (!hadGeneration) return;
            if (mod.OnLoadExecuted) ExecuteOnUnload(mod);
            if (mod.Instance != null) Destroy(mod.Instance);
            mod.Instance = null;
            LegacyRegistrationBridge.RemoveOwnedEntries(mod);
            mod.EntryType = null;
            mod.Assembly = null;
            mod.OnLoadExecuted = false;
            mod.MainExecuted = false;
            RuntimeLog.Write("released previous live generation of " + mod.Manifest.Name);
        }

        internal static bool TriggerHotReloadForLastSelected()
        {
            var selected = NativeModsPanel.LastSelected;
            if (selected == null && _instance != null) selected = Snapshot.FirstOrDefault(m => m.Manifest.Active && m.Phase == ModPhase.Loaded);
            return selected != null && RequestHotReload(selected);
        }

        internal static bool IsTrusted(ManagedMod mod)
        {
            if (_instance?._trust == null || mod == null) return false;
            try { return _instance._trust.IsTrusted(mod.Directory.Name, ModTrustStore.Fingerprint(mod)); }
            catch { return false; }
        }

        internal static IReadOnlyList<ModTrustRecord> TrustedRecords => _instance?._trust?.Snapshot ?? Array.Empty<ModTrustRecord>();
        internal static string TrustStorePath => _instance?._trust?.PathForLog;

        /// <summary>Original game flow: the row's Trust button opens a confirmation dialog first.</summary>
        internal static bool RequestTrust(ManagedMod mod)
        {
            if (_instance == null || mod == null || mod.Phase != ModPhase.Suspicious || !CompilerClient.RejectShadyCodeEnabled) return false;
            if (DialogBox.IsAnyDialogboxOpen) return false;
            DialogBoxManager.Dialog(
                "<b>Are you sure?</b>\nThis mod could seriously harm your computer. It could also be fine.\nDo you want to continue? This cannot be undone.",
                new DialogButton("Cancel", true),
                new DialogButton("Continue", true, () => TrustMod(mod)));
            RuntimeLog.Write("trust confirmation opened for " + mod.Manifest.Name);
            return true;
        }

        /// <summary>Persist trust for this exact content, then recompile like the original ForceReload.</summary>
        internal static bool TrustMod(ManagedMod mod)
        {
            if (_instance?._trust == null || mod == null || !CompilerClient.RejectShadyCodeEnabled) return false;
            if (mod.Phase != ModPhase.Suspicious) return false;
            var fingerprint = ModTrustStore.Fingerprint(mod);
            _instance._trust.Remember(mod, fingerprint, mod.ConsentMessage);
            mod.ConsentFingerprint = fingerprint;
            mod.PendingReload = mod.EntryType != null;
            _instance.Queue(mod);
            RuntimeLog.Write("user trusted suspicious mod " + mod.Manifest.Name + " fingerprint=" + ShortFingerprint(fingerprint));
            return true;
        }

        internal static bool ForgetTrust(ManagedMod mod)
        {
            if (_instance?._trust == null || mod == null) return false;
            var forgotten = _instance._trust.Forget(mod);
            if (!forgotten) return false;
            RuntimeLog.Write("forgot remembered trust for " + mod.Manifest.Name);
            NativeModsPanel.RefreshAll();
            return true;
        }

        private static string ShortFingerprint(string value) =>
            string.IsNullOrEmpty(value) ? "<none>" : value.Substring(0, Math.Min(12, value.Length));

        private static int ReadControlPort(string path)
        {
            try
            {
                var value = JObject.Parse(File.ReadAllText(path)).Value<int?>("ControlPort");
                if (value is >= 1024 and <= 65535) return value.Value;
            }
            catch { }
            return 32514;
        }

        private void Queue(ManagedMod mod)
        {
            mod.Phase = ModPhase.Queued;
            mod.Message = "Queued";
            _pending.Enqueue(mod);
            _pumping = true;
            NativeModsPanel.RefreshAll();
        }

        private static void PersistActive(ManagedMod mod)
        {
            try
            {
                var path = Path.Combine(mod.Directory.FullName, "mod.json");
                var json = JObject.Parse(File.ReadAllText(path));
                json["Active"] = mod.Manifest.Active;
                File.WriteAllText(path, json.ToString(Formatting.Indented));
                if (mod.IsDevelopment) _instance?._devWatcher?.MarkSelfWrite(mod.Directory.FullName);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("could not save active state for " + mod.Manifest.Name + ": " + ex.Message);
            }
        }

        private static void Scan()
        {
            Mods.Clear();
            foreach (var directory in Directory.GetDirectories(ModsDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var entry = ReadModDirectory(directory, false);
                if (entry != null) Mods.Add(entry);
            }
            foreach (var directory in Directory.GetDirectories(DevModsDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var entry = ReadModDirectory(directory, true);
                if (entry != null) Mods.Add(entry);
            }
            RuntimeLog.Write($"discovered {Mods.Count} local mod(s).");
        }

        private static ManagedMod ReadModDirectory(string directory, bool isDevelopment)
        {
            var manifestPath = Path.Combine(directory, "mod.json");
            if (!File.Exists(manifestPath)) return null;
            ManagedMod entry;
            try
            {
                var source = JObject.Parse(File.ReadAllText(manifestPath));
                var manifest = source.ToObject<ModManifest>();
                manifest.Name = string.IsNullOrWhiteSpace(manifest.Name) ? Path.GetFileName(directory) : manifest.Name;
                manifest.Author ??= string.Empty;
                manifest.EntryPoint ??= string.Empty;
                manifest.Scripts ??= Array.Empty<string>();
                entry = new ManagedMod { Directory = new DirectoryInfo(directory), Manifest = manifest, IsDevelopment = isDevelopment };
                var classification = ModSchemaClassifier.Classify(source, entry.Directory, manifest);
                entry.Schema = classification.Schema;
                entry.SchemaEvidence = classification.Evidence;
                RuntimeLog.Write("schema " + entry.Directory.Name + (isDevelopment ? " [dev]" : "") + ": " + classification.Schema + " [" + classification.Evidence + "] " + classification.Detail);
                if (!classification.Supported)
                {
                    entry.Phase = ModPhase.Failed;
                    entry.Message = classification.Detail;
                }
            }
            catch (Exception ex)
            {
                entry = new ManagedMod
                {
                    Directory = new DirectoryInfo(directory),
                    Manifest = new ModManifest { Name = Path.GetFileName(directory), Active = false },
                    IsDevelopment = isDevelopment
                };
                entry.Phase = ModPhase.Failed;
                entry.Message = "Invalid mod.json: " + ex.Message;
            }
            return entry;
        }

        private void Update()
        {
            _controlServer?.Pump();
            _devWatcher?.Poll();
            if (Input.GetKeyDown(KeyCode.F10)) _overlay?.Toggle();
            if (Input.GetKeyDown(KeyCode.F11)) TriggerHotReloadForLastSelected();
            if (!_attachedInitially)
            {
                _attachedInitially = true;
                NativeModsPanel.AttachToActivePage();
            }
            RunDeferredMainsIfReady();
            LegacyRegistrationBridge.TryFlush();
            if (!_pumping) return;
            while (_pending.Count > 0 && _compiles.Count < _compiler.MaxParallelCompilations)
            {
                var next = _pending.Dequeue();
                if (next.Phase == ModPhase.Disabled) continue;
                next.Phase = ModPhase.Compiling;
                next.Message = "Compiling";
                NativeModsPanel.RefreshAll();
                RuntimeLog.Write("compiling " + next.Manifest.Name);
                NativeLoadingStatus.Show(next, next.Directory.Name);
                var capture = next;
                var forceCompile = capture.PendingReload;
                _compiles[capture] = Task.Run(() =>
                {
                    var fingerprint = _cache.Fingerprint(capture);
                    var trustFingerprint = ModTrustStore.Fingerprint(capture);
                    var policyEnabled = CompilerClient.RejectShadyCodeEnabled;
                    var trusted = policyEnabled && _trust.IsTrusted(capture.Directory.Name, trustFingerprint);
                    if (!forceCompile && (!policyEnabled || trusted) && _cache.TryUse(capture, fingerprint, out var cached, out var cachedAdapter))
                        return new CompileOutcome(cached, null, true, false, trustFingerprint, cachedAdapter);
                    var path = _compiler.Compile(capture, out var error, null, out var suspicious, out var adapterSha256, trusted);
                    if (!string.IsNullOrEmpty(path)) _cache.Store(capture, fingerprint, path, adapterSha256);
                    return new CompileOutcome(path, error, false, suspicious, trustFingerprint, adapterSha256);
                });
            }
            foreach (var pair in _compiles.ToArray())
            {
                if (!pair.Value.IsCompleted) continue;
                _compiles.Remove(pair.Key);
                var mod = pair.Key;
                var task = pair.Value;
                if (task.IsFaulted)
                {
                    mod.Phase = ModPhase.Failed;
                    mod.Message = task.Exception.GetBaseException().Message;
                    RuntimeLog.Write("compile failed " + mod.Manifest.Name + ": " + FirstLine(mod.Message));
                    NativeModsPanel.RefreshAll();
                    continue;
                }
                var result = task.Result;
            if (result.CacheHit) RuntimeLog.Write("cache hit " + mod.Manifest.Name + " -> " + Path.GetFileName(result.Path) + " adapters=" + ShortFingerprint(result.AdapterSha256));
                CompleteCompile(mod, result);
            }
            if (_pending.Count == 0 && _compiles.Count == 0)
            {
                _pumping = false;
                NativeLoadingStatus.Hide();
                if (!_initialLoadComplete)
                {
                    _initialLoadComplete = true;
                    RunPendingOnLoads("initial load batch complete");
                }
            }
            else NativeLoadingStatus.Refresh();
        }

        private static void CompleteCompile(ManagedMod mod, CompileOutcome outcome)
        {
            if (mod.Phase == ModPhase.Disabled) return;
            if (outcome.Suspicious)
            {
                mod.PendingReload = false;
                mod.ConsentFingerprint = outcome.Fingerprint;
                mod.ConsentMessage = outcome.Error;
                mod.Message = "Suspicious code requires Trust.";
                mod.Manifest.Active = false;
                PersistActive(mod);
                ReleaseLiveGeneration(mod);
                mod.Phase = ModPhase.Suspicious;
                RuntimeLog.Write("suspicious code rejected for " + mod.Manifest.Name + " fingerprint=" + ShortFingerprint(outcome.Fingerprint) + ": " + FirstLine(outcome.Error));
                NativeModsPanel.RefreshAll();
                return;
            }
            if (string.IsNullOrEmpty(outcome.Path))
            {
                mod.Phase = ModPhase.Failed;
                mod.PendingReload = false;
                mod.Message = outcome.Error ?? "Compilation failed.";
                RuntimeLog.Write("compile failed " + mod.Manifest.Name + ": " + FirstLine(mod.Message));
                NativeModsPanel.RefreshAll();
                return;
            }
            var dllPath = outcome.Path;
            if (!string.IsNullOrEmpty(outcome.AdapterSha256))
                RuntimeLog.Write("compiled adapters for " + mod.Manifest.Name + " identity=" + ShortFingerprint(outcome.AdapterSha256));
            mod.ConsentFingerprint = outcome.Fingerprint;
            if (mod.Manifest.Active)
            {
                mod.Phase = ModPhase.Loading;
                mod.Message = "Compiling";
                NativeModsPanel.RefreshAll();
                Load(mod, dllPath);
            }
            else
            {
                mod.Phase = ModPhase.Disabled;
                mod.Message = "Inactive";
                RuntimeLog.Write("compiled " + mod.Manifest.Name + " (inactive)");
            }
            NativeModsPanel.RefreshAll();
        }

        private static void Load(ManagedMod mod, string dllPath)
        {
            GameObject newHost = null;
            try
            {
                if (mod.PendingReload) ReleaseLiveGeneration(mod);
                var assembly = Assembly.Load(File.ReadAllBytes(dllPath));
                var entryType = assembly.GetType(mod.Manifest.EntryPoint, false);
                if (entryType == null) throw new EntryPointNotFoundException("Entry point type not found: " + mod.Manifest.EntryPoint);
                using (var context = LegacyActivationContext.Enter(mod))
                {
                    mod.MainExecuted = false;
                    mod.OnLoadExecuted = false;
                    if (typeof(MonoBehaviour).IsAssignableFrom(entryType))
                    {
                        if (entryType.IsAbstract) throw new InvalidOperationException("Entry point MonoBehaviour is abstract.");
                        newHost = new GameObject("PPGMod:" + mod.Manifest.Name);
                        DontDestroyOnLoad(newHost);
                        newHost.AddComponent(entryType);
                    }
                    LegacyRegistrationBridge.Consume(mod, context.ActiveMetadata);
                }
                mod.Instance = newHost;
                mod.Assembly = assembly;
                mod.EntryType = entryType;
                if (mod.PendingReload)
                {
                    mod.PendingReload = false;
                    mod.Generation++;
                    RuntimeLog.Write("hot reload generation " + mod.Generation + " active for " + mod.Manifest.Name);
                    NativeSelectionMenu.RebuildAfterReload(mod);
                }
                mod.Phase = ModPhase.Loaded;
            mod.Message = "Loaded";
                RuntimeLog.Write("loaded " + mod.Manifest.Name + " from " + Path.GetFileName(dllPath));
                if (_initialLoadComplete)
                {
                    ExecuteOnLoad(mod);
                    if (CatalogBehaviour.Main != null) ExecuteMain(mod);
                }
            }
            catch (Exception ex)
            {
                if (newHost != null) Destroy(newHost);
                mod.Phase = ModPhase.Failed;
                mod.PendingReload = false;
                var cause = Unwrap(ex);
                mod.Message = cause.GetType().Name + ": " + cause.Message;
                RuntimeLog.Write("load failed " + mod.Manifest.Name + ": " + FirstLine(mod.Message));
                RuntimeLog.Write(cause.ToString());
            }
        }

        internal static void OnNativeCatalogPopulated()
        {
            if (_instance == null) return;
            if (!_initialLoadComplete)
            {
                _instance._mainsRanForCatalog = false;
                RuntimeLog.Write("native catalog populated while mods are still loading; deferring Main hooks.");
                return;
            }
            _instance._mainsRanForCatalog = true;
            LegacyRegistrationBridge.BeginCatalogPass();
            RuntimeLog.Write("native catalog populated; running legacy Main hooks.");
            foreach (var mod in Mods.Where(m => m.Phase == ModPhase.Loaded && m.EntryType != null && m.Manifest.Active).ToArray())
            {
                mod.MainExecuted = false;
                ExecuteMain(mod);
            }
        }

        private static void RunDeferredMainsIfReady()
        {
            if (_instance == null || _instance._mainsRanForCatalog || CatalogBehaviour.Main == null) return;
            OnNativeCatalogPopulated();
        }

        private static void RunPendingOnLoads(string trigger)
        {
            RuntimeLog.Write("running pending legacy OnLoad hooks: " + trigger);
            foreach (var mod in Mods.Where(m => m.Phase == ModPhase.Loaded && m.EntryType != null && m.Manifest.Active).ToArray())
                ExecuteOnLoad(mod);
        }

        private static void ExecuteOnLoad(ManagedMod mod)
        {
            if (mod.OnLoadExecuted || mod.EntryType == null) return;
            try
            {
                using (LegacyActivationContext.Enter(mod)) ObserveAsyncResult(InvokeStatic(mod.EntryType, "OnLoad"), "OnLoad", mod);
                mod.OnLoadExecuted = true;
                RuntimeLog.Write("ran legacy OnLoad for " + mod.Manifest.Name);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("legacy OnLoad failed for " + mod.Manifest.Name + ": " + Unwrap(ex));
            }
        }

        private static void ExecuteMain(ManagedMod mod)
        {
            if (mod.EntryType == null) return;
            try
            {
                using (LegacyActivationContext.Enter(mod)) ObserveAsyncResult(InvokeStatic(mod.EntryType, "Main"), "Main", mod);
                mod.MainExecuted = true;
                RuntimeLog.Write("ran legacy Main for " + mod.Manifest.Name);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("legacy Main failed for " + mod.Manifest.Name + ": " + Unwrap(ex));
            }
        }

        private static void ExecuteOnUnload(ManagedMod mod)
        {
            if (mod.EntryType == null) return;
            try
            {
                using (LegacyActivationContext.Enter(mod)) ObserveAsyncResult(InvokeStatic(mod.EntryType, "OnUnload"), "OnUnload", mod);
                mod.OnLoadExecuted = false;
                mod.MainExecuted = false;
                RuntimeLog.Write("ran legacy OnUnload for " + mod.Manifest.Name);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("legacy OnUnload failed for " + mod.Manifest.Name + ": " + Unwrap(ex));
            }
        }

        private static object InvokeStatic(Type type, string methodName)
        {
            var method = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (method == null) return null;
            try { return method.Invoke(null, null); }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
        }

        private static void ObserveAsyncResult(object outcome, string phase, ManagedMod mod)
        {
            if (outcome is not Task task || task.IsCompletedSuccessfully) return;
            if (task.IsFaulted)
            {
                RuntimeLog.Write("legacy " + phase + " failed for " + mod.Manifest.Name + ": " + Unwrap(task.Exception));
                return;
            }
            task.ContinueWith(t => RuntimeLog.Write("legacy " + phase + " failed for " + mod.Manifest.Name + ": " + Unwrap(t.Exception)),
                System.Threading.CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private static Exception Unwrap(Exception ex)
        {
            while ((ex is TargetInvocationException || ex is TypeInitializationException || ex is AggregateException) && ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }

        private static string FirstLine(string text)
        {
            var value = (text ?? string.Empty).Replace("\r", string.Empty);
            var end = value.IndexOf('\n');
            return end < 0 ? value : value.Substring(0, end);
        }
    }

    internal readonly struct CompileOutcome
    {
        public readonly string Path;
        public readonly string Error;
        public readonly bool CacheHit;
        public readonly bool Suspicious;
        public readonly string Fingerprint;
        public readonly string AdapterSha256;
        public CompileOutcome(string path, string error, bool cacheHit = false, bool suspicious = false, string fingerprint = null, string adapterSha256 = null)
        {
            Path = path; Error = error; CacheHit = cacheHit; Suspicious = suspicious; Fingerprint = fingerprint; AdapterSha256 = adapterSha256;
        }
    }
}
