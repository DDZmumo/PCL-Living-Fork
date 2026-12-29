# Mac 与主线现代工作台功能对照

对照基线为 `main` 的 `c2802991`。主线文件名均相对 `modern/Main/Glass/`。Mac 的命令入口在 `Core/Host.cs`，每次请求单独启动核心进程。主线迁移测试验证共用库，Mac 联调测试另行运行。

| 区域 | 主线参考 | Mac 已接入 | 范围与差异 |
| --- | --- | --- | --- |
| 窗口与导航 | `GlassLauncherView.xaml` | SwiftUI 轮廓、六个主入口、原稿图标、分层壁纸磨砂、侧栏展开、动效、返回栈 | 右上按原版排列主题、最小化和关闭，AppKit 无标题栏窗口执行实际操作。全屏在窗口菜单中。Mac 没有经典界面切换 |
| 启动 | `GlassLauncherView.xaml.cs` | 账号身份卡、分阶段水位进度、终止启动、游戏窗口及日志就绪检测、Java 匹配、内存建议、最近世界和 Quick Play | 用户允许后自动补全必需模组，仍有冲突时暂停启动。试玩账号受游戏权限限制 |
| 任务管理 | `GlassTaskManagerPage.cs`、`GlassFloatingAction.cs` | 悬浮进度环、总进度水位、传输速率、并发下载数、待处理文件和阶段列表、取消及错误关闭 | 支持 1 至 6 个并行下载任务，独立取消、排队及同一实例写入冲突处理。文件数是当前批次，独立安装器的传输数据不可用 |
| 游戏日志 | `MinecraftLaunchLogWindow.Modern.cs`、`GlassLogsPage.cs` | Log4j XML 事件解析、980 × 620 独立窗口、等级筛选、换行和跟随、进程指标、运行时间线、错误报告和 ZIP 导出 | GPU 显示整机占用。导出保留的运行输出与可用日志，未采集 JVM 线程转储。重启后保留最近运行元数据 |
| 账号 | `GlassAccountWorkspace.cs` | 双栏工作区、身份卡组、拖动和滚轮、背景、实例登录方式、Microsoft 设备代码、钥匙串、离线角色及 UUID、皮肤与披风库 | 已内置 Microsoft 公共客户端 ID，正版登录仍需用户授权。离线角色只可试玩。本地皮肤用于启动器预览，未接游戏内皮肤服务。外置登录仅管理验证服务器，未接入第三方身份验证 |
| 自动安装 | `GlassInstallComponentCard.cs` | 版本分类、JAR 单独保存、原版、Fabric、Fabric API、Forge、NeoForge、OptiFine、指定加载器版本和修复 | 针对现代 arm64 客户端。Forge 系修复限工作台管理的实例。OptiFine 限有可信校验值的版本和兼容的加载器。未实现 OptiFabric 和 LiteLoader 安装。原始安装器的真实执行需单独验证 |
| 整合包 | `GlassResourceBrowserPage.cs` | Modrinth 与 CurseForge 搜索、版本选择、本地及线上 .mrpack 和 CurseForge ZIP、可选文件、覆盖层、校验和取消 | 受平台分发权限限制。未实现完整 MMC 导入、整合包更新和回滚界面 |
| 下载与收藏 | `GlassResourceDetailPage.cs` | 原版游戏与社区资源分组、组件选择、项目详情、版本和依赖筛选、资源另存、收藏夹、备注、模组、资源包、光影、地图 ZIP 导入、数据包按世界安装 | Modrinth 和 CurseForge 支持必需模组的直接与间接依赖补全。CurseForge 需单独配置 API Key |
| 实例 | `GlassInstanceWorkspace.cs` | 文件夹分组、实例卡片与列表、克隆树、资源统计、实例设置、独立登录方式、Java 与内存、修复、克隆、按键冲突处理和模组依赖 | 克隆调用主线 InstanceCloneEngine。未实现完整的导出、迁移、历史版本与 MMC 组件编辑 |
| 本地内容 | `GlassLocalResourcesPage.cs` | 六类资源的导入、收藏、批量选择、排序、分页、访达定位与废纸篓。模组依赖关系，模组及资源包、光影包的启停、锁定、更新与备份。截图支持 Quick Look | 投影只校验文件头并管理文件，未接入三维预览 |
| 存档 | `GlassWorldExplorerPage.cs` | 世界元数据、批量备份、恢复到新目录 | 未移植地图渲染、完整探索器或后台自动备份 |
| 设置 | `GlassSettingsSidebar.cs` | 游戏设置选择性同步、Java、游戏目录、下载与资源、备份入口、个性化及通用开关 | 同步限同一游戏目录中的两个已有实例。没有后台同步 |
| 个性化 | `GlassPersonalizationPage.cs` | macOS 26 原生 Liquid Glass 开关、三档视觉效果、深浅主题、壁纸布局与模糊度、磨砂不透明度、侧栏和动画 | 未接入视频壁纸、音频频谱与全部自定义项 |
| 联机与更多 | `GlassTerracottaPage.cs`、`GlassTaskManagerPage.cs` | 开房准备、加入、组件状态、本机网络诊断、Quick Play、投影管理、种子查看、工具、任务、日志、帮助、链接与鸣谢 | 未接入陶瓦房间码、LivingAgent、应用自更新与全部实验功能。工具页内存数据来自本机 |

## 动效与尺寸

主窗口以 1080 × 660 点为默认尺寸。右上角浮层 128 × 48 点，每个命中区 36 × 36 点。主导航宽度为 64 或 168 点。构建时从 Windows 现代界面的 C# 图标常量提取矢量路径，在 Mac 上用 AppKit 模板图显示，主导航按 XAML 的 24 单位坐标绘制。

`Native/WorkbenchMotion.swift` 按 `GlassLauncherView.xaml.cs` 的页面姿态函数分别计算进入与退出。页面进入从 97% 和 22 点偏移开始，退出收至 94% 并移动 16 点。账号侧栏行程为 56 点，正文行程为 22 点。账号卡片的间距与缩放复用 `GlassAccountWorkspace.LayoutDeck` 的计算。跟随系统减少动态效果及性能模式，关闭动画时直接显示目标状态。Mac 窗口的最小化和恢复使用系统 Dock 动画。

原生 Liquid Glass 用于浮动操作和导航反馈。离屏快照使用兼容磨砂，系统玻璃启用状态、手动开关、性能模式和辅助功能降级由独立的 SwiftUI 窗口测试覆盖。

## 验证界限

`InstallChecks/` 在临时目录构造版本、加载器、下载和外部安装处理器的替身，调用实际安装、修复和启动参数构造流程。`Tests/` 通过随包发布的 C# 子进程检查真实读写、失效目录、备份和克隆，通过离屏窗口检查导航与辅助功能降级。网络元数据查询和模拟安装均不代表已进入实际游戏。
