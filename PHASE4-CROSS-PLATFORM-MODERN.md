# PCL-LF 第四阶段实施方案 · Linux 与 macOS 现代界面

[阶段 1](PHASE1-WPF-DECOUPLING.md) · [阶段 2](PHASE2-WPF-SHELL-ISOLATION.md) · [阶段 3](PHASE3-WINDOWS-AVALONIA.md) · [阶段 4](PHASE4-CROSS-PLATFORM-MODERN.md)

[当前实现与路径](docs/design-maps/AVALONIA_MIGRATION_MAP.md) · [Windows 记录](docs/PHASE3-PROGRESS.md) · [三端验证矩阵](src/Avalonia/docs/PHASE4-PROGRESS.md) · [32 组复核结果](src/Avalonia/docs/MAC-PARITY.md)

> Codex 任务：从第三阶段验证过的 ModernOnly 入口交付 Linux 与 macOS 现代版。Windows 沿用现代 Avalonia 预览，经典版暂时保留 WPF。三端共用 C# 业务和现代界面，平台差异由具体实现和能力查询处理。此阶段交付可安装、可启动游戏、可恢复、可诊断的版本，深度性能与视觉优化留给第五阶段。

## 1. 执行起点

- 阅读适用的 AGENTS.md、前序进度和架构文档。以第三阶段实际交付的工程名和 CLI 为准。记录主线提交、SDK、Avalonia 版本、依赖锁定、打包脚本、目标系统与 CPU。先运行 Windows Avalonia ModernOnly 基线、稳定 WPF 宿主回归及共享业务测试。
- 从独立分支按 P1–P8 实施。每次提交附所测平台与回退办法。在 [跨平台进度](src/Avalonia/docs/PHASE4-PROGRESS.md) 中按“功能、共享实现、Linux、macOS、Windows 回归、故障回退、测试证据”维护矩阵。用通过、受限、失败、未测四种明确状态，不能以跨编译成功代替运行通过。
- 不移植经典界面，不把 SwiftUI 或 JSON 子进程协议作为正式前端依赖，不复制新的游戏业务核心。默认先验证 linux-x64 和 osx-arm64，此为建议首批验证顺序。依据实际发行目标和原生依赖再决定 linux-arm64、osx-x64 等支持范围。不要宣布未上线架构已支持。

## 2. 能力边界与发布规则

| 能力 | Windows | Linux | macOS |
|---|---|---|---|
| 界面 | Avalonia 仅 Modern，稳定 WPF 仍保留现代与经典切换 | 仅 Modern | 仅 Modern |
| 核心 | 共享 .NET 业务 | 同一套 | 同一套 |
| 账号凭据 | 延续原存储 | 评估 Secret Service 等可用后端 | 优先系统钥匙串 |
| Java 发现 | 现有注册表与目录 | JAVA_HOME、PATH、发行版 JVM 目录及手动路径 | java_home、JDK 包内 Contents/Home、手动路径 |
| 进程管理 | 现有 Job Object 等 | Unix 进程与退出语义 | Unix 进程、应用包启动环境 |
| 图形与媒体 | 保留 Windows 后端 | 先通用渲染与静态回退 | 先通用渲染与静态回退 |
| 更新与安装 | 既有 Windows 路线 | 依据包类型决定可否自更新 | 按应用包签名、安装位置和分发渠道处理 |

三个平台的 Avalonia 宿主都只注册 Modern。首次选择、设置项、快捷键、菜单、深链接和帮助均不展示不可用的经典切换入口。若同步配置携带经典偏好，只在本机回退为现代界面，不把其他设备保存的 Windows 偏好覆盖掉。检查发布依赖、资源、程序集实际加载，各平台的现代包都不引入经典前端，非 Windows 包还应排除 Windows 原生库。

## 3. 从 macos-swiftui-exp 复用什么

以 [固定实验快照](https://github.com/DDZmumo/PCL-Living-Fork/tree/58ee3737e3e42649b3974fc0ae5c957619085f18) 和第一阶段的回迁台账为依据。先看 [32 组复核](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/docs/MACOS_GAPS.md)、[PARITY.md](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/PARITY.md) 与 macOS/build.sh。32 组是历史检查起点，另补主线新增功能。不要把实验版的最低系统版本直接当成 Avalonia 版的承诺。

| 实验分支来源 | 本阶段操作 | 不应带入 |
|---|---|---|
| macOS/Core/Paths.cs、BackupStorage.cs | 将第一阶段抽出的目录身份契约接到 Mac 卷与文件标识，验证外置磁盘断开、同名挂载、路径替换和只读备份 | 全局静态目录绑定、固定开发机目录 |
| macOS/Core/Host.cs、Workbench.csproj | 按命令清单与共享服务对照，逐项补缺失测试。重查普通命令短进程与长期联机会话的释放差异 | 重复的命令引擎、绕开主线业务和取消语义的捷径 |
| macOS/PCLLF.SwiftUI.Core/AdvancedLaunch.swift、WorkbenchStore.swift | 对照参数展开、目录身份、并发冲突、退出后健康确认。为 C# 补充与实验版等价的样例 | SwiftUI 状态容器、第二份实例锁、第二份启动参数生成器 |
| macOS/Core/WorldPreview.cs、SchematicPreview.cs、SchematicKit.Core | 复用第一阶段已统一的解析器；查验 cubiomes、Java 区块生成工具和格式读取器的架构、路径与许可 | Windows 二进制、直接绑定 Metal 的视图、重复编译同名解析器 |
| macOS/Assistant、账号与安装测试、macOS/build.sh | 参考钥匙串接入边界、资源归档、应用布局、原生依赖和故障样例，按现有 Avalonia 发布物调整 | 实验版身份、签名密钥、真实令牌、Swift 构建依赖和旧版本号 |

若历史 SwiftUI 用户目录与新版本不同，先列出可发现路径、配置版本和凭据访问权限。迁移采用明确来源、只读预检、备份、一次性导入、可回滚和重复执行验证。不能静默接管原实验目录或覆盖已存在的主线配置。凭据不可读取时正常重新授权，不导出明文。

## 4. 逐步执行

### P1 构建最小可运行 ModernOnly

审查工程条件、包资产、原生加载、资源生成、脚本和安装钩子。在不安装 WindowsDesktop 的环境单独还原现代入口，使用独立输出目录验证。移除公共路径上隐式运行的 PowerShell、Windows 路径拼接、注册表读取和 Windows 原生初始化。按目标平台装配具体服务，缺失可选能力不得导致首页崩溃。

先完成首页、设置、实例目录选择、Java 诊断与日志导出。无 Classic 的发布包不得出现未解析资源、错误路由或隐藏的跨前端引用。提供清单检查，按实际依赖图判断，避免误判工具附带的文本文件名。

### P2 文件系统和存储

- Linux 区分配置、持久数据、缓存、日志及运行时目录，遵循有效的 XDG 设置。macOS 用系统返回的 Application Support、Caches、日志位置。安装目录只读时启动器仍能正常运行。游戏根目录沿用用户选择，不能因为启动器路径变更而迁移实例。
- 统一路径组合与 URI 转换，区分实例身份和展示名。按所在文件系统处理大小写与 Unicode 规范化，不能全局 ToLower 或强行替换所有反斜杠。保留版本 JSON、ZIP 内路径和命令参数各自的语义。
- 检查符号链接、同名卷、只读目录、跨文件系统移动、大小写冲突、文件权限和临时文件回滚。先校验并准备，再提交，失败保留原数据。对外部 MMC/Prism 实例确认写入范围；验证导入、取消和回退后仍可由原启动器使用。

### P3 Java 发现与游戏启动

- 从桌面图标和终端分别启动，比较环境差异。实际执行候选 Java 的版本与架构探测，限制等待时间，去重并保留手动覆盖。区分 CPU、宿主进程、JVM 和游戏原生库架构，Apple Silicon 原生和转译环境分别记录。
- 在共享引擎适配操作系统规则、库选择、原生库提取、classpath 分隔符、工作目录和环境变量。参数优先通过结构化参数列表传递，避免拼接 shell 命令。验证路径含空格、中文、引号、长参数和无执行权限。仅为受控下载且校验通过的运行组件设置必要权限。
- 先跑参数计划对照，再在真实 Linux 和 Mac 上分别启动原版、代表性 Fabric/Forge/NeoForge、MMC/Prism 与 GTNH 样例。记录 Java、加载器、游戏版本及失败阶段。区分游戏本身不支持的平台与启动器缺陷，不通过改变实例内容伪造兼容。
- 测试 QuickPlay、标准输出与错误流、正常关闭、崩溃、子进程、启动取消、强制退出和运行时切换页面。只管理属于当前启动会话的进程。退出后释放锁、保留诊断，异常退出不自动确认健康状态。

### P4 账号、登录和桌面集成

- 接入系统凭据服务。覆盖无密钥环、锁定、拒绝访问、刷新失败和撤销。不可用时明确提示，提供仅本次会话等可解释降级，不落明文。验证 Microsoft 设备授权、重试与诊断、离线登录及主线已有的认证方式。
- 验证打开浏览器、文件管理器、目录选择、剪贴板、通知和单实例唤起。自定义协议和文件关联按包类型注册。确保敏感参数不进入诊断报告，异常时仍能回到主界面。
- macOS 检查菜单、Command 快捷键、关窗后再次激活与真正退出。Linux 检查输入法、缩放、桌面会话、窗口管理器差异。列出实际使用的显示后端；通过兼容层运行不能记录为原生后端通过。

### P5 下载、安装、更新和业务完整性

- 对同一测试源验证下载暂停与取消、校验失败、模组依赖审查、整合包安装与更新、MMC 组件编辑、备份恢复和环境历史。注入中断、权限拒绝和磁盘不足，检查原目录和任务状态。
- Agent、联机、离线皮肤服务等长期会话使用目标平台可执行文件。检查架构、工作路径、端口占用、启动失败、重连和退出清理。缺失外部组件时显示具体受限功能，不影响离线启动。
- 更新选择按操作系统、CPU、发行渠道和包类型过滤。禁止 Linux 或 Mac 下载并执行 Windows 更新器。受系统包管理的安装沿用原渠道。未建立可靠替换和恢复路径时，提供明确的手动更新入口。

### P6 世界预览与媒体

先验证无 GPU 或原生组件不可用时的数据加载、2D 展示和安全回退。再验证 3D 视口、投影、区块流、种子探索、缩放、后台暂停与关闭释放。对本机原生库逐项核对目标架构、加载路径、分发权和失败提示。缺少可选组件只能影响其对应功能。

分别验证静态壁纸、视频、音频和频谱。记录可用编解码器及缺少依赖时的行为。无桌面模糊时验证纯色或半透明背景的可读性。深度图形优化与平台特有效果进入第五阶段，不得把空白窗口、崩溃或基础输入失效列为优化待办。

### P7 打包、升级与恢复

在仓库根目录按目标选择下列一组。`package.py` 按 RID 选择 [Linux](src/Avalonia/Linux)、[MacOS](src/Avalonia/MacOS) 或 [Windows](src/Avalonia/Windows) 入口，检查共享程序集、运行时和预览清单。第二行的安装验证只在对应的隔离桌面执行。使用的 Python、.NET SDK、系统依赖和回退方法见[安装说明](src/Avalonia/docs/INSTALL.md)。

```sh
# Linux x64，已有 X11 会话
python3 src/Avalonia/package.py --rid linux-x64
python3 tests/Avalonia/Scripts/check_package.py linux-x64

# macOS arm64，图形登录会话
python3 src/Avalonia/package.py --rid osx-arm64 --macos-app
python3 tests/Avalonia/Scripts/check_package.py osx-arm64
```

Windows 两种包的构建顺序见[预览 CI](.github/workflows/avalonia.yml)。发布物位于 `src/Avalonia/artifacts/`，随附摘要和依赖清单。这里不创建 Release。

- Linux 先验证可解压目录，记录依赖与最低实际测试环境，再按仓库渠道选择 AppImage 或包管理格式。检查图标、桌面入口、执行权限、升级和卸载保留用户目录。
- macOS 组装 .app，检查 Info.plist、资源、运行时、原生库和辅助进程。通过 Finder 和终端测试。公开发布前按实际渠道完成签名、公证与验证。缺少凭据时交付明确标注的本地测试构建，不绕过系统保护，不把未签名产物列为正式发行。
- 在全新用户环境完成首次启动、原地升级、模拟更新失败和旧版恢复。输出校验值、依赖与许可清单，记录数据兼容和无法回退的操作。此任务只准备和验证发布物，不自行发布 Release。

### P8 三平台回归与验收

| 环境 | 必测场景 | 证据 |
|---|---|---|
| Windows | 现代预览独立运行、账号与已有实例、稳定 WPF 回归 | 第三阶段测试对照、依赖清单、升级记录 |
| Linux | 至少一套真实图形桌面，分别记录可用的 X11、Wayland 会话及实际后端 | 发行版、桌面、显示服务、CPU/GPU、输入法、游戏日志 |
| macOS | Apple Silicon 真机，Finder 启动、钥匙串、卷与原生库、退出恢复 | 系统版本、架构、应用包检查、登录与游戏结果 |
| 三端共同 | 同一组脱敏样例跑扫描、安装、启动、取消、备份、诊断和预览 | 共享业务结果差异、配置与文件变更、失败和未测项 |

最终将测试接入当前 CI，保留真实桌面验收表。为每个平台提交构建脚本、安装与回退说明、能力矩阵、已知问题、实验分支 32 组复核结果和新增功能清单。对未通过的核心流程保留阻塞项；仅将可选效果、性能与细节改善转入第五阶段。
