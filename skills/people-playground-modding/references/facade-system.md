# PPGFacade provider, facade, bridge, and ownership model

This describes the current compiler architecture as shipped. Treat provider
IDs and contracts as implementation facts, not as a promise that every old game
type exists.

## Three different jobs

### Facade

A facade supplies a **type missing from the target game** with its old usable
shape. It is not just a compile placeholder. For example the legacy
`Modification` facade is a standalone class with old fields; at registration
the runtime must actually adapt its values to the current native payload.

Do not add a facade for a type that still exists natively. Do not add one for a
type that was wholly removed if it represents a real component implementation
with engine behavior (prefer a real compatibility library binary).

### Member bridge

A member bridge is for a type that still exists but a member call no longer
resolves. The compiler rewrites only matched invocation syntax nodes to a
generated adapter, leaving unrelated native calls alone. Matching is deliberately
narrow and declared as data.

### Ownership interception

Interception applies when the native API still exists and can be called, but an
unmanaged/native registration would escape PPGFacade lifecycle ownership. The
rewriter redirects the call to `CompatRuntimeApi`, which registers through the
native API while tracking what the mod owns for unload/hot reload.

Interception is separate from a facade or bridge. Do not replace a call with a
fake result; preserve native behavior while adding ownership.

Helpers are compiler-owned source conveniences, not game facades:
`facade.compiler-support-helpers` (PPGFacade-specific `PPGModCompiler.Api.*`) and
`helper.portable` (`PPGFacade.Portable`).

## Compilation pipeline

1. The runtime probes `Assembly-CSharp.dll`, selects a prepared runtime target
   profile, and gives Roslyn the game/Unity references plus compiler-owned
   runtime assemblies.
2. Roslyn initially compiles the user's original syntax trees.
3. `SymbolDemandCollector` records unresolved missing type names and diagnostics.
   `BindingDetector` records ownership-sensitive native calls: `ModAPI.Register`
   with one argument, generic `Register<T>()` with zero arguments,
   `RegisterTool<T>`, `RegisterPower<T>`, `RegisterLiquid(id, liquid)` with two
   arguments, and known event `+=`/`-=` accesses under `ModAPI`.
4. `MemberBridgeDemandCollector` looks at unresolved member-access invocations.
   It requires the receiver type, member name, argument count, and normalized
   argument types to match a binding. The raw Roslyn error alone is not enough.
5. Candidate facades/bridges/helpers are assembled into a
   `CompatibilityPlan`.
6. `ProviderRequirementValidator` checks each provider's `Requires` against real
   referenced symbols. It handles types, methods (parameter count and normalized
   parameter/return types), fields/properties/events, namespaces, and reads
   referenced PE metadata for non-public fields. A missing requirement removes
   the provider, removes its bridge sites, and appends
   `Compatibility providers unavailable: ... missing requires ...` to a failed
   compile diagnostic.
7. `FacadeCatalog.BuildSource` generates provider source:
   `Modification`, optional support helpers, UI compatibility source, and/or
   portable helper source. Generated source has a special provider syntax-tree
   path and is not treated as user-authored code.
8. `LegacyApiRewriter` rewrites marked unresolved bridge calls and selected
   native `ModAPI` ownership calls/events. For a portable provider, the generated
   helper tree is also run through the selected rules so its `AddPower<T>` calls
   `CompatRuntimeApi.RegisterPowerCompat<T>`.
9. Policy scanning and emitted PE metadata verification run on the result.
   Canonical injected helpers/providers are compiler-owned; user copies are
   scanned as ordinary code unless they exactly match canonical portable helper
   content hashes.
10. The adapter identity includes providers, generated source and ownership
    rules. Cache and Trust fingerprints bind to the toolchain, game target, and
    adapter identity.

Important consequence: **native symbols win**. A mod using a current API should
compile with no provider. "Legacy" is the source/manifest delivery format, not
the age of the API used by code.

## Current catalog

### `facade.legacy-modification-type`

- Kind: type facade, target `SpawnableModification`.
- Demand: unresolved `Modification` type in legacy source.
- Provides: standalone `Modification` with a parameterless constructor and the
  1.27 data fields:
  `OriginalItem`, `NameOverride`, `DescriptionOverride`,
  `NameToOrderByOverride`, `CategoryOverride`, `ThumbnailOverride`,
  `InstantiateOverride`, `BeforeSpawn`, `AfterSpawn`.
- Requires the current `SpawnableModification` type and corresponding public
  fields on it.
- Runtime binding: ownership interception of `ModAPI.Register(Modification)`
  routes to `CompatRuntimeApi.RegisterModificationCompat(object)` which copies
  the facade fields into a real `SpawnableModification` and forwards to the
  native registration flow. Direct native `SpawnableModification` registration
  remains supported.
- This is a data facade with explicit adaptation, not merely `class Modification {}`.

### `bridge.catalog-perform-mod`

- Kind: member bridge, receiver `CatalogBehaviour`.
- Removed old entries carried by the bridge: `PerformMod`,
  `PerformAfterSpawn`, `PerformBeforeSpawn`.
- Each matches two overload shapes:
  `(SpawnableAsset, GameObject)` and `(string, GameObject)`.
- Rewrites to `PPGModCompiler.Api.ModdingCompat` methods with the same names.
- Requires `CatalogBehaviour.Main`, internal `beforeSpawnByAsset` and
  `afterSpawnByAsset` maps, plus `ModAPI.FindSpawnable(string)` for the string
  form.
- Runtime adapter invokes callbacks against the current callback maps / spawn
  flow. It does not restore removed `CatalogBehaviour.LocalItems`; that needs a
  separate bridge if real demands justify it.
- Matching is exact; implicit conversions, optional arguments, generics and
  property access are not generalized by this bridge.

### `bridge.legacy-loader-compile`

- Kind: member bridge using extension-method adaptation.
- Provides `LegacyBackgroundItemLoaderCompat.CompileMod` for
  `BackgroundItemLoader.CompileMod(ModMetaData)` returning
  `Task<(ModCompilationResult, ModScript)>`.
- Provides `LegacyBackgroundItemLoaderCompat.ProcessModCompilationResult` for
  the old instance-shaped call
  `ProcessModCompilationResult((ModCompilationResult, ModScript), ModMetaData)`.
- Adapters forward to `PPGNativeRuntime.CompatRuntimeApi.CompileMod` /
  `ProcessModCompilationResult`.
- Requires `ModAPI`, the two runtime methods and the target receiver bindings.
- This exists for old loader/pipeline code; new mods should not call these
  internals. The modern registry mod loader is not emulated.

### `facade.compiler-support-helpers`

- Kind: Helper provider, generated namespace `PPGModCompiler.Api`.
- Enabled when user source explicitly references that namespace, e.g. legacy
  `ModdingCompat`, `NativeAccess`, `SafeFiles`, or `Safety`.
- Supplies compiler-specific convenience source. It includes the support bundle
  also referenced by bridge providers.
- Not a public portable SDK; new mods should use `PPGFacade.Portable`.

### `helper.portable`

- Kind: Helper provider, generated namespace `PPGFacade.Portable`.
- Enabled by a using directive for that namespace/qualified references or
  unresolved `PortableHelpers` / `NativeAccess` names, provided the mod does not
  already declare local types in that namespace.
- Injects the canonical compiler-embedded `NativeAccess.cs` and
  `PortableHelpers.cs`.
- Adds `intercept.modapi.register-power`; generated `AddPower<T>` is rewritten
  to the owned runtime method.
- Requires `ModAPI`, `ToolBehaviour`, `ToolLibrary`, `CatalogBehaviour`, and
  `MapRegistry`. A mod already vendoring definitions suppresses injection.

## Ownership rules currently implemented

`LegacyApiRewriter` recognizes native `ModAPI` member accesses by syntax and
enabled rule:

| Rule | Original API | Runtime route |
|---|---|---|
| `intercept.modapi.register-modification` | `ModAPI.Register(one-arg)` | `CompatRuntimeApi.RegisterModificationCompat` |
| `intercept.modapi.register-background` | `ModAPI.Register<T>()` | `RegisterBackgroundCompat<T>()` |
| `intercept.modapi.register-tool` | `ModAPI.RegisterTool<T>(...)` | `RegisterToolCompat<T>(...)` |
| `intercept.modapi.register-power` | `ModAPI.RegisterPower<T>(...)` | `RegisterPowerCompat<T>(...)` |
| `intercept.modapi.register-liquid` | `ModAPI.RegisterLiquid(id, liquid)` | `RegisterLiquidCompat` |
| `intercept.modapi.events` | `ModAPI.OnX += / -= handler` for known events | `CompatRuntimeApi.SubscribeEvent` / `UnsubscribeEvent` |

Known legacy event names include `OnWireCreated`, `OnPinCreated`,
`OnLinkCreated`, `OnWireDestroyed`, `OnPinDestroyed`, `OnLinkDestroyed`,
`OnItemSpawned`, `OnBeforeItemSpawned`, `OnItemRemoved`, `OnItemSelected`,
`OnItemDeselected`, `OnItemActivated`, `OnGunShot`, and `OnDeath`.

`CompatRuntimeApi` stores owned modifications, backgrounds, tools/powers,
liquids, and event subscriptions keyed by `ManagedMod`; `ReleaseOwner` removes
them during disable/reload/unload. `LegacyRegistrationBridge` also manages
catalog assets, callbacks and backgrounds and replays relevant registrations
when the native catalog is rebuilt. `Main` therefore may be re-invoked.

## Known ownership and matching limits

Do not infer guarantees beyond the implementation:

- `AddPower<T>` ownership requires `LegacyActivationContext.Current`. That is
  thread-static and set during controlled synchronous calls. A helper call from
  arbitrary `Update`/UI/async code can become untracked; verify cleanup under
  reload. A compiler fix should make owner explicit rather than relying on
  ambient state.
- `PortableHelpers.AddCategory` and `AddMap` still call native registries
  directly; they are not in `CompatRuntimeApi.ReleaseOwner`. Expect possible
  stale global entries across reload until owned wrappers are implemented.
- Native `ModAPI` calls are rewritten only for bindings detected when compiling
  user trees. Generated helper source is explicitly re-run through the rule for
  `AddPower`. A precompiled helper DLL or a call hidden behind reflection is not
  rewritten.
- Bridge matching is exact normalized type matching, not Roslyn conversion
  overload resolution. It does not cover every deleted member kind or generic
  footprint.
- `Requires` validates declared availability, not behavior. Passing provider
  requirements does not prove identical runtime semantics.
- Registry/schema support remains legacy-C#-only. The modern native registry
  loader is not implemented here.

## When extending the compiler

Only add a provider when there is a concrete unresolved symbol/demand and a
truthful runtime mapping. Do not add compatibility code preemptively for every
old public member.

Checklist:

1. Reproduce a real failing legacy source with the installed target. Capture the
   missing type/member and the desired original semantics.
2. Classify: native-covered (do nothing), facade, member bridge, helper,
   ownership interception, or real library binary.
3. Define the provider in `FacadeCatalog` with stable ID, type, `Provides`,
   `TargetClass`/member fields, `AdditionalRequirements`, and exact bindings.
4. Generate only the needed shape/source. For a member bridge implement its
   adapter runtime behavior; for owned calls extend `CompatRuntimeApi` and the
   rewriter rule.
5. `Requires` is enforced at match time. Make it precise so absent targets fail
   with a clear unavailable-provider diagnostic instead of injecting a
   half-working adapter.
6. Verify positive demand, negative non-match, missing-requirement diagnostics,
   runtime behavior, and unload/reload cleanup on fresh builds. Check adapter
   identity/logs so the provider actually activated; a successful compile alone
   may just mean native symbols were used.
7. Update machine-readable inventory (`PPGCompilerWorker --list-facades`) and
   docs. Never add decompiled game implementation as provider source.

Machine inventory in the repository is generated from the same definitions;
use it to confirm exact signatures before coding. If the installed compiler
contains a newer catalog than this skill, trust the installed definitions and
report the stale skill.
