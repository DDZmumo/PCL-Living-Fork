# Avalonia 三、四阶段功能映射

[Windows 交接 28 项](../PHASE3-HANDOFF.md) · [同机性能](../PHASE3-PERFORMANCE.md) · [Windows 方案](../../PHASE3-WINDOWS-AVALONIA.md) · [三端方案](../../PHASE4-CROSS-PLATFORM-MODERN.md) · [开发规范](../../CONTRIBUTING.md) · [页面与生命周期](../../src/Avalonia/docs/WORKSPACE-PAGES.md) · [安装与回退](../../src/Avalonia/docs/INSTALL.md)

先在 [Modern/Views](../../src/Avalonia/Modern/Views) 找页面组，再按 [WorkspacePages](../../src/Avalonia/Modern/Shell/WorkspacePages.cs) 找接线。窗口与路由在 [Modern/Shell](../../src/Avalonia/Modern/Shell)，跨页状态在 [Modern/ViewModels](../../src/Avalonia/Modern/ViewModels)。[DesktopRuntime](../../src/Avalonia/Backend/Runtime/DesktopRuntime.cs) 持有业务会话，[DesktopHostServices](../../src/Avalonia/Backend/Runtime/DesktopHostServices.cs) 接收宿主能力。三端共用一个 [App](../../src/Avalonia/Modern/App.axaml.cs)。

原行为从 [WPF Modern](../../src/WPF/Modern/Main/Glass)、[共享页面与应用服务](../../src/Shared/Desktop/Features)和[公共桌面代码](../../src/Shared/Desktop/Main)交叉查找。稳定入口在 [WpfHost](../../src/WPF/Host)，其现代与经典选择仍归 WPF。下表列出代码入口与局部检查。平台实测和未测部分分别见 [Windows 进度](../PHASE3-PROGRESS.md)和[三端矩阵](../../src/Avalonia/docs/PHASE4-PROGRESS.md)。

| 路线 | 原行为 | 当前实现 | 局部检查 |
|---|---|---|---|
| A1、P1 | 启动、选实例、选 Java、进度及恢复 | [Windows](../../src/Avalonia/Windows/Program.cs) · [Linux](../../src/Avalonia/Linux/Program.cs) · [macOS](../../src/Avalonia/MacOS/Program.cs) · [实例服务](../../src/Avalonia/Backend/Instances/Instances.cs) | `SharedRuntimeTests`、`SessionTests` |
| A2 | GlassControls、动态资源、过渡、列表回收 | [通用控件](../../src/Avalonia/Shared/Controls) · [动画](../../src/Avalonia/Shared/Animations) · [工作台控件](../../src/Avalonia/Modern/Views/Common) | [Windows 实窗](../../tests/Avalonia/Windows/UI)中的 Gallery、Lists、InputParity、ToastParity |
| A3 | GlassLauncherView、ShellIntegration、标签与返回 | [主窗口](../../src/Avalonia/Modern/Shell/MainWindow.axaml.cs) · [路由](../../src/Avalonia/Modern/Shell/ShellNavigation.cs) | `ShellTests`、WorkspaceLayout |
| A3、P4、P5 | 设备登录、外置登录、离线角色、皮肤 | [账号页](../../src/Avalonia/Modern/Views/Accounts) · [授权](../../src/Avalonia/Backend/Accounts) · [凭据边界](../microsoft-account-storage.md) · [离线皮肤服务](../../src/Avalonia/Backend/Launch/DesktopSkin.cs) | `DesktopSkinTests`、`ExternalAppearanceTests`、`CredentialTests`、WindowsSessionChecks |
| A3、P2 | 目录身份、克隆、实例修改、自动备份及恢复点 | [实例页](../../src/Avalonia/Modern/Views/Instances) · [实例服务](../../src/Avalonia/Backend/Instances) · [目录绑定](../../src/Core/PCLLF.Core/Source/Application/DirectoryBinding.cs) | `CloneTests`、`AutomaticBackupsTests`、`ManagedInstanceTests` |
| A3、P3 | Java 扫描、补齐与优先级、Quick Play、进程和脚本 | [Java 服务](../../src/Avalonia/Backend/Java) · [启动和会话](../../src/Avalonia/Backend/Launch) · [OptiFabric 复现](../../src/Avalonia/docs/OPTIFABRIC.md) · [平台规则](../../src/Avalonia/Platform/System/DesktopTarget.cs) | `AutomaticJavaTests`、`LaunchParityTests`、`LaunchScriptExportTests` |
| A3、P5 | 双平台资源检索、收藏、加载器、模组与依赖检查 | [下载页](../../src/Avalonia/Modern/Views/Downloads) · [文件源与平台](../../src/Avalonia/Backend/Downloads) · [模组](../../src/Avalonia/Modern/Views/Mods) · [文件](../../src/Avalonia/Modern/Views/Resources) · [队列](../../src/Avalonia/Backend/Tasks) | `CatalogProviderTests`、`DownloadSourceTests`、`LoaderProfileTests`、`ModRelationsTests`、`DesktopJobQueueTests` |
| A3、P5 | 整合包安装更新、MMC 组件编辑与回退、导出 | [导入](../../src/Avalonia/Backend/Instances/ManagedInstances.Import.cs) · [更新](../../src/Avalonia/Backend/Modpacks) · [导出](../../src/Avalonia/Modern/Views/Export) · [随包启动器](../../src/Avalonia/docs/BUNDLES.md) | `ManagedInstanceChangeTests`、`ExportHostedTests` |
| A3、P5 | 联机与 LivingAgent | [联机](../../src/Avalonia/Backend/Multiplayer) · [Living](../../src/Avalonia/Modern/Views/Living) · [Agent 交互](../../src/Avalonia/Backend/Living) · [Agent 设计图](AGENT_DESIGN_MAP.md) | `DesktopMultiplayerTests`、`AgentMcpTests` |
| A3 | 设置、帮助、游戏日志、故障诊断与导出 | [设置](../../src/Avalonia/Modern/Views/Settings) · [帮助](../../src/Avalonia/Modern/Views/About) · [日志](../../src/Avalonia/Backend/Logs) · [异常分析](../../src/Avalonia/Backend/Logs/GameCrashReview.cs) · [工具](../../src/Avalonia/Modern/Views/Tools) | `InformationTests`、`GameLogBufferTests` |
| A4 | 内置、本地与联网主页、历史标签和动作 | [白名单与快照](../../src/Avalonia/Backend/Home) · [渲染与交互](../../src/Avalonia/Modern/Views/Home) · [兼容表](../../src/Avalonia/docs/CUSTOM-HOME.md) | `CustomHomeTests`、`OnlineHomeTests`、[实窗恢复](../../tests/Avalonia/Windows/UI/CustomHome.cs) |
| A5、P6 | 玻璃、背景、音乐、视频、频谱 | [壁纸](../../src/Avalonia/Modern/Graphics/Wallpaper) · [播放队列](../../src/Avalonia/Backend/Media) · [视频](../../src/Avalonia/Platform/Media) · [Windows 合成](../../src/Avalonia/Windows/Composition) | `MediaTests`、`QueuedAudioTests`、`FfmpegWallpaperTests` |
| A5、P6 | 世界、投影、种子、相机、2D 与 3D | [地图视口](../../src/Avalonia/Modern/Views/Worlds) · [投影](../../src/Avalonia/Modern/Views/Schematics) · [共享会话](../../src/Avalonia/Backend/Worlds) · [Windows 加速](../../src/Avalonia/Windows/Graphics) | `WorldPreviewTests`、WorldPreviewParity |
| A6、P4 | 唯一入口、恢复窗口、协议与文件转发、托盘、菜单、通知 | [DesktopSession](../../src/Avalonia/Backend/Runtime/DesktopSession.cs) · [窗口行为](../../src/Avalonia/Modern/Shell/MainWindow.Session.cs) · [平台契约](../../src/Avalonia/Platform/Contracts) | `DesktopSessionTests`、`DesktopNotificationTests`、[跨进程语言重启](../../tests/Avalonia/Windows/Integration/RestartHandoff.cs) |
| A7、P2 | WPF 与 SwiftUI 旧设置、目录与回退 | [存储布局](../../src/Avalonia/Platform/System/DesktopLayout.cs) · [WPF 导入](../../src/Avalonia/Backend/Settings/WorkspaceData.Wpf.cs) · [Mac 导入](../../src/Avalonia/docs/MAC-MIGRATION.md) · [实验版 32 组复核](../../src/Avalonia/docs/MAC-PARITY.md) | `MacSettingsImportTests`、[WPF 设置](../../tests/Avalonia/Windows/UI/WpfSettings.cs) |
| A7、P5、P7 | 识别升级渠道、独立包、校验、安装与回退 | [更新](../../src/Avalonia/Backend/Downloads/PreviewUpdates.cs) · [打包](../../src/Avalonia/package.py) · [安装器](../../src/Avalonia/install.py) | `PreviewUpdatesTests`、[安装异常](../../tests/Avalonia/Scripts/test_install.py) |
| P8 | 三端验证与已知差异 | [CI](../../.github/workflows/avalonia.yml) · [原生包启动](../../tests/Avalonia/Scripts/check_package.py) · [历史桌面样例](../../tests/Avalonia/Scripts/Linux) | 在目标架构独立安装、打开、唤起、正常退出和卸载 |

## 按改动选验证范围

普通页面或业务改动先选表内相应测试，涉及窗口生命周期时再跑窗口或对应桌面用例。新增项目、移动目录、改打包和原生库时再查依赖与发布产物。命令在仓库根目录执行。

```bash
dotnet test tests/Avalonia/Backend -c Release --filter "FullyQualifiedName~CustomHomeTests|FullyQualifiedName~OnlineHomeTests"
python3 scripts/Check-AvaloniaLayout.py
python3 scripts/Check-Documentation.py
```

详见[构建与手工验证](../../src/Avalonia/README.md)。性能对照沿用[启动记录](LAUNCH_PERFORMANCE_DESIGN_MAP.md)与[渲染记录](UI_RENDERING_DESIGN_MAP.md)。[旧 D3D 路线](UI_D3D_MIGRATION_MAP.md)和[世界设计图](WORLD_PREVIEW_DESIGN_MAP.md)中的 WPF 视图依赖仅供对照。
