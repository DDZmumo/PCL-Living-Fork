# 第二阶段进度 · Windows 宿主与独立界面

以 [第二阶段实施方案](../PHASE2-WPF-SHELL-ISOLATION.md) 和 [第一阶段进度](PHASE1-PROGRESS.md) 为验收依据。工作分支 feature/shared-runtime-and-wpf-shells，基线 604b46d0，.NET SDK 10.0.404，macOS ARM64。本机可以编译 net10.0-windows、核验程序集和资源，也可以运行不依赖 WindowsDesktop 的代码。Windows 上窗口、焦点与设备测试的结果单列。

## S1 入口与依赖清单

[基线依赖处置索引](phase2/dependency-inventory.md) 按原行号追踪各项，日志在 `artifacts/phase1/mac/baseline`。对照 ClassicFrontend、别名和路由有 104 个命中，工程、pack URI 和资源有 1599 个命中。第一阶段到 59c8dbfc 时语义清单 972 文件、234 个共用、0 未归属。历史 Windows 启动和窗口行为见 [退出流程](phase1/exit.md) 与 [原有 UI 回放](design-maps/UI_RENDERING_DESIGN_MAP.md)，未将历史回放当成本轮截图。

| 范围 | 依赖来源 | 迁移去向 |
|---|---|---|
| 启动、异常、停止 | 现代 Application 和 LauncherEntryPoint 创建应用并直接引用经典程序集 | 组合宿主负责进程入口和选择模块，各自工厂创建本地窗体并执行启动适配 |
| 页面、预览和内容 | 经典静态委托向现代取视图、标记和图像 | 共享服务返回数据，经典和现代编译各自独立适配，界面资源随模块发布 |
| 冷启动及切换 | LauncherShellSession、ShellPreparation 直接检查另一壳的类型 | 仅在对应模块本地准备 JIT、资源及首帧，协调器等待真实挂载 |
| 运行状态 | 同名 Loader、McInstance、账号和任务 UI 在两个 Main 中分别闭合 | 同一个 LauncherSession 接收中立事件，按操作身份接续，不跨程序集传递模型 |
| 编译与资源 | 经典显式 Link 到 modern 私有代码，跨程序集 BAML 与包资源 | 中立源码和本地资源，按编译项和实际 PE 复核 |

## 中立契约与宿主事务

[ShellSnapshot](../src/Core/PCLLF.Core/Source/Application/ShellSnapshot.cs) 与 [ShellLifetime](../src/Core/PCLLF.Core/Source/Application/ShellLifetime.cs) 在 Core。两端仅共享路由、窗口位置、选择和滚动信息。重复请求不会获得第二次切换权；切换结束后通知一次，回退时通知原界面。观察者异常不会中断后续订阅者。Core 的 foundation 新增并发、迟到释放、回退及 20 次往返检查。

[WPF 协调器](../src/WPF/Shared/HostContracts/WpfShellHost.cs) 仅通过 [WPF 工厂](../src/WPF/Shared/HostContracts/WpfShellContracts.cs) 获取模块，项目单独 Release 编译为 0 警告、0 错误。窗口可见且报告内容渲染后再交接主窗口并持久化，准备期间保留旧资源与输入恢复路径，退出与切换互斥。

## S2 入口、更新与退出

- 进程从 [LauncherEntryPoint](../src/WPF/Host/LauncherEntryPoint.cs) 启动。组合项目 [PCLLF.WpfHost](../src/WPF/Host/PCLLF.WpfHost.csproj) 生成 `LivingPCL.exe`、`LivingPCL.dll`。保留清单、图标、产品名、程序集版本、单实例、工作目录、日志、更新身份和重启命令。对外 UI 程序集名改为 `PCLLF.Modern` 和 `PCLLF.Classic`。读取页面的反射工具需据此选择模块。
- `--lf-wallpaper-reader` 和 `--local-skin-service` 优先分流。两种子命令都不创建 Application，不迁移账号，不轮换桌面日志。双端构建复用现代启动适配完成原有进程级初始化，单经典构建由经典适配完成。选择首个窗口、主窗口交接、延后退出和偏好提交均由协调器发起。
- 启动时只绑定一次业务会话。正常退出可能直接调用进程 Kill，已在 `LegacyMainTermination.BeforeLogFlush` 注册清理，并保留 ProcessExit 和主循环返回的幂等兜底。取消账号、释放 Agent 和结束联机依次执行。游戏和房间仍活跃时按原策略保留联机辅助进程。
- [Windows 更新服务](../src/Shared/Platform/Windows/WindowsUpdateInstaller.cs) 校验替换目标和身份。兼容桥继续使用相同四参数协议与 net48 身份。Windows 使用原有 Visual Studio 编译器，Mac 或 Linux 可用 [SDK 工程](../scripts/update-bridge/LegacyUpdateBridge.csproj) 交叉编译同一份程序。兼容性探针逐字节核对桥内负载、首次安装 ZIP 和实际主程序。

## S3 两个窗口工厂

[现代工厂](../src/WPF/Modern/Main/Application/ModernShellFactory.cs) 与 [经典工厂](../src/WPF/Classic/Main/Application/ClassicShellFactory.cs) 分别实现 [IWpfShellFactory 和 IWpfShell](../src/WPF/Shared/HostContracts/WpfShellContracts.cs)。`PrepareAsync` 只准备本模块，窗口构造和恢复在唯一的 Dispatcher 上进行。宿主保留每个模块的资源字典，替换时临时固定原窗使用的字典，提交或回退后解开。两套同名样式不会永久加入全局合并列表。

工厂通过 `BindSession` 绑定宿主创建的业务会话，各端自己维护控件、动画、滚动容器和退出展示。跨界面的日志展示选用当前模块，文件日志继续由同一个记录器写入。经典 ToolTip 类处理器只在自身活动时生效。桌面命令的线程要求在 [WpfApplicationCommands](../src/WPF/Shared/HostContracts/WpfApplicationCommands.cs) 检查，注销会使已排到 Dispatcher 的回调失效。

## S4 功能去向

| 基线跨端调用 | 当前归属 | 单独验证 |
|---|---|---|
| CreateAbout、CreateLinks、ClassicPageStyle | [资料](../src/Core/PCLLF.Core/Source/Application/AboutContent.cs)、[链接策略](../src/Core/PCLLF.Core/Source/Application/LauncherLinks.cs) 和 [共享视图](../src/Shared/Desktop/Features/About) 按模块编译。每次创建新滚动容器 | LauncherInformationTests、about-links、每端图标和许可资源 |
| 主页、帮助、SharedPayload、WebP | Core 管理下载与校验，两个模块编译同一份 [受限解析器](../src/Shared/Desktop/Features/Markup)，以本地颜色和主题创建控件。WebP 按解码程序集注册 | LauncherContentTests、custom-content-security、各自的五个原始资源 |
| ClassicAgentSession 和 AgentFactory | 会话、历史、审批和草稿在 [Agent.Core](../src/Core/PCLLF.Agent.Core/Conversation)。经典卡片、滚动和工作区绑定在 [经典模块](../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) | conversation-handoff、agent-chat-ui、agent-privacy，已翻阅的历史范围先于滚动位置恢复 |
| 投影预览与 ForceCpuPreview | [PreviewSelection](../src/Core/PCLLF.Core/Source/Application/PreviewSelection.cs) 持有选择和快照，视图由发起端创建。经典保留窗内弹层，关闭后取消加载 | WorldPreview.Tests、schematic-preview、preview-navigation |
| 世界和种子探索 | 两端读取同一世界和实例身份，各自创建 [预览容器](../src/Shared/Desktop/Features/WorldPreview)。打开失败保留来源，成功后只关闭一次 | world-preview、preview-navigation、区域与维度数据测试 |

## S5 切换、失败与交接记录

1. `LauncherSession.TrySwitch` 在同一时刻只接受一个切换请求。更新弹窗和最终替换与切换互斥。实例选择提交、尚未完成的用户决定、游戏准备、关键文件提交或未关闭弹窗会提示延后。启动后的下载、游戏、登录轮询、Agent 流和联机房间可继续。
2. 保留源窗，捕获启动实例和独立的编辑对象、路由、子页、滚动比例、显示器、逻辑尺寸和焦点。异步准备后重新核对阻塞条件。[定位代码](../src/WPF/Shared/HostContracts/ShellWindowPlacement.cs) 恢复最大化之前的正常尺寸并处理消失的显示器。
3. 目标窗口订阅同一业务会话。先 Show，再等待 Loaded、首帧、页面实际挂载及恢复产生的布局。目标呈现期间的异步异常会取消未提交的交接。在此期间不消费主动提示，不提前保存尺寸。
4. 成功后更换 MainWindow 和输入归属，写入并读回 `UiShellStyle`，提交活动前端，再关闭原窗和退订。写入失败按原类型、原值或缺值回退。恢复或超时失败销毁目标，恢复旧字典、焦点和音乐。未识别路由回首页，业务选择不丢失。
5. `ActiveShellChanged` 在成功和回退后各只通知一次。账号、更新、安装预览及游戏事件通过代次或操作 ID 排除旧答复。普通模组批量安装按文件提交，后项失败时保留并报告此前成功项。

**已运行的无窗口记录**包括 ShellLifetimeTests 的 20 轮往返、失败回退和重复点击，AccountRequestTests 的跨端排他领取，GameHandoffTests 的受控子进程与多轮切换，以及 Agent 的连续观察者替换。这些验证业务所有权，不代表窗口已经在 Windows 跑过。

**Windows 运行入口**包括 [WpfHost.Tests](../tests/PCLLF.WpfHost.Tests/Program.cs) 的 20 轮窗口往返、重复点击、字典缺失、构造、异步调度、恢复、未就绪、超时、偏好失败和退出测试。[shell-roundtrip](../tests/PCLLF.Native.Facade.Tests/ShellRoundtripChecks.cs) 另外驱动真实窗口、模板、资源和协调器，注入一次写后失败，检查 41 个旧窗、一个持续运行的 Loader、订阅数量、通知次数、设置页和关于页。扫描、登录、更新、首次询问、常驻计时与注册表使用受控输入。预热前、每轮及回收后记录托管堆、私有内存、进程、GDI 和 USER 句柄。宿主程序与测试均在 Mac 交叉编译，实际窗口数值待 Windows 运行。

## S6 物理隔离

[基线索引](phase2/dependency-inventory.md) 覆盖 104 个别名与路由命中以及 1,599 个编译和资源命中。功能迁移后，`21a768c1` 将其余 203 个共同输入移至中立目录并补齐经典端 23 个图标。保留元数据、旧图标存储格式和上游来源。只有组合宿主选择模块；共同源码中的静态字段没有跨程序集共享的假设。

第一次干净构建发现两个问题。归档没有 Git 元数据，经典标记工具的确定性源根缺失。若干图片仍按旧规则从 `LivingPCL.g.resources` 取值。修复后两个前端各有 115 个非 BAML 资源，宿主本身不复制 UI 资源。旧帮助和自定义主页中未限定程序集的地址会在解析时映射至本地模块。另将经典启动文件从原 GB18030 无损转成 UTF-8，避免编译后中文日志及异常匹配损坏。

## S7 三种构建与回归

```sh
python3 scripts/Test-LocalCi.py --suite shells
python3 scripts/Test-LocalCi.py --suite quick --suite tools
python3 scripts/Inspect-Phase1Boundaries.py --semantic
```

每种组合从同一 Git 对象与固定子模块分别导出。单端副本根本不含缺席模块的私有目录。各组合在各自独立的临时树内构建和发布，逐项核对求值输入、项目引用、PE、运行时依赖、动态字符串、BAML 和资源清单。默认配置也必须只引用已选择的模块。第一次三种均通过的主工作树快照为 `cd873725`，本地证据是 `artifacts/shell-matrix/run-1i9w6q6t/matrix.json`。

| Release win-x64 | 发布文件数 | WPF 键数 | 结果 |
|---|---:|---:|---|
| ModernOnly | 79 | 134 | 只有现代 UI、Presentation 与 WPF.Core |
| ClassicOnly | 79 | 196 | 只有经典 UI、Presentation 与 WPF.Core |
| Both | 85 | 330 | 两套模块在同一宿主提供，单端资源键与组合包一致 |

```powershell
python scripts/Test-LocalCi.py --suite wpf --suite native --suite facade
python scripts/Test-LocalCi.py --facade-group shell-roundtrip --facade-group shell-navigation --facade-group shell-switch-memory
python scripts/Test-LocalCi.py --suite package
```

上述 WPF 命令需 Windows。Windows CI 还通过 `Test-NativeLauncherSmoke.ps1` 分别以相反偏好冷启动两份单端包并重新打开，在临时资料和独立注册表环境核对偏好保留。实际的两个子进程协议由 [Test-DesktopWorkers.py](../scripts/Test-DesktopWorkers.py) 在三个发布目录验证。入口和运行条件见 [构建说明](BUILDING_MODERN.md)。

### 最终包和边界证据

[验证清单](phase2/verification.json) 固定到 `eac236db`，包含单端排除的私有目录、实际主程序引用、二进制内容摘要与平台限制。复跑 `--suite shells` 得到上表相同的文件数和键数，三个发布目录的每个文件均按生成的清单重新计算了 SHA-256。按模块比较实际资源，两个单端均与双端中对应模块的清单一致。输出位于 `artifacts/shell-matrix/run-q3tqg0nw`。

| Windows x64 开发构建 | 主程序字节数 | 首次安装 ZIP 字节数 | 结果 |
|---|---:|---:|---|
| Both 自包含 | 233,574,287 | 101,389,734 | 核验通过 |
| ModernOnly 精简 | 47,645,777 | 20,917,285 | 核验通过 |
| ClassicOnly 精简 | 48,431,616 | 21,156,038 | 核验通过 |
| Both 精简 | 62,049,322 | 30,253,150 | 核验通过 |

各包在无其他模块残留的独立源码副本运行 `Build-Release.ps1`。未植入发布凭据，未上传或实际安装。精简版需要 Windows x64 .NET 10 Desktop Runtime。原生入口、桥内负载、ZIP 内容、程序集、身份、资源、许可证和校验清单均已核对。错误组合的更新桥和主程序会被拒绝。Mac 使用独立的 x64 .NET 运行时读取 x64 主程序模块的凭据叶子方法，未调用 Application。每个界面核对了 115 个非 BAML 包键与字节、五个原始负载，以及八种生成器拒绝场景。实际文件见本地 `artifacts/phase2/release-eac236db`。

严格编译 Core、Windows 服务、WPF 组件、WPF 宿主测试与真实产品 Facade 均为零警告、零错误。完整 Release 桌面构建为 442 条警告、零错误，原交接基线 460 条警告。另在 `71ce2161` 核对过 Debug 和启用 LegacyLink 的 Release。更新替换测试仅在独占临时目录使用真实宿主和现代模块，重启已关闭。Windows 才能执行的项目仍在下方单列。

## 尚待真实 Windows 验收

- 冷启动、正常关闭、重启、单实例互斥、偏好保存、真实屏幕截图、20 次窗口往返和混合 DPI。首帧、键盘、颜色、字体、语言、动画、WebP、视频、音乐、D3D 及内存曲线仍需实机核对。没有用历史截图代替本轮结果。
- 原生 Windows 作业对象、注册表、凭据保护、NTFS 清理和长路径、Windows PowerShell 5.1、每个模块 15 次真实资源 getter 及 Culture/ResourceManager。
- 微软账户真实授权、真实联机组件、用户授权的 Minecraft 与 GTNH 实例及旧客户端自动更新重启。本机没有连接用户账号、运行真实游戏或改写已有游戏目录。
- 尚余 WPF 类型主要是本地 FormMain、页面、Dispatcher、ResourceDictionary、视觉树、控件事件、图像和视频解码、窗口互操作与渲染设备。它们保留在 Windows 适配层。两个阶段均未引入 Avalonia。

## 回退方法

按 [S6 的路径索引](phase2/dependency-inventory.md) 确认同一功能涉及的 Core、共享展示、两个模块、测试与构建项。在独立分支或新工作树从最近通过三种组合的快照重建，再回退对应功能的整组提交。不要将宿主入口、工厂、资源和项目引用单独拆开回退。初期集成提交含相互依赖，未声称每个中间提交都能独立发布。变更不要求降级用户配置或删除已有数据，恢复点、会话记录、启动日志及备份继续沿用原格式。

## Windows 交接复核 · 4150e99b 之后

- 修复 [WpfShellHost](../src/WPF/Shared/HostContracts/WpfShellHost.cs) 在目标加载期间出现阻塞仍保存新偏好的问题。窗口挂载并排空 Loaded 回调后再次检查，出现待决事项则恢复原窗口、焦点和偏好。两端普通退出在确认后异步等候可见任务实际收尾，超时保持可交互。联机退出按仍有游戏进程存活判断。
- [壁纸子进程](../src/WPF/Shared/ModernCore/Glass/WallpaperReaderWorker.cs)实测卡在 Media Foundation 首次 ReadSample。备用进程从自己可用的逻辑处理器中选择最多四个，在创建解码器之前限制工作范围。工作线程只对实际操作设期限，客户端独立限制回复等待，超时走既有失败回退。暂停不计入超时，不改变启动器或游戏的处理器偏好。实测结果不用于推断所有设备的驱动行为。
- 使用合法临时目录执行导航回放。经典动画分别验证开启与禁止动效时的行为，保留无障碍设置。正式用例的 12 个核心组、14 个附加组均返回 0。实际两套 FormMain 离线往返 20 轮，模拟一次偏好写入后回退，41 个退出窗口均可回收，一项后台任务持续运行。额外的宿主测试验证 Loaded 时出现待决定的回退。
- 三种 Windows x64 Release 组合在各自的中间与输出目录中构建，现代、经典、双端分别有 134、196、330 个界面资源键。三套目录版的 [壁纸和皮肤协议](../scripts/Test-DesktopWorkers.py)通过，包括帧内容、时间戳、暂停、回绕和退出。独立源码构建和单端真实冷启动由非 main 分支的 Build 托管工作流另行核验，保留原有用户资料保护。
