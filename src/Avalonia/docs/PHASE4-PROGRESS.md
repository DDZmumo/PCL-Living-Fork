# Avalonia 现代工作台跨平台验证

2027-01-02 · [PR #265](https://github.com/DDZmumo/PCL-Living-Fork/pull/265) · [三、四阶段功能映射](../../../docs/design-maps/AVALONIA_MIGRATION_MAP.md) · [Windows 28 项交接](../../../docs/PHASE3-HANDOFF.md) · [实验版 32 组复核](MAC-PARITY.md) · [构建、安装与回退](INSTALL.md)

## 当前范围

三个宿主使用同一套 [Modern](../Modern)、[Shared](../Shared)、[Backend](../Backend)、[Platform](../Platform) 和 [PCLLF.Core](../../Core/PCLLF.Core)。稳定 Windows WPF 两个界面及其原配置保留。预览仅提供现代界面。未将 macOS 实验版、WPF 视图或 Headless 工作区作为启动依赖。安装目录和配置独立，用户可以选择同一个游戏目录。遇到异常先关闭正在使用它的游戏和启动器，保留实例副本，再退回上一程序。

- [三端检查 c4161f8b](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53273106332)实际使用 .NET SDK 10.0.405、Avalonia 12.2.2 和固定子模块。构建机器在干净工作区还原和打包。每份压缩包旁有摘要与 `.dependencies.json`，[离线许可](../../../docs/licensing-audit.md)有 6 项历史证据待补。尚未锁定所有传递依赖。
- Linux x64 使用 Ubuntu 24.04、glibc 2.39、Xvfb 和 JDK 21，筛选后端 108 项通过、2 项跳过。另在 Debian 13 x64 用隔离的 X11 及 Weston 14 无头合成器复核。没有将 XWayland 算成原生 Wayland。
- macOS 15.8.3 arm64 使用原生 .app、JDK 21 和临时测试钥匙串，筛选后端 109 项通过、1 项跳过。通过 Launch Services 启动后检查 CoreGraphics 窗口，再由第二进程唤起。未测手动 Finder 双击、Intel 和 Rosetta。
- Windows Server 2025 x64 build 26100 使用 Win32 实窗、软件绘制、JDK 21。普通包与自包含包分别检查实际模块。另有[三种 WPF 分发和进程协议](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53281103488)、[同机 WPF 对照](../../../docs/PHASE3-PERFORMANCE.md)和[WARP、MSI 专项](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53270136158)。现有 125% 与 150% 用户桌面记录见[第三阶段历史](../../../docs/PHASE3-PROGRESS.md)。

## 验收矩阵

**通过**限定在单元格写明的步骤。**受限**表示有可用子集或依赖外部条件。**失败**表示实际尝试后未达到目标。**未测**表示没有该环境的运行记录。下列证据包含上方 CI、局部测试和本地隔离环境。历史数据单列。

| 功能 | 共享实现 | Linux x64 | macOS arm64 | Windows x64 回归 | 故障回退 | 测试证据 |
|---|---|---|---|---|---|---|
| P1 宿主与发布 | [统一入口](../Modern/App.axaml.cs)、[打包](../package.py) | 通过，自包含、X11 | 通过，本地 .app、原生窗口 | 通过，框架依赖及自包含 | 保留上一份可运行包 | [原生安装检查](../../../tests/Avalonia/Scripts/check_package.py)，依赖项分别为 70、65、67 和 68 |
| P2 配置、目录与备份 | [目录](../Platform/System/DesktopLayout.cs)、[设置](../Backend/Settings)、[目录绑定](../../Core/PCLLF.Core/Source/Application/DirectoryBinding.cs) | 通过，隔离 XDG、中文路径、链接与回收站 | 受限，实验设置导入和回退用副本验证，外接卷未测 | 通过，旧设置导入、拒绝变化、重开与锁 | 只读预检，冲突保留原目录，按记录回退 | [迁移步骤](MAC-MIGRATION.md)、`AutomaticBackupsTests` 和 `WpfImportRecoveryTests` |
| P3 Java 与启动 | [探测](../Backend/Java)、[启动服务](../Backend/Launch) | 通过，1.20.1 原版、Fabric、Forge、NeoForge 试玩 | 失败，1.20.1 原版试玩在创建窗口时停滞，GLFW 65545 | 受限，JVM 夹具、历史试玩及 MSI 管理解包 | 手选 Java，缺少匹配架构时停止准备 | 下方实测，`AutomaticJavaTests`、`UnixJavaStoreTests` |
| P3 托管实例 | [导入和组件计划](../Backend/Instances) | 通过，导入并启动受控 Prism ZIP | 通过，原生 Java 运行同一夹具 | 通过，JDK 21 夹具 | 原包只读，发布前取消或退回旧计划 | `ManagedInstanceChangeTests`。夹具核对工作目录、参数和退出，未包含完整 GTNH |
| P3 OptiFabric 1.20.1 | [兼容提示](../Backend/Downloads/Downloads.OptiFabric.cs) | 失败，Loader 0.18.4、0.20.1 重映射停滞 | 未测 | 受限，有历史阻塞记录 | 可另建 0.16.10 组合，不修改原实例 | [复现及直接 Java 对照](OPTIFABRIC.md) |
| P4 系统凭据 | [可选保存与续期](../../../docs/microsoft-account-storage.md) | 通过，临时 Secret Service | 通过，独立测试钥匙串 | 通过，当前用户 DPAPI | 锁定或不可用时使用本次会话 | `CredentialTests` 和 `MacKeychainTests`。各端真实账号、远程撤销另验 |
| P4 单实例、桌面与通知 | [DesktopSession](../Backend/Runtime/DesktopSession.cs) | 受限，X11、Wayland 首帧、二次唤起和 D-Bus | 受限，Launch Services 与终端进程唤起、正常退出 | 受限，唤起、托盘命令、语言重启和忙时否决 | 协议仅允许指定页面，打开文件先预检。通知默认关闭 | [实窗验证](../../../tests/Avalonia/Windows/Integration/RestartHandoff.cs)和 `DesktopSessionTests` |
| P5 离线皮肤与披风 | [启动适配](../Backend/Launch/DesktopSkin.cs)及[服务进程](../../Core/PCLLF.Core/Source/Application/LocalSkinServiceProcess.cs) | 通过，进程检查、Prism 和原版试玩 | 通过，安装包进程与 Prism 夹具 | 通过，安装包进程与 Prism 夹具 | 无外观时不启服务，组件或端口不可用时提示并继续 | [实测与限制](../../../docs/PHASE3-HANDOFF.md#a3-07-离线角色外观)，未验角色画面 |
| P5 安装、更新与导出 | [文件源](../Backend/Downloads)、[整合包](../Backend/Modpacks)、[任务](../Backend/Tasks) | 受限，换源、保存组件、下载暂停、三种导出、双包并存、[随包安装恢复与试玩](../../../docs/PHASE3-HANDOFF.md#a3-02-受限包首次准备与恢复) | 受限，托管变更、取消、本地应用三种导出和双包并存 | 受限，实窗任务、三种导出和双包并存 | 暂存后提交，来源失效或冲突时保留原件 | [整合包与权限](BUNDLES.md)、[三端实测](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53282145039)、`DesktopJobQueueTests`。CurseForge 真实授权另验 |
| P5 多人及 Agent | [陶瓦](../Backend/Multiplayer)、[工具](../Backend/Living) | 受限，0.4.2 本地握手、本地模型实窗调用 MCP | 受限，归档架构与受控进程 | 受限，权限窗及本地模拟服务 | 校验或连接失败后退出子进程，保留本地功能 | `UnixRoomTests`、`AgentMcpTests`。双设备入服与远程模型授权未测 |
| P6 世界与投影 | [共享会话](../Backend/Worlds)和[投影](../Backend/Schematics) | 通过，原生预测、CPU 和 Java 真实区块 | 受限，原生预测库实测，3D 交互未测 | 受限，CPU 和 WARP 逐帧对照，无物理 GPU 记录 | 缺少可选库时保留存档和史莱姆视图，生成失败保留原预览 | `WorldPreviewTests.PackagedSeedBridge`、[像素对照](../../../tests/Avalonia/Windows/Worlds/VoxelRendering.cs) |
| P6 音频和视频 | [播放队列](../Backend/Media)、[可选视频](../Platform/Media) | 受限，SDL2 虚拟输出、音频队列和本机 FFmpeg | 受限，AudioToolbox 静音 ALAC、定位和 AudioQueue，两轮清空与重开。视频未测 | 受限，Media Foundation 实际解码、循环和退出 | 设备或编解码器缺失时静音或恢复静态壁纸 | [macOS 静音检查](../../../tests/Avalonia/Backend/Preferences/MacAudioTests.cs)、`QueuedAudioTests`、`FfmpegWallpaperTests`、[Windows 媒体检查](../../../tests/Avalonia/Windows/Integration/MediaLifetime.cs) |
| P7 安装、升级与恢复 | [用户安装器](../install.py)、[更新选择](../Backend/Downloads/PreviewUpdates.cs) | 通过，两个实际包升级、占用、磁盘写满注入、中断恢复和回退 | 受限，安装、校验、启动与卸载。无发行签名与公证 | 通过，框架依赖包与独立包互换并重开 | 安装互斥，失败恢复上个包，卸载保留用户数据 | [安装失败用例](../../../tests/Avalonia/Scripts/test_install.py)、[手动回退](INSTALL.md) |
| P8 回归 | [预览 CI](../../../.github/workflows/avalonia.yml) | 通过，Ubuntu 原生包任务 | 通过，macOS 原生包任务 | 通过，Windows 预览任务 | 未将预览设为稳定渠道 | 正式发布、实体设备和外部服务不在 CI 结论内 |

### 局部复测和待验证场景

在 Debian 13 x64 的隔离 Xvfb 中用 `GameLaunchService` 启动 Minecraft 1.20.1。四份独立目录使用官方客户端、索引、对应平台库和软件 OpenGL。逐个核对 Java 子进程带 `--demo`，进程未接入网络，未使用账号或游戏音乐资源。观察到纹理图集和 854 × 480 游戏窗口后发送 `WM_DELETE_WINDOW`。时间是单次就绪记录，不作速度对比。

| 客户端 | Java | 创建启动服务后收到就绪事件 | 正常关窗退出码 |
|---|---|---|---|
| 原版 | OpenJDK 21 x64 | 17.95 秒 | 0 |
| Fabric Loader 0.16.10 | OpenJDK 21 x64 | 20.75 秒 | 0 |
| Forge 47.2.0 | Mojang Java 17 x64 | 42.46 秒 | 0 |
| NeoForge 47.1.106 | Mojang Java 17 x64 | 27.44 秒 | 0 |

- Linux 另验 [Modrinth 实际升级、中断恢复与试玩](../../../docs/PHASE3-HANDOFF.md#a3-04-普通包在线更新与恢复)。18 个模组及 12 份配置与目标版本一致，恢复后未在模组目录留下半包。
- Forge 和 NeoForge 在联网准备阶段通过 `Downloads.AddLoader` 调用官方安装器，分别完成 81 和 86 项启动库检查。两个安装器原先在 `DOWNLOAD_MOJMAPS` 阶段直接连接失败。`9f81532e` 对可表示的无凭据 HTTP 代理传递 JVM 的 HTTPS 代理参数。此测试在隔离挂载中只读使用 Debian 的 Java 系统信任库。产品未改写用户证书、信任库或游戏 JVM 参数，证书链错误会单独提示。
- 原版 3D 生成另验 25 个区块中指定的 3 × 3 均返回真实方块。原生 Wayland 单独在无 DISPLAY 的 Weston 中核实 `xdg_toplevel`、窗口缓冲及提交，未覆盖输入法或游戏窗口位置控制。
- 两个临时平台凭据库和 Windows DPAPI 都使用测试值。联网目录查询、文件校验与模拟授权各自独立。未验证有游戏授权的设备码、多角色外置服务、真实双机联机、公开分发或正式更新。未授予旧实验目录和旧版命令自动执行权限。
- 实体 Mac 的卷更换、应用隔离与系统菜单，Linux 不同桌面的输入法和缩放，Windows 多显示器、音频设备、物理 GPU 和完整 WPF 发布回退仍需单列。Mac 上的 Fabric、Forge、NeoForge 和三端的完整 GTNH 仍缺实测。
- 局部命令从[功能映射](../../../docs/design-maps/AVALONIA_MIGRATION_MAP.md)选择。CI 所用环境变量、原生包检查和测试过滤器在[工作流](../../../.github/workflows/avalonia.yml)。启动器页面覆盖范围见[工作台清单](WORKSPACE-PAGES.md)。试用失败可保留原目录并用 `install.py rollback` 切回已验证的旧程序。预览卸载不处理账号、游戏或世界。

### macOS 原版试玩的限制

[`6769f7d8` 的 Apple Silicon 专项](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53278565379)在 macOS 15.8.3、Temurin 21.0.13.1+2 上运行 1.20.1。系统进程中同时存在 `-XstartOnFirstThread` 和 `--demo`。加载 LWJGL 后，100 秒内未收到就绪事件或纹理图集记录。线程转储显示 `GLFW.glfwCreateWindow` 的错误回调正在等候 TinyFileDialogs 弹窗。脱离启动器，用相同的原生库单独创建 OpenGL 3.2 核心上下文，返回 `GLFW_FORMAT_UNAVAILABLE`（65545）。

此轮 CI 将已确认缺少图形能力的虚拟机标为 `LIMITED` 并回收进程。仍需在支持该像素格式的实体 Mac 上验证进入菜单和正常退出。`bf6bb93a` 在对应启动阶段久候时提示检查 GLFW 弹窗，未将单纯等待判定为显卡故障。

## 共享运行时接入

| 上游 C# 接口 | 桌面适配 | 验证 |
| --- | --- | --- |
| `LauncherSession`、`InstanceSelectionApplicationService`、`LauncherSelection` | `DesktopRuntime` 绑定目录、选中项和扫描批次，Avalonia 读取当前选择 | 切换目录后迟到的扫描失效，重新创建适配器时保留选择，非活动界面不能写入 |
| `JavaCatalog`、`GameManifestRules`、`InstalledGameService` | 复用 Java 版本范围、平台与功能规则、参数展开、普通实例和文件校验 | 缺失 javaVersion、探测后替换目录、安装及事务标记、同大小文件损坏 |
| `LaunchRequest`、`LaunchLifetime`、`GameProcessRunner.RunAsync` | Core 持有进程并读取输出，桌面按流拼行、限制长度、隐藏登录令牌，保留试玩和窗口选项 | 提前退出、就绪、按会话停止、释放占用、跨片段日志脱敏 |
| `DependencyReview`、`LauncherContentDownload` | 复用模组依赖检查及目录和图标的限长读取，桌面端继续限制来源和重定向 | 目录联网测试，下载及安装仍有独立流程 |
| `TaskApplicationService`、`LauncherTaskRegistry`、`Instances` | `DesktopJob` 将任务进度、取消和目录占用接回同一会话 | 安装收尾时保持占用，复制失败释放源和目标，旧句柄不能取消重试 |
| `AboutContent`、`LauncherLinks` | 页面直接读取共享说明和分类，使用已有图片和图标 | 三端编译通过，Kali 前台分类切换通过 |

桌面和 Headless 各自提供入口，直接引用同一套 C# 服务。Headless 的完整启动流程需要专门初始化的 `LauncherWorkspace`。桌面保留普通目录和离线账号的启动适配，不创建验证标记。Windows 端通过共享会话核验并启动 MMC 已发布环境，仍保留单独的工作区备份入口。下载、账号、配置迁移和联机等流程仍有预览实现。

## 与上游实例扫描的衔接

预览宿主直接调用 [PR #263](https://github.com/DDZmumo/PCL-Living-Fork/pull/263) 合入的 `PCLCS.Applications.InstanceCatalogService.Scan`。目录身份、实例顺序、选择候选、收藏、隐藏和 MMC 标识均来自 Core。首次读取实例时初始化收藏和隐藏状态，已有桌面设置优先。目录切换和退出时会取消过期扫描。

启动兼容性单独检查。普通实例解析父版本、主文件和加载器。MMC 实例走独立的身份和运行环境校验，所属游戏目录不向普通写入操作开放。`BackendTests` 对比同一目录在 Core 与桌面层的读取顺序和选择候选，并检查取消、跳过安装中的实例和扫描期间不写入游戏目录。

## 2026-12-31 及更早记录

2026-12-31 在 `67ce9bb8` 基础上复测。Kali x64 用 Java 17 启用网络目录测试，`dotnet test tests/Avalonia/Backend -c Release` 通过 547 项。Windows x64 上 VSTest 读取父进程被拒，改用临时 xUnit 运行器直接执行相同的测试程序集，547 项通过。另用 JDK 21 和前台 Win32 窗口完成 [200% 缩放检查](../../../docs/PHASE3-PROGRESS.md)。三端重新打包，九个共享程序集逐一一致。macOS 仅检查包内容。

Kali Xfce 前台用一次性配置逐组运行 `tests/Avalonia/Scripts/Linux/workbench_x11.py`，每次只操作测试窗口。

- 资源中心 125% 缩放，21 个截图点。覆盖原版筛选和配置、Mod 缩略图、收藏、筛选、详情与返回。打开备注后保存和取消按钮避开底部渐隐区。验证 Esc 放弃不写盘、重复点添加保留草稿、保存和删除同步收藏，以及返回详情和列表后保留原滚动位置。
- 帮助与信息 11 个截图点，覆盖搜索、详情、清空、日志、友链分类、关于和许可。Windows 另测帮助表格缩窗。
- Living 和联机 35 个截图点，含 9 帧光环采样。回环服务模拟请求失败，验证队列暂停、取回草稿后不自动发送、手动确认后才发出。未连接真实模型或创建联机房间。

### 早期记录

合入 `39e70ddb` 后复测了桌面后端、普通导航、资源中心、原版安装和「帮助与信息」。当时资源回归包含 19 个截图点，帮助与信息包含 11 个。外观和 Living 沿用较早的 `f06e076a` 记录。

- Kali 上执行 `dotnet test tests/Avalonia/Backend -c Release`，启用 Java 17 和网络目录测试，A3 下载与备份回归后 142 项通过。用 `demo_x11.py` 在前台 Xfce 验证原版 1.20.1 试玩、返回启动器及正常退出。
- Windows 在临时控制台复测 7 个 `InformationTests` 用例，覆盖帮助索引、许可正文、对应源码、日志轮转、状态判断和压缩包脱敏。
- 本轮 Windows 迁移测试首次出现一次 Java 接力进程状态为 Unknown 的失败，单独重跑完整六组后 313/313 通过。原因未确定。
- Windows 上执行 `scripts/Check-SharedArchitecture.py` 和 `Test-Headless`、`Test-HeadlessInstall`、`Test-HeadlessData`、`Test-HeadlessGame`、`Test-HeadlessMmc` 五组脚本，全部通过。Headless 验证使用独立工作区。
- Windows 迁移测试选取 `foundation`、`legacy-java`、`mmc-java`、`mmc-runtime-environment`、`mmc-profile`、`mmc-transactions`。系统临时目录写入受限，较长路径还会超过原生库目录限制。将测试进程的 `TEMP` 和 `TMP` 指向仓库内的 `src/Avalonia/obj` 后，apphost 一次遇到清理时的文件占用，随后以 `dotnet PCLLF.Migration.Tests.dll` 复测，313 项通过。
- Windows 的 VSTest 无法访问父进程，使用临时控制台直接调用 18 个无界面用例，覆盖会话、清单、Java、进程输出、实例与文件校验，全部通过。

### 历史分平台结果

“通过”只覆盖表中写明的步骤。“受限”表示有可用子集，“未测”表示缺少该平台的运行证据。编译和发布结果单列。Linux 使用 Kali x64、Xfce、前台 X11 和软件渲染。Windows 以 Win32 桌面夹具验证，未运行完整游戏。未在 GNOME、KDE、XWayland 或原生 Wayland 桌面验收。

| 功能 | 共享实现 | Linux x64 | macOS ARM64 | Windows x64 回归 | 故障回退 | 测试证据 |
| --- | --- | --- | --- | --- | --- | --- |
| ModernOnly 构建及发布内容 | 共享 UI、Backend、Platform、Core | 通过，自包含 | 通过，依赖 .NET 10 | 通过，依赖 .NET 10 | 旧包独立保留 | package.py 核对 RID、九份共享 DLL 的 SHA-256、运行时依赖、宿主和原生库 |
| 桌面启动及导航 | 同一份工作台 | 通过，X11、100% 和 125% | 未测 | 受限，Win32 200% | X11 可指定 --software | tests/Avalonia/Scripts/Linux/workbench_x11.py 普通与资源两组 |
| 帮助与信息 | 内置帮助、LauncherLinks、AboutContent、LogExportBackend | 受限，四页及试玩后的日志状态已测 | 未测 | 受限，帮助搜索与表格、返回、日志和关于页截图 | 未接入的示例动作给出提示 | InformationTests、PCLLF_INFORMATION_UI=1、demo-logs.png |
| 实例与 Java | Core、InstanceService、JavaDiscovery | 通过，原版 1.20.1、Java 17 | 未测 | 受限，JDK 21 和临时实例 | 支持手选 Java，保留异常实例 | BackendTests、DesktopTests，目录写入与取消检查 |
| 真实进程 | GameProcessRunner、LaunchPlan、GameLaunchService | 通过，试玩菜单和正常退出 | 未测 | 受限，JVM 夹具验证离线、试玩、退出、崩溃和取消 | 按桌面策略选择离线登录或提示试玩 | tests/Avalonia/Scripts/Linux/demo_x11.py 检查 Java 子进程、参数、菜单截图与退出日志 |
| 账号与外观 | 离线 UUID、SkinLibraryStore、MicrosoftLoginNetwork | 受限，切换、二次确认、皮肤及连通性已测，真实正版登录未测 | 未测 | 未测 | 无凭据时提供诊断，账号令牌只在内存 | 外观与网络诊断测试，未使用账号凭据 |
| 资源与文件操作 | 共享目录和文件服务 | 受限，已测筛选、改名安装原版 1.20.1、首页选中和部分本地操作 | 未测 | 受限，千行模组及筛选 | 校验失败保留已有文件，macOS 已接入 NSFileManager 废纸篓接口，待真机验证。系统拒绝回收时停止 | PCLLF_RESOURCE_UI、PCLLF_INSTALL_CACHE、BackendTests 及 WorkspaceTests |
| Living 与联机 | Agent.Core、共享工作台及动效 | 受限，模拟流式回复和联机光环已测 | 未测 | 未测 | 手动检查本地文件，缺少联机组件时仅提供诊断 | tests/Avalonia/Scripts/Linux/living_fixture.py 回环服务和 9 帧采样 |
| 安装、升级、崩溃恢复 | 独立预览目录 | 受限，手动解压 | 未测 | 未测 | 关闭预览后使用原入口 | 未做签名、自动替换或覆盖迁移 |

当时尚需验证系统凭据存储、真实联机、深链接、外置登录、完整 Agent 工具调用及 MCP、世界与投影编辑器、输入法和多显示器。Windows 经典界面不在当前预览范围。Windows 和 macOS 的参数测试在 Linux 注入目标平台，仅用于验证架构、类路径和 JVM 选项。
