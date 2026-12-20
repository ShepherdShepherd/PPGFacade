# Unity UI Extensions compatibility

People Playground 1.27 embedded Unity UI Extensions in `Assembly-CSharp.dll`.
People Playground 1.28 removed those types, so unchanged legacy C# mods using
`UnityEngine.UI.Extensions` could no longer compile.

PPGFacade supplies the official upstream library as a real binary:

```text
ppgModCompiler/runtime/PPGFacade.UIExtensions.dll
vendor/UnityUIExtensions/PPGFacade.UIExtensions.dll   (source of the payload)
```

The vendor binary is compiled from the official **Unity UI Extensions v2.3.2**
release package. It is not built from decompiled game code. Provenance, package
hash and binary hash are recorded in
[vendor/UnityUIExtensions/README.md](../vendor/UnityUIExtensions/README.md);
the BSD-3-Clause license is distributed beside it and in the installed payload.

## Coverage

The upstream assembly contains 240 public types, including controls, layout,
scrolling, tooltips, primitives, mesh effects, ColorPicker, EasingCore, Tweens,
Toggle extensions, `UIParticleSystem`, extension methods and TextMeshPro
widgets. Components are real implementations; no facade stubs are generated.

Against the older snapshot embedded in the game, this covers **223 of 227**
removed public UI types. The four unaliased old surface differences are:

- root-namespace `ColorChangedEvent` and `HSVChangedEvent`; upstream 2.3.2
  declares them under `UnityEngine.UI.Extensions.ColorPicker`
- old typo type `ExtentionMethods`; upstream uses `ExtensionMethods` and
  `UIExtensionMethods`
- nested delegate `UIVerticalScroller.IntEvent`; upstream changed that API

This is therefore an upstream binary restoration, not a byte-for-byte clone
of the game's embedded fork. Unrelated removed game internals such as
`Modification` remain facade/bridge concerns.

## Compiler and runtime behavior

- The modern runtime automatically adds the assembly to mod compiler
  references through `CompilerClient`; the service allowlists only the owned
  runtime path.
- The native 1.27 runtime does not add it because original `Assembly-CSharp`
  supplies its own embedded types. Native symbols stay preferred.
- A mod that imports the namespace without using a type does not emit a
  reference to this assembly; using a real type does.
- At runtime the bootstrap `AssemblyResolve` handler loads it from `runtime`.

## Verification

- Official v2.3.2 runtime sources compile with 0 warnings, 0 errors against
  1.28.59 Unity and TextMeshPro references.
- The binary is staged by `build.cmd`; installed payload matches SHA-256
  `44FEEEBA5ED2CE7197E0DA124F21D7DB80D946A032690648A94FF10945441068`.
- The earlier decompiler-derived implementation and source project were
  removed. No recovered game source remains in the repository.
- Live 1.28.59 probe with the official binary: compiled and loaded, added
  `UILineRenderer` and `ColorPickerControl`, and returned red from
  `HSVUtil.ConvertHsvToRgb`.
- Native 1.27.17 was verified to compile and load the original embedded types
  without referencing this compatibility DLL; a native re-run after this
  binary swap is not needed because the legacy compiler reference is
  preprocessor-excluded and the original assembly supplies all types.
