using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

#if LEGACY127
using ModificationPayload = Modification;
#else
using ModificationPayload = SpawnableModification;
#endif

#pragma warning disable CS0612, CS0618

namespace PPGNativeRuntime
{
    internal static class LegacyRegistrationBridge
    {
        private static MethodInfo ApplyModification;
        private static FieldInfo SpawnableByName;
        private static FieldInfo SpawnableByMod;
        private static FieldInfo SpawnableSet;
        private static FieldInfo AfterSpawn;
        private static FieldInfo BeforeSpawn;
        private static MethodInfo RebuildItems;
        private static string _bindingError;
        private static bool _bindingAttempted;
        private static readonly HashSet<Type> ActiveScripts = new HashSet<Type>();
        private static readonly HashSet<ModificationPayload> AppliedModifications = new HashSet<ModificationPayload>();
        private static readonly List<PendingRegistration> Pending = new List<PendingRegistration>();
        private static readonly Dictionary<ManagedMod, List<SpawnableAsset>> OwnedAssets = new Dictionary<ManagedMod, List<SpawnableAsset>>();
        private static readonly Dictionary<ManagedMod, List<ModificationPayload>> OwnedModifications = new Dictionary<ManagedMod, List<ModificationPayload>>();
        private static readonly Dictionary<ManagedMod, List<GameObject>> OwnedBackgrounds = new Dictionary<ManagedMod, List<GameObject>>();
        private static bool _catalogReadyLogged;

        private sealed class PendingRegistration
        {
            internal ManagedMod Owner;
            internal ModMetaData Metadata;
            internal readonly List<ModificationPayload> Modifications = new List<ModificationPayload>();
            internal readonly List<Type> Backgrounds = new List<Type>();
        }

        private static bool EnsureBound()
        {
            if (_bindingAttempted) return _bindingError == null;
            _bindingAttempted = true;
            var catalog = typeof(CatalogBehaviour);
            SpawnableByName = GameReflection.FindField(catalog, new[] { "spawnableByName", "spawnableAssetsByName" }, f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
            SpawnableByMod = GameReflection.FindField(catalog, new[] { "spawnableByMod", "spawnableAssetsByMod" }, f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
            SpawnableSet = GameReflection.FindField(catalog, new[] { "spawnableSet", "spawnableAssets" }, f => typeof(IEnumerable<SpawnableAsset>).IsAssignableFrom(f.FieldType));
            AfterSpawn = GameReflection.FindField(catalog, new[] { "afterSpawnByAsset", "afterSpawnByModification" }, f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
            BeforeSpawn = GameReflection.FindField(catalog, new[] { "beforeSpawnByAsset", "beforeSpawnByModification" }, f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
            ApplyModification = GameReflection.FindMethod(catalog, new[] { "ApplyModification", "ApplyMod" }, m =>
                m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ModificationPayload) && m.GetParameters()[2].ParameterType == typeof(SpawnableAsset));
            RebuildItems = GameReflection.FindMethod(catalog, new[] { "CreateItemButtons", "RebuildItemButtons" }, m =>
                m.GetParameters().Length == 0 && m.ReturnType == typeof(void) &&
                (m.Name.IndexOf("Item", StringComparison.OrdinalIgnoreCase) >= 0 || m.Name.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0));
            var missing = new List<string>();
            if (SpawnableByName == null) missing.Add("CatalogBehaviour.spawnableByName");
            if (SpawnableByMod == null) missing.Add("CatalogBehaviour.spawnableByMod");
            if (SpawnableSet == null) missing.Add("CatalogBehaviour.spawnableSet");
            if (AfterSpawn == null) missing.Add("CatalogBehaviour.afterSpawnByAsset");
            if (BeforeSpawn == null) missing.Add("CatalogBehaviour.beforeSpawnByAsset");
            if (ApplyModification == null) missing.Add("CatalogBehaviour.ApplyModification");
            if (RebuildItems == null) missing.Add("CatalogBehaviour.CreateItemButtons");
            if (missing.Count > 0)
            {
                _bindingError = string.Join(", ", missing);
                RuntimeLog.Write("legacy catalog binding incomplete: " + _bindingError);
                return false;
            }
            RuntimeLog.Write("legacy catalog binding resolved.");
            return true;
        }

        internal static bool Probe() => EnsureBound();

        internal static void Consume(ManagedMod owner, ModMetaData metadata)
        {
            EnsurePending(owner).Metadata = metadata;
            RuntimeLog.Write("queued native registrations for " + owner.Manifest.Name);
        }

        internal static void AddModification(ManagedMod owner, ModificationPayload modification)
        {
            EnsurePending(owner).Modifications.Add(modification);
            RuntimeLog.Write("queued own modification registration for " + owner.Manifest.Name + ": " + (modification.NameOverride ?? modification.GetType().Name));
        }

        internal static void AddBackground(ManagedMod owner, Type type)
        {
            EnsurePending(owner).Backgrounds.Add(type);
            RuntimeLog.Write("queued own background registration for " + owner.Manifest.Name + ": " + type.FullName);
        }

        private static PendingRegistration EnsurePending(ManagedMod owner)
        {
            for (var i = 0; i < Pending.Count; i++) if (ReferenceEquals(Pending[i].Owner, owner)) return Pending[i];
            var pending = new PendingRegistration { Owner = owner };
            Pending.Add(pending);
            return pending;
        }

        internal static void TryFlush()
        {
            CompatEventRegistry.EnsureAttachedAll();
            CompatRuntimeApi.AuditLiquidsOnce();
            if (Pending.Count == 0) return;
            if (!EnsureBound()) return;
            var catalog = CatalogBehaviour.Main;
            if (catalog == null || catalog.Catalog == null || catalog.Catalog.Items == null || catalog.Catalog.Items.Length == 0) return;
            if (!_catalogReadyLogged)
            {
                _catalogReadyLogged = true;
                RuntimeLog.Write("native catalog ready; activating queued registrations.");
            }
            var appliedAny = false;
            foreach (var pending in Pending.ToArray())
            {
                try
                {
                    appliedAny |= Apply(pending, catalog);
                    Pending.Remove(pending);
                }
                catch (Exception ex)
                {
                    var cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    pending.Owner.Phase = ModPhase.Failed;
                    pending.Owner.Message = cause.GetType().Name + ": " + cause.Message;
                    RuntimeLog.Write("registration failed " + pending.Owner.Manifest.Name + ": " + cause);
                    Pending.Remove(pending);
                }
            }
            if (appliedAny)
            {
                RebuildItems.Invoke(catalog, null);
                RuntimeLog.Write("rebuilt native item palette once for queued registrations.");
                NativeModsPanel.RefreshAll();
            }
        }

        private static bool Apply(PendingRegistration pending, CatalogBehaviour catalog)
        {
            foreach (Type type in pending.Backgrounds)
            {
                if (!ActiveScripts.Add(type)) continue;
                if (!typeof(MonoBehaviour).IsAssignableFrom(type) || type.IsAbstract)
                {
                    RuntimeLog.Write("registered background type is not instantiable: " + type.FullName);
                    continue;
                }
                var host = new GameObject("PPGModScript:" + type.Name);
                UnityEngine.Object.DontDestroyOnLoad(host);
                host.AddComponent(type);
                if (!OwnedBackgrounds.TryGetValue(pending.Owner, out var hosts)) OwnedBackgrounds[pending.Owner] = hosts = new List<GameObject>();
                hosts.Add(host);
                RuntimeLog.Write("activated background behaviour " + type.FullName + " for " + pending.Owner.Manifest.Name);
            }

            var applied = 0;
            foreach (var modification in pending.Modifications)
            {
                if (!AppliedModifications.Add(modification)) continue;
                if (modification.OriginalItem == null) throw new InvalidOperationException("Registered modification has no OriginalItem: " + modification.NameOverride);
#if LEGACY127
                var modInfo = pending.Metadata;
#else
                var modInfo = NativeUiAdapter.Instance.InfoFor(pending.Owner);
#endif
                ApplyModification.Invoke(catalog, new object[] { modification, modInfo, modification.OriginalItem });
                var clone = (SpawnableAsset)((IDictionary)SpawnableByName.GetValue(catalog))[modification.NameOverride];
                if (!OwnedAssets.TryGetValue(pending.Owner, out var owned)) OwnedAssets[pending.Owner] = owned = new List<SpawnableAsset>();
                owned.Add(clone);
                if (!OwnedModifications.TryGetValue(pending.Owner, out var ownedMods)) OwnedModifications[pending.Owner] = ownedMods = new List<ModificationPayload>();
                ownedMods.Add(modification);
                if (modification.AfterSpawn != null || modification.BeforeSpawn != null)
                {
                    var underlying = modification.OriginalItem.InstantiateOverride;
                    clone.InstantiateOverride = (Vector3 position, ref bool flipped) =>
                    {
                        using (LegacyActivationContext.Enter(pending.Owner))
                        {
                            var spawned = underlying != null
                                ? underlying(position, ref flipped)
                                : UnityEngine.Object.Instantiate(clone.Prefab, position, Quaternion.identity);
                            modification.BeforeSpawn?.Invoke(spawned);
                            modification.AfterSpawn?.Invoke(spawned);
                            return spawned;
                        }
                    };
                }
                applied++;
            }
            if (applied == 0) return false;
            RuntimeLog.Write($"registered {applied} item modification(s) for {pending.Owner.Manifest.Name} into native catalog.");
            return true;
        }

        internal static void RemoveOwnedEntries(ManagedMod owner)
        {
            CompatRuntimeApi.ReleaseOwner(owner);
            Pending.RemoveAll(pending => ReferenceEquals(pending.Owner, owner));
            if (OwnedModifications.TryGetValue(owner, out var modifications))
            {
                foreach (var modification in modifications) AppliedModifications.Remove(modification);
                OwnedModifications.Remove(owner);
            }
            if (OwnedBackgrounds.TryGetValue(owner, out var backgrounds))
            {
                foreach (var host in backgrounds) if (host != null) UnityEngine.Object.Destroy(host);
                OwnedBackgrounds.Remove(owner);
                RuntimeLog.Write("destroyed " + backgrounds.Count + " previous background host(s) for " + owner.Manifest.Name);
            }
            var catalog = CatalogBehaviour.Main;
            if (catalog == null || !OwnedAssets.TryGetValue(owner, out var assets) || !EnsureBound()) return;
            var byName = (IDictionary)SpawnableByName.GetValue(catalog);
            var set = SpawnableSet.GetValue(catalog);
            var removeFromSet = set.GetType().GetMethod("Remove");
            var byMod = (IDictionary)SpawnableByMod.GetValue(catalog);
            var after = (IDictionary)AfterSpawn.GetValue(catalog);
            var before = (IDictionary)BeforeSpawn.GetValue(catalog);
            foreach (var asset in assets)
            {
                byName.Remove(asset.name);
                byMod.Remove(asset);
                after.Remove(asset);
                before.Remove(asset);
                removeFromSet.Invoke(set, new object[] { asset });
            }
            OwnedAssets.Remove(owner);
            RuntimeLog.Write("removed " + assets.Count + " previous catalog entry/entries for hot reload of " + owner.Manifest.Name);
        }

        internal static void BeginCatalogPass()
        {
            foreach (var owner in OwnedAssets.Keys.ToArray()) RemoveOwnedEntries(owner);
            // OnLoad registrations (for example background behaviours) are queued before the
            // first map catalog exists and are not re-run by OnLoad on that map pass. Keep
            // pending owner registrations so TryFlush can apply them after Main; explicit
            // disable/reload/removal discards each owner's pending entries in RemoveOwnedEntries.
            AppliedModifications.Clear();
            ActiveScripts.Clear();
            OwnedAssets.Clear();
            CompatRuntimeApi.ResetLiquidAudit();
            RuntimeLog.Write("reset legacy registration staging for the new native catalog pass.");
        }
    }
}
