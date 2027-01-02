# PR #265 目录与职责迁移记录

[PR #265](https://github.com/DDZmumo/PCL-Living-Fork/pull/265) 从 `feature/avalonia-modern` 提交到 `avalonia-migration`。本次起点为 `dd3f264dc6a75c6760bf9862b5c53093baf9e1a4`，预检时基准分支为 `39e70ddb96b9d1d98f3a133bce05140163d63470`。MeloongCore 保持 `c774ae4c85fd94e0eaa171db21e78a65870df19b`。SDK 选择沿用仓库配置，实际使用 .NET SDK 10.0.405、Avalonia 12.2.2 和 Debian 13 x64，配置及测试实例均在隔离目录中。记录时间为北京时间 2027 年 1 月 2 日。

## 迁移与回退点

[历史路径对照](ARCHITECTURE.md) 列出项目、目录和 13 个共享文件的编译方。[页面清单](../src/Avalonia/docs/WORKSPACE-PAGES.md) 记录路由、状态和离页清理。附录 A 的 393 个目标均在 A 提交存在，随后 96 个目标随 B、C 的职责拆分更名或合并。附录 B 的 118 个路径中，101 个移至新位置，17 个原位保留，未决路径为 0。

A 和 D 合计移动 **2,206** 个受控路径。D 的 1,813 个包含 B2 新增的 `WindowsJavaHomes.cs`，已按精确例外和最长前缀去重。没有仅大小写不同的目标，也没有遗留 `avalonia/` 或 `linux/` 源码树。下表的移动数量按对应提交的 Git 树核对。B 的新增数仅统计新增 C# 文件。C 的数量指同一阶段结束时仍以 `WorkspaceHost` 开头的 C# 文件数。各批定向测试有重叠。

| 批次 | 提交 | 范围 | 本批核对 |
| --- | --- | --- | --- |
| A | `57859772` | 393 个路径，9 个项目，含 112 个测试、脚本及夹具文件 | Release 构建，迁前、迁后均发现 747 项，8 项定向通过 |
| B1 | `3ef389f7` | 新增 15 个文件，按运行时注入文件操作和废纸篓服务 | 26 项通过 |
| B2 | `a9796728` | 新增 13 个文件，Java 候选源、游戏窗口及会话能力 | 50 项通过 |
| B3 | `161a7647` | 新增 6 个文件，视频解码、worker 和只读设置来源 | 26 项通过 |
| B4 | `2daa666a` | 新增 12 个文件，联机、启动脚本、音频和 Linux 安装源 | 69 项通过 |
| C1 | `f1d16d27` | 93 个，提取无状态控件和文档取消机制 | 12 项通过 |
| C2 | `4756eb4b` | 75 个，挂载层、帮助、关于、链接和设置 | 18 项通过 |
| C3 | `f5b2f1a5` | 68 个，独立的 LivingView 及其 6 个分部文件 | 30 项通过 |
| C4 | `18fc22e9` | 28 个，ModPage 的 4 个分部和下载、实例、Java、资源等页面 | 68 项通过 |
| C5 | `8dea0383` | 15 个，WorldViewer 的 7 个分部、媒体及联机观察 | 50 项通过 |
| 资源修复 | `46db62f3` | 将默认头像 URI 对齐到 `Assets/Steve.png`，增加资源检查 | X11 启动复测通过 |
| C6 | `3f2db08d` | 1 个挂载控件，21 组页面，2 个布局分部 | 61 项通过 |
| D1 | `892dcf24` | Core 和组件 684 个路径，含 6 个材质文件与 D3D11 分部 | 151 组 foundation 通过 |
| D2 | `30374af4` | 桌面、图形、平台和展示层 336 个路径 | Windows 平台库编译通过 |
| D3 | `42d2a6e7` | 两套 WPF 前端及宿主 787 个路径 | 双壳交叉编译，三种 ShellFlavor 求值通过 |
| D4 | `429774d5` | Headless 6 个路径，解决方案输入和架构守卫 | 5 套 CLI 夹具、实际产物及架构反例通过 |

需要回退时，在独立分支上用 `git revert <提交>` 从最新批次逆序撤销，先处理依赖该批次的后续提交。保留 A 可回到搬迁后、宿主拆分前的状态。保留 C6 可单独撤回仓库级目录更改。完整回退以预检起点为准。

#270 的窗口切换功能未合入。后续同步应以 #265 合并结果为基底，只重放切换增量。其旧树中的 `linux/App`、`linux/Desktop.Windows`、`linux/Avalonia.Modern` 分别对应 `src/Avalonia/Linux`、`src/Avalonia/Windows`、`src/Avalonia/Modern`。对照包专用的 WPF 依赖不能进入默认 ModernOnly 包。

## 引用和共享源码

9 个 Avalonia 项目的直接引用由 15 条增至 21 条。Windows、Linux 和 macOS 各新增对 Backend、Platform 的两条直接引用。各宿主创建自己的服务对象，Windows 继续单独引用 `PCLLF.Platform.Windows`。Platform 删除对 `RegisteredJavaRuntimes.cs` 的源码链接，Windows 通过 `WindowsJavaHomes` 读取候选目录。Windows 音频输出使用现有的 NAudio 文件。没有新增 UI 框架、宿主间依赖或 WPF 项目引用。

执行书指定的 26 个项目、58 条直接边逐项匹配。57 个受控 C# 项目的 Debug、Release 共 114 份 MSBuild 求值记录在换算 D 阶段路径后无差异。Avalonia 与 Windows 平台库以拆分完成后的记录为准，其余项目以迁前为准。对比项包括程序集身份、目标框架、常量、入口、项目引用与别名、编译及资源输入、Link、LogicalName 和 Generator。两个根解决方案与预览解决方案中的 66 个项目或文件入口均可解析。

下表列出九个预览项目保留的 29 条跨目录 `Compile`。同一个文件在多个项目编译时分别计数。根路径均相对仓库，最后一列中的名称省略 `.cs`。其余 WPF 与历史工程保留各自的编译集合，详见[共享源码例外](ARCHITECTURE.md)。

| 编译方 | 目录 | 原因与文件 |
| --- | --- | --- |
| Backend | `src/Shared/Desktop/Features/Multiplayer/` | 保留内部包校验与更新逻辑，TerracottaComponent、TerracottaUpdates |
| Backend | `src/Components/SchematicKit/Materials/` | 共用材质处理与分部规则，BlockColors、BlockNames、BlockModelLoader、SchematicAssets、TextureAtlas.Rules、VoxelMaterialLibrary |
| Backend | `src/Shared/Presentation/Shell/` | 共用音频读取和采样，MusicFileReader、MusicSampleTap |
| Modern | `src/Shared/Desktop/Main/Glass/` | 共用布局与启动规则，StartupDecoration、AccountCarousel、ModernGuide、SidebarRowLayout |
| Modern | `src/Shared/Desktop/Main/Application/` | 启动日志模型，LaunchLogModel |
| Modern | `src/Shared/Desktop/Features/Controls/` | 侧栏图标数据，GlassSidebarIcons |
| Modern | `src/Shared/Desktop/Features/Multiplayer/` | 联机诊断规则，TerracottaDiagnostics |
| Windows | `src/Shared/WindowsGraphics/Diagnostics/` | 资源监测分部，WindowsGameResourceSampler |
| Windows | `src/Shared/WindowsGraphics/D3D11/` | 图形互操作分部，D3D11Native |
| Windows | `src/Shared/WindowsGraphics/Composition/` | 按 AVALONIA_WIN32 条件编译，GlassCompositionHost、GlassDesktopComposition、GlassWin10AccentHost、GlassWindowCloakWatch、GlassBackdropRecovery |
| Backend 测试、Windows 测试 | `tests/Avalonia/Fixtures/` | 两个项目各链接一次 ManagedInstanceFixture |
| Backend 测试 | `src/Avalonia/Modern/Shell/` | 在无图形环境直接覆盖路由和页面寿命，ShellNavigation |
| Backend 测试 | `src/Shared/Desktop/Main/Glass/` | 独立验证账号布局，AccountCarousel |
| Backend 测试 | `src/Shared/Desktop/Features/Multiplayer/` | 独立验证联机错误提示，TerracottaDiagnostics |

## 验证记录

各批使用临时 `PCLLF_PREVIEW_HOME`。下列命令或命令组退出码均为 0。构建按项目串行执行，本地增量构建使用 `-m:1 -nr:false -p:RunAnalyzers=false`。Windows 的仓库 CI 另走默认构建及完整 Avalonia 后端测试。本地按功能筛选，避免重复运行整个套件。

| 操作 | 结果 |
| --- | --- |
| `dotnet sln src/Avalonia/PCLLF.Avalonia.slnx list` 和 `dotnet restore src/Avalonia/PCLLF.Avalonia.slnx` | 9 个项目，恢复通过 |
| `dotnet build src/Avalonia/PCLLF.Avalonia.slnx -c Debug --no-restore` 及 Release 同命令 | 两次均 0 错误、0 警告 |
| `dotnet test tests/Avalonia/Backend -c Release --no-build --list-tests` | 747 项增至 753 项，新增 6 项，原 BatchUsesOnlyTheAppHostAndFingerprint 改为 CommandUsesOnlyTheAppHostAndFingerprint，批处理渲染断言随平台代码迁入 WindowsSessionChecks |
| `dotnet test tests/Avalonia/Backend -c Release --no-build --filter 'FullyQualifiedName~ShellTests\|FullyQualifiedName~DesktopTests\|FullyQualifiedName~GameWindowTests\|FullyQualifiedName~LaunchScriptExportTests'` | 最终抽查通过 53 项，无跳过 |
| `dotnet build tests/PCLLF.Migration.Tests -c Release` 和 `dotnet tests/PCLLF.Migration.Tests/bin/Release/net10.0/PCLLF.Migration.Tests.dll --group foundation` | 151/151，包含 Core 边界和嵌入资源 |
| `dotnet build src/Headless -c Release -warnaserror` | 0 错误、0 警告 |
| `python3 scripts/Test-Headless{,Install,Data,Game,Mmc}.py` 分别传入绝对 DLL 路径，Game 另传 Java 目录，Mmc 另传迁移测试 DLL 和 Java 目录 | 5 套均通过，覆盖回环安装、取消、备份恢复、Java 21 小程序与 MMC 导入 |
| `dotnet build src/WPF/Host -c Release -p:EnableWindowsTargeting=true -p:ShellFlavor=Both` | 交叉编译 0 错误，444 条警告。单独求值 ModernOnly、ClassicOnly、Both，别名与条件匹配 |
| `python3 modern/BuildResources/tests/Test-NativeResources.py --main <前端 DLL> --defer-windows-getters` | 两端各核对 115 个 pack 路径和字节哈希、5 个生成资源及 5 个实际资源、访问器元数据 |
| `python3 scripts/Check-SharedArchitecture.py --config Release --headless src/Headless/bin/Release/net10.0/PCLLF.Headless.dll --desktop src/WPF/Host/bin/Release/net10.0-windows` | 反例、公开 API、真实 CLI 取消与清理、6 份 Headless 和 7 份桌面产品 PDB 均通过 |
| `python3 scripts/tests/Test-MigrationSelection.py`、`Test-MainCiGates.py`、`Test-ShellMatrix.py` | 分别通过 198、50、9 项检查 |
| `python3 scripts/Check-AvaloniaLayout.py`、`Check-Documentation.py`、`Check-GlassControls.py`、`Check-Licenses.py` | 布局、文档、WPF 控件和许可一致。1,375 个 MPL 文件、48 个组件，[6 项既有证据待补](licensing-audit.md) |
| `python3 scripts/Inventory-Migration.py --ref f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 --output <临时 JSON>` | 重建的历史清单与受控基准逐字节一致 |
| `python3 src/Avalonia/package.py` | 同次发布 linux-x64、osx-arm64、win-x64，9 个共享程序集的 SHA-256 按文件跨端一致 |
| `python3 src/Avalonia/package.py --rid win-x64 --windows-self-contained` | 带运行时的独立预览包通过，包含 .NET 许可和第三方声明 |
| 在 `src/Avalonia/artifacts/` 分别对 `SHA256SUMS` 与 `SHA256SUMS-win-x64-standalone` 运行 `sha256sum -c` | 4 个包通过。另从归档核对 RID、依赖、许可、重复条目、Linux 文件权限和 WPF 禁入规则 |
| `git diff --check`、`git diff --cached --check` | 分批通过。核对 180 个受控图片、字体、JAR 和二进制等文件，其中 98 个迁移，内容和文件模式均保持不变 |

### 三端边界

- **Linux x64** 在隔离 X11 会话中用实际 Release 程序集挂载工作台。覆盖 22 次路由切换、两个离线实例互换、帮助查找、预览退出、带动画返回和窗口关闭取消。GIO 将中英文及逗号文件名的测试文件移入隔离废纸篓，内容可读。从压缩包解出的 apphost 权限为 `0755`，移除外部 .NET 路径后可打开 1200 × 700 窗口，接收 WM_DELETE_WINDOW 后退出码为 0。
- **Wayland** 使用独立的 Weston 14 无头合成器和软件渲染，取消 DISPLAY 后执行 `dotnet run --project src/Avalonia/Linux -c Release --no-build --no-restore -- --wayland`，观测主窗口绑定缓冲区并提交画面后结束夹具。没有显示会话时，两种启动模式均提示缺少对应会话并按预期返回 1。检查了原生 Wayland 和缺少 xdotool 时的能力限制。未验证 XWayland 外部游戏窗口、真实输入法和系统文件选择器。
- **Windows x64** [D4 在 Windows 上的 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53197219232) 已通过，包含 Java 17/21 夹具、`python scripts/Test-LocalCi.py --suite avalonia --config Release` 和自包含包。Windows 桌面可执行测试只编译，未实测双壳切换、原生窗口恢复、D3D11、视频子进程、回收站、启动脚本及真实联机。两个前端各 15 个资源访问器及实际 Culture/ResourceManager 行为仍需 Windows 验证。444 条 WPF 交叉编译警告未与 Windows 原生基线逐条比较。
- **macOS ARM64** 完成交叉发布、运行时图、原生库和归档检查。未在 Mac 上实测 Finder、废纸篓、java_home 或退出重启。

本次以已分开验证的构建、测试及打包步骤覆盖 Linux 构建脚本流程，未在 Linux 重复跑完整后端套件。未使用真实游戏账号、在线启动或用户存档。四个归档仅供本地验证，未发布正式版或特别版。

Windows 桌面复核使用隔离预览目录、JDK 21 及 ffmpeg。将 `PCLLF_TEST_JAVA` 设为单独的 Java 17 可执行文件路径，参见[运行说明](../src/Avalonia/README.md)。按对应设备执行以下命令。

```powershell
$env:PCLLF_PREVIEW_HOME = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
$env:PCLLF_MMC_TEST_JAVA = Join-Path $env:JAVA_HOME 'bin/java.exe'
python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release
pwsh -File tests/Avalonia/Scripts/Windows/MediaVideoWorkerCheck.ps1 -Configuration Release
dotnet run --project src/Avalonia/Windows -c Release -- --software
python scripts/Test-LocalCi.py --suite shells --suite package --config Release
```
