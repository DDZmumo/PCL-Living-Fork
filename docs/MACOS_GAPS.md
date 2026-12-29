# Windows 现代版仍有、Mac 尚未完整提供的功能

对照本仓库 `Windows/modern/Main` 的现代工作台与 `macOS` 下的 SwiftUI 页面、调用命令和 C# 实现。基线为 `fd53be9b` 加上本次选择条和批量导出修正。未在 Windows 上重新运行。条件入口会随实例类型、账号权限、功能隐藏和整合包策略而变化。

按用户操作归并为 32 组，8 组核心流程未接入，24 组已有部分能力。组数不代表完成比例。已排除主动取消的经典界面、液态玻璃和只与 Windows 系统 API 有关的实现细节。每行两端的链接给出比对入口，可能还涉及其他文件。

优先建议先处理实例还原点及世界自动备份，再做现有实例的组件修改和整合包升级。已有世界备份不能回退一次包含模组、加载器和配置的整包替换。

## 实例、账号和联机

| 功能 | Mac 状态 | 具体差异 | Windows 入口 | Mac 对照 |
| --- | --- | --- | --- | --- |
| 1. 已有实例改组件 | 未接入 | 已安装的原版实例不能直接增删或更换加载器。新建和修复已有入口。 | [GlassInstanceWorkspace.cs L102](../Windows/modern/Main/Glass/GlassInstanceWorkspace.cs#L102) | [Navigation.swift L60](../macOS/PCLLF.SwiftUI.Core/Navigation.swift#L60) |
| 2. 整合包更新与导出 | 未接入 | 缺本地或在线整包升级、差异预览、更新前留档、回退和整包导出。选择条导出只处理资源文件。 | [PageInstancePackUpdate.xaml L27](../Windows/modern/Main/Pages/PageInstance/PageInstancePackUpdate.xaml#L27) | [Host.cs L34](../macOS/Core/Host.cs#L34) |
| 3. 实例环境还原点 | 未接入 | 缺手动与自动环境快照、保留策略、还原及撤回。世界备份不包含整套实例环境。 | [PageInstanceRestorePoints.xaml L18](../Windows/modern/Main/Pages/PageInstance/PageInstanceRestorePoints.xaml#L18) | [Library.cs L32](../macOS/Core/Library.cs#L32) |
| 4. 跨启动器整合包 | 部分 | 能装 Modrinth 和 CurseForge 格式。尚缺 MMC、Prism、HMCL、MCBBS 等包的通用识别、导入和 MMC 组件编辑。 | [ModpackInstallEngine.cs L70](../PCLCS/Minecraft/ModpackInstallEngine.cs#L70) | [Modpack.cs L206](../macOS/Core/Modpack.cs#L206) |
| 5. 存档自动备份 | 部分 | 已有手动、批量备份和恢复为新世界。缺正常退出或升级前自动备份、保留份数、原位恢复和备份管理。 | [GlassWorldBackupControls.cs L34](../Windows/modern/Main/Glass/GlassWorldBackupControls.cs#L34) | [Library.cs L32](../macOS/Core/Library.cs#L32) |
| 6. 崩溃原因分析 | 部分 | 已有游戏日志、退出状态、报告定位和导出。尚未接入主线原因判定、修复建议和还原点联动。 | [ModCrash.cs L35](../Windows/modern/Main/Modules/Minecraft/ModCrash.cs#L35) | [RunReportCards.swift L32](../macOS/PCLLF.SwiftUI.Core/RunReportCards.swift#L32) |
| 7. 登录与皮肤站 | 部分 | 微软登录、离线角色和 UUID 已有。外置站点只能维护地址，不能完成 Yggdrasil 登录、切换角色和启动。 | [GlassSkinSites.cs L227](../Windows/modern/Main/Glass/GlassSkinSites.cs#L227) | [InstanceLogin.swift L22](../macOS/PCLLF.SwiftUI.Core/InstanceLogin.swift#L22) |
| 8. 游戏内皮肤与披风 | 部分 | 已支持本地素材库和改名。缺正版皮肤上传、账号披风列表与切换、从账号导入，以及离线皮肤随游戏生效。 | [GlassSkinLibrary.cs L600](../Windows/modern/Main/Glass/GlassSkinLibrary.cs#L600) | [SkinLibrary.swift L284](../macOS/PCLLF.SwiftUI.Core/SkinLibrary.swift#L284) |
| 9. 陶瓦联机 | 未接入 | 不能创建或加入 U/ 房间、管理成员、安装或修复陶瓦组件。可用地址簿、局域网引导、网络诊断和 Quick Play。 | [GlassTerracottaPage.cs L264](../Windows/modern/Main/Glass/GlassTerracottaPage.cs#L264) | [Lobby.swift L228](../macOS/PCLLF.SwiftUI.Core/Lobby.swift#L228) |
| 10. 启动器更新 | 未接入 | 缺应用内检查、版本通道、选源、下载和安装更新。关于页有发布记录外链。 | [GlassLauncherUpdatePage.cs L185](../Windows/modern/Main/Glass/GlassLauncherUpdatePage.cs#L185) | [ToolsAbout.swift L43](../macOS/PCLLF.SwiftUI.Core/ToolsAbout.swift#L43) |

## 启动与环境

| 功能 | Mac 状态 | 具体差异 | Windows 入口 | Mac 对照 |
| --- | --- | --- | --- | --- |
| 11. 启动参数与实例覆盖 | 部分 | 缺 JVM 与游戏参数编辑、GC 选择、启动前命令、游戏窗口标题、自定义信息和实例自动进入服务器。Mac 启动器只接受已知的 JVM 模板。 | [GlassLaunchOptionsPage.cs L264](../Windows/modern/Main/Glass/GlassLaunchOptionsPage.cs#L264) | [Launch.cs L29](../macOS/Core/Launch.cs#L29) |
| 12. 窗口与版本隔离 | 部分 | 固定隔离所有版本，不能按实例切换。启动器可见性和游戏窗口模式未覆盖 Windows 的全部选项。 | [GlassLaunchOptionsPage.cs L194](../Windows/modern/Main/Glass/GlassLaunchOptionsPage.cs#L194) | [SettingsLaunch.swift L132](../macOS/PCLLF.SwiftUI.Core/SettingsLaunch.swift#L132) |
| 13. Java 管理 | 部分 | 有本机扫描、导入、供应商分组、指定路径和 Mojang 运行时下载。缺优先级排序、移除或卸载，以及多发行版、架构和 JRE/JDK 筛选下载。 | [GlassJavaRuntimePages.cs L326](../Windows/modern/Main/Glass/GlassJavaRuntimePages.cs#L326) | [SettingsJava.swift L198](../macOS/PCLLF.SwiftUI.Core/SettingsJava.swift#L198) |
| 14. 全局个人游戏设置 | 部分 | 只能比较两个实例并选择性复制。缺持久全局模板、版本继承与排除、双向回写、冲突处理和按键方案对照。 | [PageSetupPersonal.xaml L37](../Windows/modern/Main/Pages/PageSetup/PageSetupPersonal.xaml#L37) | [LocalSync.swift L106](../macOS/PCLLF.SwiftUI.Core/LocalSync.swift#L106) |
| 15. 实例概览操作 | 部分 | 有描述、预设图标、克隆、修复、删除。缺实例文件夹改名、自定义图片图标和导出可独立启动的脚本。 | [PageInstanceOverall.xaml L57](../Windows/modern/Main/Pages/PageInstance/PageInstanceOverall.xaml#L57) | [InstanceOverview.swift L122](../macOS/PCLLF.SwiftUI.Core/InstanceOverview.swift#L122) |

## 下载与资源管理

| 功能 | Mac 状态 | 具体差异 | Windows 入口 | Mac 对照 |
| --- | --- | --- | --- | --- |
| 16. 旧版游戏和加载器 | 部分 | 自动安装面向有 Apple Silicon 原生库的版本，主要从 1.19 开始。缺 LiteLoader、OptiFabric，不能直接在 Fabric 上勾选 OptiFine。 | [PageDownloadInstall.cs L134](../Windows/modern/Main/Pages/PageDownload/PageDownloadInstall.cs#L134) | [OptiFineCard.swift L29](../macOS/PCLLF.SwiftUI.Core/OptiFineCard.swift#L29) |
| 17. 组件独立下载 | 部分 | 原版客户端另存、服务端和版本 Wiki 已有。缺安装卡片里的 Forge、NeoForge、OptiFine 单独另存与对应组件日志。 | [MinecraftInstallMenuController.cs L62](../Windows/PCLLF.WPF.Core/Downloads/MinecraftInstallMenuController.cs#L62) | [Downloads.swift L320](../macOS/PCLLF.SwiftUI.Core/Downloads.swift#L320) |
| 18. 镜像、下载源和限速 | 部分 | 可以设置并行任务数。缺游戏文件源和版本清单源选择、慢速自动切换镜像、每个任务的下载线程和带宽上限。 | [PageSetupSystem.xaml L13](../Windows/modern/Main/Pages/PageSetup/PageSetupSystem.xaml#L13) | [Settings.swift L129](../macOS/PCLLF.SwiftUI.Core/Settings.swift#L129) |
| 19. 资源跨平台搜索 | 部分 | 普通搜索在两个平台中选择一个，缺同时搜索、合并与去重，以及未核实兼容性的显式提示。 | [GlassResourceBrowserPage.cs L535](../Windows/modern/Main/Glass/GlassResourceBrowserPage.cs#L535) | [DownloadResources.swift L626](../macOS/PCLLF.SwiftUI.Core/DownloadResources.swift#L626) |
| 20. 资源详情与关系图 | 部分 | 已支持版本日志和校验值。缺模组星图、MC 百科直达和同项目的模组与数据包类型切换。 | [GlassResourceDetailPage.cs L71](../Windows/modern/Main/Glass/GlassResourceDetailPage.cs#L71) | [DownloadDetail.swift L74](../macOS/PCLLF.SwiftUI.Core/DownloadDetail.swift#L74) |
| 21. 安装前审阅 | 部分 | 已能补全必需前置、检查冲突。缺两阶段预检界面，无法逐项审阅已安装、待补和冲突列表并保留处理偏好。 | [GlassModDownloadCheckView.cs L273](../Windows/modern/Main/Glass/GlassModDownloadCheckView.cs#L273) | [DownloadDetail.swift L306](../macOS/PCLLF.SwiftUI.Core/DownloadDetail.swift#L306) |
| 22. 收藏批量安装与分享 | 部分 | 最新选择条可全选本页、跨页勾选、加减收藏夹、导出所选分享码和取消收藏。缺导入分享码、整夹导出与按目标实例批量预检下载。 | [GlassResourceBrowserPage.cs L799](../Windows/modern/Main/Glass/GlassResourceBrowserPage.cs#L799) | [DownloadResources.swift L484](../macOS/PCLLF.SwiftUI.Core/DownloadResources.swift#L484) |
| 23. 模组筛选与依赖图 | 部分 | 有前置和反向依赖的文本列表、锁定与更新。缺重复模组筛选、交互图和冲突节点、替代前置的可视化。 | [ModDependencyGraphRenderer.cs L43](../Windows/PCLLF.WPF.Core/ModDependencies/ModDependencyGraphRenderer.cs#L43) | [ResourceRows.swift L248](../macOS/PCLLF.SwiftUI.Core/ResourceRows.swift#L248) |
| 24. 文件及截图操作 | 部分 | 批量导出、启停、废纸篓和快速查看已接。缺资源单项改名、另存时改名、进入投影子目录及完整的鼠标与快捷键多选。 | [ResourcePageController.cs L285](../Windows/PCLLF.WPF.Core/Resources/ResourcePageController.cs#L285) | [ResourceRows.swift L172](../macOS/PCLLF.SwiftUI.Core/ResourceRows.swift#L172) |

## 地图、主页与工具

| 功能 | Mac 状态 | 具体差异 | Windows 入口 | Mac 对照 |
| --- | --- | --- | --- | --- |
| 25. 种子与世界探索器 | 部分 | 已有本地世界、模式、坐标与种子详情。缺输入种子预览、二维和三维地图、维度、群系或结构查询、史莱姆区块、标记与坐标截图。 | [GlassWorldExplorerPage.Tools.cs L295](../Windows/modern/Main/Glass/GlassWorldExplorerPage.Tools.cs#L295) | [MoreResources.swift L97](../macOS/PCLLF.SwiftUI.Core/MoreResources.swift#L97) |
| 26. 投影预览 | 部分 | 有真实方块坐标、四向旋转、俯视和材料计数。缺客户端与模组纹理、自由视角、平移、缩放、飞行、光照和按高度切层。 | [GlassSchematicPreview.cs L190](../Windows/modern/Main/Glass/GlassSchematicPreview.cs#L190) | [SchematicPreview.swift L65](../macOS/PCLLF.SwiftUI.Core/SchematicPreview.swift#L65) |
| 27. 启动主页和首次引导 | 未接入 | 缺主页预设、本地与在线自定义内容、主页内嵌日志和串联登录、下载、安装的首次向导。Mac 有独立日志窗和首次下载入口。 | [LauncherHomepage.cs L52](../Windows/modern/Main/Application/LauncherHomepage.cs#L52) | [WorkbenchView.swift L285](../macOS/PCLLF.SwiftUI.Core/WorkbenchView.swift#L285) |
| 28. LivingAgent | 未接入 | 没有聊天、会话历史、助手设置、操作撤销及助手诊断入口。 | [GlassHomePage.cs L125](../Windows/modern/Main/Glass/GlassHomePage.cs#L125) | [Navigation.swift L81](../macOS/PCLLF.SwiftUI.Core/Navigation.swift#L81) |
| 29. 语言与实验功能 | 未接入 | 没有工作台语言切换和独立实验页。SwiftUI 已有性能档位，未覆盖主线全部实验设置。 | [GlassSettingsSidebar.cs L25](../Windows/modern/Main/Glass/GlassSettingsSidebar.cs#L25) | [Navigation.swift L73](../macOS/PCLLF.SwiftUI.Core/Navigation.swift#L73) |
| 30. 外观与音频 | 部分 | 有图片、静音视频壁纸、色相与显隐。缺背景音乐、频谱、随游戏启停策略、壁纸自动染色及更细的背景定位。 | [GlassPersonalizationPage.cs L51](../Windows/modern/Main/Glass/GlassPersonalizationPage.cs#L51) | [Settings.swift L39](../macOS/PCLLF.SwiftUI.Core/Settings.swift#L39) |
| 31. 帮助内容 | 部分 | 有内置指南和本地只读 XML 卡片。缺完整帮助目录、分类、相似搜索、热刷新和事件体系，不能直接运行 Windows XAML 页面。 | [GlassHelpPage.cs L107](../Windows/modern/Main/Glass/GlassHelpPage.cs#L107) | [AuthoredHelp.swift L41](../macOS/PCLLF.SwiftUI.Core/AuthoredHelp.swift#L41) |
| 32. 系统设置与工具箱 | 部分 | 缺设置批量导入导出、缓存管理等选项。内存工具只显示读数，清理跳转访达，自定义文件下载交给浏览器。 | [PageOtherTest.xaml L16](../Windows/modern/Main/Pages/PageOther/PageOtherTest.xaml#L16) | [Toolbox.swift L65](../macOS/PCLLF.SwiftUI.Core/Toolbox.swift#L65) |

## 不计为 Windows 独占的项目

- Mac 版已有原版安装与启动、Microsoft 设备登录、并行任务、必需依赖补全、更新锁和备份、资源版本日志、游戏日志导出、实例克隆、手动存档备份、按键管理、静音视频壁纸和主题选色。
- CurseForge 需要独立的 API Key，当前缺少真实凭据。OptiFine 已有兼容性筛选及安装流程，尚未运行真实安装器。两者列为验证不足，不能据此认定没有实现。
- Windows 的 DWM、Direct3D、注册表、DPAPI、进程优先级和显卡偏好等实现需要逐项判断平台替代方案。Mac 已有 AppKit 窗口和磨砂、钥匙串、访达、废纸篓、Quick Look、AVFoundation 和 Apple Silicon Java 适配。
- [控件逐项对照](../macOS/CONTROLS.md) 记录布局与交互差异。[页面对照](../macOS/PARITY.md) 说明功能范围。控件映射和自动测试通过都不能证明所有 Windows 功能已可用。
