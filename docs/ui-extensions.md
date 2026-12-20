# Unity UI Extensions compatibility

People Playground 1.27 embedded Unity UI Extensions in `Assembly-CSharp.dll`.
People Playground 1.28 no longer contains those public types, so unchanged
legacy C# mods using `UnityEngine.UI.Extensions` fail to compile.

PPGFacade restores the library as a real separate assembly:

```text
ppgModCompiler/runtime/PPGFacade.UIExtensions.dll
```

Source and license: [helpers/UnityUIExtensions](../helpers/UnityUIExtensions).

## Coverage

The assembly contains all **227 public types** removed with the embedded UI
library, including nested enums/event classes:

- `UnityEngine.UI.Extensions` controls, effects, layouts, scrolling, tooltips,
  primitives, editors and extension helpers
- `UnityEngine.UI.Extensions.ColorPicker`
- `UnityEngine.UI.Extensions.EasingCore`
- `UnityEngine.UI.Extensions.Tweens`
- `UnityEngine.UI` Toggle extensions and `ReturnKeyTriggersButton`
- `ColorChangedEvent` and `HSVChangedEvent`

This is actual library code recovered from the 1.27.17 game assembly, not a
source-injected facade. Components remain real `MonoBehaviour` / `Graphic` /
`Selectable` subclasses with their original serialized fields, events, mesh
generation and lifecycle methods. Four decompiled explicit `transform` getters
were written as property implementations so the current compiler accepts them;
runtime logic was not changed.

It does not restore unrelated removed game internals (for example
`Modification`, which remains a facade, or removed loader/compiler status
components).

## Compiler behavior

| Target | Compiler reference |
|---|---|
| 1.28 modern runtime | Automatically adds `PPGFacade.UIExtensions.dll` to every mod compilation |
| 1.27 native runtime | Does not add it; original `Assembly-CSharp.dll` already provides the types |

The modern reference is part of the compiler's owned runtime allowlist, not a
user-supplied DLL. Merely importing the namespace does not emit an assembly
reference if no type is used; using a removed type emits a normal reference
to `PPGFacade.UIExtensions`.

At runtime the bootstrap `AssemblyResolve` handler loads the DLL from the
same `runtime` directory as `PPGNativeRuntime.dll`. The game itself still
comes from the installed 1.28 build; the compatibility DLL only supplies the
library types the new main assembly no longer defines.

## Verification

- Release build against 1.28.59: 0 warnings, 0 errors.
- Metadata comparison against the 1.27 public API dump: all 227 removed UI
  Extensions and related public types are present; none missing.
- Live 1.28.59 mod: compiled, loaded, added real `UILineRenderer` and
  `ColorPickerControl` components, and computed red via
  `HSVUtil.ConvertHsvToRgb`; output DLL referenced `PPGFacade.UIExtensions`.
- Live 1.27.17 mod using the same types: compiled and ran against the original
  embedded `Assembly-CSharp` types without duplicate-reference ambiguity.
- Real `7 Deadly Sins` corpus mod with policy temporarily relaxed for
  diagnosis: previously missing `UnityEngine.UI.Extensions.EasingCore` now
  compiles adapters successfully.
- Real `Electric Arcs & Mjolnir`: UI Extensions namespace errors are gone;
  its unrelated missing `ElectricCurrentController` remains.

## Attribution

Unity UI Extensions is developed by its upstream contributors under
BSD-3-Clause: <https://github.com/Unity-UI-Extensions/com.unity.uiextensions>.
The complete license text is kept with the source in
[LICENSE.md](../helpers/UnityUIExtensions/LICENSE.md) and must accompany binary
redistribution.
