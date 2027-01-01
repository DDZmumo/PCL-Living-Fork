# M1 源码边界清单

这份清单用于从[第一阶段 M1](../../PHASE1-WPF-DECOUPLING.md)指定的符号定位源码，再沿着宿主绑定检查决策、显示和平台调用。[程序集边界](../ARCHITECTURE.md)介绍了项目分工。

## 版本与统计范围

在下面列出的目录中，按 Git 树统计手写 `.cs` 路径，排除 `bin` 和 `obj`。`3ee790ff` 有 931 个文件，其中 `PCLCS` 有 422 个。本次 PR 增加 [InstanceCatalogReader](../../src/Core/PCLLF.Core/Source/Minecraft/InstanceCatalogReader.cs) 和 [InstanceCatalogService](../../src/Core/PCLLF.Core/Source/Application/InstanceCatalogService.cs)，合计 933 个，其中 `PCLCS` 有 424 个。Headless 和测试工程在这些目录之外。路径计数不涉及编译归属或语义分析。

下面保留两份本地测量结果。M1 源码快照取自已有 224 项变更的共享工作区。导入诊断取自同一工作区完成 M2 后的 Release 构建，扫描范围内有 940 个物理文件。两份结果都包含本次 PR 未纳入的其他改动。核对 PR 的编译归属和导入诊断时，请在对应检出版本重新生成清单。

## 重新生成

从仓库根目录运行[检查脚本](../../scripts/Inspect-Phase1Boundaries.py)。需要 Git、Python 3 和仓库指定的 .NET 10 SDK。可用 `--dotnet` 指定 dotnet 可执行文件，或设置 `DOTNET_ROOT`。

```powershell
python scripts/Inspect-Phase1Boundaries.py --configuration Release
$dir = 'artifacts/phase1/boundaries'
Get-Content -Raw "$dir/summary.json" | ConvertFrom-Json
$rows = Import-Csv "$dir/symbols.csv"
$rows | Where-Object { $_.path -like 'src/Core/PCLLF.Core/Source/*' -and $_.kind -in 'DispatchWait','RunInUi' }
$rows | Where-Object { $_.member -eq 'CreateLaunchHost' } | Format-Table line,kind,symbol,detail,projects
Import-Csv "$dir/sources.csv" | Where-Object { $_.path -like '*/ModLaunch*.cs' }
```

默认模式通过 `dotnet msbuild -getItem:Compile -getProperty:DefineConstants,AssemblyName` 逐个评估七个项目，无需执行构建目标。随后用 SDK 自带的 `csc` 在输出目录的临时子目录编译清单工具，用 Roslyn 按项目解析源码。默认模式不还原包，不编译产品，不加载启动器。切换到 `Debug` 或 `Snapshot` 会覆盖同一组文件，比较时请先保留上一份输出。三份清单均在 Git 忽略的 `artifacts/phase1/boundaries/` 下。

| 文件 | 用途 |
| --- | --- |
| `summary.json` | 记录 HEAD、SDK、配置、项目路径、求值时的条件常量、物理目录和各类记录数。目录中省略的符号计数为零。 |
| `sources.csv` | 每个物理路径和项目组合占一行。记录 Git 跟踪状态、文件内容 SHA256、项目和 `Link`。以 `path` 关联两端，即使 `Link` 不同或为空也能找到同一个文件。 |
| `symbols.csv` | 按路径、行列、类别、名称及上下文归并相同记录。`projects` 用 `\|` 分隔参与的项目。行列从 1 开始，`type` 和 `member` 尽可能给出外围类型及方法、构造函数或属性名。 |

## 用实际编译输入检查导入

Windows 上追加 `--semantic`，对同一组路径、行列和项目执行语义核对。默认输出到 `artifacts/phase1/boundaries-semantic/`。普通模式不会覆盖已有语义清单的目录。

```powershell
python scripts/Inspect-Phase1Boundaries.py --configuration Release --semantic --output artifacts/phase1/completion/semantic
$imports = Import-Csv artifacts/phase1/completion/semantic/imports.csv
$imports | Group-Object usage | Select-Object Name, Count
$imports | Where-Object path -like '*/MicrosoftLoginDialog.cs' | Format-Table project,line,target,usage,diagnostics
```

这个模式会构建两套 WPF。脚本在临时目录编译 Roslyn 分析器，仅给这次构建的七个项目加载。它使用编译器已生成的语法树文本、每个文件的条件常量、框架引用和程序集别名，再开启文档解析以取得隐藏级别的 `CS8019`。发现编译错误、项目报告缺失、位置无法对应或源码哈希变化均退出失败。产品不引用分析器，分析器也不修改源码。

`imports.csv` 只包含下文筛选范围内的 `using`。每行按项目、物理路径、行和列定位。重复诊断 `CS0105` 或 `CS8933` 优先于未使用诊断 `CS8019`。没有上述冗余诊断时归入 `used`，它表示该编译配置下的静态使用，不代表运行时一定执行了 UI 代码。

| M2 本地 Release 工程 | 使用 | 重复 | 未使用 |
|---|---:|---:|---:|
| Core | 20 | 25 | 0 |
| 现代 Main | 41 | 228 | 4 |
| 经典 Main | 33 | 206 | 2 |
| 现代 WPF.Core | 310 | 18 | 10 |
| 经典 WPF.Core | 303 | 15 | 7 |
| 现代 Presentation | 93 | 0 | 25 |
| 经典 Presentation | 279 | 0 | 36 |
| 合计 | 1,079 | 492 | 84 |

1,213 处物理位置对应 1,655 个编译项目记录。743 处始终使用，394 处重复，75 处始终未使用，另 1 处因条件编译而不同。[MicrosoftLoginDialog.cs](../../src/Shared/Desktop/Main/Modules/Minecraft/MicrosoftLoginDialog.cs) 第 9 行的 `System.Windows.Automation` 仅在经典分支使用，不能按现代版结果删掉。现代 [MainHintRuntime](../../src/Shared/Presentation/Shell/MainHintRuntime.cs) 第 5–7 行的三条 WPF 导入均未使用，经典[同名文件](../../classic/presentation/Shell/MainHintRuntime.cs)中则用于提示面板、布局和颜色类型。

## M1 本地源码快照

快照基于 `3ee790ff3d450f2a259200593214abf8a4e140b0` 的**带本地改动工作区**，使用 SDK 10.0.403 和 Release 默认属性。938 个物理文件中，913 个已跟踪，25 个尚未跟踪。237 个文件由多个项目编译，计入 1,175 条文件与项目的对应关系。该次扫描没有未归属文件。仅检出同一 HEAD 无法复原这份快照，比较时请核对 `sources.csv` 中的哈希。

| 物理目录 | 文件 | 多项目共用 | 可重新赋值的静态字段 | P/Invoke 声明 |
| --- | ---: | ---: | ---: | ---: |
| `PCLCS` | 435 | 0 | 27 | 75 |
| `src/WPF/Modern/Main/Modules` | 100 | 61 | 127 | 12 |
| `src/WPF/Classic/Main/Modules` | 39 | 0 | 104 | 7 |
| `src/WPF/Modern/Main/Application` | 75 | 31 | 26 | 11 |
| `src/WPF/Classic/Main/Application` | 3 | 0 | 0 | 0 |
| `PCLLF.WPF.Core` | 128 | 102 | 8 | 99 |
| `src/WPF/Shared/ClassicCore` | 22 | 0 | 1 | 0 |
| `presentation` | 55 | 37 | 5 | 10 |
| `classic/presentation` | 75 | 0 | 8 | 0 |
| `src/WPF/Modern/Presentation` | 6 | 6 | 10 | 0 |
| `src/WPF/Classic/Presentation` | 0 | 0 | 0 | 0 |
| 合计 | 938 | 237 | 316 | 214 |

目录数字不等于程序集数字。比如经典 Presentation 的项目目录本身没有手写 C# 文件，却从 `classic/presentation`、`presentation` 和 `src/WPF/Modern/Presentation` 纳入了 118 个文件。共用源码分别编译进两个程序集时，各程序集拥有各自的静态字段。两个前端引用同一 Core 程序集时，同一进程和加载上下文中的 Core 静态状态则由两端共用。

## 符号如何判读

- **导入。** `import` 单独记录 `System.Windows`、`MeloongCore.Wpf`、`PCLLF.WPF`、`Microsoft.Win32`、`System.Runtime.InteropServices`、`Avalonia` 及子命名空间，也收录含关注前缀的导入。这些记录不计为代码调用。同一作用域下普通导入去掉 `global::` 后重名会标出 `same-target-as-line`。如[现代](../../src/WPF/Modern/Main/Modules/ModModpackMode.cs)和[经典](../../src/WPF/Classic/Main/Modules/ModModpackMode.cs)的第 19–22 行都重复导入两个命名空间。即使去掉冗余导入，`CreateHost` 的泛型参数仍分别依赖现代端的 `System.Windows.FrameworkElement` 和经典端的 `PCL.MyPageRight`。其余导入按上面的编译器诊断判断，不能凭名称或出现次数推断。
- **代码标识符。** `FrmMain`、`Page`、`Dispatcher`、`RunInUi`、`DispatchWait`、`MyMsgBox`、`Hint` 区分大小写按前缀匹配，包括 `RunInUiWait` 和 `DispatcherOperation`。普通调用表达式标为 `invocation`，其他名称引用标为 `reference`，声明等保留语法节点名称。注释、字符串正文和未激活的条件分支不参与，插值中的代码会参与。[目录分页](../../src/Core/PCLLF.Core/Source/Minecraft/MmcInstances/MmcInstanceLifecycleCatalog.Paging.cs)的 `PageSize` 是分页参数，[配置](../../src/Core/PCLLF.Core/Source/Configs.cs)的 `HintModifyInstanceWarning` 是配置项。两者都不能按名字判为 UI 调用。
- **静态状态。** `static-field` 仅列显式可重新赋值的静态字段，一条声明中的多个变量分别记录。另列 689 个 `static-readonly` 供复核，包括可变对象、锁和常量式数据。例如 [LauncherHints](../../src/Core/PCLLF.Core/Source/Application/LauncherHints.cs) 的 `Pending` 引用只读，但队列会出入队，`wake` 与 `incoming` 则可以重新赋值。属性、事件、隐式后备字段及对象内部的写入需沿调用链另查。
- **平台入口。** `pinvoke` 记录 206 个 `DllImport` 和 8 个 `LibraryImport` 属性，兼容带 `Attribute` 后缀的写法。`detail` 给出字面量库名或 `<expression>`。这些是声明位置，执行条件、调用次数、别名、动态加载和托管平台 API 需另查。

## 本次 PR 中的调用链

| 层与位置 | 实际行为 | 迁移时应保留的边界 |
| --- | --- | --- |
| Core [启动预检](../../src/Core/PCLLF.Core/Source/Launch/LegacyLaunchLifecycle.cs) 与 [Loader 输入](../../src/Core/PCLLF.Core/Source/Loaders/LegacyLoaderTaskEngine.cs) | `PrecheckLaunch` 经 `DispatchWait` 读取并校验登录输入。`StartGetInput` 在缺少输入且存在委托时使用 `RunInUiWait`，随后要处理重入。 | 同步调度影响业务能否继续。检查显式输入、取消和代次复核，单看 Core 是否导入 WPF 会漏掉此处。 |
| Core [启动器激活](../../src/Shared/Platform/Windows/Startup/LauncherWindowActivation.cs) 与 [日志导出](../../src/Core/PCLLF.Core/Source/Diagnostics/LogExportBackend.Launcher.cs) | 前者用 `user32.dll` 查找并激活旧窗口。后者在 Windows 上调用 `GetPhysicallyInstalledSystemMemory`，调用返回失败或平台不支持时改记运行时可用内存。 | 窗口激活属于 Windows 宿主能力。日志导出应保留两种内存指标各自的名称和回退条件。 |
| [现代启动宿主](../../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs) 与 [经典启动宿主](https://github.com/DDZmumo/PCL-Living-Fork/blob/3ee790ff3d450f2a259200593214abf8a4e140b0/src/WPF/Classic/Main/Modules/Minecraft/ModLaunch.cs) | 两份 `CreateLaunchHost` 均绑定 `PageOtherTest.IsCleaningGameFiles`，也读取备份、克隆和历史操作的忙碌状态。后几项不会被 `Page` 前缀命中。 | 检查的是启动准入。追踪到业务占用开始和释放点，再处理界面读数。 |
| 两端各自的 `ModLaunch.ReadLoginInput` 与共用的[依赖检查](../../src/Shared/Desktop/Main/Modules/Minecraft/LaunchDependencyCheck.cs) | 现代端读取账号会话，经典端从登录页读取输入。打开取消后的诊断时，共享文件的 `PageChange` 只在 `PCLLF_CLASSIC` 分支出现。 | 登录数据与校验影响业务，诊断页跳转保留两端各自的导航。 |
| Main [现代任务栏](../../src/WPF/Modern/Main/Modules/Base/ModLoader.cs) 与 [经典任务栏](../../src/WPF/Classic/Main/Modules/Base/ModLoader.cs) | 现代端的 `TaskbarRefreshPending` 合并调度器刷新，经典端直接调用 `NativeTaskbar.Refresh()`。两端都绑定 Loader 宿主的输入调度。 | 任务栏刷新是显示策略。任务取消和写入结束要读实际工作状态。 |
| Application [现代组合入口](../../src/WPF/Modern/Main/Application/LauncherApplicationServices.cs)、[经典组合入口](../../src/WPF/Classic/Main/Application/LauncherApplicationServices.cs) 与 [账号会话](../../src/WPF/Modern/Main/Application/LauncherAccountSession.cs) | 两端的 `VerifyUiAccess` 使用 UI 线程检查。现代端的外部角色切换保存所有者和 Dispatcher，启动前还检查角色切换是否结束。 | 角色切换是否完成影响准入。控件所有权与 Dispatcher 访问检查留给宿主。 |
| WPF.Core [组件安装](../../src/WPF/Shared/ModernCore/Downloads/DownloadModifyPageInstall.cs) 与 [经典依赖图](../../src/WPF/Shared/ClassicCore/ModDependencies/ModDependencyGraphRenderer.cs) | `StartInstall` 同时检查整合包规则、按钮状态、确认结果并写提示配置。依赖图异步读图标后经 Dispatcher 更新仍可见的图像。 | 前者混合业务与控件状态，应拆出规则和用户决定。后者的图标刷新仅影响显示。 |
| Presentation [现代本地 Mod 安装](../../presentation/Mods/LegacyModPage.cs)、[经典安装](../../classic/presentation/Mods/LegacyModPage.cs) 与 [工具提示](../../src/Shared/Desktop/Presentation/NativeWpf/Controls/ModernTooltipService.cs) | 两端通过 `DispatchWait(ConfirmInstall)` 确认目标，`CopyMods` 逐项删除同名目标再复制，随后调度页面刷新。工具提示通过 Dispatcher 刷新当前控件。 | 安装确认和文件替换影响数据安全。页面与提示刷新只影响显示。本次 PR 未引入共享工作区另行开发的批量安装事务。 |

## 覆盖限制

只扫描表中目录下的 `.cs`，排除任意层级的 `bin`、`obj`。输入取 Git 已跟踪且仍存在的文件、非忽略的未跟踪文件和项目求值得到的范围内源码的并集。仅通过求值发现的忽略文件标为 `ignored-compile`。没有对应项目的文件标为 `unassigned`，按空常量集解析。工作区正在修改时请在文件稳定后重跑。

默认清单只执行项目求值，可能缺少目标运行时追加的常量、生成源码和编译项。语义模式用真实编译输入复核导入，其他符号仍按语法位置统计。清单也不覆盖 XAML、范围外的页面与控件、完整的语义调用图、运行时委托绑定或编译后的程序集引用。复核时请结合对应项目、宿主接线和真实构建结果。生成清单本身没有运行任何产品测试。
