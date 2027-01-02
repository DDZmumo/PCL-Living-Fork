# PCL-LF 第一阶段实施方案 · WPF 与 C# 业务逻辑解耦

[阶段 1](PHASE1-WPF-DECOUPLING.md) · [阶段 2](PHASE2-WPF-SHELL-ISOLATION.md) · [阶段 3](PHASE3-WINDOWS-AVALONIA.md) · [阶段 4](PHASE4-CROSS-PLATFORM-MODERN.md)

> 交给 Codex 的任务：在最新 main 上按 M1–M10 实施，保留两个 Windows WPF 界面和用户数据。交付同一套可由现代 WPF、经典 WPF、无界面宿主直接调用的 C# 业务实现。以真实构建、业务行为和回归证据验收。

**本轮进度**见 [M1–M10 实施记录](docs/PHASE1-PROGRESS.md) 与 [验证清单](docs/phase2/verification.json)。共享业务和无窗口入口已在 macOS、Linux 运行。末尾保留涉及 Windows 实机的验收框，详见[待验项](docs/PHASE2-PROGRESS.md#尚待真实-windows-验收)。

## 1. 执行约定

1. 先读仓库及子目录适用的 AGENTS.md、[架构说明](docs/ARCHITECTURE.md)、项目文件、[本地 CI](scripts/Test-LocalCi.py) 和相关测试。记录工作区状态、实际 HEAD、SDK 与子模块版本。保留用户已有改动。文中新增类型名是设计建议，现有等价实现优先。
2. 从最新 main 建立工作分支。只读检出实验分支作对照。每次完成一个可构建的纵向改动，先补行为测试，再接入现代和经典两个调用方，验证后删除被替代的业务分支。每个里程碑可拆成多个提交。不要一次性移动全部目录或一次性重写所有 Host。
3. 在实施分支维护 `docs/PHASE1-PROGRESS.md`，逐项记录里程碑、涉及文件、旧入口与新入口、测试命令和结果、剩余调用者、回退办法、下一步。每次恢复任务先读进度并复核 git diff。遇到环境限制，记录具体缺口，继续可独立验证的工作。未运行的测试不能标为通过。
4. 第一阶段不引入 Avalonia，不更改 UI 设计，不重写 Loader 调度模型，不更换用户配置和账号格式，不要求将全部页面改为 MVVM。两套 WPF 的纯页面复用、跨界面导航和宿主热切换留给第二阶段。后续只迁移现代界面到 Avalonia。Windows 经典界面暂时保留 WPF，Linux、macOS 只交付现代界面。
5. 尽量保持每个提交可单独回退。并行对照只适用于无副作用的计算，下载、授权、写文件、启动进程只执行一次。用临时目录、测试账号和可控子进程，禁止对用户真实游戏目录做清理、恢复、迁移或故障注入。

### 基线与复核

本方案审阅的 [main 快照](https://github.com/DDZmumo/PCL-Living-Fork/tree/cddff058e6dbf3b2852ba7666757a4e388273b50) 已包含 #260 的微软登录重试与诊断。[macos-swiftui-exp 快照](https://github.com/DDZmumo/PCL-Living-Fork/tree/58ee3737e3e42649b3974fc0ae5c957619085f18) 与之分叉于 `c28029915cf46398ed93804426d98173a5674f8a`。审阅时 main 独有 5 个提交，实验分支独有 12 个。执行时重新核对差异，保留主线新修复。

```bash
git status --short
git fetch origin main macos-swiftui-exp
git rev-parse HEAD origin/main origin/macos-swiftui-exp
git merge-base origin/main origin/macos-swiftui-exp
git rev-list --left-right --count origin/main...origin/macos-swiftui-exp
git submodule status --recursive
dotnet --info
python scripts/Test-LocalCi.py --help
```

在干净的独立工作区按仓库要求初始化子模块。若当前分支已有工作，沿用工作分支或另建 worktree，勿覆盖改动。以下命令以 Bash 为例，实验快照可直接读取，无需切换主工作区。

```bash
MAC=58ee3737e3e42649b3974fc0ae5c957619085f18
git show "${MAC}:PCL-Living-Fork.macOS.slnx"
git show "${MAC}:macOS/Core/Host.cs"
git ls-tree -r --name-only "$MAC" -- macOS/Core macOS/Tests macOS/InstallChecks SchematicKit.Core
git diff --stat origin/main..."$MAC" -- PCLCS modern/Core PCLLF.WorldPreview.Core PCLLF.MMCC.Core
git diff --stat "$MAC" origin/main -- src/Core/PCLLF.Core/Source/Network src/Core/PCLLF.Core/Source/Launch
```

若远程分支已更新，另查固定快照之后的变动。不得整体合并实验分支、用其解决方案替换 Windows 解决方案，或把实验分支移除 Windows 工程的提交带回主线。

## 2. 目标边界与现有资产

第一阶段的验收问题是：关闭两个 WPF 工程的构建后，能否由同一份产品业务代码完成实例扫描、账号流程、依赖检查、安装、游戏启动和退出处理？只移除 using 或把控件调用包进委托不够。

| 层 | 保留或新增的职责 | 禁止依赖 |
|---|---|---|
| [PCLLF.Core](src/Core/PCLLF.Core/PCLLF.Core.csproj) 与独立核心库 | 规则、解析、业务引擎、文件事务。保留 PCLCS.dll 身份和命名空间 | Main、Presentation、WPF、Avalonia、具体窗口 |
| [src/Core/PCLLF.Core/Source/Application](src/Core/PCLLF.Core/Source/Application) | 先在现有服务上统一输入、快照、状态与命令 | 从页面读取状态、需要 UI 消息泵才能完成的命令 |
| 可选 PCLLF.Application | 跨核心库的编排、会话与服务装配，net10.0 | WPF、平台具体类型、对 Main 的反向引用 |
| 平台契约与实现 | 契约由调用方可引用的中立层定义，Windows 实现由入口注入 | 核心反向引用平台实现、用窗口句柄表示业务输入 |
| 两套 WPF 适配层 | 读取控件、调度、导航、对话框、动画、窗口及音乐策略 | 重复实现业务检查、锁、账号写入和文件提交 |
| 新增 PCLLF.Headless | 同一产品程序集的开发验证入口 | 引用任一桌面前端、复制业务源码、通过反射启动 WPF |

**先扩展已存在的四套服务。** 现有 Core 使用通配符编译 PCLCS 源码。避免把同一文件再次编译进新项目。若引入独立 Application，依赖方向为 Application → Core。Core 引擎所需的类型留在 Core 或更低层的中立契约中。不能用循环引用或扩大 InternalsVisibleTo 解决装配问题。

| 已有实现 | 首要改造点 |
|---|---|
| [TaskApplicationService](src/Core/PCLLF.Core/Source/Application/TaskApplicationService.cs) 与 [ApplicationSnapshots](src/Core/PCLLF.Core/Source/Application/ApplicationSnapshots.cs) | 复用 RuntimeTasks、句柄、取消和 IsSettled 语义。把真实任务注册放到共享会话 |
| [LaunchApplicationService](src/Core/PCLLF.Core/Source/Application/LaunchApplicationService.cs) | 沿用 LaunchRuntimeState，查清 commands.Read、Start 和取消的实际绑定，替换依赖页面的泛型实参与委托 |
| [AccountApplicationService](src/Core/PCLLF.Core/Source/Application/AccountApplicationService.cs) | 追踪 VerifyAccess、Validate 和账号写入。分开 UI 线程访问检查与业务同步 |
| [InstanceSelectionApplicationService](src/Core/PCLLF.Core/Source/Application/InstanceSelectionApplicationService.cs) | 统一目录、实例选择与变更通知。页面临时选中项不能覆盖运行中的启动目标 |

在两个 Main 的装配点追踪上述类型被实例化的位置、泛型参数所属程序集、静态字段和实际回调。两个界面的同名类型可能来自不同程序集。跨边界传中立的实例标识、路径和不可变快照，不强制转换两个 Main 中的 McInstance、Loader 或页面类型。一个启动器会话只创建一套业务服务，切换界面仅替换订阅者。

## 3. macos-swiftui-exp 回迁清单

先读实验分支的 [架构](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/docs/ARCHITECTURE.md)、[32 组差距复核](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/docs/MACOS_GAPS.md) 和 [解决方案](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/PCL-Living-Fork.macOS.slnx)。下表路径均相对实验快照。按“候选源码、提取规则、只作参照”分别处理。每项在进度表填写来源 SHA、源符号、主线对应符号、结论、测试及许可。

| 来源 | 复用方式及目标 | 保留差异与验收 |
|---|---|---|
| src/Components/SchematicKit/Core/SchematicKit.Core.csproj 与格式读取器 | 候选源码。对比主线 SchematicKit 的读者、模型、资源及 fNbt 依赖。先用同一投影样本比较两端解析，再提取唯一的纯格式读取实现 | 实验工程只承载格式读取。旧 WPF 查看器保留程序集和渲染依赖。防止类型同名冲突。验证尺寸、方块统计、损坏文件和取消 |
| macOS/Core/SchematicPreview.cs、WorldPreview.cs | 提取投影摘要、坐标和维度校验、世界数据查询。优先调用 WorldPreview.Core 现有数据源，JObject 到强类型请求的转换留在边界 | 不搬 Metal、相机、纹理、窗口、arm64 二进制或 Swift 展示字段。验证相同存档、维度和坐标的结果及越界行为 |
| macOS/Core/BackupStorage.cs | 对照 GuardBackupStorage、VerifyBackupIdle、BackupLocationRoot，提取备份位置归属、操作互斥和迁移复核规则 | 主线保留配置路径和备份事务。测试共享存档、实例存档、还原点、目标变化和写入失败后的原数据 |
| macOS/Core/Paths.cs | 提取绑定目录后在写入前重新核对身份的策略。将卷、文件身份查询放入平台实现 | 不直接复制 Darwin 原生调用或静态 boundDirectory 到常驻进程。按操作保存绑定值。覆盖软链接替换、路径别名、目录重建 |
| macOS/Core/Host.cs、Workbench.csproj | 提取命令清单、进度与最终结果的区分、取消及错误传播。逐个追踪 partial Host 中的实现 | 不将命令 switch、标准输入输出、JObject 或全局静态状态引入产品服务。普通命令在 Mac 是短进程，迁成常驻服务后验证连续请求互不污染 |
| macOS/PCLLF.SwiftUI.Core/WorkbenchStore.swift | 提取写入互斥、队列与启动目标独立于页面选择的用例，回填 C# 任务和会话服务 | SwiftUI 状态绑定留在实验分支。切换页面或界面不重排任务，不重复提交，不改变正在启动的实例 |
| macOS/PCLLF.SwiftUI.Core/AdvancedLaunch.swift | 对照 read、payload、attach 的选项、占位符、服务器和世界参数，优先复用主线已有参数生成器 | 不引入 Swift 或把已确认过的本机选项当作跨机器授权。测试空格、Unicode、QuickPlay、MMC 参数和敏感值脱敏 |
| macOS/Assistant/LivingAgent.cs、macOS/Core/Host.cs 的 agent、terracotta | 提取会话创建、停止、取消和结果映射，复用主线 Agent.Core 和现有联机实现 | 保留本机审阅、凭据隔离和主动发送边界。测试取消后没有遗留进程或重复回调 |
| macOS/InstallChecks、macOS/Tests/AccountTests.csproj、CurseChecks、DependencyChecks | 优先移植跨平台输入样例、断言、失败路径到主线测试；先核对 csproj 实际编译项 | 去掉对 Swift 包、Mac 安装目录和真实钥匙串的依赖。不能直接运行的用例记录替代测试和差异 |

### 命令映射与取舍

从 [Host.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/Core/Host.cs) 的分发入口追到方法体。先找主线等价实现，已有能力只补差异和测试。不要为每个命令机械新增一个接口。

| Mac 命令 | 归入主线 | 关键断言 |
|---|---|---|
| scan、instanceStats、inspect、components | 实例目录和 MMC 服务 | 身份一致，未成功前不更换选择 |
| account、identity、skins | 账号与皮肤服务 | #260 重试和诊断保留，失败或取消不覆盖有效会话 |
| runtime、launchOptions、launch、memory、server | Java 与启动编排 | 区分启动计划和实际进程。不能把生成计划当作游戏已启动 |
| fileDownload、install、cursePack、packUpdate、packExport | 下载、整合包及文件事务 | 只有最终提交成功可发布新实例，取消和失败可复查 |
| dependencies、completeDependencies、toggle、resource | 模组审查与修复 | 用户决定、重查、重复修复保护一致 |
| backup、restore、history、worldBackup、backupStorage | 备份与历史 | 互斥、目录身份、回滚一致 |
| worldPreview、schematicPreview、worldSearch | 数据查询与解析 | 查询不创建渲染控件或图形设备 |

实验分支的进程通信只作为未来外部宿主的参考。第一阶段两个 WPF 和 Headless 均使用进程内 C# 调用。不要引入常驻后台、IPC 或 Swift 工具链作为 Windows 构建前提。移植代码保留来源、版权头、文件许可和相关声明；更新仓库要求的清单。

## 4. 实施顺序与提交边界

### M1 记录依赖和现有行为

- 先运行第 5 节现有基线。检查现代和经典 csproj 的 Compile、Link、ProjectReference、Aliases、条件编译、生成文件和资源，记录实际编译归属。以编译后的依赖和调用链为准。
- 在 PCLCS、两套 Main/Modules、src/WPF/Modern/Main/Application、两套 WPF.Core 与 Presentation 追踪 FrmMain、Page、Dispatcher、RunInUi、DispatchWait、MyMsgBox、Hint、DllImport、LibraryImport 和静态可变字段。区分未使用的 using、真正的业务决策和纯显示。
- 输出“入口 → 状态所有者 → 读写副作用 → 旧 UI 回调 → 目标服务 → 测试”映射。先覆盖启动、登录、取消、安装和退出。记录双界面同一场景的差异，保留有意的显示差异。

### M2 证明一个不依赖窗口的纵向调用

- 从实例扫描或已安装 Java 列表开始。复用现有 Application 类型，新增最小 Headless 入口与临时目录样例。先运行真实读取和校验，再把结果绑定回双 WPF。禁止用固定结果代替真实引擎。
- 若必须跨库编排，再建 net10.0 的 PCLLF.Application。先在入口构造共享会话，显式注入服务。保留原静态入口作为薄适配器，禁止新建全局可变服务定位器。
- 验收：三个入口读同一数据集，得到相同实例标识与排序。机器上无需 WindowsDesktop 即可构建并运行无窗口样例。

### M3 统一任务、互斥和状态

- 对照两套 ModLoader、src/Core/PCLLF.Core/Source/Loaders/LegacyLoaderContracts.cs、LegacyLoaderTaskEngine.cs。将输入委托在边界转换为快照，任务进度、日志、取消、完成分别通知。DispatcherOperation、任务栏刷新和按钮状态留在前端。
- 在 ModLaunch.CreateLaunchHost 追踪 PageOtherTest.IsCleaningGameFiles、WorldBackupsUi.IsBusy、InstanceClonerUi.IsBusy、EnvironmentHistoryUi.IsBusy。把实际操作从准备到提交或回滚的完整周期纳入业务租约。不能只删除 UI 忙碌检查。以现有 McInstanceLock 为基础，明确全局操作与实例级写入的冲突矩阵。
- 校验与获取锁须原子化。等待用户输入时不得持有会阻塞回调的内部互斥锁。恢复执行前复核操作代次、取消和目录身份。保留 Loader 工作线程身份、重入、迟到回调、StartIfNeeded 与取消语义。
- 验收：同一实例恢复与启动互斥，不同实例允许的任务仍可并发。取消两次、回滚异常、旧工作线程迟到、切换界面都不重复释放、不覆盖新任务。任务显示完成与实际文件工作结束分开验证。

### M4 配置、实例、Java 和路径

- 从 ModBase、Settings、ModMinecraft、ModJava 和 LegacyJavaContracts 梳理持久化与 UI 访问。复用现有配置键、默认值、目录约定、MMC 引用和读写时序。调用方传入已选择的路径，文件选择器仅在前端。
- 选择实例与启动目标分离。创建请求时捕获实例、目录身份、账号引用、Java 偏好、内存、启动选项和目标。像素尺寸由前端按 DPI 转换一次，Headless 使用明确配置或已有默认值。
- 验收：Java 自动选择、指定 Java 失效、Unicode 与空格路径、MMC 外置目录、扫描中切换选中项。打开另一个页面后原启动请求仍针对原实例。

### M5 账号与微软授权

- 复用 src/Core/PCLLF.Core/Source/Network 下 MicrosoftLoginNetwork、MicrosoftDeviceAuthorization、MicrosoftLoginDiagnostics 和 src/Core/PCLLF.Core/Source/Launch/LegacyLaunchOAuth。保留 main 的网络重试、取消分类和双界面诊断。不要用较早 Mac 实现覆盖。
- 设备授权发出带有效期的挑战，前端负责显示和打开浏览器。以账号和请求代次关联结果。成功后通过现有会话保存路径一次提交。移除核心对 MicrosoftLoginDialog.Report、等待弹窗队列及登录控件的调用。
- 验收：离线登录、授权成功、拒绝、过期、重试、超时、取消后迟到成功、旧账号刷新与新账号切换竞争。用模拟 HTTP 验证协议与写入时序。真实授权单列人工验证。令牌、设备码与凭据不得进入日志或测试快照。

### M6 启动和进程生命周期

- 在现代与经典 ModLaunch.CreateLaunchHost 对照拆分设置、实例、账号、Java、依赖、进程和显示。把 LegacyLaunchLifecycle 中 LoginPage、LaunchingPage、OpenLaunchLog、RefreshRecentVisibility 和 DispatchWait 迁到前端订阅或输入准备。保留 SaveBatch 等非启动路径。
- 在 LegacyLaunchDependencies 中将数字弹窗结果映射为领域决定。先写特征测试锁定当前语义：1 进入可用修复分支，2 取消，3 仍然启动，其余按原逻辑返回模组管理。修复选择要带真实选中项。保留重复修复防护、复查、取消和 mods 目标重验。无决定时明确返回需要输入，不默认放行。
- 把 ModWatcher、LegacyWatcher 的进程事实与音乐、隐藏、还原、退出策略拆开。业务发布创建进程、游戏就绪、退出和崩溃；UI 决定窗口与音乐行为。区分启动过程结束与游戏会话结束，保留多进程计数和游戏期间需要的锁。
- 验收：原版、加载器、MMC/GTNH、QuickPlay、保存脚本、进程启动失败、正常退出与崩溃。先用可控子进程核验参数、工作目录、退出码和回收，再用授权的本地实例做真实启动。参数对照必须脱敏。

### M7 下载、安装与模组

- 分离 ModNet、ModDownload、ModDownloadPreparation、ModDownloadDependencies、ModModpack、ResourceSearcher 和 ModpackUpdateFlow 的计算与展示。业务返回安装计划、目标版本、冲突、备份和覆盖范围；UI 收集选择；执行前核验计划仍有效。
- 对照 Mac install、dependencies、packUpdate 的输入输出，保留主线文件事务、校验、重试与回滚。进度达到 100% 仍需等待提交完成。不得让两套 UI 重复发起写入。
- 验收：本地测试源模拟中断、错误校验值、取消、文件占用、磁盘写入失败和重试。校验旧实例可用，临时文件按原策略处理，没有半成品出现在实例列表。

### M8 平台能力分离

- M2 起按需提取契约，本步集中检查遗漏。WindowsChildProcessJobObject、NativeMemoryOptimizer、凭据、注册表、Java 发现、系统内存、文件关联、更新安装等放到无 WPF 的 Windows 实现。文件选择、DWM、窗口句柄、图像显示仍归桌面适配层。
- 优先使用标准 .NET API。为真实平台差异提供小接口和能力查询。对不支持的能力给出明确结果，禁止伪成功或悄悄放宽校验。Headless 中立工程不得静态引用 Windows 实现；用独立 Windows 装配入口或测试宿主验证真实 Windows 服务。
- 验收：Linux 可构建共享层，Windows 真实实现按原逻辑运行，模拟平台缺少优化能力时常规启动不受影响。

### M9 清理剩余业务与复用实验成果

- 逐项验收备份恢复、历史、克隆、崩溃报告、更新、资源收藏、账号皮肤、联机、Agent、世界与投影。每项至少一条成功路径和一条失败或取消路径。M1 清单中每个真实调用必须有归属。
- 执行第 3 节对照，记录复用、保留主线或延后原因。主页内容获取与校验独立，受限标记解析、控件、动画、视频和 D3D 呈现仍归 WPF。测试无图形设备下数据查询。
- 验收：两个前端对同一操作得到一致的业务结果；任何界面退出订阅都不会终止仍在运行的业务或泄漏旧窗口。

### M10 无界面入口、依赖检查与发布回归

- 将 M2 的入口扩展到实例扫描、Java、账号、依赖审查、安装、启动、进程退出、备份恢复、崩溃报告。提供帮助、临时工作区参数、结构化结果、明确退出码及取消方式。缺少授权、用户决定或平台能力分开报告。默认不写真实用户目录。
- 将架构检查接入现有 CI。检查编译目标、传递引用、程序集公开签名和产品实际装配；检测 WPF、WinForms、WindowsDesktop、Avalonia、Main、Presentation 反向引用。加入无 Dispatcher、无同步上下文的业务运行测试，防止仅靠委托隐藏 UI 依赖。
- 清理迁移完成的旧实现、无用静态缓存和事件订阅，更新 docs/ARCHITECTURE.md、测试入口和来源清单。保留纯界面适配与第二阶段待办清单。

## 5. 构建、测试与完成判定

先核对当前脚本帮助。以下为审阅基线已有命令，按改动选择定向回归，最终覆盖完整相关套件。

```bash
dotnet build src/Core/PCLLF.Core/PCLLF.Core.csproj -c Release
python scripts/Test-LocalCi.py --suite quick
python scripts/Test-LocalCi.py --suite migration
```

Windows 环境另跑。若有工具链、历史链接或资源前置条件，按脚本配置，记录跳过原因。

```powershell
python scripts/Test-LocalCi.py --suite facade --facade-group application-services
python scripts/Test-LocalCi.py --suite wpf --suite native --suite facade
```

扩充 [ApplicationServiceChecks.cs](tests/PCLLF.Native.Facade.Tests/ApplicationServiceChecks.cs) 与 Migration.Tests，新增 Headless 和应用服务用例，使用真实产品 DLL。将新增命令写入进度文档和 CI，Linux 运行无界面测试，Windows 运行两个界面。既有故障需附基线对比，禁止删除断言或把跳过记为通过。

- [x] 仅构建共享核心与 Headless 可完成真实业务路径，生产服务未被另一份测试实现替代。
- [ ] 主线与实验分支差异逐条有去向，Windows 数据、账号、MMC 与文件事务兼容，现有 #260 诊断保留。
- [ ] 业务不读页面、不控制导航、不依赖 UI 调度。无界面和双 WPF 的同输入业务结果一致。
- [ ] 切换界面、取消和失败不会重复写入、丢任务或遗留锁。真实系统未验证项单独列出。
- [x] 提交结果包含变更摘要、依赖图、测试证据、未解决项和第二阶段剩余界面引用清单。

工作量初估为 45–85 人日。完成 M1 和 M2 后按实际剩余调用、平台验证和回归失败重新估算。估算不作为验收依据。
