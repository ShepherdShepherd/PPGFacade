# Facade Provider 类型与当前目录

状态：当前实现清单，2026-12-19。机器可读版本由 `PPGCompilerWorker --list-facades` 生成，保存在 [facade-providers.json](facade-providers.json)。

## Provider 类型

`FacadeProviderDefinition` 不再用自由文本 `Kind` 或版本名描述包装对象。它包含：

| 字段 | 含义 |
|---|---|
| `Id` | 稳定 provider 标识；需求匹配器按它启用提供者 |
| `Type` | `Facade`、`MemberBridge` 或 `Helper` |
| `ProvidedType` | 暴露给 mod 源码的兼容类或命名空间 |
| `Provides` | 对外提供的类型、成员符号；member bridge 同时列出消费者可见的目标成员契约和实际 adapter 符号 |
| `MemberBindings` | member bridge 的精确映射：目标类、目标成员、参数类型、adapter 类与方法、调用形态 |
| `TargetClass` | 包装/访问的当前原生目标类 |
| `TargetMethods` / `TargetFields` / `TargetProperties` | 绑定到目标类的成员 |
| `AdditionalRequirements` | 目标绑定之外的运行时或原生依赖 |
| `Requires` | 由目标类、三类目标成员和附加依赖统一生成的必需符号；匹配器在激活 provider 前验证真实引用中的类型、成员、方法和签名，缺失时不注入并报告不可用原因 |

`Provides` 与 `Requires` 都由强类型 `FacadeSymbol` 构成：

```text
N:namespace
T:type
M:return/types and parameters : return type
F:DeclaringType.field : field type
P:DeclaringType.property : property type
E:DeclaringType.event : delegate type
```

目标成员的简短数组仍是运行时反射和需求校验的权威；日志、adapter SHA 和 JSON 清单从同一定义投影，不另写一份说明。

## 当前 facade / bridge 类

正常编译中最多只有以下三个兼容类；是否加入本次 mod 由需求匹配器决定。

| 类 | Provider 类型 | 包装对象 | Provider Id |
|---|---|---|---|
| `Modification` | `Facade` | 当前 `SpawnableModification` 数据载荷 | `facade.legacy-modification-type` |
| `PPGModCompiler.Api.ModdingCompat` | `MemberBridge` | 当前 `CatalogBehaviour` 的 spawn callback maps | `bridge.catalog-perform-mod` |
| `LegacyBackgroundItemLoaderCompat` | `MemberBridge` | 当前 `BackgroundItemLoader` 实例，转发到自有编译运行时 | `bridge.legacy-loader-compile` |

`facade.compiler-support-helpers` 的 `Type` 是 `Helper`，不算业务 facade。它会发出显式引用的编译器辅助命名空间；support bundle 当前还包含非 facade 的 `NativeAccess`、`SafeFiles`、`Safety`。`ModdingCompat` 同时是上述成员桥和 support bundle 的一部分，因此 `Provides` 列表会出现它及其公开入口，这是实际生成源码的并集。这些 `PPGModCompiler.Api.*` 类仅为 PPGFacade 兼容旧代码；新代码应使用 `helper.portable` 提供的 [PPGFacade.Portable](portable-helpers.md)：默认无需复制，只有移植到其他 compiler 时才 vendor 两个源码文件。

`SafeApiSource.Build()` 中旧的整类 `ModAPI` 遮蔽模板只保留给 `--print-safe-api` 诊断输出，不是正常编译的 provider，不在下表计数中。

## 1. `facade.legacy-modification-type`

类型：`Facade`

提供：`Modification` 独立类，采用 1.27 字段形状，不继承当前原生类型。注册时由运行时把这些字段复制到当前 `SpawnableModification`。

### Provides

```text
T:Modification
M:Modification..ctor() : System.Void
F:Modification.OriginalItem : SpawnableAsset
F:Modification.NameOverride : string
F:Modification.DescriptionOverride : string
F:Modification.NameToOrderByOverride : string
F:Modification.CategoryOverride : Category
F:Modification.ThumbnailOverride : UnityEngine.Sprite
F:Modification.InstantiateOverride : InstantiateOverride
F:Modification.BeforeSpawn : System.Action<UnityEngine.GameObject>
F:Modification.AfterSpawn : System.Action<UnityEngine.GameObject>
```

### Requires（当前 1.28 目标）

```text
T:SpawnableModification
F:SpawnableModification.OriginalItem
F:SpawnableModification.NameOverride
F:SpawnableModification.DescriptionOverride
F:SpawnableModification.NameToOrderByOverride
F:SpawnableModification.CategoryOverride
F:SpawnableModification.ThumbnailOverride
F:SpawnableModification.InstantiateOverride
F:SpawnableModification.BeforeSpawn
F:SpawnableModification.AfterSpawn
```

## 2. `bridge.catalog-perform-mod`

类型：`MemberBridge`

提供：1.27 的 `PerformMod`，以及改名后的 `PerformAfterSpawn`、`PerformBeforeSpawn`；每个入口都有 asset 对象与 asset 名称两个重载。只在目标缺失原生入口时启用：需求提取器读取未解析调用的接收者类型、成员名和实参类型，与下表的 `MemberBindings` 精确匹配，之后只改写该语法节点。

目标字段：

```text
TargetClass = CatalogBehaviour
TargetMethods = []
TargetFields = Main, beforeSpawnByAsset, afterSpawnByAsset
TargetProperties = []
```

额外需求：`ModAPI.FindSpawnable(System.String)`，用于字符串重载。

### Provides

```text
N:PPGModCompiler.Api
T:PPGModCompiler.Api.NativeAccess
T:PPGModCompiler.Api.ModdingCompat
T:PPGModCompiler.Api.SafeFiles
T:PPGModCompiler.Api.Safety
M:PPGModCompiler.Api.ModdingCompat.PerformMod(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformMod(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(System.String, UnityEngine.GameObject) : System.Void
M:CatalogBehaviour.PerformMod(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformMod(string, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformAfterSpawn(string, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformBeforeSpawn(string, UnityEngine.GameObject) : void
```

### MemberBindings

```text
M:CatalogBehaviour.PerformMod(SpawnableAsset, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformMod(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformMod(string, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformMod(string, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformAfterSpawn(string, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(string, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : void
M:CatalogBehaviour.PerformBeforeSpawn(string, UnityEngine.GameObject) : void
  -> M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(string, UnityEngine.GameObject) : void
```

### Requires

```text
T:CatalogBehaviour
F:CatalogBehaviour.Main
F:CatalogBehaviour.beforeSpawnByAsset
F:CatalogBehaviour.afterSpawnByAsset
M:ModAPI.FindSpawnable(System.String) : SpawnableAsset
```

## 3. `bridge.legacy-loader-compile`

类型：`MemberBridge`

提供：1.28 已删除的 `BackgroundItemLoader.CompileMod` 与 `ProcessModCompilationResult` 兼容扩展方法，转交我们的 `CompatRuntimeApi`。需求侧看到的是目标实例调用；匹配后改写为静态扩展方法调用，并把原 receiver 作为 adapter 的第一个实参。

目标字段：

```text
TargetClass = BackgroundItemLoader
TargetMethods = []
TargetFields = []
TargetProperties = []
```

### Provides

```text
N:PPGModCompiler.Api
T:PPGModCompiler.Api.NativeAccess
T:PPGModCompiler.Api.ModdingCompat
T:PPGModCompiler.Api.SafeFiles
T:PPGModCompiler.Api.Safety
M:PPGModCompiler.Api.ModdingCompat.PerformMod(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformMod(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(System.String, UnityEngine.GameObject) : System.Void
T:LegacyBackgroundItemLoaderCompat
M:LegacyBackgroundItemLoaderCompat.CompileMod(BackgroundItemLoader, ModMetaData) : Task<(ModCompilationResult, ModScript)>
M:LegacyBackgroundItemLoaderCompat.ProcessModCompilationResult(BackgroundItemLoader, (ModCompilationResult, ModScript), ModMetaData) : System.Void
M:BackgroundItemLoader.CompileMod(ModMetaData) : Task<(ModCompilationResult, ModScript)>
M:BackgroundItemLoader.ProcessModCompilationResult((ModCompilationResult, ModScript), ModMetaData) : void
```

### MemberBindings

```text
M:BackgroundItemLoader.CompileMod(ModMetaData) : Task<(ModCompilationResult, ModScript)>
  -> M:LegacyBackgroundItemLoaderCompat.CompileMod(BackgroundItemLoader, ModMetaData) : Task<(ModCompilationResult, ModScript)>
M:BackgroundItemLoader.ProcessModCompilationResult((ModCompilationResult, ModScript), ModMetaData) : void
  -> M:LegacyBackgroundItemLoaderCompat.ProcessModCompilationResult(BackgroundItemLoader, (ModCompilationResult, ModScript), ModMetaData) : void
```

### Requires

```text
T:BackgroundItemLoader
T:ModAPI
M:PPGNativeRuntime.CompatRuntimeApi.CompileMod(BackgroundItemLoader, ModMetaData) : Task<(ModCompilationResult, ModScript)>
M:PPGNativeRuntime.CompatRuntimeApi.ProcessModCompilationResult(BackgroundItemLoader, (ModCompilationResult, ModScript), ModMetaData) : System.Void
```

## 4. `facade.compiler-support-helpers`

类型：`Helper`，不是 facade 类。仅当源码显式引用 `PPGModCompiler.Api` 时启用。

目标字段：

```text
TargetClass = null
TargetMethods = []
TargetFields = []
TargetProperties = []
```

### Provides

当前发出完整 support bundle，因此符号集合与 `bridge.catalog-perform-mod` 相同：

```text
N:PPGModCompiler.Api
T:PPGModCompiler.Api.NativeAccess
T:PPGModCompiler.Api.ModdingCompat
T:PPGModCompiler.Api.SafeFiles
T:PPGModCompiler.Api.Safety
M:PPGModCompiler.Api.ModdingCompat.PerformMod(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformMod(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformAfterSpawn(System.String, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(SpawnableAsset, UnityEngine.GameObject) : System.Void
M:PPGModCompiler.Api.ModdingCompat.PerformBeforeSpawn(System.String, UnityEngine.GameObject) : System.Void
```

### Requires

```text
T:ModAPI
```

## 5. `helper.portable`

类型：`Helper`。源码只在 mod 请求 `PPGFacade.Portable` 时按需注入；默认开发不需要把 helper 复制进 mod。显式声明了本地 `PPGFacade.Portable` 类型（例如已 vendor 规范文件）时不重复注入。生成源码仍使用同一套规范 `NativeAccess` 与 `PortableHelpers`；同时自动加入 `intercept.modapi.register-power`，让 `AddPower<T>` 进入归属托管。完整清单见 [portable-helpers.md](portable-helpers.md)。

### Provides

```text
N:PPGFacade.Portable
T:PPGFacade.Portable.NativeAccess
T:PPGFacade.Portable.PortableHelpers
M:PPGFacade.Portable.PortableHelpers.AddCategory(System.String, System.String, UnityEngine.Sprite) : System.Boolean
M:PPGFacade.Portable.PortableHelpers.CreateMap(System.String, System.String, UnityEngine.Sprite, UnityEngine.Sprite, UnityEngine.GameObject, System.Action<UnityEngine.Transform>, System.String) : Map
M:PPGFacade.Portable.PortableHelpers.AddMap(Map) : System.Boolean
M:PPGFacade.Portable.PortableHelpers.AddPower<T>(System.String, System.String, UnityEngine.Sprite, System.String) : System.Boolean
```

另有 `NativeAccess` 的泛型/非泛型字段读取、写入、实例与静态调用方法，机器清单见 [facade-providers.json](facade-providers.json)。

### Requires

```text
T:ModAPI
T:ToolBehaviour
T:ToolLibrary
T:CatalogBehaviour
T:MapRegistry
```

## 生成与核验

```powershell
dotnet .\tools\worker-facade-inventory\PPGCompilerWorker.dll --list-facades
```

该命令直接读取已编译的强类型 `FacadeCatalog`，输出每个 provider 的 `type`、`providedType`、`provides`、`targetClass`、`targetMethods`、`targetFields`、`targetProperties`、`requires` 与 `binds`。更新 provider 后重新生成本页与 JSON；运行时绑定日志中的 `type`、`providedType`、`provides`、`requires`、`binds` 使用同一 `CanonicalBinding()`。
