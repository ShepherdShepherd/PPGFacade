# `PPGFacade.Portable` agent reference

## Default use under PPGFacade

Do not copy helper files for a normal build. Add:

```csharp
using PPGFacade.Portable;
```

When compiling user source, the matcher sees a using directive for
`PPGFacade.Portable` or unresolved `PortableHelpers` / `NativeAccess` names and
enables provider `helper.portable`. The worker injects the canonical two
source files into that mod build. It also adds
`intercept.modapi.register-power` so `AddPower<T>` reaches the owned runtime
path. This was verified in a live mod whose compiled `AddPower` called
`CompatRuntimeApi.RegisterPowerCompat<T>`.

If the mod already declares types in namespace `PPGFacade.Portable` (for
example copied canonical source), the compiler detects the local definitions
and does not inject duplicates. Unchanged canonical files are recognized by
hash as audited compiler helpers; edited copies are ordinary user code.

## Porting to another compiler

Only when leaving PPGFacade, copy these files unchanged into the mod source
folder and add both to `Scripts`:

```text
helpers/PPGFacade.Portable/NativeAccess.cs
helpers/PPGFacade.Portable/PortableHelpers.cs
```

The namespace stays `PPGFacade.Portable`; call sites do not change. They use
only public APIs present in 1.27 and 1.28 and do not reference
`PPGModCompiler.*` or `PPGNativeRuntime.*`. Under another compiler they call its
native registration APIs and do not get PPGFacade ownership cleanup.

`PPGFacade.Portable.dll` exists for optional IDE references or non-PPGFacade
build projects. Normal PPGFacade mods should not copy it into their folder;
source injection is what enables ownership rewriting.

## API behavior and readiness

### `PortableHelpers.AddCategory`

```csharp
public static bool AddCategory(string name, string description, Sprite icon = null)
```

Returns `false` until `CatalogBehaviour.Main`/native catalog is available or
if the name already exists in catalog or modded catalog. Otherwise calls
native `ModAPI.RegisterCategory`.

### `PortableHelpers.CreateMap`

```csharp
public static Map CreateMap(
    string name, string description = "",
    Sprite thumbnail = null, Sprite preview = null,
    GameObject prefab = null, Action<Transform> instantiateOverride = null,
    string uniqueIdentity = null)
```

Creates a real `Map` ScriptableObject and fills its fields. Generates a GUID
identity when omitted.

### `PortableHelpers.AddMap`

```csharp
public static bool AddMap(Map map)
```

Returns `false` for null/already-registered identity. Assigns a GUID if the map
has no identity and calls native `MapRegistry.Register`.

### `PortableHelpers.AddPower<T>`

```csharp
public static bool AddPower<T>(
    string name, string description, Sprite icon, string parent = null)
    where T : ToolBehaviour
```

Returns `false` before `ToolLibrary.Instance` exists or when the same
type/name/parent is already present. Otherwise calls native
`ModAPI.RegisterPower<T>`. Under an automatically injected PPGFacade build the
call is rewritten to `CompatRuntimeApi.RegisterPowerCompat<T>` so power
registration can be owned.

### `NativeAccess`

Scoped reflection over private fields and non-virtual private methods of types
declared in the running game's `Assembly-CSharp`. Representative calls:

```csharp
float value = NativeAccess.GetField<float>(instance, "privateField");
NativeAccess.SetField(instance, "privateField", value);
NativeAccess.Call(instance, "PrivateMethod", argument);
var stat = NativeAccess.GetStaticField<int>(typeof(CatalogBehaviour), "privateStatic");
```

It rejects members outside the running game assembly, non-private members,
open generic methods, and signatures involving IO/reflection/interop/networking/
diagnostics/security/serialization/XML or known loader internals. It is a
restricted helper, not a sandbox or permission system.

## Current ownership caveats

These are implementation limits to account for in mods and compiler work:

- `AddPower<T>` ownership depends on `LegacyActivationContext.Current`, which
  is a thread-static owner set during synchronous `OnLoad`, `Main`, `OnUnload`,
  registration callbacks, and similar PPGFacade-controlled invocations.
  Calling `AddPower` later from `Update`, a UI button callback, a coroutine
  continuation, or arbitrary async callback may register the power without an
  owner, so hot reload will not clean it up. Prefer synchronous registration in
  `Main`/`OnLoad` and verify reload.
- `AddCategory` and `AddMap` currently call native global registries directly.
  They are not yet tracked by `CompatRuntimeApi.ReleaseOwner`; a reload can
  leave stale globally registered entries. Do not assume simply calling them
  again after reload is safe. Design idempotence and verify in a live probe.
- `AddCategory` and `AddPower` are readiness-gated and return `false`; they do
  not queue until ready. Retry only when the catalog/tool library is actually
  ready (usually from `Main` for category/power).
- A directly referenced prebuilt helper DLL under another compiler is not
  rewritten for ownership. Under PPGFacade source injection is preferred.

Do not silently swallow `false` from registration helpers; log or surface the
result. Existing category/map cleanup is a known compiler gap, not intended
mod-author responsibility.
