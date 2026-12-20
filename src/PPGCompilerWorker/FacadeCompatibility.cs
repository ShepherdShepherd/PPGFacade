using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

internal sealed class CompatibilityPlan
{
    internal List<string> Providers { get; } = new();
    internal HashSet<string> Rules { get; } = new(StringComparer.Ordinal);
    internal Dictionary<SyntaxTree, Dictionary<TextSpan, MemberBridgeBinding>> BridgeSites { get; } = new();
    internal int DemandCount { get; set; }
    internal int NativeCovered { get; set; }
    internal string AdapterSha256 { get; set; } = string.Empty;
    internal string TargetAssemblySha256 { get; set; } = string.Empty;
    internal bool NativeLegacyModificationType { get; set; }
    internal List<string> ProviderFailures { get; } = new();
    internal bool LegacyModificationType => Providers.Contains(FacadeCatalog.LegacyModificationType);
    internal bool NeedsSupportSource => Providers.Contains(FacadeCatalog.SpawnPerformModBridge) || Providers.Contains(FacadeCatalog.LegacyLoaderBridge) || Providers.Contains(FacadeCatalog.CompilerSupportHelpers);
    internal bool IncludeLegacyLoader => Providers.Contains(FacadeCatalog.LegacyLoaderBridge);

    internal SyntaxTree BuildProviderTree(CSharpParseOptions options) => Providers.Count == 0 ? null : CSharpSyntaxTree.ParseText(
        FacadeCatalog.BuildSource(Providers, NativeLegacyModificationType), options, path: SafeApiSource.ProviderMarkerPrefix + string.Join("+", Providers) + ">");

    internal List<ApiBinding> ToBindings()
    {
        var result = new List<ApiBinding>
        {
            new ApiBinding { Contract = "compiler.symbol-demands", Implementation = "PPGCompilerWorker.SymbolDemandCollector.v1", Evidence = "demands=" + DemandCount + "; native-covered=" + NativeCovered },
            new ApiBinding { Contract = "compiler.adapters", Implementation = "sha256:" + AdapterSha256.Substring(0, 16), Evidence = "target-api=" + TargetAssemblySha256.Substring(0, 12) + "; " + (Providers.Count == 0 ? "no facade" : "facade=" + string.Join(",", Providers)) + "; intercept=" + (Rules.Count == 0 ? "none" : string.Join(",", Rules.OrderBy(x => x, StringComparer.Ordinal))) }
        };
        foreach (var provider in Providers)
        {
            var definition = FacadeCatalog.Find(provider);
            result.Add(new ApiBinding
            {
                Contract = "compiler.facade." + provider,
                Implementation = definition.Contract,
                Evidence = definition.CanonicalBinding()
            });
        }
        return result;
    }
}

internal enum FacadeProviderType
{
    Facade,
    MemberBridge,
    Helper
}

internal enum FacadeSymbolKind
{
    Namespace,
    Type,
    Method,
    Field,
    Property,
    Event
}

internal sealed class FacadeSymbol
{
    internal FacadeSymbolKind Kind { get; }
    internal string Signature { get; }
    internal string Canonical => Prefix(Kind) + ":" + Signature;

    private FacadeSymbol(FacadeSymbolKind kind, string signature)
    {
        Kind = kind;
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
    }

    internal static FacadeSymbol Namespace(string name) => new(FacadeSymbolKind.Namespace, name);
    internal static FacadeSymbol Type(string name) => new(FacadeSymbolKind.Type, name);
    internal static FacadeSymbol Method(string signature) => new(FacadeSymbolKind.Method, signature);
    internal static FacadeSymbol Field(string signature) => new(FacadeSymbolKind.Field, signature);
    internal static FacadeSymbol Property(string signature) => new(FacadeSymbolKind.Property, signature);
    internal static FacadeSymbol Event(string signature) => new(FacadeSymbolKind.Event, signature);

    private static string Prefix(FacadeSymbolKind kind) => kind switch
    {
        FacadeSymbolKind.Namespace => "N",
        FacadeSymbolKind.Type => "T",
        FacadeSymbolKind.Method => "M",
        FacadeSymbolKind.Field => "F",
        FacadeSymbolKind.Property => "P",
        FacadeSymbolKind.Event => "E",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

internal sealed class FacadeProviderDefinition
{
    internal string Id { get; init; }
    internal FacadeProviderType Type { get; init; }
    internal string ProvidedType { get; init; }
    internal string Contract { get; init; }
    internal FacadeSymbol[] Provides { get; init; } = Array.Empty<FacadeSymbol>();
    internal string TargetClass { get; init; }
    internal string[] TargetMethods { get; init; } = Array.Empty<string>();
    internal string[] TargetFields { get; init; } = Array.Empty<string>();
    internal string[] TargetProperties { get; init; } = Array.Empty<string>();
    internal FacadeSymbol[] AdditionalRequirements { get; init; } = Array.Empty<FacadeSymbol>();
    internal MemberBridgeBinding[] MemberBindings { get; init; } = Array.Empty<MemberBridgeBinding>();
    internal string Description { get; init; }

    internal IReadOnlyList<FacadeSymbol> Requires
    {
        get
        {
            var symbols = new List<FacadeSymbol>();
            if (!string.IsNullOrEmpty(TargetClass))
            {
                symbols.Add(FacadeSymbol.Type(TargetClass));
                symbols.AddRange(TargetMethods.Select(name => FacadeSymbol.Method(TargetClass + "." + name)));
                symbols.AddRange(TargetFields.Select(name => FacadeSymbol.Field(TargetClass + "." + name)));
                symbols.AddRange(TargetProperties.Select(name => FacadeSymbol.Property(TargetClass + "." + name)));
            }
            symbols.AddRange(AdditionalRequirements);
            return symbols;
        }
    }

    internal string TypeToken => Type switch
    {
        FacadeProviderType.Facade => "facade",
        FacadeProviderType.MemberBridge => "member-bridge",
        FacadeProviderType.Helper => "helper",
        _ => throw new ArgumentOutOfRangeException()
    };

    internal string CanonicalBinding()
    {
        return "type=" + TypeToken + "; providedType=" + ProvidedType +
               "; provides=[" + string.Join(", ", Provides.Select(symbol => symbol.Canonical)) + "]" +
               "; targetClass=" + (TargetClass ?? "-") +
               "; requires=[" + string.Join(", ", Requires.Select(symbol => symbol.Canonical)) + "]" +
               "; binds=[" + string.Join(", ", MemberBindings.Select(binding => binding.Canonical)) + "]";
    }
}

internal enum MemberBridgeShape
{
    StaticMethod,
    InstanceMethod,
    ExtensionMethod
}

/// <summary>
/// A consumer-facing member contract supplied by a bridge, paired with the wrapper
/// implementation that will replace the unresolved invocation site.
/// </summary>
internal sealed class MemberBridgeBinding
{
    internal string TargetClass { get; init; }
    internal string TargetMember { get; init; }
    internal MemberBridgeShape Shape { get; init; }
    internal string[] ParameterTypes { get; init; } = Array.Empty<string>();
    internal string ReturnType { get; init; }
    internal string AdapterType { get; init; }
    internal string AdapterMethod { get; init; }

    internal string ProvidedSignature => TargetClass + "." + TargetMember + "(" + string.Join(", ", ParameterTypes) + ") : " + ReturnType;
    internal string ProvidedSymbol => "M:" + ProvidedSignature;
    internal string AdapterSymbol => "M:" + AdapterType + "." + AdapterMethod + "(" +
        string.Join(", ", (Shape == MemberBridgeShape.ExtensionMethod ? new[] { TargetClass }.Concat(ParameterTypes) : ParameterTypes)) + ") : " + ReturnType;
    internal string Canonical => "target=[" + ProvidedSymbol + "]; adapter=[" + AdapterSymbol + "]; shape=" + Shape;
}

internal static class FacadeCatalog
{
    internal const string LegacyModificationType = "facade.legacy-modification-type";
    internal const string SpawnPerformModBridge = "bridge.catalog-perform-mod";
    internal const string LegacyLoaderBridge = "bridge.legacy-loader-compile";
    internal const string CompilerSupportHelpers = "facade.compiler-support-helpers";
    internal const string PortableHelperProvider = "helper.portable";

    private static readonly (string Name, string Type)[] LegacyModificationFieldTypes =
    {
        ("OriginalItem", "SpawnableAsset"), ("NameOverride", "string"), ("DescriptionOverride", "string"),
        ("NameToOrderByOverride", "string"), ("CategoryOverride", "Category"), ("ThumbnailOverride", "UnityEngine.Sprite"),
        ("InstantiateOverride", "InstantiateOverride"), ("BeforeSpawn", "System.Action<UnityEngine.GameObject>"),
        ("AfterSpawn", "System.Action<UnityEngine.GameObject>")
    };
    private static readonly string[] LegacyModificationFields = Array.ConvertAll(LegacyModificationFieldTypes, field => field.Name);

    private static readonly FacadeSymbol[] SupportHelperProvides =
    {
        FacadeSymbol.Namespace("PPGModCompiler.Api"),
        FacadeSymbol.Type("PPGModCompiler.Api.NativeAccess"),
        FacadeSymbol.Type("PPGModCompiler.Api.ModdingCompat"),
        FacadeSymbol.Type("PPGModCompiler.Api.SafeFiles"),
        FacadeSymbol.Type("PPGModCompiler.Api.Safety")
    };

    private static readonly FacadeSymbol[] SpawnBridgeProvides =
    {
        FacadeSymbol.Type("PPGModCompiler.Api.ModdingCompat"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformMod(SpawnableAsset, UnityEngine.GameObject) : System.Void"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformMod(System.String, UnityEngine.GameObject) : System.Void"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(System.String, UnityEngine.GameObject) : System.Void"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void"),
        FacadeSymbol.Method("PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(System.String, UnityEngine.GameObject) : System.Void")
    };

    private static readonly MemberBridgeBinding[] SpawnMemberBindings =
    {
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformMod", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "SpawnableAsset", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformMod" },
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformMod", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "string", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformMod" },
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformAfterSpawn", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "SpawnableAsset", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformAfterSpawn" },
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformAfterSpawn", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "string", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformAfterSpawn" },
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformBeforeSpawn", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "SpawnableAsset", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformBeforeSpawn" },
        new() { TargetClass = "CatalogBehaviour", TargetMember = "PerformBeforeSpawn", Shape = MemberBridgeShape.StaticMethod, ParameterTypes = new[] { "string", "UnityEngine.GameObject" }, ReturnType = "void", AdapterType = "PPGModCompiler.Api.ModdingCompat", AdapterMethod = "PerformBeforeSpawn" }
    };

    private static readonly FacadeSymbol[] LegacyLoaderProvides =
    {
        FacadeSymbol.Type("LegacyBackgroundItemLoaderCompat"),
        FacadeSymbol.Method("LegacyBackgroundItemLoaderCompat.CompileMod(BackgroundItemLoader, ModMetaData) : Task<(ModCompilationResult, ModScript)>"),
        FacadeSymbol.Method("LegacyBackgroundItemLoaderCompat.ProcessModCompilationResult(BackgroundItemLoader, (ModCompilationResult, ModScript), ModMetaData) : System.Void")
    };

    private static readonly MemberBridgeBinding[] LegacyLoaderMemberBindings =
    {
        new() { TargetClass = "BackgroundItemLoader", TargetMember = "CompileMod", Shape = MemberBridgeShape.ExtensionMethod, ParameterTypes = new[] { "ModMetaData" }, ReturnType = "Task<(ModCompilationResult, ModScript)>", AdapterType = "LegacyBackgroundItemLoaderCompat", AdapterMethod = "CompileMod" },
        new() { TargetClass = "BackgroundItemLoader", TargetMember = "ProcessModCompilationResult", Shape = MemberBridgeShape.ExtensionMethod, ParameterTypes = new[] { "(ModCompilationResult, ModScript)", "ModMetaData" }, ReturnType = "void", AdapterType = "LegacyBackgroundItemLoaderCompat", AdapterMethod = "ProcessModCompilationResult" }
    };

    private static readonly FacadeSymbol[] PortableHelperProvides =
    {
        FacadeSymbol.Namespace("PPGFacade.Portable"),
        FacadeSymbol.Type("PPGFacade.Portable.NativeAccess"),
        FacadeSymbol.Type("PPGFacade.Portable.PortableHelpers"),
        FacadeSymbol.Method("PPGFacade.Portable.NativeAccess.GetField(System.Object, System.String) : System.Object"),
        FacadeSymbol.Method("PPGFacade.Portable.NativeAccess.GetField<T>(System.Object, System.String) : T"),
        FacadeSymbol.Method("PPGFacade.Portable.NativeAccess.SetField(System.Object, System.String, System.Object) : System.Void"),
        FacadeSymbol.Method("PPGFacade.Portable.NativeAccess.Call(System.Object, System.String, System.Object[]) : System.Void"),
        FacadeSymbol.Method("PPGFacade.Portable.NativeAccess.CallStatic(System.Type, System.String, System.Object[]) : System.Void"),
        FacadeSymbol.Method("PPGFacade.Portable.PortableHelpers.AddCategory(System.String, System.String, UnityEngine.Sprite) : System.Boolean"),
        FacadeSymbol.Method("PPGFacade.Portable.PortableHelpers.CreateMap(System.String, System.String, UnityEngine.Sprite, UnityEngine.Sprite, UnityEngine.GameObject, System.Action<UnityEngine.Transform>, System.String) : Map"),
        FacadeSymbol.Method("PPGFacade.Portable.PortableHelpers.AddMap(Map) : System.Boolean"),
        FacadeSymbol.Method("PPGFacade.Portable.PortableHelpers.AddPower<T>(System.String, System.String, UnityEngine.Sprite, System.String) : System.Boolean")
    };

    private static FacadeSymbol[] SymbolUnion(params FacadeSymbol[][] groups) =>
        groups.SelectMany(group => group).GroupBy(symbol => symbol.Canonical, StringComparer.Ordinal).Select(group => group.First()).ToArray();

    private static readonly FacadeSymbol[] SupportBundleProvides = SymbolUnion(SupportHelperProvides, SpawnBridgeProvides);

    private static readonly FacadeProviderDefinition[] Definitions =
    {
        new()
        {
            Id = LegacyModificationType, Type = FacadeProviderType.Facade, ProvidedType = "Modification",
            Contract = "type:Modification", TargetClass = "SpawnableModification",
            Provides = new[] { FacadeSymbol.Type("Modification"), FacadeSymbol.Method("Modification..ctor() : System.Void") }
                .Concat(LegacyModificationFieldTypes.Select(field => FacadeSymbol.Field("Modification." + field.Name + " : " + field.Type))).ToArray(),
            TargetFields = LegacyModificationFields,
            Description = "copies the legacy fields into the current native registration payload"
        },
        new()
        {
            Id = SpawnPerformModBridge, Type = FacadeProviderType.MemberBridge, ProvidedType = "PPGModCompiler.Api.ModdingCompat",
            Contract = "members:CatalogBehaviour.PerformMod,PerformAfterSpawn,PerformBeforeSpawn", TargetClass = "CatalogBehaviour",
            Provides = SymbolUnion(SupportBundleProvides, SpawnMemberBindings.Select(binding => FacadeSymbol.Method(binding.ProvidedSignature)).ToArray()),
            MemberBindings = SpawnMemberBindings,
            TargetFields = new[] { "Main", "beforeSpawnByAsset", "afterSpawnByAsset" },
            AdditionalRequirements = new[]
            {
                FacadeSymbol.Method("ModAPI.FindSpawnable(System.String) : SpawnableAsset")
            },
            Description = "invokes callbacks through the current catalog before/after spawn maps"
        },
        new()
        {
            Id = LegacyLoaderBridge, Type = FacadeProviderType.MemberBridge, ProvidedType = "LegacyBackgroundItemLoaderCompat",
            Contract = "members:BackgroundItemLoader.CompileMod,ProcessModCompilationResult", TargetClass = "BackgroundItemLoader",
            Provides = SymbolUnion(SupportBundleProvides, LegacyLoaderProvides, LegacyLoaderMemberBindings.Select(binding => FacadeSymbol.Method(binding.ProvidedSignature)).ToArray()),
            MemberBindings = LegacyLoaderMemberBindings,
            AdditionalRequirements = new[]
            {
                FacadeSymbol.Type("ModAPI"),
                FacadeSymbol.Method("PPGNativeRuntime.CompatRuntimeApi.CompileMod(BackgroundItemLoader, ModMetaData) : Task<(ModCompilationResult, ModScript)>"),
                FacadeSymbol.Method("PPGNativeRuntime.CompatRuntimeApi.ProcessModCompilationResult(BackgroundItemLoader, (ModCompilationResult, ModScript), ModMetaData) : System.Void")
            },
            Description = "forwards removed loader compilation calls into our compiler runtime"
        },
        new()
        {
            Id = CompilerSupportHelpers, Type = FacadeProviderType.Helper, ProvidedType = "PPGModCompiler.Api",
            Contract = "namespace:PPGModCompiler.Api",
            Provides = SupportBundleProvides,
            AdditionalRequirements = new[] { FacadeSymbol.Type("ModAPI") },
            Description = "supplies compiler-owned helper APIs explicitly referenced by a mod"
        },
        new()
        {
            Id = PortableHelperProvider, Type = FacadeProviderType.Helper, ProvidedType = "PPGFacade.Portable",
            Contract = "namespace:PPGFacade.Portable",
            Provides = PortableHelperProvides,
            AdditionalRequirements = new[]
            {
                FacadeSymbol.Type("ModAPI"), FacadeSymbol.Type("ToolBehaviour"), FacadeSymbol.Type("ToolLibrary"),
                FacadeSymbol.Type("CatalogBehaviour"), FacadeSymbol.Type("MapRegistry")
            },
            Description = "injects the canonical compiler-neutral portable helpers when requested; sources can also be vendored for another compiler"
        }
    };

    internal static FacadeProviderDefinition Find(string id) => Definitions.FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException(id);
    internal static IReadOnlyList<FacadeProviderDefinition> All => Definitions;

    internal static string InventoryJson()
    {
        var providers = Definitions.Select(definition => new
        {
            id = definition.Id,
            type = definition.TypeToken,
            providedType = definition.ProvidedType,
            provides = definition.Provides.Select(symbol => new { kind = symbol.Kind.ToString().ToLowerInvariant(), symbol = symbol.Signature, canonical = symbol.Canonical }),
            targetClass = definition.TargetClass,
            targetMethods = definition.TargetMethods,
            targetFields = definition.TargetFields,
            targetProperties = definition.TargetProperties,
            requires = definition.Requires.Select(symbol => new { kind = symbol.Kind.ToString().ToLowerInvariant(), symbol = symbol.Signature, canonical = symbol.Canonical }),
            binds = definition.MemberBindings.Select(binding => new { target = binding.ProvidedSymbol, adapter = binding.AdapterSymbol, shape = binding.Shape.ToString() }),
            description = definition.Description
        });
        return JsonSerializer.Serialize(new { schema = "ppg-facade-provider-inventory-v2", providers }, new JsonSerializerOptions { WriteIndented = true });
    }

    internal static string BuildSource(IReadOnlyList<string> providers, bool nativeLegacyModificationType = false)
    {
        if (providers.Count == 0) return string.Empty;
        var support = providers.Contains(SpawnPerformModBridge) || providers.Contains(LegacyLoaderBridge) || providers.Contains(CompilerSupportHelpers);
        var legacyType = providers.Contains(LegacyModificationType);
        var source = new StringBuilder();
        if (support) source.Append(SafeApiSource.BuildSupport(providers.Contains(LegacyLoaderBridge), nativeLegacyModificationType));
        if (legacyType) source.Append(LegacyModificationFacade);
        if (providers.Contains(PortableHelperProvider))
        {
            if (!support)
                source.Insert(0, "using System;\nusing System.Collections.Generic;\nusing System.Reflection;\nusing UnityEngine;\n");
            source.Append(PortableHelperTrust.BuildProviderSource());
        }
        return source.ToString();
    }

    // This is the 1.27 data shape, deliberately not inheriting the current native type.
    // Registration adapts it explicitly, so changes to SpawnableModification fields in a
    // future game build cannot silently change which fields a legacy mod populates.
    private static readonly string LegacyModificationFacade = "public class Modification\n{\n" +
        string.Join(string.Empty, Array.ConvertAll(LegacyModificationFieldTypes, field => "    public " + field.Type + " " + field.Name + ";\n")) +
        "}\n";
}

internal static class CompatibilityMatcher
{
    internal static CompatibilityPlan Match(Compilation raw, IReadOnlyList<SyntaxTree> userTrees,
        bool hasNativeModification, bool hasNativeSpawnableModification, string targetAssemblySha256)
    {
        var plan = new CompatibilityPlan();
        plan.TargetAssemblySha256 = targetAssemblySha256 ?? string.Empty;
        plan.NativeLegacyModificationType = hasNativeModification && !hasNativeSpawnableModification;
        var typeMissing = userTrees.Any(tree =>
        {
            var model = raw.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.ValueText != "Modification" || name.Parent is MemberAccessExpressionSyntax) continue;
                var symbol = model.GetSymbolInfo(name).Symbol;
                if (symbol == null || symbol is IErrorTypeSymbol) return true;
            }
            return false;
        });
        if (typeMissing && !hasNativeModification && hasNativeSpawnableModification)
            plan.Providers.Add(FacadeCatalog.LegacyModificationType);

        var demands = SymbolDemandCollector.Collect(raw, userTrees);
        plan.DemandCount = demands.Count;
        plan.NativeCovered = demands.Count; // every bound reference is supplied by a real reference; mod-declared symbols are excluded
        MemberBridgeDemandCollector.Collect(raw, userTrees, plan.Providers, plan.BridgeSites);
        BindingDetector.Detect(raw, userTrees, plan.Rules);
        if (userTrees.Any(tree => tree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString().StartsWith("PPGModCompiler.Api", StringComparison.Ordinal) == true)))
            plan.Providers.Add(FacadeCatalog.CompilerSupportHelpers);
        var requestsPortableHelpers = false;
        var definesLocalPortableHelpers = false;
        foreach (var tree in userTrees)
        {
            var model = raw.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                var imported = directive.Name?.ToString() ?? string.Empty;
                if (imported == "PPGFacade.Portable" || imported.StartsWith("PPGFacade.Portable.", StringComparison.Ordinal))
                    requestsPortableHelpers = true;
            }
            foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration) is INamedTypeSymbol type &&
                    SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, raw.Assembly) &&
                    type.ContainingNamespace.ToDisplayString() == "PPGFacade.Portable")
                    definesLocalPortableHelpers = true;
            }
            if (!definesLocalPortableHelpers)
            {
                foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (name.Identifier.ValueText != "PortableHelpers" && name.Identifier.ValueText != "NativeAccess") continue;
                    var symbol = model.GetSymbolInfo(name).Symbol;
                    if (symbol == null || symbol is IErrorTypeSymbol) requestsPortableHelpers = true;
                }
            }
        }
        if (requestsPortableHelpers && !definesLocalPortableHelpers)
        {
            plan.Providers.Add(FacadeCatalog.PortableHelperProvider);
            plan.Rules.Add(LegacyApiRewriter.RuleRegisterPower);
        }
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in plan.Providers.ToList())
        {
            var missing = ProviderRequirementValidator.Missing(raw, FacadeCatalog.Find(provider));
            if (missing.Count == 0) continue;
            rejected.Add(provider);
            plan.Providers.Remove(provider);
            plan.ProviderFailures.Add(provider + " unavailable: missing requires " + string.Join(", ", missing.Select(symbol => symbol.Signature)));
        }
        if (rejected.Count > 0)
        {
            foreach (var tree in plan.BridgeSites.Keys.ToList())
            {
                var sites = plan.BridgeSites[tree];
                foreach (var span in sites.Where(pair => rejected.Any(id => FacadeCatalog.Find(id).MemberBindings.Any(binding => ReferenceEquals(binding, pair.Value)))).Select(pair => pair.Key).ToList())
                    sites.Remove(span);
                if (sites.Count == 0) plan.BridgeSites.Remove(tree);
            }
        }
        plan.Providers.Sort(StringComparer.Ordinal);

        using var sha = SHA256.Create();
        var identity = new StringBuilder("symbol-facade-v2\n");
        identity.Append("target-api=").Append(plan.TargetAssemblySha256).Append('\n');
        foreach (var provider in plan.Providers)
        {
            var definition = FacadeCatalog.Find(provider);
            identity.Append("provider=").Append(provider).Append(';').Append(definition.CanonicalBinding()).Append('\n');
        }
        identity.Append("rules=").Append(string.Join(",", plan.Rules.OrderBy(x => x, StringComparer.Ordinal))).Append('\n');
        identity.Append("source=").Append(FacadeCatalog.BuildSource(plan.Providers, plan.NativeLegacyModificationType));
        plan.AdapterSha256 = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity.ToString())));
        return plan;
    }
}

/// <summary>Resolves declared provider requirements against real referenced target symbols.</summary>
internal sealed class ProviderRequirementValidator
{
    private readonly Compilation _compilation;
    private readonly Dictionary<string, List<INamedTypeSymbol>> _types = new(StringComparer.Ordinal);

    private ProviderRequirementValidator(Compilation compilation)
    {
        _compilation = compilation;
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly) AddNamespace(assembly.GlobalNamespace);
        }
    }

    internal static List<FacadeSymbol> Missing(Compilation compilation, FacadeProviderDefinition provider)
    {
        var validator = new ProviderRequirementValidator(compilation);
        return provider.Requires.Where(symbol => !validator.Exists(symbol)).ToList();
    }

    private void AddNamespace(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            AddType(type);
        }
        foreach (var child in ns.GetNamespaceMembers()) AddNamespace(child);
    }

    private void AddType(INamedTypeSymbol type)
    {
        var full = type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty).Replace('+', '.');
        AddName(full, type);
        AddName(type.Name + (type.Arity > 0 ? "`" + type.Arity : string.Empty), type);
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (!string.IsNullOrEmpty(ns)) AddName(ns + "." + type.Name + (type.Arity > 0 ? "`" + type.Arity : string.Empty), type);
        foreach (var nested in type.GetTypeMembers()) AddType(nested);
    }

    private void AddName(string name, INamedTypeSymbol type)
    {
        if (!_types.TryGetValue(name, out var list)) _types[name] = list = new List<INamedTypeSymbol>();
        list.Add(type);
    }

    private bool Exists(FacadeSymbol requirement)
    {
        switch (requirement.Kind)
        {
            case FacadeSymbolKind.Type:
                return FindType(requirement.Signature).Count > 0;
            case FacadeSymbolKind.Namespace:
                return _compilation.GlobalNamespace.GetNamespaceMembers().Any(ns => ns.ToDisplayString() == requirement.Signature);
            case FacadeSymbolKind.Field:
            case FacadeSymbolKind.Property:
            case FacadeSymbolKind.Event:
                return ExistsMember(requirement.Signature, requirement.Kind);
            case FacadeSymbolKind.Method:
                return ExistsMethod(requirement.Signature);
            default:
                return false;
        }
    }

    private bool ExistsMember(string signature, FacadeSymbolKind kind)
    {
        var colon = signature.LastIndexOf(" : ", StringComparison.Ordinal);
        var declared = colon >= 0 ? signature.Substring(0, colon) : signature;
        var dot = declared.LastIndexOf('.');
        if (dot <= 0) return false;
        var owners = FindType(declared.Substring(0, dot));
        var name = declared.Substring(dot + 1);
        foreach (var owner in owners)
        {
            foreach (var member in owner.GetMembers(name))
            {
                if (kind == FacadeSymbolKind.Field && member is IFieldSymbol) return true;
                if (kind == FacadeSymbolKind.Property && member is IPropertySymbol) return true;
                if (kind == FacadeSymbolKind.Event && member is IEventSymbol) return true;
            }
        }
        if (kind == FacadeSymbolKind.Field)
        {
            var ownerName = declared.Substring(0, dot).Substring(declared.Substring(0, dot).LastIndexOf('.') + 1);
            foreach (var reference in _compilation.References.OfType<PortableExecutableReference>())
            {
                if (string.IsNullOrEmpty(reference.FilePath) || !File.Exists(reference.FilePath)) continue;
                using var stream = File.OpenRead(reference.FilePath);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) continue;
                var metadata = pe.GetMetadataReader();
                foreach (var handle in metadata.TypeDefinitions)
                {
                    var type = metadata.GetTypeDefinition(handle);
                    if (metadata.GetString(type.Name) != ownerName) continue;
                    foreach (var fieldHandle in type.GetFields())
                        if (metadata.GetString(metadata.GetFieldDefinition(fieldHandle).Name) == name) return true;
                }
            }
        }
        return false;
    }

    private bool ExistsMethod(string signature)
    {
        var open = signature.IndexOf('(');
        var close = open < 0 ? -1 : signature.IndexOf(") : ", open, StringComparison.Ordinal);
        if (close < 0) return false;
        var declared = signature.Substring(0, open);
        var dot = declared.LastIndexOf('.');
        if (dot <= 0) return false;
        var owners = FindType(declared.Substring(0, dot).Replace("`1", string.Empty));
        var name = declared.Substring(dot + 1);
        if (name.EndsWith("`1", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 2);
        var expectedParameters = SplitParameters(signature.Substring(open + 1, close - open - 1));
        var expectedReturn = NormalizeType(signature.Substring(close + 4));
        foreach (var owner in owners)
        {
            foreach (var method in owner.GetMembers(name).OfType<IMethodSymbol>())
            {
                if (method.Parameters.Length != expectedParameters.Count) continue;
                var parametersMatch = true;
                for (var i = 0; i < expectedParameters.Count; i++)
                {
                    if (!TypeMatches(method.Parameters[i].Type, expectedParameters[i])) { parametersMatch = false; break; }
                }
                if (parametersMatch && TypeMatches(method.ReturnType, expectedReturn)) return true;
            }
        }
        return false;
    }

    private List<INamedTypeSymbol> FindType(string signature)
    {
        var normalized = signature.Replace("global::", string.Empty);
        if (_types.TryGetValue(normalized, out var exact)) return exact;
        var simple = normalized.Substring(normalized.LastIndexOf('.') + 1);
        return _types.TryGetValue(simple, out var shortName) ? shortName : new List<INamedTypeSymbol>();
    }

    private static List<string> SplitParameters(string value)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(value)) return result;
        var depth = 0;
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '<' || value[i] == '(') depth++;
            else if (value[i] == '>' || value[i] == ')') depth--;
            else if (value[i] == ',' && depth == 0) { result.Add(NormalizeType(value.Substring(start, i - start))); start = i + 1; }
        }
        result.Add(NormalizeType(value.Substring(start)));
        return result;
    }

    private static bool TypeMatches(ITypeSymbol actual, string expected)
    {
        return string.Equals(NormalizeType(actual), expected, StringComparison.Ordinal);
    }

    private static string NormalizeType(string type)
    {
        var value = Regex.Replace(type, @"\s+", string.Empty).Replace("global::", string.Empty);
        return value.Replace("System.String", "string").Replace("System.Void", "void").Replace("System.Object", "object")
            .Replace("System.Boolean", "bool").Replace("System.Int32", "int");
    }

    private static string NormalizeType(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return NormalizeType(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
            return "(" + string.Join(",", tuple.TupleElements.Select(element => NormalizeType(element.Type))) + ")";
        switch (type.SpecialType)
        {
            case SpecialType.System_String: return "string";
            case SpecialType.System_Void: return "void";
            case SpecialType.System_Object: return "object";
            case SpecialType.System_Boolean: return "bool";
            case SpecialType.System_Int32: return "int";
        }
        if (type is INamedTypeSymbol named)
        {
            var name = named.Name;
            if (named.IsGenericType) name += "<" + string.Join(",", named.TypeArguments.Select(NormalizeType)) + ">";
            return name;
        }
        return type.Name;
    }
}

internal static class SymbolDemandCollector
{
    internal static HashSet<string> Collect(Compilation compilation, IReadOnlyList<SyntaxTree> trees)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var info = model.GetSymbolInfo(name);
                Add(result, compilation, info.Symbol);
                foreach (var candidate in info.CandidateSymbols) Add(result, compilation, candidate);
            }
            foreach (var creation in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                var declared = model.GetDeclaredSymbol(creation);
                Add(result, compilation, declared?.BaseType);
            }
        }
        return result;
    }

    private static void Add(HashSet<string> result, Compilation compilation, ISymbol symbol)
    {
        if (symbol == null || symbol is IErrorTypeSymbol || symbol is INamespaceSymbol || symbol is IAliasSymbol) return;
        if (SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly)) return;
        var key = Key(symbol);
        if (!string.IsNullOrEmpty(key)) result.Add(key);
    }

    private static string Key(ISymbol symbol)
    {
        switch (symbol)
        {
            case INamedTypeSymbol type:
                return "T:" + TypeName(type.OriginalDefinition);
            case IMethodSymbol method:
            {
                var original = (method.ReducedFrom ?? method).OriginalDefinition;
                var parameters = string.Join(",", original.Parameters.Select(p => p.RefKind + " " + TypeName(p.Type)));
                return "M:" + TypeName(original.ContainingType.OriginalDefinition) + "::" + original.Name + "`" + original.TypeParameters.Length + "(" + parameters + "):" + TypeName(original.ReturnType);
            }
            case IPropertySymbol property:
            {
                var original = property.OriginalDefinition;
                return "P:" + TypeName(original.ContainingType.OriginalDefinition) + "::" + original.Name + "(" + string.Join(",", original.Parameters.Select(p => TypeName(p.Type))) + "):" + TypeName(original.Type);
            }
            case IFieldSymbol field:
                return "F:" + TypeName(field.ContainingType.OriginalDefinition) + "::" + field.Name + ":" + TypeName(field.Type);
            case IEventSymbol evt:
                return "E:" + TypeName(evt.ContainingType.OriginalDefinition) + "::" + evt.Name + ":" + TypeName(evt.Type);
            default:
                return string.Empty;
        }
    }

    private static string TypeName(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return TypeName(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";
        return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
    }
}

/// <summary>
/// Turns unresolved member invocations into consumer-facing member demands and binds
/// them to a declared bridge target member with matching receiver and parameter types.
/// </summary>
internal static class MemberBridgeDemandCollector
{
    internal static void Collect(Compilation compilation, IReadOnlyList<SyntaxTree> trees,
        List<string> providers, Dictionary<SyntaxTree, Dictionary<TextSpan, MemberBridgeBinding>> sites)
    {
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax access) continue;
                var bound = model.GetSymbolInfo(invocation).Symbol;
                if (bound != null && bound is not IErrorTypeSymbol) continue;
                var receiver = TypeOf(access.Expression, model);
                if (receiver == null || receiver.TypeKind == TypeKind.Error) continue;
                var arguments = invocation.ArgumentList.Arguments;
                var argumentTypes = new List<string>(arguments.Count);
                var complete = true;
                foreach (var argument in arguments)
                {
                    var argumentType = TypeOf(argument.Expression, model);
                    if (argumentType == null || argumentType.TypeKind == TypeKind.Error)
                    {
                        complete = false;
                        break;
                    }
                    argumentTypes.Add(TypeKey(argumentType));
                }
                if (!complete) continue;

                foreach (var definition in FacadeCatalog.All.Where(provider => provider.Type == FacadeProviderType.MemberBridge))
                {
                    foreach (var binding in definition.MemberBindings)
                    {
                        if (binding.TargetMember != access.Name.Identifier.ValueText) continue;
                        if (binding.TargetClass != receiver.Name && binding.TargetClass != TypeKey(receiver)) continue;
                        if (binding.ParameterTypes.Length != argumentTypes.Count) continue;
                        var matches = true;
                        for (var i = 0; i < argumentTypes.Count; i++)
                        {
                            if (!string.Equals(binding.ParameterTypes[i], argumentTypes[i], StringComparison.Ordinal))
                            {
                                matches = false;
                                break;
                            }
                        }
                        if (!matches) continue;
                        if (!providers.Contains(definition.Id)) providers.Add(definition.Id);
                        if (!sites.TryGetValue(tree, out var bindings)) sites[tree] = bindings = new Dictionary<TextSpan, MemberBridgeBinding>();
                        bindings[invocation.Span] = binding;
                    }
                }
            }
        }
    }

    private static ITypeSymbol TypeOf(ExpressionSyntax expression, SemanticModel model)
    {
        var type = model.GetTypeInfo(expression).Type;
        if (type != null && type.TypeKind != TypeKind.Error) return type;
        return model.GetSymbolInfo(expression).Symbol as ITypeSymbol;
    }

    private static string TypeKey(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return TypeKey(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
            return "(" + string.Join(", ", tuple.TupleElements.Select(element => TypeKey(element.Type))) + ")";
        if (type.SpecialType == SpecialType.System_String) return "string";
        if (type.SpecialType == SpecialType.System_Void) return "void";
        return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
    }
}

internal static class BindingDetector
{
    internal static void Detect(Compilation compilation, IReadOnlyList<SyntaxTree> trees, HashSet<string> rules)
    {
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax access) continue;
                var owner = ReceiverType(model, access.Expression, compilation);
                var name = access.Name.Identifier.ValueText;
                var genericArity = (access.Name as GenericNameSyntax)?.TypeArgumentList.Arguments.Count ?? 0;
                if (owner == "ModAPI")
                {
                    if (name == "Register" && genericArity == 0 && invocation.ArgumentList.Arguments.Count == 1) rules.Add(LegacyApiRewriter.RuleRegisterModification);
                    else if (name == "Register" && genericArity == 1 && invocation.ArgumentList.Arguments.Count == 0) rules.Add(LegacyApiRewriter.RuleRegisterBackground);
                    else if (name == "RegisterTool" && genericArity == 1) rules.Add(LegacyApiRewriter.RuleRegisterTool);
                    else if (name == "RegisterPower" && genericArity == 1) rules.Add(LegacyApiRewriter.RuleRegisterPower);
                    else if (name == "RegisterLiquid" && genericArity == 0 && invocation.ArgumentList.Arguments.Count == 2) rules.Add(LegacyApiRewriter.RuleRegisterLiquid);
                }
            }
            foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (!assignment.IsKind(SyntaxKind.AddAssignmentExpression) && !assignment.IsKind(SyntaxKind.SubtractAssignmentExpression)) continue;
                if (assignment.Left is MemberAccessExpressionSyntax access && ReceiverType(model, access.Expression, compilation) == "ModAPI" &&
                    LegacyApiRewriter.LegacyEvents.ContainsKey(access.Name.Identifier.ValueText)) rules.Add(LegacyApiRewriter.RuleEvents);
            }
            foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                if (access.Parent is not AssignmentExpressionSyntax) continue;
                // Event +=/-= was detected semantically above; no name-only fallback for event-like members on other objects.
            }
        }
    }

    private static string ReceiverType(SemanticModel model, ExpressionSyntax receiver, Compilation compilation)
    {
        var type = model.GetTypeInfo(receiver).Type;
        if (type != null && type.TypeKind != TypeKind.Error) return type.Name;
        var compact = receiver.ToString().Replace(" ", string.Empty).TrimStart('@');
        if (compact == "ModAPI" || compact == "global::ModAPI") return "ModAPI";
        if (compact == "CatalogBehaviour" || compact == "global::CatalogBehaviour") return "CatalogBehaviour";
        if (compact == "BackgroundItemLoader" || compact == "global::BackgroundItemLoader") return "BackgroundItemLoader";
        return string.Empty;
    }
}
