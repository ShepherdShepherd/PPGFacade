using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;

#pragma warning disable CS0612, CS0618

namespace PPGNativeRuntime
{
    /// <summary>Stable entry points emitted into legacy mod wrappers.</summary>
public static class CompatRuntimeApi
    {
        private static readonly Dictionary<ManagedMod, List<string>> OwnedLiquids = new Dictionary<ManagedMod, List<string>>();
        private sealed class OwnedTool { internal ToolLibrary.Tool Value; internal Type Type; internal bool Power; }
        private static readonly Dictionary<ManagedMod, List<OwnedTool>> OwnedTools = new Dictionary<ManagedMod, List<OwnedTool>>();

        public static Task<(ModCompilationResult result, ModScript script)> CompileMod(BackgroundItemLoader loader, ModMetaData mod)
        {
            try
            {
                if (mod == null) return Task.FromResult<(ModCompilationResult, ModScript)>((new ModCompilationResult(false, "Mod not installed", false), null));
                var manifest = new ModManifest
                {
                    Name = mod.Name, Author = mod.Author, Description = mod.Description,
                    ModVersion = mod.ModVersion, GameVersion = mod.GameVersion, EntryPoint = mod.EntryPoint,
                    Scripts = mod.Scripts ?? Array.Empty<string>(), Tags = mod.Tags ?? Array.Empty<string>(),
                    Active = true, ThumbnailPath = mod.ThumbnailPath,
                    CreatorUGCIdentity = mod.CreatorUGCIdentity, UGCIdentity = mod.UGCIdentity
                };
                var managed = new ManagedMod { Directory = new DirectoryInfo(mod.MetaLocation), Manifest = manifest };
                var path = ModRuntime.SharedCompiler.Compile(managed, out var error, NativeAssemblyLocations());
                if (string.IsNullOrEmpty(path))
                {
                    RuntimeLog.Write("legacy CompileMod compatibility failed for " + mod.Name + ": " + (error ?? "Compilation failed."));
                    return Task.FromResult<(ModCompilationResult, ModScript)>((new ModCompilationResult(false, error ?? "Compilation failed.", false), null));
                }
                var script = new ModScript
                {
                    RelativePath = mod.MetaPath,
                    AbsoluteScriptPaths = (mod.Scripts ?? Array.Empty<string>())
                        .Select(s => Path.GetFullPath(Path.Combine(mod.MetaLocation, s))).ToArray(),
                    AssemblyData = File.ReadAllBytes(path)
                };
                RuntimeLog.Write("legacy CompileMod compatibility compiled " + mod.Name + " -> " + Path.GetFileName(path));
                return Task.FromResult<(ModCompilationResult, ModScript)>((new ModCompilationResult(true, null, false), script));
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("legacy CompileMod compatibility failed for " + (mod?.Name ?? "<null>") + ": " + ex.Message);
                return Task.FromResult<(ModCompilationResult, ModScript)>((new ModCompilationResult(false, ex.Message, false), null));
            }
        }

        private static string[] NativeAssemblyLocations()
        {
            try
            {
                var loader = GameReflection.FindType("ModLoader");
                var field = loader?.GetField("assemblyLocations", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                return field?.GetValue(null) as string[] ?? Array.Empty<string>();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("legacy CompileMod could not read runtime-added assembly references: " + ex.Message);
                return Array.Empty<string>();
            }
        }

        public static void ProcessModCompilationResult(BackgroundItemLoader loader, (ModCompilationResult result, ModScript script) tuple, ModMetaData mod)
        {
            if (!tuple.result.Success || tuple.script == null) return;
            if (tuple.script.LoadedAssembly == null && tuple.script.AssemblyData != null)
            {
                tuple.script.LoadedAssembly = Assembly.Load(tuple.script.AssemblyData);
                tuple.script.AssemblyData = null;
            }
            RuntimeLog.Write("legacy ProcessModCompilationResult compatibility loaded " + (mod?.Name ?? "<null>") + " assembly=" + tuple.script.LoadedAssembly?.FullName);
        }

        public static void RegisterModification(
#if LEGACY127
            Modification
#else
            SpawnableModification
#endif
            modification)
        {
            if (modification == null) throw new ArgumentNullException(nameof(modification));
            var owner = LegacyActivationContext.Current ?? throw new InvalidOperationException("Modification registration requires an active legacy compatibility context.");
            LegacyRegistrationBridge.AddModification(owner, modification);
        }

        public static void RegisterModificationCompat(
#if LEGACY127
            Modification
#else
            SpawnableModification
#endif
            modification) => RegisterModification(modification);

#if !LEGACY127
        /// <summary>
        /// Accepts the standalone legacy Modification facade. Native SpawnableModification
        /// stays accepted directly; legacy fields are copied explicitly at registration.
        /// </summary>
        public static void RegisterModificationCompat(object legacyModification)
        {
            if (legacyModification is SpawnableModification native)
            {
                RegisterModification(native);
                return;
            }
            if (legacyModification == null) throw new ArgumentNullException(nameof(legacyModification));
            var adapted = new SpawnableModification();
            var type = legacyModification.GetType();
            CopyField<SpawnableAsset>("OriginalItem");
            CopyField<string>("NameOverride");
            CopyField<string>("DescriptionOverride");
            CopyField<string>("NameToOrderByOverride");
            CopyField<Category>("CategoryOverride");
            CopyField<UnityEngine.Sprite>("ThumbnailOverride");
            CopyField<InstantiateOverride>("InstantiateOverride");
            CopyField<Action<GameObject>>("BeforeSpawn");
            CopyField<Action<GameObject>>("AfterSpawn");
            RuntimeLog.Write("adapted legacy Modification facade for registration");
            RegisterModification(adapted);

            void CopyField<T>(string name)
            {
                var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (field == null) throw new MissingFieldException(type.FullName, name);
                var value = field.GetValue(legacyModification);
                var target = typeof(SpawnableModification).GetField(name, BindingFlags.Public | BindingFlags.Instance);
                if (target == null) throw new MissingFieldException(typeof(SpawnableModification).FullName, name);
                target.SetValue(adapted, value is T typed ? typed : (T)value);
            }
        }
#endif

        public static void RegisterLiquidCompat(string id, Liquid liquidInstance) => RegisterLiquid(id, liquidInstance);

        public static void RegisterBackground(Type type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            var owner = LegacyActivationContext.Current ?? throw new InvalidOperationException("Background registration requires an active legacy compatibility context.");
            LegacyRegistrationBridge.AddBackground(owner, type);
        }

        public static void RegisterBackgroundCompat<T>() where T : MonoBehaviour => RegisterBackground(typeof(T));
        public static void RegisterToolCompat<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour =>
            RegisterToolCore(typeof(T), name, description, icon, parent, false);
        public static void RegisterPowerCompat<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour =>
            RegisterToolCore(typeof(T), name, description, icon, parent, true);

        public static void RegisterLiquid(string id, Liquid liquidInstance)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Liquid id is required.", nameof(id));
            if (liquidInstance == null) throw new ArgumentNullException(nameof(liquidInstance));
            var owner = LegacyActivationContext.Current ?? throw new InvalidOperationException("Liquid registration requires an active legacy compatibility context.");
            if (Liquid.HasID(id))
            {
                // Match the original API's diagnostic without replacing another mod's liquid.
                Liquid.Register(id, liquidInstance);
                return;
            }
            Liquid.Register(id, liquidInstance);
            if (!OwnedLiquids.TryGetValue(owner, out var ids)) OwnedLiquids[owner] = ids = new List<string>();
            ids.Add(id);
            RuntimeLog.Write("registered own liquid " + id + " for " + owner.Manifest.Name);
        }

        public static void RegisterTool<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour =>
            RegisterToolCore<T>(name, description, icon, parent, false);

        public static void RegisterPower<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour =>
            RegisterToolCore<T>(name, description, icon, parent, true);

        private static void RegisterToolCore<T>(string name, string description, Sprite icon, string parent, bool power) where T : ToolBehaviour
            => RegisterToolCore(typeof(T), name, description, icon, parent, power);

        internal static void RegisterToolCore(Type type, string name, string description, Sprite icon, string parent, bool power)
        {
            var library = ToolLibrary.Instance;
            if (library == null)
            {
                Debug.LogError("You can't register custom tools/powers before a map is loaded");
                RuntimeLog.Write("tool/power registration deferred failure for unloaded map: " + type.Name);
                return;
            }
            var collection = power ? library.Powers : library.Tools;
            var entry = new ToolLibrary.Tool(name, description, icon, type.Name, parent);
            collection.Add(entry);
            ToolLibrary.ModdedTypes.Add(type);
            var owner = LegacyActivationContext.Current;
            if (owner != null)
            {
                if (!OwnedTools.TryGetValue(owner, out var entries)) OwnedTools[owner] = entries = new List<OwnedTool>();
                entries.Add(new OwnedTool { Value = entry, Type = type, Power = power });
            }
            library.BroadcastCollectionChange();
            RuntimeLog.Write("registered own " + (power ? "power " : "tool ") + type.Name);
        }

        public static void SubscribeEvent(string eventName, Delegate handler) => CompatEventRegistry.Subscribe(eventName, handler);

        public static void UnsubscribeEvent(string eventName, Delegate handler) => CompatEventRegistry.Unsubscribe(eventName, handler);

        internal static void ReleaseOwner(ManagedMod owner)
        {
            CompatEventRegistry.ReleaseOwner(owner);
            if (OwnedTools.TryGetValue(owner, out var tools))
            {
                OwnedTools.Remove(owner);
                var library = ToolLibrary.Instance;
                if (library != null)
                {
                    foreach (var entry in tools)
                    {
                        var collection = entry.Power ? library.Powers : library.Tools;
                        var removed = collection.Remove(entry.Value);
                        if (removed && !HasTrackedType(entry.Type)) ToolLibrary.ModdedTypes.Remove(entry.Type);
                    }
                    library.BroadcastCollectionChange();
                }
                RuntimeLog.Write("released " + tools.Count + " owned tool/power registration(s) for " + owner.Manifest.Name);
            }
            if (!OwnedLiquids.TryGetValue(owner, out var ids)) return;
            OwnedLiquids.Remove(owner);
            var registryField = typeof(Liquid).GetField("Registry", BindingFlags.Static | BindingFlags.NonPublic);
            var setField = typeof(Liquid).GetField("LiquidSet", BindingFlags.Static | BindingFlags.NonPublic);
            var registry = registryField?.GetValue(null) as IDictionary;
            var setObject = setField?.GetValue(null);
            var removeFromSet = setObject?.GetType().GetMethod("Remove", new[] { typeof(Liquid) });
            foreach (var id in ids)
            {
                if (registry == null || !registry.Contains(id)) continue;
                var instance = registry[id];
                registry.Remove(id);
                if (instance is Liquid liquid && removeFromSet != null) removeFromSet.Invoke(setObject, new[] { (object)liquid });
            }
            RuntimeLog.Write("released " + ids.Count + " owned liquid(s) for " + owner.Manifest.Name);
        }

        private static bool HasTrackedType(Type type)
        {
            foreach (var entries in OwnedTools.Values)
                foreach (var entry in entries)
                    if (entry.Type == type) return true;
            return false;
        }

        private static bool _liquidAuditWritten;
        internal static void ResetLiquidAudit() => _liquidAuditWritten = false;

        internal static void AuditLiquidsOnce()
        {
            if (_liquidAuditWritten || CatalogBehaviour.Main == null) return;
            _liquidAuditWritten = true;
            var registryField = typeof(Liquid).GetField("Registry", BindingFlags.Static | BindingFlags.NonPublic);
            var registry = registryField?.GetValue(null) as IDictionary;
            var gameAssembly = typeof(Liquid).Assembly;
            var custom = new List<string>();
            if (registry != null)
            {
                foreach (DictionaryEntry entry in registry)
                {
                    if (entry.Value != null && entry.Value.GetType().Assembly != gameAssembly)
                        custom.Add(entry.Key + "=" + entry.Value.GetType().FullName + (Liquid.HasLiquid((Liquid)entry.Value) ? "" : "[not-in-LiquidSet]"));
                }
            }
            var mixes = LiquidMixingController.MixInstructions;
            var relevant = new List<string>();
            foreach (var mix in mixes)
            {
                if (mix == null) continue;
                var targetType = mix.TargetLiquid?.GetType();
                if (mix.TargetLiquid == null) { relevant.Add("null-target"); continue; }
                if (targetType.Assembly == gameAssembly) continue;
                var sourceOk = true;
                if (mix.SourceLiquids != null) foreach (var source in mix.SourceLiquids) if (source == null || !Liquid.HasLiquid(source)) sourceOk = false;
                var targetInRegistry = false;
                if (registry != null) foreach (DictionaryEntry entry in registry) if (ReferenceEquals(entry.Value, mix.TargetLiquid)) { targetInRegistry = true; break; }
                relevant.Add(targetType.FullName + " sourcesOk=" + sourceOk + " targetInSet=" + Liquid.HasLiquid(mix.TargetLiquid) + " targetInRegistry=" + targetInRegistry);
            }
            RuntimeLog.Write("liquid audit: custom=[" + string.Join("; ", custom) + "] mixes=" + mixes.Count + " relevant=[" + string.Join("; ", relevant) + "]");
        }
    }
}
