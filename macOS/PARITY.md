# Mac 现代工作台的 32 组功能

基线为 PCL Living Fork 的 main 分支 c2802991。编号沿用初次差异审查。本表把操作入口、实现和已做过的验证放在一起。每行的测试链接指向可重复执行的用例，真实账号和公网服务的验证边界在下面单列。

构建时运行 ./build.sh test 可在构建目录中生成 MigrationChecks.json。该文件索引已经通过的测试记录。同一条集成测试可以覆盖多个功能，索引条数不计入断言总数。

## 实例、账号与联机

| 功能与入口 | 行为 | 验证和限制 |
| --- | --- | --- |
| 1. [已有实例改组件](PCLLF.SwiftUI.Core/InstanceComponents.swift)<br>实例管理 → 修改组件 | 在原实例上预览加载器、组件和文件差异，确认后替换，保留个人文件。 | 验证了组件增删、过期确认、文件锁、取消和还原。1.21.1 的 Forge、NeoForge 和 OptiFine 另用官方处理器在隔离目录实测。 [用例](InstallChecks/ComponentChecks.cs) |
| 2. [整合包更新与导出](PCLLF.SwiftUI.Core/InstancePackUpdate.swift)<br>实例管理 → 整合包更新、导出 | 支持本地包和在线版本，合并用户配置，更新前留档，导出时按项目筛选并排除私有数据。 | 模拟在线更新并执行本地升级、四种格式再导入和跨版本回退。强制中断测试子进程后恢复，逐一比对 15 个原始文件的摘要。 [用例](InstallChecks/PackageUpdateChecks.cs) |
| 3. [实例环境还原点](PCLLF.SwiftUI.Core/InstanceHistory.swift)<br>实例管理 → 还原点 | 手动命名、自动留档、查看变化、按健康状态筛选，支持还原、撤回和保留策略。 | 验证了启动前留档、真实游戏正常退出标记、跨卷迁移、过期确认和还原前自动留档。 [用例](Tests/ProtectionChecks.swift) |
| 4. [跨启动器整合包](PCLLF.SwiftUI.Core/ModpackContent.swift)<br>下载 → 整合包 → 从文件安装 | 识别 MultiMC、Prism、HMCL、MCBBS、Modrinth 与 CurseForge。允许将可识别组件转换为独立实例。 | 测试了嵌套包、组件修改和异常路径。未知加载器补丁、命令和自定义脚本不会自动执行。 [用例](InstallChecks/PackageFormatChecks.cs) |
| 5. [存档自动备份](PCLLF.SwiftUI.Core/WorldBackups.swift)<br>实例管理 → 存档、设置 → 备份与还原 | 正常退出和升级前自动备份，按世界保留份数，可校验、原位恢复、另存为新世界或迁移备份位置。 | 对比了正常退出、崩溃和手动停止，实际写入、还原和搬移了共享及独立存档。 [用例](Tests/ProtectionChecks.swift) |
| 6. [崩溃原因分析](PCLLF.SwiftUI.Core/RunReportCards.swift)<br>更多 → 日志，或异常退出提示 | 将脱敏材料送入主线原因分析器，显示修复建议、近期变更和还原点入口。 | 用已知原因的报告验证匹配与建议，验证正常退出、手动停止和账号错误不会误报游戏崩溃。 [用例](Tests/RunReportTests.swift) |
| 7. [登录与皮肤站](PCLLF.SwiftUI.Core/ExternalLoginCard.swift)<br>游戏账号 → 外置登录 | 站点发现、确认凭据接收方、登录选角、刷新、注销和按实例绑定。 | 模拟 Yggdrasil 服务验证角色与凭据边界。未使用真实用户的第三方登录凭据。 [用例](Tests/ExternalAccountTests.cs) |
| 8. [游戏内皮肤与披风](PCLLF.SwiftUI.Core/SkinLibrary.swift)<br>游戏账号 → 皮肤库与外观 | 支持正版皮肤导入与上传、披风切换与隐藏，离线角色通过临时本机服务加载外观。 | 受控接口验证正版上传和披风。离线角色实际导入两种纹理，26.3 试玩 JVM 加载组件、进入标题界面并退出。未更改真人账号或进世界目测披风。 [用例](Tests/ExternalAccountChecks.swift) |
| 9. [陶瓦联机](PCLLF.SwiftUI.Core/Lobby.swift)<br>联机 → 创建、加入与组件管理 | 支持 U/ 房间、成员操作、局域网转发、组件安装与修复。 | 实际安装、启动、轮询和卸载 arm64 陶瓦组件。创建、加入与成员操作使用受控接口，未建立公网房间。 [用例](InstallChecks/TerracottaChecks.cs) |
| 10. [启动器更新](PCLLF.SwiftUI.Core/LauncherUpdatePage.swift)<br>设置 → 更新 | 可选 CNB 或 GitHub、正式或预览，检查版本、校验候选包、替换与失败回滚。 | 读取过两个实际发布源，未找到可安装的 Mac 发布包。使用本机签名的测试应用完成替换、启动和回滚。 [用例](Tests/ApplicationUpdateChecks.swift) |

## 启动与运行环境

| 功能与入口 | 行为 | 验证和限制 |
| --- | --- | --- |
| 11. [启动参数与实例覆盖](PCLLF.SwiftUI.Core/LaunchEditor.swift)<br>设置 → 启动选项、实例管理 → 设置 | 支持 JVM 与游戏参数、GC、窗口标题、自定义信息、启动前命令与实例服务器。 | 测试了全局继承、独立覆盖、占位符、保留参数、命令确认、文件被替换和取消。 [用例](InstallChecks/AdvancedLaunchChecks.cs) |
| 12. [窗口与版本隔离](PCLLF.SwiftUI.Core/GameDirectories.swift)<br>设置 → 启动选项、实例管理 → 设置 | 支持窗口尺寸、最大化、全屏、启动器可见性、新建版本的隔离策略和逐实例切换。 | 用 AppKit 实窗测试隐藏与还原。检查共享与独立目录的启动、模组、按键、存档和克隆边界。 [用例](InstallChecks/VersionOptionsChecks.cs) |
| 13. [Java 管理](PCLLF.SwiftUI.Core/JavaDownloads.swift)<br>设置 → Java | 支持按版本、发行版、架构和 JRE/JDK 筛选，调整优先级、移出列表及卸载受管理的安装。 | 验证下载校验、优先级和卸载保护。用独立的 ARM64 Java 8、21、25 验证旧版参数桥、安装器和原版启动。 [用例](InstallChecks/JavaManagerChecks.cs) |
| 14. [全局个人游戏设置](PCLLF.SwiftUI.Core/PersonalOptionsEditor.swift)<br>设置 → 游戏设置同步、实例管理 → 基础设置同步 | 导入全局个人方案，按项继承、排除和回写，处理冲突并比较按键。 | 测试启动合并、退出回写、排除、预览失效、YOSBR 和保留已有语言。 [用例](InstallChecks/PersonalOptionsChecks.cs) |
| 15. [实例概览操作](PCLLF.SwiftUI.Core/InstanceOverview.swift)<br>实例管理 → 概览 | 实例改名与跨目录移动，支持本地图标、导出启动脚本和重设启动参数。 | 验证跨物理卷移动、失败还原和共享依赖保护。实际运行了带文件校验的试玩启动脚本夹具。 [用例](InstallChecks/VersionRelocationChecks.cs) |

## 下载与资源管理

| 功能与入口 | 行为 | 验证和限制 |
| --- | --- | --- |
| 16. [旧版游戏和加载器](PCLLF.SwiftUI.Core/OptiFabricCard.swift)<br>下载 → 原版游戏 → 版本及可选组件 | 增加可校验的旧版本、Apple Silicon 原生库、Java 8 参数桥、LiteLoader、OptiFabric 与 Fabric 上的 OptiFine。 | 核对 37 个旧版清单和 9 种 LiteLoader 组合，验证 Java 8 参数桥。OptiFabric 在受控平台环境测试，未启动所有组合。 [用例](InstallChecks/LegacyChecks.cs) |
| 17. [组件独立下载](PCLLF.SwiftUI.Core/ComponentDownloadActions.swift)<br>安装卡片 → 另存与更新日志 | Forge、NeoForge、OptiFine 可在安装前独立另存，保留版本日志入口和文件校验。 | 实测三份官方组件及安装处理器。Forge 和 NeoForge 在断网沙盒内使用已校验的本地 Mojang 清单和映射。未启动加载器客户端。 [用例](InstallChecks/ForgeChecks.cs) |
| 18. [镜像、下载源和限速](PCLLF.SwiftUI.Core/TransferSettings.swift)<br>设置 → 下载与资源 | 游戏文件、版本目录、社区资源分开选择来源，支持慢速切换、下载并发、限速、命名和首次游戏语言。 | 实测限速、并行上限和慢速请求。覆盖 MCIM 无密钥流程、真实官方请求、镜像坏包回退及密钥隔离。 [用例](InstallChecks/TransferPolicyChecks.cs) |
| 19. [资源跨平台搜索](PCLLF.SwiftUI.Core/DownloadResources.swift)<br>下载 → 社区资源 → 全部平台 | 同时查询两个平台，合并相同项目、保留另一平台入口，并提示待核实的兼容性。 | 官方 API 与公共镜像分别实测 Fabric API 范围搜索、文件列表、下载与合并，另测失效平台、游标和来源标识。 [用例](Tests/CurseChecks/CombinedSearch.cs) |
| 20. [资源详情与关系图](PCLLF.SwiftUI.Core/ResourceStars.swift)<br>资源详情 → 模组星图 | 支持版本精确匹配、星图、依赖或被依赖边、MC 百科直达、模组和数据包切换。 | 测试了真实版本详情、模拟依赖网络、缺失节点、不同节点数和替代前置布局。 [用例](Tests/CurseChecks/ModStars.cs) |
| 21. [安装前审阅](PCLLF.SwiftUI.Core/ResourceInstallReview.swift)<br>资源版本 → 检查并安装 | 两阶段审阅已安装、将下载、缺失和冲突，支持记住偏好。自动安装仅适用于已确认且完整核验的单个项目。 | 直连官方接口预检并在隔离实例安装 Fabric API，和单独下载的 JAR 逐字节比对。另测篡改、冲突、过期清单和只装主模组。 [用例](Tests/DependencyChecks/ResourceReview.cs) |
| 22. [收藏批量安装与分享](PCLLF.SwiftUI.Core/FavoriteSharing.swift)<br>收藏 → 导入分享码、导出、批量安装 | 跨平台代码解析、整夹导出、部分导入、目标实例选择和按版本偏好批量预检。 | 验证跨平台编号、非法输入、重复项目、收藏夹合并及模组、地图、资源和光影批次。 [用例](Tests/ResourcePageTests.swift) |
| 23. [模组筛选与依赖图](PCLLF.SwiftUI.Core/ModNetwork.swift)<br>实例管理 → 模组 → 更新依赖索引、行菜单 | 重复筛选、依赖与被依赖、冲突及可替代前置，支持交互图和补全入口。 | 验证重复条目、禁用状态、反向边、索引重用、更新以及未经确认不写入。 [用例](Tests/DependencyTests.swift) |
| 24. [文件及截图操作](PCLLF.SwiftUI.Core/ResourceInteraction.swift)<br>本地资源和截图的行菜单与快捷键 | 支持单项改名、另存为、投影子目录、快速查看、范围及多项选择、启停、批量导出和废纸篓。 | 在两种大小写规则的卷上验证改名、过期目录、另存冲突和链接保护，检查了三种批量操作栏宽度。 [用例](InstallChecks/ResourceOperationChecks.cs) |

## 地图、主页与工具

| 功能与入口 | 行为 | 验证和限制 |
| --- | --- | --- |
| 25. [种子与世界探索器](PCLLF.SwiftUI.Core/WorldExplorer.swift)<br>更多 → 种子探索器、存档 → 地图 | 提供 2D 和 3D、维度、群系、结构、史莱姆区块、坐标、标记和导出。区分真实存档、快速预测和原版生成。 | 共享核心验证 29 个版本的三维度预测。实测 26.3 主世界 25 个区块，下界和末地各 9 个，重复请求均命中缓存。 [用例](Tests/WorldPreviewChecks.swift) |
| 26. [投影预览](PCLLF.SwiftUI.Core/SchematicMetalView.swift)<br>更多 → 投影管理、实例管理 → 投影/原理图 | 客户端和模组纹理、旋转、平移、缩放、自由飞行、光照、切层、拾取、材料计数与 PNG 导出。 | 实测 Metal 绘制、拾取、切层、自由飞行及 4,212 个方块的测试房屋。缺失材质以示意色和提示标明。 [用例](Tests/SchematicChecks.swift) |
| 27. [启动主页和首次引导](PCLLF.SwiftUI.Core/FirstRun.swift)<br>首次启动，设置 → 个性化 → 启动主页 | 分步登录、安装和工作台引导，主页预设、本地或 HTTPS 内容、缓存和嵌入日志。 | 验证中断接续、页面定位、本地模板、在线内容与缓存。只解析受支持的声明式元素。 [用例](Tests/HomeGuideChecks.swift) |
| 28. [LivingAgent](PCLLF.SwiftUI.Core/AssistantViews.swift)<br>更多 → LivingAgent、主页与诊断入口 | 支持模型设置、流式对话、会话历史、诊断草稿、设置建议、确认和撤销。 | 用本地兼容接口验证模型列表、流式响应和工具权限。没有使用用户的云端模型账号。 [用例](Tests/AssistantChecks.swift) |
| 29. [语言与实验功能](PCLLF.SwiftUI.Core/LanguageSettings.swift)<br>设置 → 语言、实验功能 | 支持系统语言、简体中文与英文，提供静态壁纸渲染选择、启动加速和分阶段计时。 | 实测英文窗口和用户原文保留、三种渲染路径及真实游戏启动计时。 [用例](Tests/LanguageChecks.swift) |
| 30. [外观与音频](PCLLF.SwiftUI.Core/PersonalizationControls.swift)<br>设置 → 个性化 | 默认系统窗后磨砂。支持自选图片和静音视频、壁纸取色与定位、本地音乐播放、频谱及随游戏启停。 | 核对默认与自选背景，使用离线静音数据测试播放、频谱、暂停、队列和游戏生命周期。 [用例](Tests/PersonalizationChecks.swift) |
| 31. [帮助内容](PCLLF.SwiftUI.Core/GuideContent.swift)<br>更多 → 帮助 | 46 篇双语指南覆盖 Windows 正式版公开的 35 个主题。支持分类、相似搜索、嵌套条目、忽略规则、热刷新和受支持事件。 | 实际增删本地条目并检测刷新，验证用户原文、双语检索、受限按钮和图片来源。不会运行 Windows 可执行 XAML。 [用例](Tests/HomeGuideChecks.swift) |
| 32. [系统设置与工具箱](PCLLF.SwiftUI.Core/SettingsBackup.swift)<br>设置 → 通用、更多 → 工具百宝箱 | 设置预览导入与备份、分组重置、目录缓存、调试选项、内存回收、安全清理与文件下载。 | 实际测了偏好回退、替换目录拒绝、范围下载、取消和清理。内存回收限当前进程，公告只保存显示偏好。 [用例](Tests/PreferenceChecks.swift) |

## 外观、交互和验证界限

- 主工作台默认 1080 × 660 点，紧凑布局 950 × 560 点。主导航为 64 / 168 点。右上角依次为主题、最小化、关闭，外框 128 × 48 点，命中及还原见 [实窗检查](Tests/WorkspaceChecks.swift)。
- 与新版 GlassShellIntegration 的空壁纸设置一致，默认显示 NSVisualEffectView 窗后磨砂。未选壁纸不会加载插画，侧栏没有默认图片取色。深色主背景为 #181818，浅色为 #F1F3F6，默认面板不透明度 85%。用户自选图片和视频的默认不透明度 74.8%。关闭磨砂、性能模式或系统降低透明度时使用主题色。
- [WorkbenchMotion](PCLLF.SwiftUI.Core/WorkbenchMotion.swift) 按进入 97% 和 22 点、退出 94% 和 16 点计算页面姿态。账号侧栏和正文行程分别为 56 与 22 点。导航、折叠、批量操作栏和拖动使用原生动画，可响应系统减少动态效果。最小化、访达、文件选择、废纸篓和可访问性由 AppKit 处理。
- 联机和更新测试包含受控的异常响应。未使用真实账号执行微软或外置登录、修改正版皮肤，未建立公网双端房间或从公开渠道安装未来的 Mac 更新。官方安装处理器已在隔离环境运行，真实打开标题界面的版本为原版 26.3。
- 成果包含 [控件对照](CONTROLS.md) 和 [构建说明](README.md)。视觉验证使用 Mac 原生视图、按键鼠标事件、窗口和动效采样。Windows 一侧对照现代工作台源码及已提供的截图，尚未做双系统逐像素录屏比对。
