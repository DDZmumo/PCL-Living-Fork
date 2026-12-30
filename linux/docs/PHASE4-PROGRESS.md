# Avalonia 现代工作台跨平台验证

2026-12-30 · `feature/avalonia-modern` · [共享运行时基线 4150e99b](https://github.com/DDZmumo/PCL-Living-Fork/tree/4150e99be5cfe046c7e00cd39b784fe40083817c) · [原型存档 dc652273](https://github.com/DDZmumo/PCL-Living-Fork/tree/dc65227313f6adeb3d27a94ee9dec4be0dc8936b) · [Windows 方案](https://github.com/DDZmumo/PCL-Living-Fork/blob/4150e99b/PHASE3-WINDOWS-AVALONIA.md) · [跨平台方案](https://github.com/DDZmumo/PCL-Living-Fork/blob/4150e99b/PHASE4-CROSS-PLATFORM-MODERN.md)

## 工程边界

独立验证第三阶段的 ModernOnly 入口和第四阶段的宿主边界。全部工程留在 `linux/`，原解决方案、WPF 入口与打包流程保持原样。直接使用上游前两阶段提供的 C# 应用层。Windows 双 Avalonia、数据迁移和安装升级仍需单独验收。

- App 选择 X11 或 Wayland，Desktop.Windows 选择 Win32，Desktop.MacOS 选择 Avalonia.Native。只有对应宿主直接引用对应的 Avalonia 平台包。
- Avalonia.Modern 和 Avalonia.Shared 面向 net10.0。复用仓库的图标、图片、说明和部分中立 C# 文件。现代页面共享同一套视图与交互，Shared 目前主要承载动画，尚未完整提取通用控件。
- Backend 引用 modern/Core（PCLCS）和 Platform。Agent 功能引用 PCLLF.Agent.Core。启动预检、实例兼容性、进程和下载仍有预览实现，随上游提供公开应用服务逐项接入。Platform 处理路径、系统注册的 Java 位置、回收站及桌面能力。
- 本次构建使用 .NET SDK 10.0.403、Avalonia 12.2.2 和 MeloongCore c774ae4c。直接包版本见 Directory.Build.props 与各 csproj。尚未锁定所有传递依赖。跨平台发布使用 package.py，Linux 单端测试打包可用 build.sh。使用方法见 [README](../README.md)。

## 共享运行时接入

| 上游 C# 接口 | 桌面适配 | 验证 |
| --- | --- | --- |
| `LauncherSession`、`InstanceSelectionApplicationService`、`LauncherSelection` | `DesktopRuntime` 绑定目录、选中项和扫描批次，Avalonia 读取当前选择 | 切换目录后迟到的扫描失效，重新创建适配器时保留选择，非活动界面不能写入 |
| `JavaCatalog`、`LaunchRequest`、`LaunchLifetime`、`GameProcessRunner.Start` | 平台提供候选路径，Core 探测 Java 并绑定实例，桌面适配层负责试玩参数和输出流 | 启动取消、进程就绪、退出和占用释放，另有前台 Java 17 试玩 |
| `TaskApplicationService`、`LauncherTaskRegistry`、`Instances` | `DesktopJob` 将任务进度、取消和目录占用接回同一会话 | 安装收尾时保持占用，复制失败释放源和目标，旧句柄不能取消重试 |
| `AboutContent`、`LauncherLinks` | 页面直接读取共享说明和分类，使用已有图片和图标 | 三端编译通过，新分类界面待人工验收 |

这批改动保留了普通游戏目录的启动适配。上游 `InstalledGameService` 仅接受专门初始化的 `LauncherWorkspace`。完整下载、账号、配置迁移和联机等流程尚有预览实现。Windows 的两套 WPF 宿主及其切换流程未改动。

## 与上游实例扫描的衔接

预览宿主直接调用 [PR #263](https://github.com/DDZmumo/PCL-Living-Fork/pull/263) 合入的 `PCLCS.Applications.InstanceCatalogService.Scan`。目录身份、实例顺序、选择候选、收藏、隐藏和 MMC 标识均来自 Core。首次读取实例时初始化收藏和隐藏状态，已有桌面设置优先。目录切换和退出时会取消过期扫描。

启动兼容性单独检查。继承式版本或 MMC 实例即使排在原版之前，也不会被当作原版启动。`BackendTests` 对比同一目录在 Core 与桌面层的读取顺序和选择候选，并检查取消、跳过安装中的实例和扫描期间不写入游戏目录。

## 验收矩阵

本轮在 Kali 上执行 `dotnet test linux/Tests -c Release`，启用 Java 17 和网络目录测试，99 项通过。最终接入 `DesktopRuntime` 后再次通过 `demo_x11.py`。下表中导航、资源、外观和 Living 的界面回归记录来自本分支较早的 `f06e076a`。Windows 的 VSTest 无法访问父进程，使用临时控制台直接调用 7 个无界面会话测试方法，全部通过。上游 `scripts/Check-SharedArchitecture.py` 通过。

“通过”只覆盖表中写明的步骤。“受限”表示有可用子集，“未测”表示缺少该平台的运行证据。编译和发布结果单列。实际桌面为 Kali Linux x64、Xfce、前台 X11，使用软件渲染。未在 GNOME、KDE、XWayland 或原生 Wayland 桌面验收。

| 功能 | 共享实现 | Linux x64 | macOS ARM64 | Windows x64 回归 | 故障回退 | 测试证据 |
| --- | --- | --- | --- | --- | --- | --- |
| ModernOnly 构建及发布内容 | 共享 UI、Backend、Platform、Core | 通过，自包含 | 通过，依赖 .NET 10 | 通过，依赖 .NET 10 | 旧包独立保留 | package.py 核对 RID、七份共享 DLL 的 SHA-256、运行时依赖、宿主和原生库 |
| 桌面启动及导航 | 同一份工作台 | 通过，X11、100% 和 125% | 未测 | 未测 | X11 可指定 --software | Tests/workbench_x11.py 普通与资源两组 |
| 实例与 Java | Core、InstanceService、JavaDiscovery | 通过，原版 1.20.1、Java 17 | 未测 | 未测 | 支持手选 Java，保留异常实例 | BackendTests、DesktopTests，目录写入与取消检查 |
| 真实进程 | LaunchPlan、GameLaunchService | 通过，试玩菜单和正常退出 | 未测 | 未测 | 未登录时沿用单人试玩 | Tests/demo_x11.py 检查 Java 子进程、参数、菜单截图与退出日志 |
| 账号与外观 | 离线 UUID、SkinLibraryStore、MicrosoftLoginNetwork | 受限，切换、二次确认、皮肤及连通性已测，真实正版登录未测 | 未测 | 未测 | 无凭据时提供诊断，账号令牌只在内存 | 外观与网络诊断测试，未使用账号凭据 |
| 资源与文件操作 | 共享目录和文件服务 | 受限，已测浏览、筛选和部分本地操作 | 未测 | 未测 | 校验失败保留已有文件，macOS 废纸篓未接入时停止 | 资源测试及 BackendTests |
| Living 与联机 | Agent.Core、共享工作台及动效 | 受限，模拟流式回复和联机光环已测 | 未测 | 未测 | 手动检查本地文件，缺少联机组件时仅提供诊断 | Tests/living_fixture.py 回环服务和 9 帧采样 |
| 安装、升级、崩溃恢复 | 独立预览目录 | 受限，手动解压 | 未测 | 未测 | 关闭预览后使用原入口 | 未做签名、自动替换或覆盖迁移 |

尚需验证系统凭据存储、真实联机、深链接、外置登录、完整 Agent 工具调用及 MCP、世界与投影编辑器、输入法和多显示器。Windows 经典界面不在当前预览范围。Windows 和 macOS 的参数测试在 Linux 注入目标平台，仅用于验证架构、类路径和 JVM 选项。
