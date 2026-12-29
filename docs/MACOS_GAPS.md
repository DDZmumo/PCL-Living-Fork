# Windows 新版到 macOS 的迁移复核

对照 main 分支 c2802991 的现代工作台。经典界面和 Liquid Glass 不在交付范围。Windows 旧工程的对照链接指向移除前的固定提交。Mac 的原生视图、AppKit 事件处理以及共享业务代码均可独立构建。

首轮将问题归并为 32 组。实现时先处理环境还原点、世界备份和数据恢复，再改动组件、整合包与启动流程，随后推进资源和工具。原审查编号用于查找对应功能，不代表相互独立的完成百分比。

详细测试入口、真实服务与模拟验证的区别见 [Mac 功能与验收说明](../macOS/PARITY.md)。Windows 一侧按仓库源码核查，未在这里运行 Windows 应用。

## 实例、账号与联机

| 原编号与功能 | Windows 对照 | Mac 入口 | 实现 |
| --- | --- | --- |
| 1. 已有实例改组件 | [GlassInstanceWorkspace.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassInstanceWorkspace.cs#L102) | [实例管理 → 修改组件](../macOS/PCLLF.SwiftUI.Core/InstanceComponents.swift) | [C#](../macOS/Core/Components.cs) · [回归](../macOS/InstallChecks/ComponentChecks.cs) |
| 2. 整合包更新与导出 | [PageInstancePackUpdate.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageInstance/PageInstancePackUpdate.xaml#L27) | [实例管理 → 整合包更新、导出](../macOS/PCLLF.SwiftUI.Core/InstancePackUpdate.swift) | [C#](../macOS/Core/PackUpdate.cs) · [回归](../macOS/InstallChecks/PackageUpdateChecks.cs) |
| 3. 实例环境还原点 | [PageInstanceRestorePoints.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageInstance/PageInstanceRestorePoints.xaml#L18) | [实例管理 → 还原点](../macOS/PCLLF.SwiftUI.Core/InstanceHistory.swift) | [C#](../macOS/Core/EnvironmentPoints.cs) · [回归](../macOS/Tests/ProtectionChecks.swift) |
| 4. 跨启动器整合包 | [ModpackInstallEngine.cs](../PCLCS/Minecraft/ModpackInstallEngine.cs#L70) | [下载 → 整合包 → 从文件安装](../macOS/PCLLF.SwiftUI.Core/ModpackContent.swift) | [C#](../macOS/Core/PackageFormats.cs) · [回归](../macOS/InstallChecks/PackageFormatChecks.cs) |
| 5. 存档自动备份 | [GlassWorldBackupControls.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassWorldBackupControls.cs#L34) | [实例管理 → 存档、设置 → 备份与还原](../macOS/PCLLF.SwiftUI.Core/WorldBackups.swift) | [C#](../macOS/Core/InstanceProtection.cs) · [回归](../macOS/Tests/ProtectionChecks.swift) |
| 6. 崩溃原因分析 | [ModCrash.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Modules/Minecraft/ModCrash.cs#L35) | [更多 → 日志，或异常退出提示](../macOS/PCLLF.SwiftUI.Core/RunReportCards.swift) | [C#](../macOS/Core/CrashAnalysis.cs) · [回归](../macOS/Tests/RunReportTests.swift) |
| 7. 登录与皮肤站 | [GlassSkinSites.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassSkinSites.cs#L227) | [游戏账号 → 外置登录](../macOS/PCLLF.SwiftUI.Core/ExternalLoginCard.swift) | [C#](../macOS/Core/ExternalAccount.cs) · [回归](../macOS/Tests/ExternalAccountTests.cs) |
| 8. 游戏内皮肤与披风 | [GlassSkinLibrary.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassSkinLibrary.cs#L600) | [游戏账号 → 皮肤库与外观](../macOS/PCLLF.SwiftUI.Core/SkinLibrary.swift) | [C#](../macOS/Core/AccountAppearance.cs) · [回归](../macOS/Tests/ExternalAccountChecks.swift) |
| 9. 陶瓦联机 | [GlassTerracottaPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassTerracottaPage.cs#L264) | [联机 → 创建、加入与组件管理](../macOS/PCLLF.SwiftUI.Core/Lobby.swift) | [C#](../macOS/Core/TerracottaSession.cs) · [回归](../macOS/InstallChecks/TerracottaChecks.cs) |
| 10. 启动器更新 | [GlassLauncherUpdatePage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassLauncherUpdatePage.cs#L185) | [设置 → 更新](../macOS/PCLLF.SwiftUI.Core/LauncherUpdatePage.swift) | [C#](../macOS/Core/LauncherUpdate.cs) · [回归](../macOS/Tests/ApplicationUpdateChecks.swift) |

## 启动与运行环境

| 原编号与功能 | Windows 对照 | Mac 入口 | 实现 |
| --- | --- | --- |
| 11. 启动参数与实例覆盖 | [GlassLaunchOptionsPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassLaunchOptionsPage.cs#L264) | [设置 → 启动选项、实例管理 → 设置](../macOS/PCLLF.SwiftUI.Core/LaunchEditor.swift) | [C#](../macOS/Core/LaunchOptions.cs) · [回归](../macOS/InstallChecks/AdvancedLaunchChecks.cs) |
| 12. 窗口与版本隔离 | [GlassLaunchOptionsPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassLaunchOptionsPage.cs#L194) | [设置 → 启动选项、实例管理 → 设置](../macOS/PCLLF.SwiftUI.Core/GameDirectories.swift) | [C#](../macOS/Core/Launch.cs) · [回归](../macOS/InstallChecks/VersionOptionsChecks.cs) |
| 13. Java 管理 | [GlassJavaRuntimePages.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassJavaRuntimePages.cs#L326) | [设置 → Java](../macOS/PCLLF.SwiftUI.Core/JavaDownloads.swift) | [C#](../macOS/Core/JavaPackages.cs) · [回归](../macOS/InstallChecks/JavaManagerChecks.cs) |
| 14. 全局个人游戏设置 | [PageSetupPersonal.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageSetup/PageSetupPersonal.xaml#L37) | [设置 → 游戏设置同步、实例管理 → 基础设置同步](../macOS/PCLLF.SwiftUI.Core/PersonalOptionsEditor.swift) | [C#](../macOS/Core/PersonalOptions.cs) · [回归](../macOS/InstallChecks/PersonalOptionsChecks.cs) |
| 15. 实例概览操作 | [PageInstanceOverall.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageInstance/PageInstanceOverall.xaml#L57) | [实例管理 → 概览](../macOS/PCLLF.SwiftUI.Core/InstanceOverview.swift) | [C#](../macOS/Core/RelocateInstance.cs) · [回归](../macOS/InstallChecks/VersionRelocationChecks.cs) |

## 下载与资源管理

| 原编号与功能 | Windows 对照 | Mac 入口 | 实现 |
| --- | --- | --- |
| 16. 旧版游戏和加载器 | [PageDownloadInstall.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageDownload/PageDownloadInstall.cs#L134) | [下载 → 原版游戏 → 版本及可选组件](../macOS/PCLLF.SwiftUI.Core/OptiFabricCard.swift) | [C#](../macOS/Core/LegacyProfiles.cs) · [回归](../macOS/InstallChecks/LegacyChecks.cs) |
| 17. 组件独立下载 | [MinecraftInstallMenuController.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/PCLLF.WPF.Core/Downloads/MinecraftInstallMenuController.cs#L62) | [安装卡片 → 另存与更新日志](../macOS/PCLLF.SwiftUI.Core/ComponentDownloadActions.swift) | [C#](../macOS/Core/ComponentDownloads.cs) · [回归](../macOS/InstallChecks/ForgeChecks.cs) |
| 18. 镜像、下载源和限速 | [PageSetupSystem.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageSetup/PageSetupSystem.xaml#L13) | [设置 → 下载与资源](../macOS/PCLLF.SwiftUI.Core/TransferSettings.swift) | [C#](../macOS/Core/TransferPolicy.cs) · [回归](../macOS/InstallChecks/TransferPolicyChecks.cs) |
| 19. 资源跨平台搜索 | [GlassResourceBrowserPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassResourceBrowserPage.cs#L535) | [下载 → 社区资源 → 全部平台](../macOS/PCLLF.SwiftUI.Core/DownloadResources.swift) | [C#](../macOS/Core/ResourceDiscovery.cs) · [回归](../macOS/Tests/CurseChecks/CombinedSearch.cs) |
| 20. 资源详情与关系图 | [GlassResourceDetailPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassResourceDetailPage.cs#L71) | [资源详情 → 模组星图](../macOS/PCLLF.SwiftUI.Core/ResourceStars.swift) | [C#](../macOS/Core/ResourceStars.cs) · [回归](../macOS/Tests/CurseChecks/ModStars.cs) |
| 21. 安装前审阅 | [GlassModDownloadCheckView.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassModDownloadCheckView.cs#L273) | [资源版本 → 检查并安装](../macOS/PCLLF.SwiftUI.Core/ResourceInstallReview.swift) | [C#](../macOS/Core/ResourceReview.cs) · [回归](../macOS/Tests/DependencyChecks/ResourceReview.cs) |
| 22. 收藏批量安装与分享 | [GlassResourceBrowserPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassResourceBrowserPage.cs#L799) | [收藏 → 导入分享码、导出、批量安装](../macOS/PCLLF.SwiftUI.Core/FavoriteSharing.swift) | [C#](../macOS/Core/ArchiveReview.cs) · [回归](../macOS/Tests/ResourcePageTests.swift) |
| 23. 模组筛选与依赖图 | [ModDependencyGraphRenderer.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/PCLLF.WPF.Core/ModDependencies/ModDependencyGraphRenderer.cs#L43) | [实例管理 → 模组 → 更新依赖索引、行菜单](../macOS/PCLLF.SwiftUI.Core/ModNetwork.swift) | [C#](../macOS/Core/DependencyGraph.cs) · [回归](../macOS/Tests/DependencyTests.swift) |
| 24. 文件及截图操作 | [ResourcePageController.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/PCLLF.WPF.Core/Resources/ResourcePageController.cs#L285) | [本地资源和截图的行菜单与快捷键](../macOS/PCLLF.SwiftUI.Core/ResourceInteraction.swift) | [C#](../macOS/Core/ResourceActions.cs) · [回归](../macOS/InstallChecks/ResourceOperationChecks.cs) |

## 地图、主页与工具

| 原编号与功能 | Windows 对照 | Mac 入口 | 实现 |
| --- | --- | --- |
| 25. 种子与世界探索器 | [GlassWorldExplorerPage.Tools.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassWorldExplorerPage.Tools.cs#L295) | [更多 → 种子探索器、存档 → 地图](../macOS/PCLLF.SwiftUI.Core/WorldExplorer.swift) | [C#](../macOS/Core/WorldPreview.cs) · [回归](../macOS/Tests/WorldPreviewChecks.swift) |
| 26. 投影预览 | [GlassSchematicPreview.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassSchematicPreview.cs#L190) | [更多 → 投影管理、实例管理 → 投影/原理图](../macOS/PCLLF.SwiftUI.Core/SchematicMetalView.swift) | [C#](../macOS/Core/ViewportScenes.cs) · [回归](../macOS/Tests/SchematicChecks.swift) |
| 27. 启动主页和首次引导 | [LauncherHomepage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Application/LauncherHomepage.cs#L52) | [首次启动，设置 → 个性化 → 启动主页](../macOS/PCLLF.SwiftUI.Core/FirstRun.swift) | [C#](../macOS/Core/ContentPages.cs) · [回归](../macOS/Tests/HomeGuideChecks.swift) |
| 28. LivingAgent | [GlassHomePage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassHomePage.cs#L125) | [更多 → LivingAgent、主页与诊断入口](../macOS/PCLLF.SwiftUI.Core/AssistantViews.swift) | [C#](../macOS/Assistant/LivingAgent.cs) · [回归](../macOS/Tests/AssistantChecks.swift) |
| 29. 语言与实验功能 | [GlassSettingsSidebar.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassSettingsSidebar.cs#L25) | [设置 → 语言、实验功能](../macOS/PCLLF.SwiftUI.Core/LanguageSettings.swift) | [C#](../macOS/Core/ContentPages.cs) · [回归](../macOS/Tests/LanguageChecks.swift) |
| 30. 外观与音频 | [GlassPersonalizationPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassPersonalizationPage.cs#L51) | [设置 → 个性化](../macOS/PCLLF.SwiftUI.Core/PersonalizationControls.swift) | [AVFoundation](../macOS/PCLLF.SwiftUI.Core/BackgroundMusicPlayer.swift) · [回归](../macOS/Tests/PersonalizationChecks.swift) |
| 31. 帮助内容 | [GlassHelpPage.cs](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassHelpPage.cs#L107) | [更多 → 帮助](../macOS/PCLLF.SwiftUI.Core/GuideContent.swift) | [C#](../macOS/Core/ContentPages.cs) · [回归](../macOS/Tests/HomeGuideChecks.swift) |
| 32. 系统设置与工具箱 | [PageOtherTest.xaml](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Pages/PageOther/PageOtherTest.xaml#L16) | [设置 → 通用、更多 → 工具百宝箱](../macOS/PCLLF.SwiftUI.Core/SettingsBackup.swift) | [C#](../macOS/Core/GameCleanup.cs) · [回归](../macOS/Tests/PreferenceChecks.swift) |

## 复核时修订的判断

- Windows 新工作台启动时没有预设图片。UiGlassWallpaperPath 默认空，桌面背景由系统磨砂处理。经典版的两张昼夜插画已从 Mac 工作台和交付资源中移除。见 [GlassShellIntegration](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassShellIntegration.cs#L886) 和 [GlassTheme](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/modern/Main/Glass/GlassTheme.cs#L43)。
- Windows 设置页的文件导入导出在本次基线上只有开发中提示。Mac 可导出一组明确允许迁移的设置，导入前逐项列出变化并备份，排除本机凭据、启动命令和个人路径。
- 公告目前只保存显示偏好。Mac 工具箱按进程回收可释放的内存，不能保证回收特定数量。
- 采用原生的 SwiftUI 和 AppKit 后，磨砂、滚动、键盘焦点、文件选择、标题切换和最小化受系统与辅助功能影响。没有用源文件数量或静态截图推定逐像素一致。
- [原生控件对照](../macOS/CONTROLS.md) 记录控件行为。[模块关系](ARCHITECTURE.md) 记录共享代码、独立进程与平台边界。
