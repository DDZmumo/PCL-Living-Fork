# 第三阶段 Windows Avalonia 迁移记录

[PR 交接 28 项](PHASE3-HANDOFF.md) · [同机性能](PHASE3-PERFORMANCE.md) · [现行功能映射](design-maps/AVALONIA_MIGRATION_MAP.md) · [第三阶段路线图](../PHASE3-WINDOWS-AVALONIA.md) · [跨平台记录](../src/Avalonia/docs/PHASE4-PROGRESS.md) · [PR #265](https://github.com/DDZmumo/PCL-Living-Fork/pull/265)

以 `avalonia-migration` 的 `39e70ddb` 为 WPF 基线。稳定入口、经典版与现代 WPF 仍保留。开发预览使用 `src/Avalonia/Windows` 的独立 ModernOnly 宿主、一个 `LauncherSession` 和单独的预览目录。停用预览后可以直接返回 WPF。表中“受限”表示已覆盖部分路径，未验收的功能不作为替换依据。

## 页面及服务映射

[三端 CI 记录](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53273106332)覆盖 Windows ModernOnly 和两套 Unix 原生包。Windows 预览与经典、现代 WPF 宿主独立构建。下表的状态描述已经验证的范围，历史截图与手工对照保留在后文。视觉调整、真实账号和特定硬件另验。

| 阶段与 WPF 行为 | Avalonia 入口 | 状态 | 自动验证 | 画面证据与待办 |
|---|---|---|---|---|
| A1 · 入口、实例、Java 与离线启动 | [Windows](../src/Avalonia/Windows/Program.cs)、[DesktopRuntime](../src/Avalonia/Backend/Runtime/DesktopRuntime.cs) | 受限 | SessionTests、SharedRuntimeTests、LaunchParityTests | 下文留有 Windows 实例和试玩记录，[同机对照](PHASE3-PERFORMANCE.md)已记录首轮和重复样例，真实游戏失焦与恢复未测 |
| A2 · GlassControls、主题、动效、回收列表 | [Shared](../src/Avalonia/Shared)、[工作台控件](../src/Avalonia/Modern/Views/Common) | 受限 | Gallery、Lists、InputParity、MessageDialog、ToastParity | 现有实窗记录覆盖高分屏，全部缩放组合和输入法另验 |
| A3 · GlassLauncherView、导航、账号、设置与诊断 | [主壳](../src/Avalonia/Modern/Shell)、[按页清单](../src/Avalonia/docs/WORKSPACE-PAGES.md) | 受限 | ShellTests、CredentialTests、InformationTests、GameLogBufferTests | Windows 实窗检查导航与设置。第三方登录需用户重新授权 |
| A3 · 下载、收藏、整合包、MMC、克隆与导出 | [下载](../src/Avalonia/Modern/Views/Downloads)、[实例](../src/Avalonia/Modern/Views/Instances)、[整合包](../src/Avalonia/Backend/Modpacks) | 受限 | DesktopJobQueueTests、ManagedInstanceChangeTests、CloneTests、ExportHostedTests | 已接入 MMC、Modrinth、CurseForge 和[随包导出](../src/Avalonia/docs/BUNDLES.md)。两种含程序的 ZIP 均在 Windows 实际启动，真实平台账号另验 |
| A3 · Agent、联机、帮助 | [Living](../src/Avalonia/Modern/Views/Living)、[联机](../src/Avalonia/Modern/Views/Multiplayer)、[帮助](../src/Avalonia/Modern/Views/About) | 受限 | AgentMcpTests、DesktopMultiplayerTests、InformationTests | 本地模拟调用覆盖同意、拒绝和撤销。外部模型与真实跨网联机未测 |
| A4 · LauncherMarkup 自定义主页 | [兼容清单](../src/Avalonia/docs/CUSTOM-HOME.md)、[页面](../src/Avalonia/Modern/Views/Home) | 通过 | CustomHomeTests、OnlineHomeTests、[实窗预览与恢复](../tests/Avalonia/Windows/UI/CustomHome.cs) | 内置、本机和 HTTPS 快照使用受限解析。14 张历史示例卡片已读，危险动作停用。实窗截图点 `windows-home-content` |
| A5 · 系统合成、壁纸、媒体、存档、种子和投影 | [Windows 合成](../src/Avalonia/Windows/Composition)、[媒体](../src/Avalonia/Windows/Media)、[预览会话](../src/Avalonia/Backend/Worlds) | 受限 | GlassParity、WorldPreviewParity、WorldPreviewTests、MediaTests | CPU 回退、Windows 离屏 D3D11、Media Foundation 和 WaveOut。跨屏、显卡驱动、设备丢失与音频设备热拔插仍需实机 |
| A6 · 独立入口、转发、托盘、重启、脚本和 worker | [WindowsSession](../src/Avalonia/Windows/Integration/WindowsSession.cs)、[DesktopSession](../src/Avalonia/Backend/Runtime/DesktopSession.cs) | 受限 | DesktopSessionTests、LaunchScriptExportTests、WindowsSessionChecks、[RestartHandoff](../tests/Avalonia/Windows/Integration/RestartHandoff.cs)、独立包检查 | 成功重启后保持实例、主题和日志偏好。预览读取导入项时跳过 WPF 界面偏好，后台脚本独占配置 |
| A7 · 升级、重装、回退与稳定版共存 | [设置导入](../src/Avalonia/Modern/ViewModels/Workbench.WpfSettings.cs)、[安装与回退](../src/Avalonia/docs/INSTALL.md) | 受限 | WpfSettings、PreviewUpdatesTests、test_install.py | 原版设置保留。安装回退不撤销用户对游戏文件的修改。未替换稳定发布入口 |

## Windows 现代版交接

本轮以[原评论 28 项逐条复核](PHASE3-HANDOFF.md)为准。现代界面工程位于 [src/Avalonia](../src/Avalonia/README.md)。Windows 入口在 [Desktop.Windows](../src/Avalonia/Windows/Program.cs)，Linux、macOS 和 Windows 使用同一份现代界面源码。独立预览沿用自己的配置目录，不改变经典 WPF 和现代 WPF 发布入口。

- [游戏日志](../src/Avalonia/Modern/Views/Logs/GameLogWindow.axaml)使用非从属窗口，自动打开、手动查看、启动错误和异常退出复用该窗口。与 WPF 共用[输出解析与筛选规则](../src/Shared/Desktop/Main/Application/LaunchLogModel.cs)、Windows 资源采样器与运行栈导出。见[实窗测试](../tests/Avalonia/Windows/UI/GameLogWindowChecks.cs)。
- 账号、设置、菜单和提示统一使用随包字体，游戏输出保持等宽。常规、中等、粗体来自未修改的 HarmonyOS Sans SC，见[字体校验](../tests/Avalonia/Windows/UI/LauncherFontChecks.cs)。账号卡片共享[排列算法](../src/Shared/Desktop/Main/Glass/AccountCarousel.cs)，启动引导共享[步骤定义](../src/Shared/Desktop/Main/Glass/ModernGuide.cs)。
- 在 Windows x64 上执行 [ModernOnly CI](../.github/workflows/avalonia.yml) 中的命令。测试 Java 17 的路径放在 `PCLLF_TEST_JAVA`，托管实例的可信 Java 21 路径放在 `PCLLF_MMC_TEST_JAVA`，均指向 java.exe。实窗套件另需 JAVA_HOME 指向 JDK 21。默认不访问在线目录，设置 `PCLLF_CATALOG_TEST=1` 后才测试在线目录。
- Windows、Linux 和 Apple Silicon 本地包[均已导出三种格式并解压启动](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53282145039)。还有第三方分发权、真实登录、跨网联机与硬件矩阵需要复核。不在该分支实现另一个 WPF 切换宿主，独立对照包在 [#270](https://github.com/DDZmumo/PCL-Living-Fork/pull/270) 跟进。跨分支对接须按现有宿主目录核对，避免覆盖 WindowsSession 和本机诊断接线。

## 既往工作记录

下文按原提交保留当时的路径、命令、结果及未完成项。复测请使用[当前说明](../src/Avalonia/README.md)。

## 合入前的保护项

`91e91f73` 复用 PCL 隔离规则，阻止未知目标写入，阻止加载失败或过期的配置覆盖原件。安装完成只在原流程和原选择均有效时切换。取消请求发生在提交过程中时，由生产者的实际返回结果决定是否执行收尾。Kali 测试 131 项通过。Windows 的 VSTest 读取父进程被拒，临时控制台直接调用其中 13 个保护用例通过。

## A1 验收命令与边界

初次提交 `891d86a9`。A2 之后同一套桌面测试会继续执行控件和列表用例。

```powershell
python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release
python scripts/Test-LocalCi.py --suite avalonia --config Release
dotnet run --project src/Avalonia/Windows -c Release
```

第一条需要交互式 Windows 桌面及指向 JDK 21 的 JAVA_HOME。测试用空配置、真实 Win32 窗口和临时编译的 Main.java，实例元数据模拟 1.21.1。它检查试玩授权参数、中文与韩文混合路径、带空格和表情的参数、正常退出、就绪前退出、崩溃及取消，测试结束后清理自己的临时目录。第二条使用 VSTest。第三条打开常规预览，使用预览配置。

2026-12-31，Windows x64，200% 缩放，Release。一次独立进程从构造应用到窗口可见且实例选中为 4165 ms。完成四次进程验证后，静置 3 秒再测 2 秒，CPU 为单核的 19.40%，私有内存 337.2 MiB。连续请求 60 个合成批次，提交至渲染完成的 p50 为 13.3 ms，p95 为 15.8 ms。这是预览测试宿主的采样，无法由此推断屏幕呈现帧率或与 WPF 的性能差异。

JDK 21 在目录名含表情时曾报告 URL 解码错误。目录改为中韩文与空格、表情保留在参数中后通过。未做真实 IME 组合输入、不同 DPI 显示器间拖动、100% 至 150% 系统缩放、冷暖启动分组及同机 WPF 性能对照。Windows 未使用用户游戏与账号。截图和日志仅保存在本地测试输出目录。

## A2 控件与列表

对应提交 `5452f112`。

沿用上面的 `avalonia-desktop` 命令。需要截图时先设置 `$env:PCLLF_AVA_EVIDENCE = "$PWD/src/Avalonia/artifacts/ava36-shots"`。目录中包含 windows-home、windows-logs、windows-about、windows-mods、windows-instances 和 controls-light、controls-dark 七张 PNG。测试日志见 `artifacts/local-ci/Release-avalonia-desktop.log`。

- [控件样例](../tests/Avalonia/Windows/UI/Gallery.cs) 使用实际工作台样式与 Shared 按钮、输入框和卡片。测试覆盖明暗主题热切换、焦点、键盘、校验、忙碌禁用、通知、动画反向及窗口关闭后停止回调。
- [列表回归](../tests/Avalonia/Windows/UI/Lists.cs) 在隔离目录创建 4 个 fixture 和 996 个 sample 空 jar。Win32 在 200% 系统缩放下把请求的 1360 × 840 限制到 1295 × 815 逻辑像素。一次 Release 实测从进入模组页至首批布局为 416 ms，绑定 13 / 1000 行。输入 `sample-0` 后 55 ms，实际生成 13 / 996 行。这是本地桌面单次观测，不与离屏夹具换算速度比。
- 滚动八次至末页，再连续输入三个筛选词，核对每个已生成行的文件名和原选实例。共 17 个容器、172 次绑定。另建 1000 个实例目录，经实际扫描，列表首屏共绑定 19 行。断言限制容器和绑定数，不以这台机器的毫秒数作为通过条件。
- [ViewportList](../src/Avalonia/Shared/Controls/ViewportList.cs) 复用外层容器，换行时重建其内容并释放上一行的控件。文件详情按需创建。通用弹窗、所有页面的键盘顺序和持续滚动时的帧耗时仍待验收。

## A3 主页与实例图标

- [实例目录](../src/Core/PCLLF.Core/Source/Application/InstanceCatalogService.cs) 在本地快照附带已有的 Logo 元数据，不改变 Headless 的 JSON 输出。保留内置方块图标和实例自己的 `PCL/Logo.png`，不跟随任意绝对路径或外部网址。自定义图标经过链接、文件类型、长度、像素尺寸检查并在后台缩小。
- [工作台](../src/Avalonia/Modern/Views/Instances/InstancePages.cs) 在首页和列表复用同一控件。实例和项目缩略图仅在挂载时请求，脱离时释放，迟到结果不得覆盖新一行。Win32 已测试切换、延迟返回和重新挂载，新增 windows-home-custom.png。Kali 测试 133 项通过。未接入历史版本自定义路径和完整的资源图标库。

## A3 离线登录与试玩

[WPF 的 ResolveLaunchAccess](../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs) 区分离线角色、正版会话和用户明确选择的试玩。Avalonia 的 [Workbench](../src/Avalonia/Modern/ViewModels/Workbench.cs) 和 [LaunchPlan](../src/Avalonia/Backend/Launch/LaunchPlan.cs) 分别处理提示和参数，保留原有快速进入的正版验证要求。预览仅在 Microsoft 权益与角色验证成功后记住登录历史，不迁移 WPF 注册表，不保存令牌。

Win32 夹具模拟 en-US 和 zh-CN 两组区域，先验证「返回」不会创建进程，再校验明确选择试玩后的四类退出和离线启动。JVM 直接核对试玩参数的存在与缺失，截图为 windows-access.png。Kali 单元测试 134 项通过。真实 Microsoft 授权、购买提醒计数和跨存储迁移仍待验证。

## A3 下载与资源中心

[PageDownloadInstall](../src/WPF/Modern/Main/Pages/PageDownload/PageDownloadInstall.cs) 对应 [InstallSelection](../src/Avalonia/Modern/Views/Downloads/DownloadPages.Install.cs)。保留现有版本索引和工作台，沿用所选发行条目的校验值。版本名检查、临时网络故障的重试条件与 C# 安装服务共用。Fabric 和 Fabric API 支持独立选择及清除。资源详情继承搜索中的加载器、游戏版本，目标不匹配时只允许另存。文件同名、摘要不同时在开始传输前报错。

- Kali Xfce 前台，软件渲染、125%。在 `PCLLF_RESOURCE_UI=1` 基础上设置 `PCLLF_INSTALL_CACHE` 指向受信任的 1.20.1 缓存目录，再运行 `tests/Avalonia/Scripts/Linux/workbench_x11.py`。这会在临时目录复制 assets 与 libraries，联网安装原版 1.20.1。此用例不启动游戏。
- 2026-12-31 实测从版本筛选进入安装页，提示已有同名实例，改名后回车下载。补齐资源并确认客户端大小、原实例配置未变、暂存目录清理及首页选中 Vanilla-acceptance。截图为 release-config125、install-ready、install-progress、install-finished。第一次索引连接重置，已加入有限重试。初次安装等待上限两分钟不足，改为最多十分钟并记录每半分钟的资源数量。
- 140 项 Kali 测试通过。该次验证范围为 1.19 至 1.21.x 的正式版，沿用预览的音乐资源排除设置。上述前台验收未安装 Fabric API、Forge 或 MMC。第三方依赖精确锁定和批量更新回滚待验收。

## A3 帮助与信息复测

[GlassHelpPage](../src/WPF/Modern/Main/Glass/GlassHelpPage.cs) 对应 [Help](../src/Avalonia/Modern/Views/About/HelpPage.cs) 和 [HelpDetail](../src/Avalonia/Modern/Views/About/HelpPage.HelpDetail.cs)。内置教程的图形、按钮图标、文字对齐和提示标记使用受限控件绘制，不执行任意 XAML。友链和关于页的内容宽度上限分别为 1050 和 800。

Kali 前台设置 `PCLLF_INFORMATION_UI=1`，依次验证帮助、详情、返回、Ctrl+F 搜索、Esc 清空、日志、友链、分类切换、关于、展开、离线许可。11 个截图点通过，保留原有 F5 刷新与日志导出流程。

## A3 备份与还原

[实例管理](../src/Avalonia/Modern/Views/Instances/InstancePages.Library.cs) 在导出压缩包和创建还原点前显示还原限制。[LibraryFiles](../src/Avalonia/Backend/Settings/WorkspaceData.cs) 对备份和还原使用相同的上限，最多 50,000 项，解压后合计不超过 4 GiB。预检遍历文件，超限或路径不符合要求时不创建压缩包。写入期间再次检查长度，取消或失败只清理本次创建的暂存文件。还原仍写入新目录，同名目标保留原件。

[WorkspaceTests](../tests/Avalonia/Backend/Runtime/WorkspaceTests.cs) 覆盖刚好达到上限、多一项、多一字节、预检取消、非法名称和同名还原。容量边界使用长度参数验证，未在磁盘生成 4 GiB 文件。这里验证的是实例目录备份，尚未接入完整工作区的恢复流程。

## 本轮复核

2026-12-31，Kali x64 启用 Java 17 和网络目录测试后 142 项通过。Windows Release 的 `avalonia-desktop` 通过，千行模组页首次布局绑定 13 行，实例页绑定 19 行。三端预览包通过宿主与共享程序集一致性检查。macOS 仅交叉构建。以上结果包含 `37e25604` 的图标、`56057359` 的启动选择、`ebed52be` 的下载和 `c9303f9c` 的帮助与信息改动。

## Windows 现代界面复核（基于 7e515409）

- A1 用独立预览目录和测试 JVM 验证启动、过早退出、崩溃、取消、离线参数与返回工作台。测试没有登录真实账号或启动完整游戏。
- A2 在 Win32 窗口检查实例设置的字段右边界、下拉弹层、分段选项和滑块的实际模板。参见 [InstanceFields](../tests/Avalonia/Windows/Launch/InstanceFields.cs) 和 [GlassSliders](../src/Avalonia/Modern/Themes/GlassSliders.axaml)。内存采用 WPF 的分段刻度，自定义第 17 格写入 4096 MiB。控件尺寸按 DIP 计算，允许显示缩放带来的像素取整。
- A3 覆盖普通实例的概览、设置、登录方式、Java、组件、按键、同步、整合包更新、克隆、导出、还原和资源页面。新版将完整目录备份与分享导出分开。分享前仍应检查所选文件，尤其是配置和存档。
- Windows x64 上构建 `src/Avalonia/PCLLF.Avalonia.slnx` 的 Release 配置，启用 JDK 17 和目录测试后通过 530 项。另用 JDK 21 运行 `tests/Avalonia/Windows`，在 125% 缩放下检查深浅主题、宽窄布局、键盘和选择状态。千条模组与实例列表首次布局分别绑定 24 和 19 行，具体数量会随视口变化。

本轮结论限于 Windows 预览。待验收范围包括真实在线授权、完整游戏与多人联机、跨屏 DPI、Linux 和 macOS 的当前界面。上述检查不覆盖 A4 至 A7 的完整要求，保留 WPF 入口。

## 公共控件和资源页复核（基于 6654847f）

- [选择控件](../tests/Avalonia/Windows/UI/GlassChoices.cs)检查开关行程、复选框勾线、混合态、键盘焦点、动画反转及禁用动画。[交互测试](../tests/Avalonia/Windows/UI/InteractionMotion.cs)在实际导出编辑器上反向切换展开状态，确认收起时立即停止响应点击，反转后保留编辑器，并检查快速换页后旧页退出。
- [资源页](../src/Avalonia/Modern/Views/Resources/ResourcePages.ResourceList.cs)统一模组、资源包、光影和投影的搜索、工具栏、筛选、排序、分页和多选浮条。WPF 模组页将搜索单独放在工具卡外，其余资源放在卡内。为保持四个页面切换时位置一致，Avalonia 统一放在卡内。截图保留大缩略图，存档保留备份组。
- [布局测试](../tests/Avalonia/Windows/Launch/ResourceLayout.cs)在一次性游戏目录里分别创建三项资源，对照四页的坐标和尺寸，再检查全选、取消、筛选和 980 × 620 工具栏。大列表另测默认每页 30 项与显示全部时的虚拟化。
- 删除和替换交给操作系统回收，取消和失败路径使用测试替身。旧预览的隐藏目录只作保护，不提供应用内回收站入口。真实系统回收、不同磁盘卷和外部程序占用的行为仍需人工验证。

检查依赖仍走预览版的本地检查，未覆盖 WPF 完整的在线依赖索引更新。检查资源更新需主动触发。该轮覆盖常用控件和页面路径，未验收全部交互状态或逐帧一致性。

## 高分屏与资源写入复核（基于 67ce9bb8）

- Windows 200% 下运行 `python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release`。[布局用例](../tests/Avalonia/Windows/UI/WorkspaceLayout.cs)沿用 125% 下采集的 WPF 坐标与误差范围，检查 14 页的侧栏、标题、内容列和首张卡片。本机工作区为 1280 × 752 DIP，实测窗口为 980 × 620、1110 × 740 和 1280 × 752。放不下 1360 × 840 的显示器按 WPF 留白和列宽上限推算期望值，能容纳时仍用原始测量值。未做跨屏拖动或逐像素比对。
- [帮助用例](../tests/Avalonia/Windows/UI/ModernPages.cs)检索「帮助 JSON 格式」，检查 11 行、4 列、44 个单元格。缩至 810 × 620 后验证能横向滚到最后一列，返回时保留搜索，Esc 清空。导出动效测试改为等待真实的打包设置加载，避免在扫描占位页点击高级选项。
- 千条模组全部显示时首次布局绑定 36 行，滚动筛选共创建 29 个容器。千条实例首次绑定 18 行。控件、模组列表末行选择浮条、返回顶部和自定义图标测试通过。统计值随窗口变化。
- [安装计划](../src/Avalonia/Backend/Downloads/CatalogInstallPlan.cs)在检查资源和提交每个文件前复用启动流程的版本隔离判定。[回归测试](../tests/Avalonia/Backend/Runtime/CatalogTests.cs)覆盖配置缺失、传输期间以及首个文件发布后变更隔离设置，确认不会写入错误的游戏目录，并保留外部的设置修改。

## A2、A3 窗内交互与预览复核（基于 df4ffa63）

- [悬浮竖栏](../src/Avalonia/Modern/Shell/MainWindow.Rail.cs)从 64 DIP 展开到 168 DIP。普通窗口优先向左使用工作区空间，保留正文和右边缘位置。空间不足时只在窗内消化剩余宽度，最大化或原生 Wayland 下在窗口内展开。[桌面测试](../tests/Avalonia/Windows/UI/Shell.cs)在 Win32 125% 下测得完整左移 130 像素，核对动画反向、贴边、收起还原和游戏启动尺寸。
- [对话层](../src/Avalonia/Modern/Shell/MainWindow.Dialog.cs)承载确认、重命名、描述、收藏夹和模组关系等操作。测试覆盖长内容滚动、Esc、焦点恢复、重复操作和取消。文件夹菜单限制在工作区内，菜单和提示按所在主题取色。独立启动日志和系统文件选择器仍保留。
- [世界预览测试](../tests/Avalonia/Windows/Worlds/WorldPreviewParity.cs)在 1360 × 840、980 × 620 和 810 × 620 下检查界面边界、地图工具和视角、投影分层和光照、方块统计、返回列表及异步清理。工具面板共用当前帧的缩小模糊图，低开销模式仅用主题底色。截图使用测试存档和投影，不能据此推断大型真实存档的帧率或所有材质的显示效果。
- [实例布局](../tests/Avalonia/Windows/UI/WorkspaceLayout.cs)检查 760、810、900、930、960、980、1110、1360 DIP 八档宽度下 14 个页面的主要位置。模组、资源包、光影和投影的资源行高为 44 DIP。另测千项列表筛选、多选和分页，以及资源备注编辑器重复打开、刷新、光标和滚动保留。
- 安装时复核版本目录、版本文件、加载器和隔离设置。回滚仅删除句柄校验通过的已发布文件。Windows 验证不覆盖 Unix 独有的文件替换分支。本轮未实机验收 X11、Wayland、macOS、跨屏缩放或完整游戏流程，A2 和 A3 仍为部分覆盖。

## A2、A3 交互复核（基于 707b8b0c）

| 使用路径 | 对照内容 | 可复跑的检查 |
| --- | --- | --- |
| 主窗口、悬浮栏及下拉层 | 按当前显示器工作区还原窗口，保持右边缘和游戏尺寸。菜单按两个端点换算屏幕坐标 | [跨屏](../tests/Avalonia/Windows/UI/DisplayLayout.cs)、[菜单](../tests/Avalonia/Windows/UI/MenuParity.cs) |
| 磨砂、对话框和工具提示 | 主页、侧栏、窗口操作条、标题、分组、卡片及弹层按当前变换采样。按视觉档位降级，换肤后释放不活跃的图片 | [像素与平移缩放](../tests/Avalonia/Windows/UI/GlassParity.cs)、[模态层](../tests/Avalonia/Windows/UI/MessageDialog.cs)、[图标与换肤](../tests/Avalonia/Windows/UI/WpfSettings.cs) |
| 资源和实例 | 共用渐隐悬停条，动作区不推移标题。实例按列进入，分类和副本开合支持中途反向 | [千项列表](../tests/Avalonia/Windows/UI/Lists.cs)、[副本和焦点](../tests/Avalonia/Windows/Launch/InstanceFolders.cs) |
| 本机 Java 和下载 | 按实际路径识别安装来源及别名，检查更新显示在各自的行内。下载目录作为独立子页，返回保留筛选和滚动位置 | [Java 列表](../tests/Avalonia/Windows/Launch/JavaParity.cs)、[发现与比较](../tests/Avalonia/Backend/Launch/JavaDiscoveryTests.cs) |
| 任务管理 | 进度、步骤、并发及速率由实际任务上报。测试中通过本地 HTTP 替身依次验证等待、取消、失败、重试和单项关闭 | [任务页](../tests/Avalonia/Windows/UI/TaskParity.cs)、[队列](../tests/Avalonia/Backend/Runtime/DesktopJobQueueTests.cs) |
| 投影与材质 | 共享方块状态、模型、贴图规则和光线渲染。独立适配解码、透视相机和统计图标。使用实例 JAR、模组、KubeJS 与启用的 ZIP。无贴图时使用近似色 | [投影材质](../tests/Avalonia/Backend/Worlds/WorldSchematicMaterialTests.cs)、[图标及 ZIP 覆盖](../tests/Avalonia/Windows/Worlds/SchematicTextures.cs)、[分层和动效](../tests/Avalonia/Windows/Worlds/WorldPreviewParity.cs) |
| 沿用 WPF 配置 | Windows 只读白名单、导入确认、取消与持久化，保留预览目录隔离。账号和登录授权不在导入范围内 | [来源](../tests/Avalonia/Backend/Preferences/WpfSettingsSourceTests.cs)、[映射](../tests/Avalonia/Backend/Preferences/WpfSettingsImportTests.cs)、[保存后重读](../tests/Avalonia/Windows/UI/WpfSettings.cs) |

Windows 实测包含 125% 与 150% 两个显示器间的窗口和浮层移动，另测 448 组布局。桌面套件使用隔离资料、临时版本目录和测试 JVM，投影使用合成方块和本地测试贴图。

以上为该次复核的范围。后续 Windows 验证见下表。

## Windows 启动验证与剩余差距

| 路径 | 验证内容 | 仍需验证 |
| --- | --- | --- |
| 系统磨砂 | 在 Windows 11 实窗检查悬浮栏、头像、窗口工具条的原生区域，跨 125% 和 150% 屏幕、最小化、恢复、明暗主题、降级与待机释放。参见 [GlassParity](../tests/Avalonia/Windows/UI/GlassParity.cs) | Windows 10 的 Accent 路径和不同显卡的实际效果 |
| Java | 空本机列表从 Mojang 准备 Java 21 并通过启动流程运行测试 JVM。单独验证 Java 8、17、21、25 的下载和探测，以及 Temurin 17 受管 ZIP 安装、复用和卸载。参见 [AutomaticJavaTests](../tests/Avalonia/Backend/Launch/AutomaticJavaTests.cs) | MSI 只验证选择和取消，未在本机静默安装 |
| 游戏安装与启动 | 以隔离目录和试玩身份验证 1.8.9、25w10a、26.4-snapshot-10、Fabric、Quilt、LiteLoader、Forge、NeoForge、OptiFine 及 Forge 与 OptiFine 组合。验证实际窗口和退出。参见 [LoaderProfileTests](../tests/Avalonia/Backend/Launch/LoaderProfileTests.cs) | 未穷举全部版本、模组、平台和 Java 组合。旧版 Forge 1.7.10 和 1.12.2 拒绝试玩，需要已有游戏授权才能继续 |
| MMC / Prism | 在旧版 Forge 隔离副本上按已发布的 Windows x64、Java 26 环境核验 1,550 个文件并启动到 FML。身份变化、目录替换、未确认命令均有保护 | 该样例同样受试玩限制。未验证正版进入游戏、运行环境变更和组件编辑 |
| 启动交互 | 检查自动选择、依赖确认、原生库准备、取消、异常退出、窗口恢复、分流日志脱敏、后台资源释放。参见 [LaunchDecisions](../tests/Avalonia/Windows/Launch/LaunchDecisions.cs)、[LaunchParityTests](../tests/Avalonia/Backend/Launch/LaunchParityTests.cs) 和 [GameLogBufferTests](../tests/Avalonia/Backend/Runtime/GameLogBufferTests.cs) | 真实 Microsoft 和外置账号登录、加入服务器、长期游戏与直播日志 |

Windows 实测使用独立的预览配置、测试角色和游戏目录，试玩结果不能证明正版登录成功。后台回收按活动策略释放已离开的页面、媒体和预览缓存。新版不再主动清空 Windows 工作集。工作集下降不能等同于私有提交量下降。切回时需要重新加载部分资源。

A2、A3 仍有未核对的页面与边界条件，完整跨平台验收见第四阶段。经典界面暂时保留 WPF，原有稳定入口继续可用。
