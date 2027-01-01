# Avalonia 现代工作台跨平台验证

2026-12-31 · `feature/avalonia-modern` · [分支起点 4150e99b](https://github.com/DDZmumo/PCL-Living-Fork/tree/4150e99be5cfe046c7e00cd39b784fe40083817c) · [原型存档 dc652273](https://github.com/DDZmumo/PCL-Living-Fork/tree/dc65227313f6adeb3d27a94ee9dec4be0dc8936b) · [Windows 方案](https://github.com/DDZmumo/PCL-Living-Fork/blob/4150e99b/PHASE3-WINDOWS-AVALONIA.md) · [跨平台方案](https://github.com/DDZmumo/PCL-Living-Fork/blob/4150e99b/PHASE4-CROSS-PLATFORM-MODERN.md)

## 工程边界

独立验证第三阶段的 ModernOnly 入口和第四阶段的宿主边界。预览工程位于 `src/Avalonia/`。[PR #265](https://github.com/DDZmumo/PCL-Living-Fork/pull/265) 以 `avalonia-migration` 为合并目标，已同步到 [39e70ddb](https://github.com/DDZmumo/PCL-Living-Fork/commit/39e70ddb96b9d1d98f3a133bce05140163d63470)。公共服务扩展位于 PCLCS。Windows 宿主与 WPF 共享系统磨砂的原生实现，按编译目标选择窗口类型和调度器。Windows 端的启动验证、控件样例和千行列表见[第三阶段进度](../../../docs/PHASE3-PROGRESS.md)。Windows 双 Avalonia、数据迁移和安装升级仍需单独验收。

- App 选择 X11 或 Wayland，Desktop.Windows 选择 Win32，Desktop.MacOS 选择 Avalonia.Native。只有对应宿主直接引用对应的 Avalonia 平台包。
- Avalonia.Modern 和 Avalonia.Shared 面向 net10.0。复用仓库的图标、图片、说明和部分中立 C# 文件。现代页面共享同一套视图与交互，Shared 已提供动画、基础控件和虚拟化列表。
- Backend 引用 modern/Core（PCLCS）和 Platform。Agent 功能引用 PCLLF.Agent.Core。Platform 处理路径、系统注册的 Java 位置、回收站及桌面能力。
- 本次构建使用 .NET SDK 10.0.403、Avalonia 12.2.2 和 MeloongCore c774ae4c。直接包版本见 Directory.Build.props 与各 csproj。尚未锁定所有传递依赖。跨平台发布使用 package.py，Linux 单端测试打包可用 build.sh。使用方法见 [README](../README.md)。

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

## 验收矩阵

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

### 分平台结果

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

尚需验证系统凭据存储、真实联机、深链接、外置登录、完整 Agent 工具调用及 MCP、世界与投影编辑器、输入法和多显示器。Windows 经典界面不在当前预览范围。Windows 和 macOS 的参数测试在 Linux 注入目标平台，仅用于验证架构、类路径和 JVM 选项。
