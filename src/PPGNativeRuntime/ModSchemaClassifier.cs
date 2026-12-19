using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PPGNativeRuntime
{
    internal enum ModSchemaKind { LegacyCSharp, NewRegistry, Mixed, Unknown, UnsupportedInput }

    internal sealed class ModClassification
    {
        internal ModSchemaKind Schema;
        internal string Evidence = string.Empty;
        internal string Detail = string.Empty;
        internal bool Supported => Schema == ModSchemaKind.LegacyCSharp;
    }

    internal static class ModSchemaClassifier
    {
        private static readonly string[] HardLegacy = { "EntryPoint", "Scripts", "Author", "ModVersion", "Description" };
        private static readonly string[] SoftLegacy = { "Active", "ThumbnailPath", "UGCIdentity", "CreatorUGCIdentity", "AssemblyName" };
        private static readonly string[] NewCore = { "Identifier", "Authors", "Summary", "Dependencies", "LoadBefore", "LoadAfter" };

        internal static ModClassification Classify(JObject json, DirectoryInfo directory, ModManifest manifest)
        {
            var keys = new HashSet<string>(json.Properties().Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            var hard = HardLegacy.Where(keys.Contains).ToArray();
            var soft = SoftLegacy.Where(keys.Contains).ToArray();
            var modern = NewCore.Where(keys.Contains).ToArray();
            var version = keys.Contains("Version");
            var modernEvidence = modern.Concat(version && hard.Length == 0 ? new[] { "Version" } : Array.Empty<string>()).ToArray();
            var result = new ModClassification();
            if (modern.Length > 0 && hard.Length > 0 || version && modern.Length > 0 && hard.Length > 0)
            {
                result.Schema = ModSchemaKind.Mixed;
                result.Evidence = "legacy=" + string.Join(",", hard.Concat(soft)) + "; new=" + string.Join(",", modern.Concat(version ? new[] { "Version" } : Array.Empty<string>()));
                result.Detail = "mixed migration schema; not compiled as legacy C#";
            }
            else if (modern.Length > 0)
            {
                result.Schema = ModSchemaKind.NewRegistry;
                result.Evidence = "new=" + string.Join(",", modern.Concat(version ? new[] { "Version" } : Array.Empty<string>())) + (soft.Length > 0 ? "; ignored legacy leftovers=" + string.Join(",", soft) : string.Empty);
                result.Detail = "new registry schema detected; this runtime has no verified new loader/API implementation";
            }
            else if (hard.Length > 0)
            {
                result.Schema = ModSchemaKind.LegacyCSharp;
                result.Evidence = "legacy=" + string.Join(",", hard.Concat(soft)) + (version ? "; ignored extra=Version" : string.Empty);
                var sources = FindSources(manifest, directory);
                if (sources.Length == 0)
                {
                    result.Schema = ModSchemaKind.UnsupportedInput;
                    result.Detail = "legacy schema but no readable .cs source; precompiled DLL-only mods are unsupported";
                }
                else result.Detail = "legacy C# source=" + string.Join(",", sources);
            }
            else
            {
                result.Schema = ModSchemaKind.Unknown;
                result.Evidence = "only shared or unknown fields";
                result.Detail = "cannot select legacy schema; no automatic wrapper";
            }
            return result;
        }

        private static string[] FindSources(ModManifest manifest, DirectoryInfo directory)
        {
            var root = Path.GetFullPath(directory.FullName).TrimEnd(new[] { '\\' }) + Path.DirectorySeparatorChar;
            var found = new List<string>();
            foreach (var script in manifest.Scripts ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(script) || !script.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                string full;
                try { full = Path.GetFullPath(Path.Combine(directory.FullName, script)); } catch { continue; }
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) found.Add(script);
            }
            return found.ToArray();
        }
    }
}
