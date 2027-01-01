# M1 项目求值与程序集归属

本页回答三个问题。两个界面分别编译了哪些文件，交付目录中的 DLL 实际引用了谁，以及哪些依赖要在运行时解析。入口、状态与副作用另见[启动](launch.md)、[账号](accounts.md)、[任务](tasks.md)、[安装](installation.md)、[退出](exit.md)和[源码边界](boundaries.md)。

## PR 与本地测量的区别

本次 PR 在 `3ee790ff` 上增加 [Headless 工程](../../PCLLF.Headless/PCLLF.Headless.csproj)，保留原有七个主体工程的编译规则。按 Git 树核对，[Core](../../src/Core/PCLLF.Core/PCLLF.Core.csproj) 的 `src/Core/PCLLF.Core/Source/**/*.cs` 通配范围由 422 个文件增加到 424 个。具体编译归属可按下方命令复查。

本页的 MSBuild、PE 和 PDB 统计来自已有 224 项变更的本地工作区及其 M2 增量。该工作区包含额外的源码拆分和链接调整。本次 PR 的两套 Main 仍分别编译[现代 ModLaunch.cs](../../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs) 与[经典 ModLaunch.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/3ee790ff3d450f2a259200593214abf8a4e140b0/src/WPF/Classic/Main/Modules/Minecraft/ModLaunch.cs)。经典端通过 [Main 工程](../../src/WPF/Classic/Main/PCLLF.Classic.csproj)链接现代的 `MmcLaunch*.cs`、`JavaRuntimeChoices.cs` 和 `LaunchDependencyCheck.cs`。[经典 WPF.Core](../../src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj) 仍编译自己的资源页与依赖检查控制器。

## 复查办法

在 Windows 仓库根目录用 .NET 10 SDK、PowerShell 7.2 或更高版本运行。已有对应产物时，直接运行第二行。SDK 不在 PATH 时，分别给两条命令追加 `--dotnet` 或 `-DotNet` 及 dotnet.exe 的路径。

```powershell
python scripts/Test-LocalCi.py --suite native --config Release
pwsh -NoProfile -File scripts/Inspect-Phase1Assemblies.ps1
$report = Get-Content -Raw artifacts/phase1/assemblies/inventory.json | ConvertFrom-Json
$modern = $report.Projects | Where-Object { $_.Properties.AssemblyName -eq 'LivingPCL' }
$classic = $report.Projects | Where-Object { $_.Properties.AssemblyName -eq 'PCLLF.Classic' }
$modern.ProjectReference | Format-Table AssemblyName,Aliases,PrivateAssets,Path
$modern.Binary.ProductReferences
$classic.Compile | Where-Object { $_.Path -in $modern.Compile.Path } | Format-Table Path,Link
$classic.Binary.Documents | Where-Object { $_ -match 'WithEventsProjected|ClassicMarkup' }
```

- [本地 CI](../../scripts/Test-LocalCi.py) 的 `native` 和 `facade` 都会构建 Main。默认检查 `src/WPF/Modern/Main/bin/local-ci/Release/net10.0-windows/` 中随同一个入口分发的 DLL 与 Portable PDB。传 `-ExistingRelease` 可单独对照 `src/WPF/Modern/Main/bin/Release/net10.0-windows/`，求值使用普通 Release 设置，另写 `inventory-release.json`。两种模式都不检查 `bin/local-ci-link`、历史 net48 工程或用户配置。
- [检查脚本](../../scripts/Inspect-Phase1Assemblies.ps1)从现代 Main 沿 `ProjectReference` 递归执行 `dotnet msbuild -getProperty -getItem`，带 `Configuration=Release`、`ContinuousIntegrationBuild=true` 和与 CI 相同的 `OutputPath`。只求值，不触发还原、构建或启动器代码。每个项目保留物理路径、求值后的 Link、条件常量、框架、包、别名、资源及友元信息。
- `Binary` 来自 PE 元数据和符号文件。`Mvid` 标识对应模块，`AssemblyRef` 是完整直接引用，`ProductReferences` 取其中同一项目图内的程序集，`BoundaryTypes` 只列关键类型，`Manifest` 保留资源名和资源容器内的键。PDB 先核对 CodeView 的 GUID 和时间戳，再用 SHA-256 对照求值的非 obj C# 源文件。源码变更、漏编和旧路径分别可从 `ChangedOrMissingInPdb`、`ExtraSourcesInPdb` 排查，二者有记录时命令失败。
- `Documents` 记录 PDB 文档名，含虚拟生成源码与有行号映射的 XAML。它不能还原全部编译器开关，也不校验所有 XAML、原生负载和资源字节。脚本不解析动态加载、不运行 UI、不对发布包和游戏行为给出结论。

## M1 本地编译输入

M1 快照基于 `3ee790ff3d450f2a259200593214abf8a4e140b0` 上含本地修改的工作区、SDK 10.0.403、Release 默认属性。对照当时已有的普通 Release，七个项目共 1,700 份非 obj C# 编译输入均与 PDB 一致。另将[源码扫描](boundaries.md)选定的 1,175 行 `sources.csv` 按项目、路径和 SHA-256 逐行核对，差异 0。对应的 `LivingPCL` 模块 MVID 为 `e253fe56-48bc-4f04-acf2-0a0c107dfd6b`，`PCLCS` 为 `4f3050ce-ebfd-4347-9a53-679d35b82467`。先前的 local-ci 目录有八个程序集与当时源码不符，已排除。

`Link` 是 `Compile` 中带链接元数据的项数，含 SDK 自动补全的链接。`Page / App` 分别计 `Page` 与 `ApplicationDefinition`，`Resource / Embedded` 分别计 `Resource` 与 `EmbeddedResource`。生成目标后新增的文件不计入求值数量。

| 工程与输出程序集 | Compile | Link | Page / App | Resource / Embedded | PDB 中 obj 下的 C# 文档 |
|---|---:|---:|---:|---:|---:|
| [现代 Main](../../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) `LivingPCL` | 415 | 0 | 18 / 1 | 115 / 1 | 23 |
| [经典 Main](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) `PCLLF.Classic` | 420 | 131 | 64 / 0 | 86 / 0 | 66 |
| [现代 Presentation](../../src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj) `PCLLF.Presentation` | 61 | 55 | 0 / 0 | 0 / 0 | 5 |
| [经典 Presentation](../../src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj) `PCLLF.Classic.Presentation` | 118 | 118 | 16 / 0 | 0 / 0 | 21 |
| [现代 WPF.Core](../../src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj) `PCLLF.WPF.Core` | 128 | 0 | 0 / 0 | 0 / 0 | 3 |
| [经典 WPF.Core](../../src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj) `PCLLF.Classic.WPF.Core` | 124 | 102 | 0 / 0 | 0 / 0 | 3 |
| [共享 Core](../../src/Core/PCLLF.Core/PCLLF.Core.csproj) `PCLCS` | 435 | 435 | 0 / 0 | 0 / 1 | 7 |

比较两个工程的 `Compile.FullPath`，相同路径表示同一份源码编入两个程序集。只按 Link 或文件名比较会混淆同名的两份实现。

| M1 本地工程对 | 同一物理文件 | 当时的编译归属 |
|---|---:|---|
| Main | 131 | 当时的本地重构将 `ModLaunch.cs` 纳入共享，单独保留两端的 `ModLaunch.Shell.cs`、`ModMinecraft.cs`、`ModLoader.cs`、`LauncherApplicationServices.cs`。本次 PR 未纳入这项重构。 |
| Presentation | 43 | `presentation` 下 37 份和 `src/WPF/Modern/Presentation/NativeWpf` 下 6 份。经典另编译 `classic/presentation` 下 75 份，包含自己的 `LegacyModPage.cs` 和 `MusicRuntime.cs` 扩展。 |
| WPF.Core | 102 | 现代使用 SDK 默认 Compile。经典显式选择共用控制器，再加 22 份本地文件。资源页和依赖对话框分别使用 `.Modern.cs`、`.Classic.cs`。 |

## 本地程序集引用与类型

下表只列 13 个产品工程之间的边。第二列来自 MSBuild，第三列列出 PE 的额外直接引用。这些程序集经由项目依赖传入编译器，使用其类型后在 DLL 中形成直接引用。

| 使用方 | ProjectReference 对应的程序集 | AssemblyRef 额外出现 |
|---|---|---|
| LivingPCL | PCLCS、现代和经典两套 Presentation 与 WPF.Core、PCLLF.Classic、PCLLF.Agent.Core、SchematicKit、PCLLF.WorldPreview.Core、PCLLF.WorldPreview.Wpf | MeloongCore、PCLLF.MMCC.Core |
| PCLLF.Classic | PCLCS、经典 Presentation 与 WPF.Core、PCLLF.Agent.Core、SchematicKit | MeloongCore、PCLLF.MMCC.Core |
| 各 Presentation | PCLCS、各自的 WPF.Core | MeloongCore |
| 各 WPF.Core | PCLCS | MeloongCore、PCLLF.MMCC.Core |
| PCLCS | MeloongCore、PCLLF.MMCC.Core | 无 |
| PCLLF.Agent.Core | PCLCS | 无 |
| PCLLF.WorldPreview.Wpf | PCLLF.WorldPreview.Core、SchematicKit、现代 WPF.Core | 无 |
| SchematicKit | PCLLF.WorldPreview.Core | 无 |
| MeloongCore、PCLLF.MMCC.Core、PCLLF.WorldPreview.Core | 无 | 无 |

现代 Main 是 `WinExe`，入口 [LauncherEntryPoint](../../src/WPF/Host/LauncherEntryPoint.cs)。经典 Main 是类库。现代 Main 给三项经典引用分别设置 `classic`、`classicPresentation`、`classicWpf`，均为 `PrivateAssets="compile"`。别名用于编译期消歧，三个程序集仍随入口分发。[Facade 工程](../../tests/PCLLF.Native.Facade.Tests/PCLLF.Native.Facade.Tests.csproj)在工程引用和指定 `LauncherMainAssembly` 的二进制引用两条路径中都显式设置三组别名。

两套 Main 各自定义 `PCL.LauncherApplicationServices`、`PCL.ModLaunch`、`PCL.ModMinecraft+McInstance` 和泛型 `PCL.ModLoader+LoaderTask`。两套 WPF.Core 各自定义 `PCLCS.ResourcePageController`，两套 Presentation 各自定义 `LegacyModPage` 和 `MusicRuntime`。四个应用服务的泛型定义只在 `PCLCS.dll`，但[现代装配](../../src/WPF/Modern/Main/Application/LauncherApplicationServices.cs)和[经典装配](../../src/WPF/Classic/Main/Application/LauncherApplicationServices.cs)用各自的宿主类型闭合并保存静态实例。跨界面交接需要中立标识与快照，不能强制转换另一程序集的实例或 Loader。

两套 Main 和 Presentation 启用 WPF 与 WinForms，两套 WPF.Core 只启用 WPF。`PCLCS`、`PCLLF.MMCC.Core`、`PCLLF.Agent.Core` 和 `PCLLF.WorldPreview.Core` 目标为 `net10.0`，`MeloongCore` 为 `netstandard2.0`。这五个库均无指向两套宿主、Presentation、WPF 或 WinForms 的直接程序集引用。`PCLCS` 只给 `PCLLF.Migration.Tests` 配置了友元访问。其引用中仍有 `Microsoft.Win32.Registry`，世界预览 Core 嵌入 `cubiomes_pcl.dll`。无 WindowsDesktop 引用不能保证所有路径在非 Windows 上可用。

## 本地生成与资源核对

| 检查对象 | 生成来源与运行时归属 |
|---|---|
| PCLCS | 通配 `src/Core/PCLLF.Core/Source/**/*.cs` 排除 bin 和 obj。唯一求值的 EmbeddedResource 为 `PCLCS.Localization.en-US.json`。[CoreResources.rsp](../../src/Core/PCLLF.Core/CoreResources.rsp)再传入 `Launch\JavaWrapper.jar`、`Launch\LwjglUnsafeAgent.jar`、`Launch\ModKeybindPatch.jar`、`Launch\authlib-injector.jar`、`Resource\WikiEntries.txt`、`Minecraft\OptiFineHashes.json`。这七个清单名区分大小写和反斜线。 |
| 现代 Main | [MainResources.targets](../../src/Shared/Desktop/Main/MainResources.targets)生成 `LFResources/Resources.Designer.cs` 和 `PCL.Resources.resources`。后者含 `Custom`、`ForgeInstaller`、`Help`、`Transformer`、`libwebp64`。设计器已列入求值的 Compile，不能把 PDB 的 obj 文档数全部加到 Compile 上。非正式构建另有 `DevelopmentBuildTime.g.cs`。 |
| 经典 Main | [ClassicMarkup.targets](../../src/WPF/Classic/Main/ClassicMarkup.targets)对 `Application.xaml`、`GlassLauncherView.xaml`、`GlassPresentationResources.xaml` 的生成副本改写程序集名，再提取 `ApplicationResources.xaml`。四份均为 Page。[LfWithEvents.targets](../../modern/BuildEvents/LfWithEvents.targets)按 [WithEvents.map](../../src/WPF/Classic/Main/WithEvents.map)投影，PDB 中有 52 份 `WithEventsProjected` 生成文档。`PCLLF.Classic.dll` 不嵌入 `PCL.Resources.resources`，[SharedPayload.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/3ee790ff3d450f2a259200593214abf8a4e140b0/src/WPF/Classic/Main/SharedPayload.cs)用 `Assembly.Load("LivingPCL")` 取得资源。该动态反向依赖不会显示在 AssemblyRef 表中。 |
| WPF pack 资源 | `LivingPCL.g.resources` 有 134 个键，含 19 个 BAML。`PCLLF.Classic.g.resources` 有 150 个键，含 64 个 BAML。经典 Presentation 另有 16 个 BAML。现代 Presentation 的 `Controls/*.xaml` 通配在本次求值匹配 0 项。更改程序集名或 Link 前需复查 pack URI 与 XAML 绑定。 |
| 生成器 | PDB 包括 SDK 的全局导入、程序集特性以及按工程启用的 PolySharp、正则表达式和 LibraryImport 生成文档。构建期工具 `ResourceGenerator` 和 `Lf.Build.Tasks` 不属于上面的运行时工程图。 |

## 条件差异

以下是额外的 MSBuild 求值结果。不能据此认定已验证对应发布包、渲染后端或旧联机功能。

- 七个工程的 Debug 均有 `DEBUG`、`SNAPSHOT`，优化关闭。Snapshot 有 `SNAPSHOT` 且优化开启。Release 有 `RELEASE`。经典 Main 另有 `PCLLF_CLASSIC`，例如[Java 选择](../../src/Shared/Desktop/Main/Application/JavaRuntimeChoices.cs)在同一源码内按此选择宿主实现。`LFOfficialRelease=true` 给两套 Main 增加 `OFFICIAL_RELEASE`，现代 Main 跳过开发时间生成。
- `EnableLegacyLink=true` 只给经典 Main 增加 `LEGACY_LINK` 以及 `PageLinkMain`、`PageSetupLink` 两组 XAML 和代码文件。`EnableUiEffectsPrototype=true` 使两套 WPF.Core 各增加 [10 个着色器和 1 个原生 DLL](../../native/ui_effects/UiEffects.targets)。默认 Release 均不含这些资源。
- 两套 Main 都导入 [CredentialBuild.targets](../../src/Shared/Desktop/Main/CredentialBuild.targets)。仅指定 `GeneratedCredentialSource` 时才链接 `BuildOnly/BuildCredentials.g.cs`。复查命令使用普通本地输入，不需要生成或提供凭据。

```powershell
dotnet msbuild src/WPF/Classic/Main/PCLLF.Classic.csproj -p:Configuration=Release -p:EnableLegacyLink=true -p:LFOfficialRelease=true -getProperty:DefineConstants,Optimize -getItem:Compile,Page
dotnet msbuild src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj -p:EnableUiEffectsPrototype=true -getItem:EmbeddedResource
```

已有行为断言可从 [CoreBoundaryTests](../../tests/PCLLF.Migration.Tests/CoreBoundaryTests.cs)、[WPF 边界与资源原始字节](../../tests/PCLLF.Modern.Wpf.Tests/Program.cs)和[经典窗口及 pack 资源](../../tests/PCLLF.Native.Facade.Tests/OriginalClassicFrontendChecks.cs)复核。实际运行记录见[阶段进度](../PHASE1-PROGRESS.md)。

## M2 本地增量

与上面的 M1 快照相比，Core 的 Compile 和 Link 均由 435 增到 437。新增的 [InstanceCatalogReader](../../src/Core/PCLLF.Core/Source/Minecraft/InstanceCatalogReader.cs) 和 [InstanceCatalogService](../../src/Core/PCLLF.Core/Source/Application/InstanceCatalogService.cs) 只在该工程编译。[Headless](../../PCLLF.Headless/PCLLF.Headless.csproj) 是独立的 net10.0 控制台入口，仅直接引用 Core。两个 Main 不引用它，它也不在现代 Main 的 13 项递归工程图内。命令行入口单独检查 runtimeconfig、deps 和无桌面运行时执行结果，详见[进度](../PHASE1-PROGRESS.md)。

普通 Release 和 local-ci Release 两次检查分别比对了 1,845 份非生成 C# 输入，未发现缺失或多余的源码。用户工作区继续修改后如需复核，应先使用目标构建方式生成同一批 DLL 与 PDB，再执行对应的检查命令。
