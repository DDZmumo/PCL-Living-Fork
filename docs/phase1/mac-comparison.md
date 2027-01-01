# macos-swiftui-exp 与 main 对照及回迁结果

> 原 M1 复核使用 `3ee790ff`。本轮从 `604b46d0` 交接快照继续，含 `origin/main db4bd97a` 的全部修改。2026-12-30 再核对远端，实验分支仍为 `58ee3737e3e42649b3974fc0ae5c957619085f18`。当前主线与实验分支独有提交分别为 13 和 12。下方基线表与当时的结论保留，文末记录实际回迁。

**M2 可沿用主线的实例目录规则。** Mac 的 `scan` 用 Apple 芯片的原生库和 Java 条件计算 `ready`。直接移植会改变 Windows 的可见实例、顺序与选择，还会遗漏 MMC 事务状态。可借用的是按根目录区分实例、取消后丢弃过期结果，以及分开观察扫描和提交的测试场景。

本文记录[第一阶段方案](../../PHASE1-WPF-DECOUPLING.md)第 1、3 节的源码复核。主线栏以提交时的代码为准，未把共享工作区中已有的未提交修改算作分支差异。本次只读对照两端 Git 对象，没有切换分支、合并、移植源码或执行 Mac 程序。表中测试名用于定位现有断言和待补场景，实际主线构建与运行结果由 `docs/PHASE1-PROGRESS.md` 记录。

## 基线与复核命令

| 对象 | 复核结果 |
| --- | --- |
| `HEAD`、`origin/main` | `3ee790ff3d450f2a259200593214abf8a4e140b0`，工作区位于 `main`，已有修改、删除及未跟踪文件 |
| `origin/macos-swiftui-exp` | `58ee3737e3e42649b3974fc0ae5c957619085f18`，与方案固定快照相同，无后续增量。下文所有 Mac 路径和符号均取自这个 SHA |
| 共同祖先 | `c28029915cf46398ed93804426d98173a5674f8a` |
| 两侧独有提交 | 主线 10，实验分支 12。方案审阅时为 5 和 12。主线自 `cddff058` 新增的 5 个提交涉及实施方案和设计文档 |
| `MeloongCore` | 两端均固定在 `c774ae4c85fd94e0eaa171db21e78a65870df19b`，本地子模块也在此版本 |

在仓库根目录用 PowerShell 复核。本次使用已更新的本地远端跟踪引用。重新取样时先运行 `git fetch origin main macos-swiftui-exp`。SDK 与测试脚本入口可用 `dotnet --info`、`python scripts/Test-LocalCi.py --help` 核对。

```powershell
git status --short
git rev-parse HEAD origin/main origin/macos-swiftui-exp
git merge-base origin/main origin/macos-swiftui-exp
git rev-list --left-right --count origin/main...origin/macos-swiftui-exp
git log --oneline --left-right origin/main...origin/macos-swiftui-exp
git submodule status --recursive
$mac = '58ee3737e3e42649b3974fc0ae5c957619085f18'
git show "${mac}:docs/ARCHITECTURE.md"
git show "${mac}:docs/MACOS_GAPS.md"
git show "${mac}:PCL-Living-Fork.macOS.slnx"
git show "${mac}:macOS/Core/Workbench.csproj"
git show "${mac}:macOS/Core/Host.cs"
git show "${mac}:macOS/Core/LaunchProfile.cs"
git show "${mac}:macOS/PCLLF.SwiftUI.Core/WorkbenchStore.swift"
git show 3ee790ff:src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftInstances.cs
git ls-tree -r --name-only $mac -- macOS/Core macOS/Tests macOS/InstallChecks SchematicKit.Core
git diff --stat "origin/main...$mac" -- PCLCS modern/Core PCLLF.WorldPreview.Core PCLLF.MMCC.Core
git diff --stat $mac origin/main -- src/Core/PCLLF.Core/Source/Network src/Core/PCLLF.Core/Source/Launch
git diff --stat $mac origin/main -- src/Core/PCLLF.Core/Source/Application src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftFolders.cs src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftInstances.cs src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.cs
git ls-tree "${mac}:SchematicKit.Core"
git ls-tree 3ee790ff:SchematicKit
```

- **从共同祖先到 Mac**，指定四个目录共 39 个文件，增加 794 行、删除 211 行。变化集中在 `PCLCS` 的备份、路径、Java、资源、安装等规则和 `PCLLF.WorldPreview.Core` 的世界读取与生成。`src/Core/PCLLF.Core` 和 `PCLLF.MMCC.Core` 在该范围没有变化。Mac 删除了历史 `src/Core/PCLLF.Core/Source/PCLCS.csproj`，Windows 保留原工程和解决方案。
- **从 Mac 到主线**，`src/Core/PCLLF.Core/Source/Network` 和 `src/Core/PCLLF.Core/Source/Launch` 共 11 个文件，增加 549 行、删除 217 行。保留 #260 的 `MicrosoftLoginNetwork.Send`、`PollDevice`、`DiagnoseAsync` 和 `LegacyLaunchOAuth.cs` 的分阶段调用。`LegacyServerAddress.TryParse` 的差异仅为类型及方法可见性，主线仍为 `internal`。另保留 #259 的 NeoForge 内嵌依赖、运行时可选依赖和清单折行修正。两端已提交的 `src/Core/PCLLF.Core/Source/Application` 及命令所列三个实例文件没有差异。
- **工程边界**，Mac 解决方案含 6 个共享工程、1 个工作台宿主和 6 个测试工程。上面的目录枚举分别得到 Core 98、Tests 60、InstallChecks 26、SchematicKit.Core 7 个文件。Mac 的 `docs/MACOS_GAPS.md` 按共同祖先上的现代界面归并 32 组功能，未覆盖经典界面。它引用的 `da77cbfc` 下 `Windows/` 是历史对照目录。当前主线的工程边界以[架构说明](../ARCHITECTURE.md)为准。

## 实例扫描的调用链与副作用

实验入口是 [Host.Main 第 52 行](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/Core/Host.cs#L52) → [LaunchProfile.cs 的 Scan 和 ScanProfiles](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/Core/LaunchProfile.cs#L210)。`macOS/Core/Instances.cs` 实现克隆和最近存档。主线[现代](../../src/WPF/Modern/Main/Modules/Minecraft/ModMinecraft.cs)与[经典](../../src/WPF/Classic/Main/Modules/Minecraft/ModMinecraft.cs)的 `ModMinecraft.InitMcInstanceList` 分别在基线第 273、310 行把 `Loader.Input` 和取消回调交给 [LegacyMinecraftService.InitMcInstanceList](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftInstances.cs)。泛型 `McInstance` 和静态字段各属对应的 Main 程序集。

| 观察点 | Mac 快照 | 主线基线与 M2 边界 |
| --- | --- | --- |
| 根目录、实例身份 | `LibraryState.swift` 的 `Preferences.directoryKey` 使用卷 UUID（可空）和目录路径，`instanceKey` 再拼入目录叶名。`Transport.swift` 的 `Core.call` 核对卷并传入设备号和 inode。`Paths.cs` 的 `BindDirectory` 与 `Under` 复核根身份和链接。扫描行的 `id` 取目录名 | [LegacyMcInstance](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.cs) 由 `PathVersion` 得到 `Name`，相等判断使用 `PathUtils.IsSame`。`PathIndie` 可指向公共目录或 MMC 的游戏根。对照时用所属根和版本目录定位，不能按 JSON 的 `id`、游戏版本号或共享存档路径合并 |
| 枚举、过滤 | 只枚举 `versions` 下非点号开头的子目录。`CloneOrigins` 给大小写折叠后唯一的路径建立克隆关系，歧义行仍单列 | [LegacyMinecraftDirectoryScanner.GetDirectories](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftFolders.cs) 按调用方逻辑根复核目录存在性，排除 `MmcImportVisibility.IsPrivateReservation` 和 `MmcInstanceLifecycleVisibility.IsCompletedQuarantine` 确认归属的目录。名称前缀本身不足以隐藏。目录消失按空处理，其他错误仍向外传播 |
| 普通实例和 MMC | `ReadProfile` 查同名 JSON，限制单份 4 MiB、继承链 16 层并拒绝循环和重复属性。`CheckFiles(verify: false)` 与 `SelectJava` 仍检查文件、原生库及 Java。损坏条目可附带失败原因，`OwnedComponents` 可从 Mac 安装标记恢复描述 | [InstanceCatalogReader.Prepare](../../src/Core/PCLLF.Core/Source/Minecraft/InstanceCatalogReader.cs) 对普通目录处理空目录、保留目录及 `.pclignore`，遇管理状态不明或受管目录保留诊断机会。`GetJsonPath` 允许回退到含 `mainClass/type/id` 的其他 JSON。[MmcInstanceInspector.Read](../../src/Core/PCLLF.Core/Source/Minecraft/MmcInstances/MmcInstanceInspection.cs) 核对主定义、`InstanceId`、`Generation` 与投影摘要。不能把 Mac 的 `ready` 或列举结果当作启动或写入许可 |
| 顺序 | `ScanProfiles` 先 `OrdinalIgnoreCase` 再 `Ordinal`，目录行顺序独立于 `OrderedJava`。一次返回 `instances` 和 `runtimes` | 底层 `GetDirectories` 未显式排序。`InitMcInstanceListWithCache` 按 `PCL.ini` 的 `CardKeyN/CardValueN` 恢复顺序。批量准备每批最多 12 项、并行度最多 4，按输入顺序取结果。全量扫描见下文 |
| 发布与失败 | `WorkbenchStore.refresh` 取消旧任务，结果返回后核对取消和目录键。优先保留仍存在的请求或保存选项，再选首个可用项，最后回退到首行。失败清空当前扫描结果，保留已存选择。C# 的 `Scan` 没有令牌参数，`CloneOrigins` 使用 `CancellationToken.None` | `InitMcInstanceList` 在计算选中项前和发布前检查取消。存在非错误卡片时，先找名称匹配且状态非错误的实例，否则取非错误卡片中首个状态非错误项。成功调用 `StoreInstances`、`SelectInstance`。非取消异常会清空内存列表、内存选择和 `InstanceCache`，保留磁盘 `Version`。只读调用不应执行这些发布操作 |

全量扫描的卡片顺序为收藏、可装模组、常规、不常用、愚人节、错误、隐藏（`-1, 2, 3, 4, 5, 6, 1`）。前五类通过 [LegacyMinecraftListOrder.SortByComparison](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftContracts.cs) 排序。至少一项发行年份不早于 2000 时先按发行时间降序，再依次优先有 Fabric、NeoForge、Forge、OptiFine、LiteLoader 的项，最后按组件编号及名称降序。比较相等时优先原先靠前的项。该方法会消耗输入列表。错误和隐藏卡片不走这个比较器。

两套 WPF 的 [InstanceSelectionPageController.Render](../../src/WPF/Shared/ModernCore/Instances/InstanceSelectionPageController.cs) 随后按受管和普通实例分组，分别应用隐藏筛选和克隆树，优先呈现 MMC。`InstanceListScanChecks.Run` 用 13 个普通实例检查跨批次的缓存顺序，`CheckFullScan` 另用 3 个实例检查元数据和缓存修正。[InstanceCatalogParityChecks](../../tests/PCLLF.Native.Facade.Tests/InstanceCatalogParityChecks.cs) 进一步比较两个 Main 的完整加载、发布、缓存命中、标记变化以及独立进程结果。比较范围是业务列表和选择，未把窗口分组与控件布局作为目录顺序。

**写入审计**。Mac 的 `scan` 不在 `GuardBackupStorage` 或 `BeginInstanceOperation` 的加锁名单，扫描方法内未见更新主线缓存的代码。Swift 的 `refresh` 仍会修改 `settings.selected`。主线旧流程在第一次取消检查前就可能写 `PCL.ini/InstanceCache` 和卡片缓存、清理首载的 `.pclignore`、刷新组件清单并保存配置。[LegacyMcInstance.Load](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.Load.cs) 可重写普通实例的 `PCL/Setup.ini`，`ResolveGameDirectory` 可初始化隔离设置。[SelectInstance](../../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftFolders.cs) 还会写 `Version`、刷新最近存档并按登录服务器变更处理账号缓存。取消只能阻止尚未发生的发布，无法撤销上述写入。只读样例应在临时目录对比执行前后的文件和选择状态。

## 实验代码候选与验证入口

下表缩写 `Core/`、`Swift/` 分别指固定快照的 `macOS/Core/`、`macOS/PCLLF.SwiftUI.Core/`。此表仅记录 M1 时的源码核对。许可栏中的 MPL 指实验快照相应源码的 SPDX 与 `licenses/MPL-COVERED-FILES.txt` 均标为 MPL-2.0，项目文件、资源和其他来源另计。

| 来源及符号（`58ee3737`） | 主线对应入口 | 提取建议、待验证场景与测试入口 | 源码许可 |
| --- | --- | --- | --- |
| `Core/LaunchProfile.cs` 的 `ScanProfiles/CloneOrigins`、`Core/Java.cs` 的 `InstalledJava` | `LegacyMinecraftDirectoryScanner`、`LegacyMinecraftService`、`InstanceCloneGroupsEngine.Build`、`LegacyJavaService` | M2 只借用输入场景。比较同根顺序、不同根同名、中文和空格、损坏项、取消及 MMC 可见性。定位 `InstanceListScanChecks`、`MmcImportVisibilityChecks`、`MmcSelectionGroupingChecks` | MPL |
| `src/Components/SchematicKit/Core/SchematicReader.cs` 的 `SchematicService.Read` 和同目录工程 | [SchematicService.LoadAsync](../../src/Components/SchematicKit/Wpf/Integration/SchematicService.cs) 在解析后创建 `TextureAtlas` | 候选源码。两端的 `SchematicMetadata/Nbt/Options/Parser/Strings` 对应五个文件 Git blob 相同，均引用 fNbt 1.0.0。先用同一文件比尺寸、计数、损坏及取消，再决定如何提供一个纯读取入口，保留原 WPF 程序集，避免重复定义同名类型。定位 `SchematicPreviewChecks` | 仅新增 Reader 明列 MPL，五个同源文件保留原许可，fNbt 为 BSD-3-Clause |
| `Core/SchematicPreview.cs` 的 `SchematicPreview`、`Core/WorldPreview.cs` 的 `PreviewDimension/Coordinate/PreviewY/ProbeMap/WorldSearch` | `SchematicParser.Read`、`SaveWorldSource.ProbePoint`、`SeedWorldSource.ProbePoint`、`LauncherWorldApplication` | 提取统计与查询校验。区分存档实测、种子预测和越界，排除 Metal、相机、图形设备和写标记操作。Mac 的 `SurveyAsync` 另依赖新增的 `SaveAreaSurvey.cs`。定位 `PCLLF.WorldPreview.Tests`、`WorldPreviewChecks` | MPL，额外数据源另核 |
| `Core/BackupStorage.cs` 的 `GuardBackupStorage/VerifyBackupIdle/BackupLocationRoot/BackupStorage` | `BackupStorageLocation.CheckedRoot/ValidateDestination/MoveTo`、`WorldBackupEngine`、`EnvironmentHistoryEngine` | 提取共享与独立存档、还原点的归属和提交前复核规则。保留 Windows 配置路径及原事务。覆盖目标变化、占用、写入失败，定位 `BackupStorageLocationTests`、`WorldBackupPipelineTests`、`EnvironmentHistoryPipelineTests` | MPL |
| `Core/Paths.cs` 的 `DirectoryBinding.Capture/Verify/StableKey`、`BindDirectory/Under` | `MmcInstancePaths.Resolve/EnsureNoLinks`、`InstanceResourcePaths.EnsureWithin`、`MmcInstanceInspector.Read` | 提取操作期间复核目录的时机。路径边界和物理身份各自验证。Darwin 的 `getattrlist` 及静态 `boundDirectory` 留在 Mac。定位 `InstanceResourcePathTests`、`MmcInstanceLifecycleTests`，补链接替换、别名、删除后同名重建 | MPL |
| `Core/Host.cs` 的 `Main/Report/Emit`、`Core/Workbench.csproj`、`Swift/Transport.swift` 的 `OperationChild.request` | `TaskApplicationService.Observe`、`ApplicationTaskSnapshot.IsSettled`、`ApplicationTaskHandle.RequestCancellation` | 只参照进度、错误和完成的区分。通过 `ApplicationServiceTests`、`ApplicationServiceChecks` 检查迟到结果、重复取消、连续请求隔离。保留进程内调用 | MPL |
| `Swift/WorkbenchStore.swift` 的 `refresh/perform/schedule/launch`、`Core/InstanceProtection.cs` 的 `BeginInstanceOperation` | `LegacyMinecraftInstanceLocks`、`LaunchApplicationService.Start`、`InstanceSelectionApplicationService.Select` | 提取同一范围成组写入互斥、排队与启动目标固定的用例。切页不重排队列，任务收尾后再释放。定位 `ApplicationServiceTests`、`ApplicationServiceChecks` | MPL |
| `Swift/AdvancedLaunch.swift` 的 `read/payload/attach`、`Core/LaunchOptions.cs` 的 `CheckLaunchOptions` | `LegacyLaunchEngine.McLaunchArgumentsJVM/McLaunchArgumentsGame/McLaunchArgumentsReplace` | 用现有生成器复核 Unicode、空格、服务器与世界参数互斥、MMC 占位符和脱敏。本机确认不能随配置迁往另一设备。定位 `QuickPlayFlowTests`、`MmcLaunchChecks` | MPL |
| `macOS/Assistant/LivingAgent.cs` 的 `LivingAgent/ProposeAgentSetting`、`Core/Terracotta.cs` 的 `Terracotta`、`Core/TerracottaSession.cs` 的 `RunTerracottaSession` | `PclAgentRuntime.CreateSessionAsync`、`TerracottaLobbyController`、`TerracottaConnection.StopAsync` | 只参照会话生命周期。区分组件管理和常驻会话，保留本地审阅、发送确认和凭据隔离。定位 `AgentPrivacyChecks`、`TerracottaLobbyChecks`，补取消后回调与子进程回收 | MPL |
| `macOS/InstallChecks/Program.cs` 的 `Host.Main/ScanFixture/CheckPublication`，`ForgeChecks.cs` 的 `CheckForge` | `InstanceListScanChecks`、`JavaRuntimeDownloadChecks`、`ModpackExportChecks` | 优先取“缺 Java 与坏清单分开报告”、加载器修复前后、发布碰撞、取消后无半成品的断言，替换 Apple JRE 和 Mac 卷前置 | MPL |
| `macOS/Tests/AccountTests.cs` 的 `AccountTests.Main/Reject` | `MicrosoftLoginNetworkTests`、`LoginNetworkViewChecks` | 参照模拟请求、轮询退避、令牌轮换、取消、错误脱敏。保留 #260 诊断。模拟测试与真实授权分开 | MPL |
| `macOS/Tests/CurseChecks/Checks.cs` 的 `Host.Main` | `LocalResourceUpdateDiscoveryChecks`、`NativeModDownloadChecks` | 参照平台身份、分页、依赖来源、损坏下载与重定向拒绝，覆盖错误不泄露密钥 | MPL |
| `macOS/Tests/DependencyChecks/Program.cs` 的 `Host.Main` | `ModDependencyInspectorPipelineTests`、`ModDownloadDependencyChecks` | 参照未批准时零请求、内容变化与版本不兼容时清理暂存，保留主线重查及 #259 修正 | MPL |

**测试编译范围**。四个实验 C# 测试工程都链接 `macOS/Core/*.cs` 并排除 `Host.cs`，同时引用主 Core、SchematicKit.Core、WorldPreview.Core。`AccountTests.csproj` 关闭默认编译，只额外编入 `AccountTests.cs`、`ExternalAccountTests.cs` 和 `AppearanceTests.cs`，嵌入 Steve 图片。另三个工程用默认编译项纳入各自目录的 C# 文件。以上测试不能证明生产 `Host.Main`、Swift 管道或真实钥匙串已通过。主线测试应直接引用产品程序集。

**许可复核**。按实验清单核对了 `macOS/Core`、`macOS/Assistant`、`macOS/PCLLF.SwiftUI.Core`、`macOS/InstallChecks`、`macOS/Tests` 下的 335 个 C# 与 Swift 文件。后续实际复制前，按[项目许可范围](../../licenses/README.md)逐文件保留来源、版权头及适用许可，核对[第三方清单](../../licenses/manifest.json)及通知。此次未复制实现、资源或测试文件。

## 命令分发与主线去向

`Workbench.csproj` 编译 `osx-arm64` 自包含的 `WorkbenchCore`，另链接 `../Assistant/*.cs`。`Host.Main` 的普通分发包含 67 个命令，另有 `--local-skin-service` 和 `--terracotta-session` 两种独立模式。普通请求经 `BindDirectory → ConfigureTransfers → GuardBackupStorage → BeginInstanceOperation` 再分发。Swift 只在有最终 `result` 且子进程退出码为 0 时接收成功结果。M2 不引入该通信协议、Swift 工具链或静态宿主。下表仅列方案第 3 节命令映射表中的 29 个命令，源文件均相对 `macOS/Core/`，分发目标均为 `Host` 的分部实现。

| 命令 | 源方法与位置（`58ee3737`） | 主线对应与保留条件 |
| --- | --- | --- |
| `scan`、`instanceStats`、`inspect`、`components` | `LaunchProfile.cs:210 Scan`、`InstanceStats.cs:9 InstanceStats`、`Library.cs:69 InspectInstance`、`Components.cs:169 Components` | 目录与选择服务、`InstanceResourceCatalog.Scan`、`MmcInstanceDefinitionChangeBackend.PreviewAsync/CommitAsync`。统计只读一层，详情还查世界、模组和备份。组件提交需重校签名和预览，不能在扫描中执行。即使 `inspect` 也会经储存锁创建路径 |
| `account`、`identity`、`skins` | `Account.cs:9 Account` → `AccountClient.Run/AccountOperations.Run`，`AccountWorkspace.cs:21 PlayerIdentity`、`:62 Skins` | `AccountApplicationService`、`LauncherAccountSession`、`SkinLibraryStore`。保留 #260 的阶段重试和诊断，失败和取消不覆盖有效会话 |
| `runtime`、`launchOptions`、`launch`、`memory`、`server` | `InstallRuntime.cs:98 InstallRuntime`、`LaunchOptions.cs:14 CheckLaunchOptions`、`Launch.cs:177 Launch`、`Host.cs:135 RecommendMemory`、`:142 ValidateServer` | `LegacyJavaService.CreateDownloadPlan`、`LegacyLaunchEngine.McLaunchStart`、`InstanceRamPolicy.Automatic`、`LegacyServerAddress.TryParse`。Mac 的 `Launch` 校验文件并准备临时目录，返回 Java 和参数。实际进程创建、游戏就绪需另验 |
| `fileDownload`、`install`、`cursePack`、`packUpdate`、`packExport` | `ToolboxDownload.cs:52 FileDownload`、`Install.cs:141 Install`、`CursePack.cs:13 CursePack` → `Modpack`、`PackUpdate.cs:84 PackUpdate`、`PackExport.cs:120 PackExport` | `LegacyToolboxDownloadSession`、`MinecraftDownloadClient`、`ModpackInstallEngine`、`PackUpdateFlowEngine`、`ModpackExportPipeline` 和 `MmcInstanceExportBackend`。保留主线事务，最终提交成功才发布。Mac 的 `InstallPublication.cs` 使用 Darwin 独占重命名 |
| `dependencies`、`completeDependencies`、`toggle`、`resource` | `Dependencies.cs:59 Dependencies`、`DependencyInstall.cs:33 CompleteDependencies`、`Library.cs:101 ToggleMod`、`Projects.cs:120 InstallResource` | `ModDependencyInspection`、`LegacyLaunchEngine.McLaunchDependencyCheck/InstallLaunchDependencies`、`ResourceDownloadOperations`。核对授权、实际选择、重查、重复修复与写入前文件变化 |
| `backup`、`restore`、`history`、`worldBackup`、`backupStorage` | `Library.cs:116 Backup`、`:124 Restore`、`InstanceProtection.cs:137 InstanceHistory`、`:93 WorldBackupCommand`、`BackupStorage.cs:141 BackupStorage` | 复用世界备份、环境历史和存储位置事务。覆盖跨目录归属、运行中互斥、提交前目标复核及失败保留原数据 |
| `worldPreview`、`schematicPreview`、`worldSearch` | `WorldPreview.cs:127 WorldPreview`、`SchematicPreview.cs:10 SchematicPreview`、`WorldPreview.cs:180 WorldSearch` | 复用 WorldPreview.Core 数据源和投影解析。查询与地图标记写入、原版支持安装、场景绘制分开验证，数据查询不创建渲染控件 |

## M3–M10 的实际取舍

各行均以 `58ee3737e3e42649b3974fc0ae5c957619085f18` 为实验来源，原方法与测试编译范围见上表。主线的启动器配置、账号、MMC 事务和网络重试继续生效。没有合并实验分支、替换 Windows 解决方案或引入 Swift 工具链。

| 实验源码与符号 | 本轮结论与主线实现 | 验证与许可 |
|---|---|---|
| LaunchProfile.ScanProfiles、Java.InstalledJava | 保留 [InstanceCatalogService](../../src/Core/PCLLF.Core/Source/Application/InstanceCatalogService.cs) 的发布与排序，复用 Java 路径规则。Linux 对不同大小写的实例分别建立身份 | Test-Headless.py、legacy-java、SessionCatalogTests。原 Java 适配保留 LF 许可 |
| SchematicKit.Core、SchematicService.Read | 对照两份源码与同一 Sponge 样本后，五个相同格式文件由 [SchematicKit.Core](../../src/Components/SchematicKit/Core/SchematicKit.Core.csproj) 编译。WPF 原程序集保留渲染和类型转发 | WorldPreview.Tests 验证尺寸、统计、坏文件与取消。保留原 SchematicKit 来源和 fNbt 许可，新增独立读取入口按 MPL 列出 |
| SchematicPreview、WorldPreview.ProbeMap、WorldSearch | 采用区块、坐标、维度与世界范围读取，直接复用 [WorldPreview.Core](../../src/Components/WorldPreview/Core/PCLLF.WorldPreview.Core.csproj)。不复制 Apple 图形设备或窗口 | 区域压缩、负坐标、越界、损坏区块及预览交接测试。提取的独立区块数据实现按 MPL 标注 |
| BackupStorage.GuardBackupStorage、VerifyBackupIdle、BackupLocationRoot | 以主线引擎和 [BackupApplicationService](../../src/Core/PCLLF.Core/Source/Application/BackupApplicationService.cs) 实现共享和隔离存档的租约、迁移前核验及撤销。保留原历史格式 | world-backups、environment-history、instance-clone 与 Test-HeadlessData.py。保留原引擎许可，新增业务层按 MPL |
| Paths.DirectoryBinding、BindDirectory、Under | 每次操作单独保存[目录绑定](../../src/Core/PCLLF.Core/Source/Application/DirectoryBinding.cs)。卷、节点和文件替换按平台校验。Darwin 的句柄提交规则用于 Agent 与还原清理，Linux 使用本机实现 | 实例同名重建、软硬链接、撤销、暂存替换、权限、扩展属性及取消。独立文件事务按 MPL |
| Host.Main、Report、Emit、Workbench.csproj | 命令格式只在 [Headless](../../PCLLF.Headless/Commands.cs) 解析。任务进度与最终状态分离。未引入常驻服务、Swift IPC 或进程级目录变量 | 真实进程、退出码、取消、无 UI 上下文检查。CLI 与独立服务按 MPL |
| WorkbenchStore.refresh、schedule、launch | 提取并发、过期回调和固定目标的场景。[LauncherSelection](../../src/Core/PCLLF.Core/Source/Application/LauncherSelection.cs) 与任务登记在进程内共享 | foundation、validation-loaders、双端 instance-list-scan。参照用例，未复制 Swift |
| AdvancedLaunch.read、payload、attach | 使用主线参数构造器和 [LaunchRequest](../../src/Core/PCLLF.Core/Source/Application/LaunchRequest.cs)。固定 JVM、GC、窗口、脚本和目标，受管版本另核验实例偏好和发布定义 | Quick Play、MMC 启动、参数脱敏和真实 JDK 样例。保留主线启动器许可，新增快照按 MPL |
| LivingAgent、Terracotta、RunTerracottaSession | 采用有界宿主生命周期，复用 Agent.Core 与主线联机实现。设备凭据、工具授权和房间进程均由本次会话管理 | 离线流式会话、审批、受控子进程、跨壳回退。Agent.Core 沿用 MPL，原联机实现保留自身许可 |
| InstallChecks、CheckForge | 对照缺少 Java、损坏安装、实际发布和取消，实际使用本地 ZIP、回环 HTTP、JDK 与受管 Forge 覆盖。不会提交未完成的实例 | Test-HeadlessInstall.py、Test-HeadlessMmc.py、pack-update。用例重写，现有 LF 引擎保留来源 |
| AccountTests、CurseChecks、DependencyChecks | 使用主线 #260 的设备挑战、退避和诊断。移植测试意图，增加账号竞争、错误元数据、依赖计划和内容变化的拒绝样例。保留原平台授权边界 | AccountRequestTests、mod-dependency-online、mod-dependencies、LegacyFoundationTests。新独立测试按 MPL，原有测试按原许可 |

按文件核对 [MPL 清单](../../licenses/MPL-COVERED-FILES.txt) 和[第三方声明](../../THIRD-PARTY-NOTICES.md)。已运行的命令、具体版本及不能在本机运行的项目见[第一阶段进度](../PHASE1-PROGRESS.md)。Swift 视图、钥匙串、Metal、系统集成和 Apple 二进制均未纳入本次 Windows 构建。
