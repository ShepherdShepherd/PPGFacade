# Inspecting the installed game without copying code

PPGFacade's compiler references the actual installed game assemblies. That is
the primary API source of truth. This skill intentionally bundles **no
decompiled game source**. Do not add it to any mod, generated provider, or the
compiler.

## Start with metadata and live behavior

Prefer, in order:

1. The Roslyn/compiler diagnostic: exact missing type/member and target line.
2. A metadata view of the installed assembly: type names, method signatures,
   base types, fields, interfaces, attributes, and assembly references. Reflection
   metadata or a decompiler's API/type-system view is usually enough.
3. Runtime inspection with PPGFacade's developer CLI against a tiny local probe.
4. Decompiling a specific type solely to understand call flow when metadata is
   insufficient.

The current game assembly is normally:

```text
<game root>\People Playground_Data\Managed\Assembly-CSharp.dll
```

Unity modules are siblings in that `Managed` directory. PPGFacade's runtime
also owns generated compatibility assemblies under
`<game root>\ppgModCompiler\runtime`; those are not substitutes for the game.

If PPGFacade has recorded a capability profile in a local test version, it may
be under `FacadeMods\adapter-profiles\adapter-profile.json`. For a new build or
from source checkout, the compiled worker can probe a target:

```text
dotnet PPGCompilerWorker.dll --probe <Assembly-CSharp.dll> [probe-cache-directory]
```

The result is JSON about the matched runtime adapter, target assembly hash, and
API capabilities. This is local research; do not assume another game version
will match the same profile.

## Local decompilation for understanding only

ILSpy, dnSpyEx, JetBrains dotPeek, and similar tools can show selected types.
For a terminal workflow, install/use ILSpy's command-line tool locally, for
example:

```powershell
dotnet tool install --global ilspycmd
ilspycmd "<game root>\People Playground_Data\Managed\Assembly-CSharp.dll" -t CatalogBehaviour
```

Consult `ilspycmd --help` for your installed version: options can write a whole
project or decompile a single type. If using a GUI, open the local DLL and
navigate to one type.

Rules for agents:

- Ask/confirm only what you need: e.g. "does this method still exist and what
  does it call?" or "which fields are serialized?" Do not bulk dump the game.
- Keep any temporary output in an OS temp directory outside the repository or
  mod. Delete it when finished.
- Never commit, copy, paste, lightly rename, or mechanically translate
  decompiled method bodies into a mod, facade, helper, or library. That is
  copying implementation, not interoperability research. Write original code
  from observable public behavior/signatures and document your source.
- Do not redistribute decompiled assemblies or extracted game code. If an API
  library is genuinely open source, use its official upstream release and
  license rather than a decompiled copy.
- Respect applicable licenses and local law. Decompilation permissions differ
  by jurisdiction and EULA. This skill tells you how to inspect for compatibility;
  it is not legal advice or permission to copy.

## What to record for compatibility work

When investigating a failing mod, record:

```text
Target game version:
Assembly-CSharp SHA-256:
Mod source + exact compiler diagnostic:
Missing or mismatched symbol:
Does the type still exist natively?
Does a different signature or renamed member exist?
What runtime behavior must the adapter preserve?
Which provider category is appropriate?
```

Do not rely on a changelog alone. API drift includes renamed/removed public
types, moved namespaces, changed members, and changed third-party dependencies.
Conversely do not insert a facade for a symbol that Roslyn can bind natively:
that introduces unnecessary generated code and adapter identity churn.

## Useful original-evidence checks

- Compile a minimal independent C# probe against the installed assembly with
  Roslyn/`dotnet` or put a tiny mod in `FacadeMods\dev`.
- Use conditional breakpoints/logging in your own probe to see which callback
  runs. Do not instrument or alter the game installation for diagnosis.
- For a public open-source helper such as Unity UI Extensions, use the official
  project release and license, and keep the binary provenance and license in
  the payload. Do not use a decompiled game snapshot as source.
- If tooling needs a reference assembly beyond managed defaults, inspect what
  the compiler supplies and request an explicit compiler change only with a
  concrete unresolved-symbol reproduction.

## Distribution boundary

Researching local binaries does not authorize distributing them or bypassing
the game author's rules. In particular, do not upload executables, assemblies,
or C# source to the Steam Workshop, and do not hide those artifacts in custom
containers or archives. Keep PPGFacade as a local, third-party compatibility
tool and wait for/use official loader support where appropriate.
