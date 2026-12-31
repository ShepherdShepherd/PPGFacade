---
name: people-playground-modding
description: Develop and debug legacy C# People Playground mods with PPGFacade. Use for mod.json layout, EntryPoint lifecycle, portable helpers, compile/runtime diagnostics, compatibility provider selection, and deciding whether a missing API needs a facade, member bridge, helper, or no compatibility code at all.
---

# People Playground modding with PPGFacade

This is the offline skill shipped inside the PPGFacade compiler. Read it before
editing or diagnosing a mod. It explains how to work with the installed game;
it does not contain or embed game source code.

## Ground rules

- PPGFacade is a local compatibility tool, not the official mod loader. Never
  represent it as endorsed by the game author.
- Do not upload executables, assemblies, installers, or C# source to the Steam
  Workshop. Packing an assembly into another format does not change that rule.
- Mods are trusted native code running with the user's privileges. A policy
  pass or a Trust entry is not a sandbox. Do not help bypass policy, Trust, or
  moderation.
- The supported input is a legacy `mod.json` plus readable C# source files.
  Modern registry-schema mods, mixed-schema mods, and DLL-only mods are outside
  this compiler's scope.
- Do not copy decompiled game code into a mod, repository, skill, or generated
  artifact. Decompilation is for understanding an API on the local machine;
  write original code and proper compatibility shims instead.

## Fast workflow

1. Identify the game root and target game version. Prefer the installed
   `People Playground_Data\Managed\Assembly-CSharp.dll` as the symbol source of
   truth. Never assume an old symbol still exists.
2. Put a development mod under:

   ```text
   <game root>\FacadeMods\dev\<mod>\mod.json
   ```

   Ordinary user mods live under `FacadeMods\<mod>\`; do not use the stock
   `Mods\` folder, which belongs to the native/official loader.
3. Start with a small, original `Entry` MonoBehaviour or static entry class and
   a source-only `mod.json`.
4. Launch the game normally. PPGFacade compiles, loads, and hot-reloads the dev
   mod. Use `ppgdev` from `<game root>\ppgModCompiler\devkit` for status and
   runtime inspection.
5. Read the real compilation diagnostic before editing. Do not add compatibility
   code just because an API sounds old; Roslyn binds native symbols directly.

Need exact manifest fields, lifecycle, examples, and diagnostics? Read
[references/mod-authoring.md](references/mod-authoring.md).

## Decide before adding compatibility code

Classify the failure first:

| Failure | Correct response |
|---|---|
| Roslyn resolves a public symbol in the installed game | Use the native API. No facade or bridge is needed. |
| A call fails because a still-present type removed/renamed a member | Consider an existing member bridge; otherwise design a new one. |
| A whole old type is missing and mods construct/use it as a data shape | Consider a type-level facade. |
| A missing helper API can be provided as new compiler source | Consider a `Helper` provider, or use portable helpers. |
| A native API exists but registration must be owned and cleaned up | Need an ownership interception rule, not a facade. |
| A required library such as Unity UI Extensions is absent | Use/restore a real library assembly, not hundreds of fake facade classes. |
| The mod needs new registry schema or precompiled DLL loading | Stop: unsupported product scope, do not fake it with a facade. |

Use `PPGFacade.Portable` for new code by default:

```csharp
using PPGFacade.Portable;
using UnityEngine;

namespace ExampleMod
{
    public class Entry : MonoBehaviour
    {
        public static void OnLoad()
        {
            Map map = PortableHelpers.CreateMap(
                "Example Map", "Created by a small compatibility-safe mod",
                uniqueIdentity: "example-mod-map");
            Debug.Log("example map registered: " + PortableHelpers.AddMap(map));
        }
    }
}
```

The namespace is injected automatically when requested; do not copy helper
files into a normal PPGFacade mod. Only vendor the canonical two helper files
when porting to another compiler. Helper caveats and full signatures are in
[references/portable-helpers.md](references/portable-helpers.md).

## Current compatibility system in one minute

PPGFacade is driven by actual symbol demand, not a version switch:

1. Roslyn compiles the original mod against the installed game references.
2. `SymbolDemandCollector` records missing types. `BindingDetector` notices
   ownership-sensitive `ModAPI` calls and events.
3. For an unresolved instance call, the member-bridge matcher compares receiver
   type, method name, argument types, and argument count against explicit
   `MemberBindings`.
4. Candidate providers must pass `Requires` validation against real referenced
   types/members/method signatures. A failed requirement removes that provider
   and reports why.
5. Selected providers add generated compatibility source or rewrite only the
   matched call site. `LegacyApiRewriter` separately redirects matched native
   `ModAPI` calls to `CompatRuntimeApi`.
6. Policy scan, emitted metadata verification, adapter identity, cache and Trust
   all bind to the same provider/rule selection.

Current provider IDs:

| ID | Kind | Purpose |
|---|---|---|
| `facade.legacy-modification-type` | Facade | Emits old standalone `Modification` field shape; runtime copies fields into current `SpawnableModification`. |
| `bridge.catalog-perform-mod` | Member bridge | Rewrites removed `CatalogBehaviour.PerformMod/BeforeSpawn/AfterSpawn` calls to `PPGModCompiler.Api.ModdingCompat`. |
| `bridge.legacy-loader-compile` | Member bridge | Forwards removed `BackgroundItemLoader` compile/result calls to PPGFacade's runtime. |
| `facade.compiler-support-helpers` | Helper | Supplies explicitly requested `PPGModCompiler.Api.*` support source. It is PPGFacade-specific, not a portable SDK. |
| `helper.portable` | Helper | Injects canonical `PPGFacade.Portable.NativeAccess` and `PortableHelpers` when requested; adds owned `RegisterPower` interception. |

Ownership interception currently covers `ModAPI.Register(Modification)`,
generic `Register<T>()` backgrounds, `RegisterTool<T>`, `RegisterPower<T>`,
`RegisterLiquid(id, liquid)`, and the known legacy `ModAPI.*` event
subscriptions. It applies only when the matching binding rule was detected.

For architecture, exact facade fields, bridge contracts, ownership behavior,
known gaps, and when to extend the compiler, read
[references/facade-system.md](references/facade-system.md).

## Inspecting game APIs without shipping game code

Use ILSpy, dnSpyEx, or another local decompiler only as a research tool, for
example `ilspycmd <Assembly-CSharp.dll> -t <TypeName>`. Read signatures and call
flow, then write your own implementation. Keep any temporary decompiler output
outside the repository and delete it when finished. Do not copy decompiled
method bodies, including renamed copies. See
[references/api-research.md](references/api-research.md) for safer metadata
first workflows and the decompilation boundary.

## Useful installed commands

Run from `<game root>\ppgModCompiler\devkit` or put it on `PATH`:

```text
ppgdev status <mod>          current phase/message
ppgdev reload <mod>          request dev hot reload
ppgdev enable <mod>          enable a known mod
ppgdev disable <mod>         disable and release its generation
ppgdev mods                  list discovered mods
ppgdev tail 80               tail runtime console lines
ppgdev skill list            list compiler-bundled agent skills
ppgdev skill show people-playground-modding
ppgdev skill show people-playground-modding facade-system
```

If the runtime is not running, inspect:

```text
<game root>\ppgModCompiler\logs\runtime.log
<game root>\ppgModCompiler\logs\compiler-*.log
%USERPROFILE%\AppData\LocalLow\Studio Minus\People Playground\Player.log
```

Do not edit cached compiled output or the policy/Trust files to make a failure
disappear. Fix source, or report the compiler bug with reproduction evidence.

## References bundled with this skill

- [references/mod-authoring.md](references/mod-authoring.md): manifest,
  lifecycle, dev loop, diagnostics, safety, and minimal working patterns.
- [references/portable-helpers.md](references/portable-helpers.md): API,
  readiness, ownership caveats, and when to vendor for another compiler.
- [references/facade-system.md](references/facade-system.md): complete current
  provider/bridge/interception model and extension rules.
- [references/api-research.md](references/api-research.md): metadata and
  decompiler research workflow without copying implementation.
