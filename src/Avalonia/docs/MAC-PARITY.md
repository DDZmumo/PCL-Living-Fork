# 第四阶段 · SwiftUI 实验版 32 组功能复核

按[固定快照 58ee3737 的编号](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/docs/MACOS_GAPS.md)核对 [PARITY](https://github.com/DDZmumo/PCL-Living-Fork/blob/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/PARITY.md)、C# 服务和现有 Avalonia 入口。复核对象是行为、文件和权限。现代版直接复用主线 Core，未引入 SwiftUI、实验版子进程、旧更新器或第二份会话管理。实验版设置只在[明确导入](MAC-MIGRATION.md)后生效。

表中 32 组均可定位到代码。最后一列列出可选择的回归入口和限制。测试名用于筛选，具体在目标系统执行过的项目另见[三端矩阵](PHASE4-PROGRESS.md)。macOS CI 运行的是 Apple Silicon 本地测试包，不能据此推断所有界面均通过人工验收。

| 原编号和场景 | 当前入口与行为 | 局部检查及保留差异 |
|---|---|---|
| 1. 已有实例改组件 | [普通实例](../Modern/Views/Instances/InstancePages.Modify.cs)列出变更并安装为新实例。[托管实例](../Backend/Instances/ManagedInstances.Changes.cs)使用组件计划和回退 | `ManagedInstanceChangeTests`。普通修改不自动迁移模组与存档 |
| 2. 整合包更新与导出 | [更新](../Backend/Modpacks)核对来源、摘要和本地改动，[导出](BUNDLES.md)可保存配置 | `DesktopPackUpdateTests`、`ExportHostedTests`。Mac 本地测试包可附带完整 .app，签名或隔离标记无法保留时只支持内容导出 |
| 3. 实例环境还原点 | [历史页](../Modern/Views/Instances/InstancePages.CloneHistory.cs)查看、筛选、创建和恢复副本 | `CloneTests`。退出前未确认就绪的游戏不应记作健康运行 |
| 4. 跨启动器整合包 | [导入预检](../Modern/Views/Downloads/DownloadPages.ManagedImport.cs)和[修复](../Backend/Instances/ManagedInstances.Repair.cs)区分普通包和 MMC 或 Prism | `ManagedInstanceChangeTests`。在隔离目录内启动 JDK 21 样例，拒绝未经确认的外部操作 |
| 5. 存档自动备份 | [备份](../Backend/Instances/AutomaticBackups.cs)和[设置](../Modern/Views/Settings/SettingsPages.BackupSettings.cs) | `AutomaticBackupsTests`。拔出外置磁盘及换卷仍需人工复测 |
| 6. 崩溃原因 | [更多 → 日志](../Modern/Views/Logs/LogPages.cs)用[共享分析器](../../../src/Core/PCLLF.Core/Source/Application/CrashReportService.cs)给出本地建议，拒绝过期运行记录 | `InformationTests`。不输出原始错误行和私密参数，历史变更需在还原点页核对 |
| 7. 登录与皮肤站 | [账号](../Modern/Views/Accounts)可配置应用、外置服务和实例固定方式，[凭据](../../../docs/microsoft-account-storage.md)单独授权保存 | `CredentialTests`、`MacKeychainTests`。未接管实验版钥匙串，真实授权另验 |
| 8. 皮肤与披风 | [皮肤库](../Modern/Views/Accounts/AccountPages.Skins.cs)、[角色外观](../Backend/Accounts/PlayerWardrobe.cs)和[本地服务](../Backend/Launch/DesktopSkin.cs) | `DesktopAccountTests`、`DesktopSkinTests`。可用操作取决于账号和服务权限 |
| 9. 陶瓦联机 | [组件与会话](../Backend/Multiplayer)按平台校验归档和可执行文件 | `UnixRoomTests`、`DesktopMultiplayerTests`。Mac 使用用户态组件，未验证两台设备进入同一世界 |
| 10. 启动器更新 | [检查](../Backend/Downloads/PreviewUpdates.cs)按系统、架构和包型过滤，[安装](INSTALL.md)保留上一版本 | `PreviewUpdatesTests`。本地 .app 使用校验后的手动更新，尚无签名分发 |
| 11. 启动参数与覆盖 | [启动设置](../Backend/Settings/WorkspaceData.LaunchSettings.cs)、[启动计划](../Backend/Launch/LaunchPlan.cs)和[脚本](../Backend/Launch/LaunchScriptExport.cs) | `LaunchSettingsTests`、`LaunchScriptExportTests`。旧命令不自动执行 |
| 12. 窗口与版本隔离 | [启动服务](../Backend/Launch/GameLaunchService.cs)处理窗口参数、工作目录和实例数据目录 | `GameWindowTests`、`LaunchParityTests`。系统允许的置顶、标题和位置控制因宿主而异 |
| 13. Java 管理 | [发现、补全与受管安装](../Backend/Java)区分平台和 JVM 架构，复核归档与文件树 | `AutomaticJavaTests`、`UnixJavaStoreTests`。只验证了目标原生架构，未验证 Rosetta |
| 14. 全局个人设置 | [个人设置](../Modern/Views/Settings/SettingsPages.PersonalSettings.cs)向选定实例同步 | `PersonalSettingsTests`。保留写入前确认 |
| 15. 实例概览操作 | [概览](../Modern/Views/Instances/InstancePages.Overview.cs)及[维护](../Backend/Instances/InstanceMaintenance.cs) | `InstanceMaintenanceTests`。涉及重命名、目录占用和未完成事务时重新核对实例 |
| 16. 旧游戏与加载器 | [加载器](../Backend/Downloads/LoaderCatalog.cs)与[修复](../Backend/Downloads/LoaderRepair.cs)按版本和平台准备 | `LoaderProfileTests`。历史组合与旧游戏授权仍有限制，见 [OptiFabric](OPTIFABRIC.md) |
| 17. 组件独立下载 | [组件文件](../Backend/Downloads/Downloads.ComponentFiles.cs)单独另存，避免启动安装器 | `ComponentFileTests`。实测另存 Forge 1.20.1-47.2.0，独立下载不代表游戏启动成功 |
| 18. 镜像、下载源与限速 | [目录和文件源](../Backend/Downloads/DownloadSources.cs)分开设置，[传输](../Backend/Tasks/DesktopTransfer.cs)支持暂停和取消 | `DownloadSourceTests`、`DownloadBandwidthTests`、`DesktopJobQueueTests`。只暂停可控传输 |
| 19. 资源跨平台搜索 | [项目搜索](../Modern/Views/Downloads/DownloadPages.Search.cs)、[平台筛选](../Backend/Downloads/Catalog.Providers.cs)和[本地更新](../Backend/Resources/CurseForgeUpdateLookup.cs) | `CatalogProviderTests`、`CurseForgeUpdateTests`。Modrinth 默认可用，CurseForge 需要有效 API 密钥 |
| 20. 项目详情与关系 | [版本与依赖](../Modern/Views/Downloads/DownloadPages.ProjectDetail.cs)、[已安装关系](../Backend/Mods/ModRelations.cs) | `CatalogTests`、`ModRelationsTests`。平台 ID 分开处理，不能凭同名合并项目 |
| 21. 安装前审阅 | [安装计划](../Backend/Downloads/CatalogInstallPlan.cs)和[安装页](../Modern/Views/Downloads/DownloadPages.ProjectInstall.cs) | `CatalogProviderTests`、`ResourceLockIsolationTests`。在提交前再次检查目录及目标 |
| 22. 收藏批量安装与分享 | [收藏夹与批量操作](../Modern/Views/Downloads/DownloadPages.Favorites.cs)、[本地收藏](../Backend/Resources/FavoriteLibrary.cs) | `ResourceLibraryTests`、`CatalogProviderTests`。分享前检查个人备注 |
| 23. 模组筛选与依赖图 | [模组页](../Modern/Views/Mods)复用[关系布局](../Backend/Mods/ModRelationsLayout.cs) | `ModRelationsLayoutTests`、`ModRelationsTests`。实窗千行样例在 Windows 验证 |
| 24. 文件及截图操作 | [资源列表](../Modern/Views/Resources)和[回收站](../Backend/Resources/ResourceTrash.cs) | `AssetLibraryTests`、`ResourceLibraryTests`。回收站拒绝时停止，不改为永久删除 |
| 25. 种子与世界探索器 | [视口](../Modern/Views/Worlds)及[可选真实区块](../Backend/Worlds/WorldPreviewSession.Generation.cs) | `WorldPreviewTests`。验证原生预测库架构，缺少原版文件或 Java 时保留已有视图 |
| 26. 投影预览 | [投影](../Modern/Views/Schematics)与[共享模型](../Backend/Schematics) | `WorldSchematicMaterialTests`。使用通用渲染，未引入 SwiftUI 的 Metal 视图 |
| 27. 主页与首次引导 | [自定义主页](CUSTOM-HOME.md)和[引导](../Modern/Shell/MainWindow.Guide.cs) | `CustomHomeTests`、`OnlineHomeTests`。旧标记仅解析允许的标签和动作 |
| 28. LivingAgent | [会话](../Backend/Living/AgentThread.cs)、[本地检查](../Backend/Living/AgentInspection.cs)和 [MCP](../Modern/Views/Living/LivingPage.Mcp.cs) | `AgentThreadTests`、`AgentMcpTests`。Linux 已测本地模型和受控 MCP 工具，第三方服务需另外授权 |
| 29. 语言与实验功能 | [语言](../Modern/Views/Settings/SettingsPages.Language.cs)、[系统选项](../Modern/Views/Settings/SettingsPages.SystemSettings.cs)和[会话](../Backend/Runtime/DesktopSession.cs) | `DesktopSessionTests`。Windows 已实测新进程接管，macOS 另验 |
| 30. 外观与音频 | [个性化](../Modern/Views/Settings/SettingsPages.Appearance.cs)、[音频](../Backend/Media)与[视频](../Platform/Media) | `QueuedAudioTests`、`FfmpegWallpaperTests`。Mac 使用系统音频服务，视频需本机 FFmpeg |
| 31. 帮助内容 | [帮助与信息](../Modern/Views/About)和[索引](../Backend/Home/InformationCatalog.cs) | `InformationTests`。部分帮助示例的启动和下载动作不执行 |
| 32. 系统设置与工具箱 | [设置文件](../Backend/Settings/WorkspaceData.PortableSettings.cs)、[历史迁移](MAC-MIGRATION.md)、[工具](../Backend/Runtime/Toolbox.cs) | `MacSettingsImportTests`、`WorkspaceTests`。忽略实验版凭据、命令和本机路径，内存回收效果取决于系统 |

## 在旧清单之外复核的功能

- [工作台 54 条路由](WORKSPACE-PAGES.md)含嵌套页、独立日志和返回行为。[Windows 交接](../../../docs/PHASE3-HANDOFF.md)另列三种随包导出、权限、来源绑定、账号恢复及进程互斥。
- [桌面会话](../Backend/Runtime/DesktopSession.cs)覆盖双开唤起、受限协议和本地 .mrpack 预检。Mac 菜单、Dock 与应用激活由[原生宿主](../MacOS)注册。通知默认关闭。
- [安装与回退](INSTALL.md)记录用户安装位置、更新锁、依赖清单和升级失败恢复。试用版和旧实验版各自保存设置，切回时先关闭当前实例和关联进程。
