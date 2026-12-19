using System;
using System.IO;
using System.Reflection;

#pragma warning disable CS0612, CS0618

namespace PPGNativeRuntime
{
    internal static class LegacyActivationContext
    {
        [ThreadStatic] private static ManagedMod _current;
        internal static ManagedMod Current => _current;

        private static readonly FieldInfo MetadataField = typeof(ModAPI).GetField("metadata", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo ValidField = typeof(ModAPI).GetField("metaDataIsValid", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo LiquidField = typeof(Global).GetField("allowedToRegisterExternalLiquids", BindingFlags.Static | BindingFlags.NonPublic);

        internal static Scope Enter(ManagedMod mod)
        {
            var manifest = mod.Manifest;
            var previousMetadata = (ModMetaData)MetadataField.GetValue(null);
            var previousValid = (bool)ValidField.GetValue(null);
            var previousLiquid = (bool)LiquidField.GetValue(null);
            var previousOwner = _current;
            _current = mod;
            MetadataField.SetValue(null, new ModMetaData
            {
                Name = manifest.Name,
                Author = manifest.Author,
                Description = manifest.Description,
                ModVersion = manifest.ModVersion,
                GameVersion = manifest.GameVersion,
                ThumbnailPath = manifest.ThumbnailPath,
                EntryPoint = manifest.EntryPoint,
                Tags = manifest.Tags,
                Scripts = manifest.Scripts,
                Active = true,
                MetaLocation = mod.Directory.FullName,
                MetaPath = Path.Combine(mod.Directory.FullName, "mod.json"),
                CreatorUGCIdentity = manifest.CreatorUGCIdentity,
                UGCIdentity = manifest.UGCIdentity
            });
            ValidField.SetValue(null, true);
            LiquidField.SetValue(null, true);
            return new Scope((ModMetaData)MetadataField.GetValue(null), previousMetadata, previousValid, previousLiquid, previousOwner);
        }

        internal sealed class Scope : IDisposable
        {
            private readonly ModMetaData _metadata;
            private readonly bool _valid;
            private readonly bool _liquid;
            private readonly ManagedMod _previousOwner;

            internal Scope(ModMetaData activeMetadata, ModMetaData previousMetadata, bool valid, bool liquid, ManagedMod previousOwner)
            {
                ActiveMetadata = activeMetadata;
                _metadata = previousMetadata;
                _valid = valid;
                _liquid = liquid;
                _previousOwner = previousOwner;
            }

            internal ModMetaData ActiveMetadata { get; }

            public void Dispose()
            {
                MetadataField.SetValue(null, _metadata);
                ValidField.SetValue(null, _valid);
                LiquidField.SetValue(null, _liquid);
                _current = _previousOwner;
            }
        }
    }
}
