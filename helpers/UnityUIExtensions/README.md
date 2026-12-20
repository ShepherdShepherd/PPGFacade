# Unity UI Extensions compatibility library

People Playground 1.27 embedded Unity UI Extensions inside `Assembly-CSharp.dll`.
People Playground 1.28 removed it, so legacy C# mods referencing
`UnityEngine.UI.Extensions`, `UnityEngine.UI.Extensions.ColorPicker`,
`UnityEngine.UI.Extensions.EasingCore`, `UnityEngine.UI.Extensions.Tweens`,
`ExtensionsToggle`, or `ReturnKeyTriggersButton` stopped compiling.

This project restores those real components as `PPGFacade.UIExtensions.dll`
instead of compile-only facades. The sources under `src/` are the library
recovered from the game's 1.27.17 assembly, so serialized fields and component
behavior stay faithful. Four decompiler-generated explicit `transform` getter
methods were rewritten into explicit property implementations for the current
C# compiler; no runtime logic was changed.

Upstream project and license: [Unity UI Extensions](https://github.com/Unity-UI-Extensions/com.unity.uiextensions),
BSD-3-Clause. See [LICENSE.md](LICENSE.md).

The modern PPGFacade runtime adds the built DLL to mod compiler references.
The native 1.27 runtime does not add it because its original
`Assembly-CSharp.dll` still provides those types. At runtime the bootstrap
assembly resolver loads the DLL from `ppgModCompiler/runtime`.
