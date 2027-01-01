# M1 游戏启动调用链

范围从启动请求到游戏进程交给 Watcher。[登录与账号会话](accounts.md)和[游戏会话与退出](exit.md)另列。表中列出源码中的现有断言与待补项，本文未运行构建、测试或游戏。**请求获准、进程创建、游戏就绪、游戏退出是四个不同的时点。** 导出脚本只走前一段。

## 编译归属

- 基线 `3ee790ff` 的 [现代工程](../../modern/Main/PCL-Living-Fork.Modern.csproj)与[经典工程](../../classic/modern/Main/PCLLF.Classic.csproj)分别编译[现代 ModLaunch](../../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs) 和 [经典 ModLaunch](https://github.com/DDZmumo/PCL-Living-Fork/blob/3ee790ff3d450f2a259200593214abf8a4e140b0/classic/modern/Main/Modules/Minecraft/ModLaunch.cs)。两份 `CreateLaunchHost` 各自绑定登录、进度、内存、尺寸和依赖确认回调。
- 下文路径以仓库根为准，`M/` 代表 `modern/Main/`，`C/` 代表 `classic/modern/Main/`，「两端」表示各自同名文件，`MC/` 代表 `modern/Main/Modules/Minecraft/`，`引擎/` 代表 `src/Core/PCLLF.Core/Source/Launch/`。经典还链接 `MC/MmcLaunch*.cs`、`MC/LaunchDependencyCheck.cs` 等，并定义 `PCLLF_CLASSIC`。两个 Main 程序集分别为 `LivingPCL` 与 `PCLLF.Classic`，同源类仍有各自的类型身份、静态服务和运行状态。
- [Core 工程](../../src/Core/PCLLF.Core/PCLLF.Core.csproj)通过 `src/Core/PCLLF.Core/Source/**/*.cs` 编译应用服务与引擎，输出 `PCLCS.dll`。两端各自在 `Application/LauncherApplicationServices.cs` 用本程序集的 `ModLaunch.McLaunchOptions`、`ModMinecraft.McInstance`、`ModLoader.LoaderTask<McLaunchOptions, object>`、`ModLoader.LoaderCombo<object>`、`ModWatcher.Watcher` 闭合 `LaunchApplicationService`。仅共享源码无法让另一个宿主复用正在运行的会话。

## 入口与准入

| 入口与调用 | 状态所有者 | 读取与副作用 | 旧 UI 回调与两端差异 | 目标职责 | 现有测试与缺口 |
|---|---|---|---|---|---|
| 现代 `M/Glass/GlassLauncherView.xaml.cs` 的 `LaunchButton_Click` → `StartRequested` → `M/Glass/GlassShellRuntime.cs` 的 `OnStartRequested` → `LauncherApplicationServices.Launch.Start()` | 视图保存显示快照，实例与启动状态由应用服务持有 | 启动中点击改发 `CancelRequested`。无可用实例且允许安装、列表空闲等条件满足时转下载页 | 取消待办实例设置，调用 `PageChange` 或请求刷新 | WPF 留按键、导航和刷新，服务判断是否可启动 | `glass-shell` 覆盖按钮事件，待补真实准入与无实例分流 |
| 经典 `C/NativeHandles/PCL.PageLaunchLeft.Handles.cs` 的 `BtnLaunch` → `C/Pages/PageLaunch/PageLaunchLeft.xaml.cs` 的 `LaunchButtonClick` → `classic/presentation/Launch/LegacyLaunchLeft.cs` 同名方法 → `CreateHost().StartGame` → `ModLaunch.McLaunchStart(options)` → 同一应用接口 | `LegacyLaunchLeft.launchButtonState` 是按钮状态 | 校验加载态、按钮与右页状态，3 启动、2 转安装，愚人节逻辑可写 `AprilYear` | 显式导航与动画。`C/FormMain.Glass.cs` 中 `GlassShellPreferred` 为 false，勿将同名 Glass 路径视为经典首页 | 保留经典交互，只投递一次请求 | `classic-shell` 有页面检查，待补状态 2、3 的点击与回车等价性 |
| 两端 `Modules/ModEvent.cs` 的 `Launch`、`Modules/Minecraft/QuickPlayWorlds.cs` 的 `Start`、`Pages/PageInstance/PageInstanceOverall.xaml.cs` 的 `LaunchScript` → `McLaunchStart(options)` | 调用方显式传 `Instance` 及 `ServerIp`、`QuickPlayWorld` 或 `SaveBatch` | `PCLLF.WPF.Core/Instances/RecentWorldQuickPlay.cs` 校验实例、版本、世界路径、在跑游戏。`InstanceOverallPageController.cs` 的 `Script` 先要求普通实例 | 前者导航主页，后者弹保存框。两份控制器均由经典 WPF.Core 链接 | 将准入检查纳入启动服务，前端传用户选好的路径 | Migration `quick-play`、Facade `launch-process` 有规则与参数检查，待补导出与进服入口 |
| 两端共用 `M/Application/TerracottaLobbyController.cs` 的 `LaunchGame` 和 `M/Application/Agent/LauncherAgentRepairTargetBridge.cs` 的 `LauncherRepairService.Target.RelaunchAsync` → `Launch.Start(options)` | 均设置 `KeepLauncherVisible`，修复重启还按选项对象关联尝试 | 前者检查 `CanLaunch`，后者仅用于普通实例，复核修复结果并等待对应的 `LauncherRepairService.ProcessStarted` | 修复桥经 `Application.Current.Dispatcher` 发起并轮询 | 按请求标识发布创建结果，保留可见性意图 | `terracotta-lobby`、`agent-repair` 是相关入口，待补另一请求不能误报成功 |
| 两端 `Application/LauncherApplicationServices.cs` 的 `CreateLaunchService` → [LaunchApplicationService.Start](../../src/Core/PCLLF.Core/Source/Application/LaunchApplicationService.cs) → `ModLaunch.StartFromApplication` | 静态 `LaunchOwner.Runtime` 保存目标、选项、根任务、组合任务、Java、参数、编码、取消提示、进程与 Watcher。`InitializeApplicationTasks` 建根任务，登录任务归 `AccountOwner` | `VerifyUiAccess`、防重入、根任务或组合任务处于 Loading 或仍有工作线程时拒绝。通过账号检查后复用根任务，目标取显式实例或 `SelectionOwner.Runtime.Instance`。拒绝或激活前异常恢复原 Runtime，激活后异常保留新会话 | `RunInUi()` 检查线程，`Hint` 报忙。均阻止 `InstanceLogin.Picking` 和角色待选，现代还检查 `LauncherAccountSession.ExternalCharacterSwitchPending` | 会话内串行准入，账号状态由账号服务提供。只在适配器检查控件线程 | `foundation`、`application-services` 覆盖重入、失败恢复、固定目标与工作线程收尾，待补双宿主同时请求 |

两版回车入口在 `presentation/Window/LegacyMainWindowInput.cs` 与 `classic/presentation/Window/LegacyMainWindowInput.cs`。两端 `FormMain.xaml.cs` 将 `LaunchButton` 分别接到 `glassShell.StartFromHome()` 和 `FrmLaunchLeft.LaunchButtonClick()`。现代经 `M/Glass/GlassShellIntegration.cs` 检查初始选择已完成。

## 引擎到进程

两端 `Modules/Minecraft/ModLaunch.cs` 的静态 `Service` 各自通过 `CreateLaunchHost()` 装配。[LegacyLaunchHost](../../src/Core/PCLLF.Core/Source/Launch/LegacyLaunchHost.cs) 既有工作委托也有页面回调。`Dispatch`、`DispatchWait` 分别调用 `ModBase.RunInUi`、`RunInUiWait`。[引擎](../../src/Core/PCLLF.Core/Source/Launch/LegacyLaunchEngine.cs)的 `WriteLaunchLog` 先过滤令牌与用户名，再写日志和调试界面，迁移时保留脱敏顺序。下表的 `LegacyLaunch*.cs` 均为 `引擎/` 下同一个 `LegacyLaunchEngine` 的分部文件。

| 入口与调用 | 状态所有者 | 读取与副作用 | 旧 UI 回调与两端差异 | 目标职责 | 现有测试与缺口 |
|---|---|---|---|---|---|
| [LegacyLaunchLifecycle.cs](../../src/Core/PCLLF.Core/Source/Launch/LegacyLaunchLifecycle.cs) 的 `McLaunchStart(options)` → `GetLaunchBlockReason` → 根 `McLaunchLoader.Start` | `CurrentLaunchOptions` 转发 Runtime。`ReadLaunchInstance` 在活动且目标非空时读固定目标，其他时候读当前选择 | 检查整合包目录、清理、加载态。显式切换会先加载并写选择，再检查备份、克隆、历史、整合包更新、实例锁和中断的环境修改。恢复 Runtime 不会回滚这次选择 | `PageOtherTest.IsCleaningGameFiles`、`WorldBackupsUi/InstanceClonerUi/EnvironmentHistoryUi.IsBusy` 参与决策。切换刷新按钮与账号，放行后执行 `AprilGiveup`、移除实例选择页 | 以 `McInstanceLock` 为基础协调完整操作周期，保留 `WorldBackups.IsBusy` 等真实业务约束 | `application-services`，待补显式切换后被拒、检查与写入竞争 |
| 根任务重载 `McLaunchStart(loader)` → `RunLaunch` → `PrecheckLaunch` → `CreateLaunchCombo` | 引擎保存 `launchLog`，Runtime 保存组合任务。两端 `ReadLaunch` 取根任务、目标路径、可读 PID 与 `ModWatcher.HasRunningMinecraft` | 校验游戏根、版本路径和实例状态，以 `!MmcInstanceInspector.Read(PathVersion).IsLegacy` 分流。检查登录输入，部分离线情形会选择试玩或取消。组合任务登记到任务栏 | `DispatchWait` 切启动页、非导出时开日志窗、取账号输入。现代读 `LauncherAccountSession`，经典读登录页。`McLaunchState` 及进度刷新在现代更新最近世界与进度，在经典切换左右页、清日志。失败仍走 `MicrosoftLoginDialog.Report` 或消息框 | 预收集输入，发布阶段、日志与错误，赞助和网站提示归前端，试玩是业务决定 | 待补无 Dispatcher 的预检、旧任务迟到、日志窗失败与账号切换 |
| 普通实例含加载器，`BuildClientLaunchSteps` → `LegacyLaunchArguments.cs`、`LegacyLaunchPrerun.cs` | Runtime 的 Java 与编码，选定库列表供参数和 natives 共用 | Java 选择或下载、登录及可选内存优化可并行。`ClientFixStep` 包装 `ModDownload.DlClientFix`，强制阻塞，之后才恢复存档、检查模组、构造参数、解压、预启动。可能写配置、启动器档案或 GPU 偏好 | `PageOtherTest.MemoryOptimize`、`MyWpfExtension.Computer.Info`。两端用 `InstanceRamPolicy`，现代经 `LauncherMemory.ForInstance`，经典经 `PageInstanceSetup.GetRam` | 保留 Loader 阻塞与取消语义，注入内存及平台能力，冻结 Java 偏好、目录与参数 | `launch-process` 有补全阻塞测试，待补 Java 与补全交错、跨页后工作目录不变 |
| 普通 `LegacyLaunchDependencies.cs` 的 `CheckLaunchDependencies` → `ModLaunch.DependencyContext/DependencyReport/DependencyPlan` → `InstallLaunchDependencies` | `ModDependencyAutoFill.Service` 持有已接受结果，单次循环保存已尝试操作。报告、方案仍以 `Source` 携带 Main 类型 | 关闭检查、导出或不可加载模组时跳过。读取整合包来源及本地归档，按需在线补充。关闭自动补全仍可评估本地方案 | `RunInUi` 更新模组页警告，`DispatchWait` 确认或导航。现代用 `GlassModDependencyCheckView` 与 `LauncherInstanceContext.Instance`，经典用 `ModDependencyCheckView` 与 `PageInstanceLeft.Instance` | 依赖服务返回报告、可选操作和所需决定，UI 只收集选择 | `launch-dependencies` 覆盖复查和重复修复，`agent-chat-ui` 覆盖诊断分支。待补下表完整决定矩阵 |
| 普通 `LegacyLaunchProcess.cs` 的 `McLaunchCustom` → `McLaunchRun` | 选项保存环境还原点，`StoreProcess` 写 Runtime 并通知修复服务 | 写过滤令牌的脚本。导出成功打开文件位置并 `CancelParent`，不执行自定义命令或启动游戏。正常路径可执行 `cmd.exe`，再按条件捕获环境、复查忙碌、恢复存档、准备本地皮肤并校验启动库。游戏工作目录为 `PathIndie` | `OpenExplorer`、提示与日志留在前端。`Modules/Base/ModBase.cs` 的 `StartProcess` → `src/Core/PCLLF.Core/Source/Foundation/LegacyBaseOperations.cs` → `Process.Start` | 进程服务记录 `GameRunJournal.RecordStarted`，保留创建后取消、皮肤挂接失败时的回收，再交接 `McLaunchWait` | `launch-process` 用受控 cmd，待补创建失败、导出成功无游戏进程、导出失败 |
| MMC 登录及可选内存步骤 → `MC/MmcLaunch.cs` 的 `CreateSteps` → `Context.PrepareAsync`、`Custom` | 每次新建 Context，保存实例标识、Java、偏好、认证及准备快照 | 拒绝 `SaveBatch`。恢复旧会话，按实际 `GameRootLeaf` 定位，等本次登录完成，`MmcLaunchJava.SelectAsync` 选 Java，按确认采用变体、执行包内 PreLoad，`MmcInstanceBackend.PrepareLaunchAsync` 准备文件，再准备认证、存档、个人设置、QuickPlay 和用户命令 | `ConfirmVariantAdoption`、`ConfirmPackageCommands` 默认经 `RunInUiWait` 与 `MyMsgBox`。缺少 MMC 适配器会失败，不进入普通补全或普通依赖弹窗 | 保持独立 MMC 编排，以显式决定替代静态确认委托 | `mmc-launch-java`、`mmc-variant-launch`、`mmc-phase2-dotmc-active-root`，待补两端缺少决定时的行为 |
| MMC `Context.Start` → `引擎/MmcRuntimeLaunchBuilder.cs` 的 `BuildPreparedAsync` → [MmcSessions.Launch](../../src/Core/PCLLF.Core/Source/Minecraft/MmcTransactions/MmcSessions.cs) | 目录准入租约、Java pin、持久会话记录和 `MmcLaunch.Active`。直接写 `McLaunchProcess` 与 `McLaunchWatcher` | 核对类路径和启动权限，释放租约后执行 PreLaunch，必要时重验输入。重新取得租约，同一线程完成末次校验、写 Launching、启动、写 Running。直接启动走 `Process.Start`，包内包装命令走同目录 `MmcSessionProcessTree.cs` 的 `CreateProcessW` 并核认 Java 子进程 | 决策与外部命令均在最终租约外，租约内不得等待 UI。此路径不经过普通 `StoreProcess` | 保护连续登记区间，将 Windows 进程树能力与会话协议分开。无法证明退出时保留恢复资料 | `mmc-launch-replay`、`mmc-phase2-launch` 使用隔离夹具。待补无窗口组合与授权本地实例验收 |

## 依赖决定与迁移次序

| 旧返回值 | 必须保留的结果 |
|---|---|
| 1 | 仅在有修复且未重复时执行。携带真实选中的禁用项、还原与替换确认。重验 `mods` 目录，`McInstanceLock.TryAcquire` 成功后由 `RedoableWorker` 安装，等待停止再复查。新前置可再次询问，已尝试项不得重复执行。 |
| 2 | 取消。`LaunchDependencyCheck.Confirm` 的 Agent 诊断入口也返回 2，等待旧启动和实例占用结束后才尝试打开诊断。 |
| 3 | 记住这次检查结果并仍然启动，相同结果可复用。 |
| 其他、1 但无可用修复或方案重复 | 打开目标实例的模组管理并取消。无宿主决定时新接口应返回“需要输入”，不可默认放行。 |

1. M2 已接入共享实例目录读取与候选选择，启动前仍需单独检查目标。用 `tests/PCLLF.Migration.Tests/ApplicationServiceTests.cs` 与 `tests/PCLLF.Native.Facade.Tests/ApplicationServiceChecks.cs` 固定准入、取消收尾与选择语义，再补两版真实入口、上表决定和目录变更测试。
2. M3–M5 先统一会话与操作互斥，再固定实例目录身份、账号引用、设置及尺寸。普通跟随窗口时，现代读取 `GlassView.BodyFrame`，经典读取 `PanForm`，经 `GetPixelSize` 后引擎另扣标题栏，旧 Java 还有 DPI 修正。MMC 继承全局窗口模式时由 `MC/MmcLaunchPreferences.cs` 直接量取 `FrmMain`。先对照不同 DPI 的最终参数，再迁移换算。普通 QuickPlay 覆盖自动进服，MMC 当前拼接 `ExtraGameArgs`，未见直接读取 `ServerIp`，应单测这一差异。
3. M6 分离决定、日志和进程事实，M8 提取 Windows 实现。先用临时目录及受控子进程验证脱敏参数、工作目录、只创建一次与失败回收。Facade 组见 [Facade 测试入口](../../tests/PCLLF.Native.Facade.Tests/Program.cs)，其中 MMC 回放等需显式选择。真实 Minecraft、GTNH 与真实授权另验。
