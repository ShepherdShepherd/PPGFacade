# Portable helpers

`PPG.PortableHelpers` is a small, compiler-neutral helper assembly for People Playground mods. It never references `PPGModCompiler.*` or `PPGNativeRuntime.*`, and it only calls public game APIs that exist in both 1.27 and 1.28.

The generated `PPGModCompiler.Api.*` classes remain a PPGFacade-only compatibility convenience. New mods that want to work with multiple compilers should use the portable helpers below instead.

## Two ways to use it

### 1. Vendor the source

Copy these two files unchanged into your mod's script folder and list them in `mod.json` `Scripts`:

```text
helpers/PPG.Portable/NativeAccess.cs
helpers/PPG.Portable/PortableHelpers.cs
```

Example manifests for both loaders accept ordinary `.cs` sources. No assembly reference or PPGFacade package is required, so the same source files compile under the official compiler, PPGFacade, or another compiler.

```csharp
using PPG.Portable;
using UnityEngine;

public static class PortableExample
{
    public static void Main()
    {
        PortableHelpers.AddCategory("My Category", "Added from my mod");

        Map map = PortableHelpers.CreateMap("My Map", "Created at runtime");
        PortableHelpers.AddMap(map);

        bool added = PortableHelpers.AddPower<MyPower>("My Power", "A custom power", null);
    }
}

public class MyPower : ToolBehaviour
{
}
```

When these canonical source files are vendored unchanged under PPGFacade, they are recognized as audited portable helpers rather than suspicious mod-authored reflection. PPGFacade also rewrites the `ModAPI.RegisterPower<T>` call inside `AddPower<T>` so the registration belongs to the mod and is cleaned up on disable or hot reload. Edited copies no longer match the canonical hash and are scanned like any other mod code.

### 2. Reference the prebuilt assembly

`build.cmd` publishes:

```text
dist/ppgModCompiler/portable-helpers/PPG.PortableHelpers.dll
dist/ppgModCompiler/portable-helpers/source/NativeAccess.cs
dist/ppgModCompiler/portable-helpers/source/PortableHelpers.cs
dist/ppgModCompiler/mod-dev/PPGMod.csproj
dist/ppgModCompiler/mod-dev/PPG.PortableHelpers.dll
dist/ppgModCompiler/mod-dev/PPG.PortableHelpers.xml
```

A mod with its own compiler can reference `PPG.PortableHelpers.dll` directly. The DLL targets `netstandard2.1`, contains no PPGFacade compiler or runtime references, and was compiled successfully against both installed game versions. Under another compiler it calls that compiler's normal native APIs. Under PPGFacade, the referenced DLL works as ordinary native registration but is not rewritten for ownership cleanup; vendor the source files when automatic cleanup is wanted.

### VS Code and a `.csproj`

The game's mod format remains source files plus `mod.json`; the `.csproj` is for editor IntelliSense and an optional compile check, not a replacement mod package. Copy `dist/ppgModCompiler/mod-dev/PPGMod.csproj`, `PPG.PortableHelpers.dll`, and `PPG.PortableHelpers.xml` into your mod source folder (or point `PPGPortableHelpers` at the DLL). Open that folder in VS Code with C# Dev Kit or the C# extension. The project includes your `.cs` files by default and references the helper assembly plus common game modules with `Private=false`.

```powershell
dotnet build .\PPGMod.csproj -p:GameRoot="C:\Path\To\People Playground"
```

`PPGMod.csproj` defaults `GameRoot` to the default Steam library and looks for `PPG.PortableHelpers.dll` beside itself, then in this repository's `dist` output. Override paths without editing the project:

```powershell
dotnet build .\PPGMod.csproj `
  -p:GameRoot="D:\SteamLibrary\steamapps\common\People Playground" `
  -p:PPGPortableHelpers="C:\People Playground Modding\PPGFacade\dist\ppgModCompiler\portable-helpers\PPG.PortableHelpers.dll"
```

Add more TMP/UI/game module references to the project when your mod uses them. Do not copy the editor-check output DLL into the mod in place of source compilation; PPGFacade and the official compiler still build from your `.cs` sources.

## API

### `PortableHelpers.AddCategory(string name, string description, Sprite icon = null)`

Checks that the catalog is ready and no category with the same name already exists, then registers the category through native `ModAPI.RegisterCategory`. Returns `false` when the catalog is unavailable or the name is already registered.

### `PortableHelpers.CreateMap(...)` and `AddMap(Map map)`

`CreateMap` creates a `Map` ScriptableObject with name, description, thumbnail, preview, prefab, optional instantiate override, and unique identity (a GUID when omitted). `AddMap` registers it through native `MapRegistry.Register`, assigning a GUID when the map has no identity. It returns `false` if that identity is already registered.

### `PortableHelpers.AddPower<T>(string name, string description, Sprite icon, string parent = null)`

Checks that `ToolLibrary.Instance` is available and that the same type/name pair is not already present, then calls the native `ModAPI.RegisterPower<T>`. Returns `false` when no map has loaded yet or the power is already present.

### `NativeAccess`

Typed private-field and non-virtual private-method access over types declared in the running `Assembly-CSharp`:

```csharp
float value = NativeAccess.GetField<float>(item, "privateField");
NativeAccess.SetField(item, "privateField", value);
NativeAccess.Call(item, "PrivateMethod", argument);
var staticValue = NativeAccess.GetStaticField<int>(typeof(CatalogBehaviour), "privateStatic");
```

It obtains `Assembly-CSharp` from the game's own `CatalogBehaviour` type rather than a compiler-generated alias. It refuses other assemblies (including Steam and loader types), non-private members, open generic methods, and types whose signatures touch IO, reflection, interop, networking, diagnostics, security, serialization, XML, or known loader internals. This is a scoped reflection surface, not a sandbox.

## Compiler independence check

The helper project is built against both 1.27.17 and 1.28.59, and the compiled DLL contains no `PPGModCompiler` or `PPGNativeRuntime` references. A live 1.28.59 integration probe vendored both files unchanged, passed the safety policy and emitted-metadata verification, and successfully registered a map before any map had loaded. The category and power helpers correctly returned `false` before their native catalogs were ready; their success paths call the same native `ModAPI.RegisterCategory` and `ModAPI.RegisterPower<T>` methods documented above.
