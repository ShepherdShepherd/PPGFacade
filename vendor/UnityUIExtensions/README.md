# Unity UI Extensions binary

`PPGFacade.UIExtensions.dll` is compiled from the official Unity UI Extensions
**v2.3.2** release, not from code decompiled out of People Playground.

- Official project: <https://github.com/Unity-UI-Extensions/com.unity.uiextensions>
- Official release: <https://github.com/Unity-UI-Extensions/com.unity.uiextensions/releases/tag/v2.3.2>
- Upstream package used: `UnityUIExtensions-2.3.2.unitypackage`
- Package SHA-256: `5F48FB6C90D7CC6B663BFD6EF799AF860235ECA647D1D56B6596BEF43F67BA57`
- Binary SHA-256: `44FEEEBA5ED2CE7197E0DA124F21D7DB80D946A032690648A94FF10945441068`

Build inputs were the upstream `Runtime/Scripts/**/*.cs` files from that
package (Editor scripts excluded), targeting `netstandard2.1` with
`UNITY_5_3_OR_NEWER` defined and referenced against the installed 1.28.59
Unity/TextMeshPro assemblies. No upstream source is stored in this repository;
only the compiled BSD-3-Clause binary and its license are redistributed.

The assembly contains 240 public types. It covers 223 of the 227 public UI
types removed from the game's older embedded snapshot. Four old surface
differences are not aliased: root-namespace `ColorChangedEvent` and
`HSVChangedEvent` (upstream 2.3.2 moved them into
`UnityEngine.UI.Extensions.ColorPicker`), the old `ExtentionMethods` spelling,
and nested `UIVerticalScroller.IntEvent`.

License: see [LICENSE.md](LICENSE.md), BSD-3-Clause.
