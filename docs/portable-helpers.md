# Portable helpers

`PPGFacade.Portable` is a small, compiler-neutral helper assembly for People Playground mods. Its implementation never references `PPGModCompiler.*` or `PPGNativeRuntime.*`, and it only calls public game APIs present in both 1.27 and 1.28.

The generated `PPGModCompiler.Api.*` classes remain a legacy PPGFacade-only convenience. New mods should use `PPGFacade.Portable` instead.

## Default with PPGFacade: no files to copy

Just import the namespace and use the helpers:

```csharp
using PPGFacade.Portable;
using UnityEngine;

public static class PortableExample
{
    public static void OnLoad()
    {
        PortableHelpers.AddCategory("My Category", "Added from my mod");
        PortableHelpers.AddMap(PortableHelpers.CreateMap("My Map", "Created at runtime"));
        PortableHelpers.AddPower<MyPower>("My Power", "A custom power", null);
    }
}

public class MyPower : ToolBehaviour
{
}
```

When PPGFacade sees a `using PPGFacade.Portable;` demand (or unresolved `PortableHelpers` / `NativeAccess` references), its demand matcher enables the modular `helper.portable` provider. The worker injects the canonical helper source into that mod build and adds the `intercept.modapi.register-power` rule, so `AddPower<T>` is routed through PPGFacade's ownership handling. Nothing is copied into the mod folder and no assembly reference is needed for normal PPGFacade builds.

If the mod already declares types in `PPGFacade.Portable` (for example when porting with vendored source), the compiler detects the local definitions and does not inject duplicates.

`AddCategory` and `AddPower` return `false` until the game has created `CatalogBehaviour.Main` / `ToolLibrary.Instance`. `AddMap` works as soon as `MapRegistry` is available.

## Porting to another compiler: vendor the source

Only when moving the mod to the official compiler or another compiler, copy these two files unchanged into the mod's script folder and add them to `mod.json` `Scripts`:

```text
helpers/PPGFacade.Portable/NativeAccess.cs
helpers/PPGFacade.Portable/PortableHelpers.cs
```

The namespace stays `PPGFacade.Portable`, so the mod's `using` and calls do not change. The files compile without PPGFacade packages against both game versions and call public native APIs that other compilers already support.

If those unchanged files are also built by PPGFacade, they are recognized as audited canonical helpers by content hash rather than suspicious mod-authored reflection. `AddPower<T>` is still rewritten for ownership. Edited copies no longer match the hash and are scanned as ordinary mod code.

## Prebuilt assembly and VS Code

`build.cmd` publishes:

```text
dist/ppgModCompiler/portable-helpers/PPGFacade.Portable.dll
dist/ppgModCompiler/portable-helpers/source/NativeAccess.cs
dist/ppgModCompiler/portable-helpers/source/PortableHelpers.cs
dist/ppgModCompiler/mod-dev/PPGMod.csproj
dist/ppgModCompiler/mod-dev/PPGFacade.Portable.dll
dist/ppgModCompiler/mod-dev/PPGFacade.Portable.xml
```

The DLL targets `netstandard2.1`, has no PPGFacade compiler/runtime references, and builds against both installed game versions. It exists for editor references and for mods with their own build project. Under PPGFacade source injection is preferred because it enables ownership rewriting; a directly referenced DLL calls public native APIs but is not rewritten.

The game's mod format remains source files plus `mod.json`; `.csproj` is only for VS Code IntelliSense and an optional compile check. Copy `PPGMod.csproj`, `PPGFacade.Portable.dll`, and `PPGFacade.Portable.xml` into the mod source folder and open it with the C# extension or C# Dev Kit. The template includes all local `.cs` files and references the helper plus common Unity modules with `Private=false`.

```powershell
dotnet build .\PPGMod.csproj -p:GameRoot="C:\Path\To\People Playground"
```

`PPGMod.csproj` defaults `GameRoot` to the usual Steam location and finds the DLL beside itself or in this repository's `dist` output. Override paths without editing:

```powershell
dotnet build .\PPGMod.csproj `
  -p:GameRoot="D:\SteamLibrary\steamapps\common\People Playground" `
  -p:PPGPortableHelpers="C:\People Playground Modding\PPGFacade\dist\ppgModCompiler\portable-helpers\PPGFacade.Portable.dll"
```

## API

### `PortableHelpers.AddCategory(string name, string description, Sprite icon = null)`

Checks catalog readiness and duplicate names, then calls native `ModAPI.RegisterCategory`. Returns `false` when the catalog is unavailable or the name already exists.

### `PortableHelpers.CreateMap(...)` and `AddMap(Map map)`

`CreateMap` creates a `Map` ScriptableObject with name, description, thumbnail, preview, prefab, optional instantiate override, and identity (GUID when omitted). `AddMap` registers it through native `MapRegistry.Register` and returns `false` for a duplicate identity.

### `PortableHelpers.AddPower<T>(name, description, icon, parent = null)`

Checks `ToolLibrary.Instance` and duplicate type/name entries, then calls native `ModAPI.RegisterPower<T>`. Returns `false` before a map has loaded or when the entry already exists.

### `NativeAccess`

Typed private-field and non-virtual private-method access over types declared in the running `Assembly-CSharp`:

```csharp
float value = NativeAccess.GetField<float>(item, "privateField");
NativeAccess.SetField(item, "privateField", value);
NativeAccess.Call(item, "PrivateMethod", argument);
var staticValue = NativeAccess.GetStaticField<int>(typeof(CatalogBehaviour), "privateStatic");
```

It obtains `Assembly-CSharp` from the game's own `CatalogBehaviour` type rather than a compiler-generated alias. It refuses other assemblies (including Steam and loader types), non-private members, open generic methods, and member signature types touching IO, reflection, interop, networking, diagnostics, security, serialization, XML, or known loader internals. This is a scoped reflection surface, not a sandbox.

## Verification

- The helper project builds against both 1.27.17 and 1.28.59; the DLL contains no `PPGModCompiler` or `PPGNativeRuntime` references.
- A live 1.28.59 probe with only `Entry.cs` and `using PPGFacade.Portable;` compiled through the automatically selected `helper.portable` provider. Compiler logs confirmed `facade=helper.portable; intercept=intercept.modapi.register-power`, and the probe successfully registered a map during `OnLoad`.
- A vendored-source probe also compiled through source and emitted-metadata policy checks. Its early readiness checks returned `false` for category and power before those native catalogs existed; their success paths directly call the documented public native methods.
- The VS Code template compiled a sample mod using all helpers with 0 warnings and 0 errors.
