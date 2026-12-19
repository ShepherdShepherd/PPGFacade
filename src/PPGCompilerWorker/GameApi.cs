using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PPGCompilerWorker;

/// <summary>
/// Reads the game's own metadata to decide whether a compatibility shim is needed.
/// This never loads the game assembly; it only inspects its type table.
/// </summary>
internal static class GameApi
{
    public static string AssemblySha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    public static string ProbeJson(string assemblyPath, string cacheDirectory = null)
    {
        var hash = AssemblySha256(assemblyPath);
        var cachePath = string.IsNullOrWhiteSpace(cacheDirectory) ? null : Path.Combine(cacheDirectory, hash + ".json");
        if (cachePath != null && File.Exists(cachePath))
        {
            try
            {
                var cached = JsonNode.Parse(File.ReadAllText(cachePath))?.AsObject();
                if (cached != null && (string)cached["assemblySha256"] == hash && (string)cached["matchedAdapter"] is "legacy127" or "modern")
                {
                    cached["probeCache"] = "hit";
                    return cached.ToJsonString();
                }
            }
            catch (JsonException) { }
        }
        var types = ReadTypes(assemblyPath);
        var legacy = types.Contains("Modification") && !types.Contains("SpawnableModification");
        var modern = !types.Contains("Modification") && types.Contains("SpawnableModification") && types.Contains("ModdingApi");
        var facts = new
        {
            assembly = assemblyPath,
            assemblySha256 = hash,
            matchedAdapter = legacy ? "legacy127" : modern ? "modern" : "unsupported",
            hasModApi = types.Contains("ModAPI"),
            hasModdingApi = types.Contains("ModdingApi"),
            hasModification = types.Contains("Modification"),
            hasSpawnableModification = types.Contains("SpawnableModification"),
            hasModificationManager = types.Contains("ModificationManager"),
            hasIModInfo = types.Contains("IModInfo"),
            hasIModLoader = types.Contains("IModLoader"),
            hasModLoaderRegistry = types.Contains("ModLoaderRegistry"),
            hasModListUiBehaviour = types.Contains("ModListUiBehaviour"),
            hasOldModListBehaviour = types.Contains("ModListBehaviour"),
            hasOldCompilerEntry = HasMethod(assemblyPath, "BackgroundItemLoader", "CompileMod"),
            requiresLegacy127Runtime = legacy,
            compilerOwnedFacade = !types.Contains("Modification") && types.Contains("SpawnableModification"),
            probeCache = cachePath == null ? "disabled" : "miss"
        };
        var json = JsonSerializer.Serialize(facts);
        if (cachePath != null && (legacy || modern))
        {
            Directory.CreateDirectory(cacheDirectory);
            File.WriteAllText(cachePath, json);
        }
        return json;
    }

    private static HashSet<string> ReadTypes(string path)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            if (metadata.GetString(type.Namespace).Length == 0) names.Add(metadata.GetString(type.Name));
        }
        return names;
    }

    private static bool HasMethod(string path, string typeName, string methodName)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            if (metadata.GetString(type.Namespace).Length != 0 || metadata.GetString(type.Name) != typeName) continue;
            foreach (var methodHandle in type.GetMethods())
            {
                if (metadata.GetString(metadata.GetMethodDefinition(methodHandle).Name) == methodName) return true;
            }
        }
        return false;
    }

    public static bool HasType(IReadOnlyList<string> references, string typeName)
    {
        foreach (var reference in references)
        {
            if (!Path.GetFileName(reference).Equals("Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(reference)) continue;

            try
            {
                using var stream = new FileStream(reference, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) continue;
                var metadata = pe.GetMetadataReader();
                foreach (var handle in metadata.TypeDefinitions)
                {
                    var type = metadata.GetTypeDefinition(handle);
                    if (metadata.GetString(type.Name) == typeName &&
                        metadata.GetString(type.Namespace).Length == 0)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }
}
