# Mod authoring, lifecycle, and debugging

## Project shape

PPGFacade accepts the legacy source-mod shape:

```text
<game root>\FacadeMods\dev\MyMod\
  mod.json
  Entry.cs
  ...
```

For ordinary use omit `dev`: `<game root>\FacadeMods\MyMod\`. PPGFacade never
scans the native `Mods\` folder. A mod may include images or other assets, but
the compiler only compiles listed `.cs` files plus source its demand matcher
injects.

Typical `mod.json`:

```json
{
  "Name": "My Mod",
  "Author": "Author Name",
  "Description": "Short description",
  "ModVersion": "1.0.0",
  "GameVersion": "1.28.59",
  "EntryPoint": "MyMod.Entry",
  "Scripts": ["Entry.cs"],
  "Active": true
}
```

Recognized manifest fields are `Name`, `Author`, `Description`, `ModVersion`,
`GameVersion`, `EntryPoint`, `Scripts`, `Tags`, `Active`, `ThumbnailPath`,
`CreatorUGCIdentity`, `UGCIdentity`, and optional `AssemblyName`.

Rules:

- `EntryPoint` is the full namespace-qualified type name, without assembly.
- `Scripts` are relative source paths; every needed source file must be listed.
- Use a unique namespace and type names to avoid colliding with other mods or
  the game.
- `Active` controls whether an ordinary mod is enabled. Development mods are
  loaded from `dev` and hot-reloaded on source changes, but may still be
  disabled by state; use `ppgdev status <name>` rather than guessing.
- A mod that needs language features must target APIs available in the current
  C# language/compiler. All normal game references plus the current runtime
  helpers are supplied by the compiler.

## Entry type and lifecycle

The simplest entry is a `MonoBehaviour`:

```csharp
using UnityEngine;

namespace MyMod
{
    public class Entry : MonoBehaviour
    {
        public static void OnLoad()
        {
            Debug.Log("My Mod loaded");
        }

        public static void Main()
        {
            Debug.Log("My Mod catalog hook");
        }

        public static void OnUnload()
        {
            Debug.Log("My Mod unloaded");
        }
    }
}
```

PPGFacade looks up the `EntryPoint` type and invokes compatible static methods
if present:

- `OnLoad()` runs once per loaded generation, including a hot-reloaded one.
- `Main()` runs when the native catalog is available and again after a native
  catalog rebuild. **Treat it as repeatable/idempotent.** Do not assume it runs
  exactly once per generation.
- `OnUnload()` runs during release/disable/reload if the generation had run
  `OnLoad`.
- If the entry derives from `MonoBehaviour`, its normal Unity methods such as
  `Start`, `Update`, `Awake`, and `OnDestroy` also run on a generated host.
  Only instantiate components from the mod's own loaded types.

`OnLoad` is early. A map registry may be available while UI catalog and
`ToolLibrary.Instance` are not. `Main` is the catalog-ready hook. For helper
registration readiness rules, see `portable-helpers.md`.

Keep registration in the intended hook:

```csharp
using PPGFacade.Portable;
using UnityEngine;

namespace MyMod
{
    public class Entry : MonoBehaviour
    {
        public static void OnLoad()
        {
            Map map = PortableHelpers.CreateMap(
                "My Map", "A compatibility-safe custom map",
                uniqueIdentity: "my-mod-map");
            Debug.Log("map added: " + PortableHelpers.AddMap(map));
        }
    }
}
```

## Native API first

Write ordinary C# against the installed game API. If Roslyn finds a native
type/member with a matching signature, PPGFacade does not wrap it. A mod that
uses a newly introduced 1.28 API still compiles directly when that symbol
exists. Conversely an old mod that only uses surviving APIs needs no facade.

Do not reintroduce old APIs at their original names to bypass an actual type
system issue unless the compiler's provider architecture supports it. Do not
invent methods on a native class; use a member bridge or a new helper instead.

## Portable helpers

Modern new code can use `PPGFacade.Portable` with no file copying:

```csharp
using PPGFacade.Portable;
```

The compiler sees the demand, enables `helper.portable`, injects the canonical
helpers into that build, and adds ownership interception for `AddPower<T>`.
Only when porting the same mod to another compiler should the two files from
`helpers/PPGFacade.Portable` be copied into the mod unchanged. Do not vendor
them while developing under PPGFacade unless testing the portability path.

Available public helpers:

- `PortableHelpers.AddCategory(string name, string description, Sprite icon = null)`
- `PortableHelpers.CreateMap(string name, string description = "", Sprite thumbnail = null, Sprite preview = null, GameObject prefab = null, Action<Transform> instantiateOverride = null, string uniqueIdentity = null)`
- `PortableHelpers.AddMap(Map map)`
- `PortableHelpers.AddPower<T>(string name, string description, Sprite icon, string parent = null) where T : ToolBehaviour`
- `NativeAccess` scoped reflection for private members of the running game
  assembly, for example `GetField<T>(object, string)`,
  `SetField(object, string, object)`, `Call(object, string, params object[])`,
  `GetStaticField<T>(Type, string)`, and corresponding static call helpers.

Readiness and ownership caveats are important; read
`portable-helpers.md` before relying on them in a hot-reloaded mod.

## What the compiler supplies automatically

On modern targets the compiler adds references to:

- normal Unity and game assemblies from `People Playground_Data\Managed`
- `PPGFacade.Portable` only for helper injection; it is source, not a reference
  the mod should copy
- the compiler-owned runtime assembly
- `PPGFacade.UIExtensions.dll` on modern targets, restoring the removed UI
  Extensions library. Native 1.27 does not add it because its game assembly
  still contains the embedded types.

Legacy helper namespace `PPGModCompiler.Api` is compiler-specific. New mods
should prefer `PPGFacade.Portable`, not `PPGModCompiler.Api.*`.

## Security, Trust, and diagnostics

The worker checks suspicious constructs before emitting executable bytes. It
may reject reflection, dynamic code, unsafe/native interop, or other constructs
by policy. The default policy rejects suspicious code. A legitimate mod that
needs a flagged capability can be reviewed through the normal Trust flow; this
is the user's decision, not the agent's. Editing `runtime.json` to disable the
policy affects the whole installation and should not be done to make a mod pass
without the user's explicit request.

Trust binds mod content and the effective toolchain/adapters. Any source,
dependency, runtime, game target, provider, or policy change may invalidate
it. Trust never elevates a mod beyond the game process's normal privileges.

Useful logs:

```text
<game root>\ppgModCompiler\logs\runtime.log
<game root>\ppgModCompiler\logs\compiler-YYYYMMDD.log
%USERPROFILE%\AppData\LocalLow\Studio Minus\People Playground\Player.log
```

Typical phases:

- `Queued` / `Compiling`: wait for the async pipeline.
- `Loaded`: assembly loaded; lifecycle hooks can run.
- `Failed`: read full compiler/runtime message. A missing native symbol is a
  compile error, not something to hide with a broad facade.
- `Suspicious`: policy blocked emission; inspect findings and report them.
- Disabled: enabled state is off.

The developer command `ppgdev` can query the running game:

```text
ppgdev status MyMod
ppgdev mods
ppgdev reload MyMod
ppgdev tail 80
```

`ppgdev skill ...` works offline without a running game. If `ppgdev status`
returns an error, use the log files above.

## Debugging checklist

1. Confirm `mod.json` parses and `EntryPoint`/`Scripts` match actual names.
2. Read the first Roslyn error and verify the signature against the installed
   `Assembly-CSharp.dll`; do not assume a symbol is missing from memory.
3. If the error names a missing old type/member, determine whether a facade,
   member bridge, helper, or ownership rule applies (see `facade-system.md`).
4. Fix only the demonstrated gap. Avoid broad try/catch around registration or
   fake success values that hide failure.
5. Hot reload the dev mod and inspect phase plus logs. Verify cleanup by
   disabling/re-enabling and checking for duplicates, stale entries, or leaked
   owned registrations.

## Scope and compatibility limits

- Only legacy source mods with `mod.json` are compiled.
- Native registry-schema/mixed-schema mods and precompiled DLL-only mods are
  intentionally unsupported. This is a loader-format boundary, not an API-age
  limit.
- Source compatibility does not prove behavioral equivalence. Private field
  layouts, reflection strings, timing, serialization, and engine-version
  behavior can still differ.
- PPGFacade is a third-party beta. Do not promise universal compatibility or
  official support.
