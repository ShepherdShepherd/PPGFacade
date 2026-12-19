using System.Collections.Generic;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

internal static class ApiContracts
{
    internal static List<ApiBinding> Probe(IReadOnlyList<string> references)
    {
        var native = GameApi.HasType(references, "ModAPI");
        var bindings = new List<ApiBinding>
        {
            Binding("game.api.generation", native ? "native-1.27-api.direct-with-narrow-adapters.v1" : "modern-1.28-types.facade.v1", native ? "probe found matching original Modification/ModAPI surface; no source-shadowing facade needed" : "probe found missing legacy Modification/API shape; generate facade"),
            Binding("modapi.modification.register", native ? "PPGNativeRuntime.own-queue-via-compiler-adapter.v1" : "PPGNativeRuntime.own-queue.v1", native ? "narrow call-site rewrite redirects ModAPI.Register(Modification) to our queue; other native APIs stay direct" : "generated facade Register(SpawnableModification); owner-scoped pending list"),
            Binding("legacy.loader.compile-mod-removed", native ? "game.native-existing.v1" : "PPGNativeRuntime.compiler-bridge.v1", native ? "1.27 retains original BackgroundItemLoader.CompileMod/ProcessModCompilationResult" : "extension wraps instance CompileMod/ProcessModCompilationResult into real compiler request and Assembly.Load"),
            Binding("modapi.background.register", "PPGNativeRuntime.own-queue.v1", native ? "narrow generic call-site adapter; owner-scoped pending list" : "generated compatibility wrapper; owner-scoped pending list"),
            Binding("modapi.liquid.register", native ? "PPGNativeRuntime.own-registry.v1" : "unsupported", native ? "narrow call-site adapter records owner and writes Liquid registry" : "native ModAPI missing"),
            Binding("modapi.asset.load", native ? "PPGOriginal.ModAPI.native-context.v1" : "unsupported", native ? "native ModAPI symbol present" : "native ModAPI missing"),
            Binding("modapi.input.register", native ? "PPGOriginal.ModAPI.native-context.v1" : "unsupported", native ? "native ModAPI symbol present" : "native ModAPI missing"),
            Binding("modapi.tool-power.register", native ? "PPGNativeRuntime.own-tool-library.v1" : "unsupported", native ? "narrow generic call-site adapter writes current ToolLibrary collections" : "native ModAPI missing"),
            Binding("modapi.events.legacy", native ? "PPGNativeRuntime.own-event-bridge.v1" : "unsupported", native ? "owner-scoped subscriptions through stable native event fields" : "native ModAPI missing")
        };
        return bindings;
    }

    private static ApiBinding Binding(string contract, string implementation, string evidence) =>
        new() { Contract = contract, Implementation = implementation, Evidence = evidence };
}
