# Mac 与主线现代工作台功能对照

对照基线为 `main` 的 `c2802991`。主线文件名均相对 `modern/Main/Glass/`。Mac 的命令入口在 `Core/Host.cs`，每次请求单独启动核心进程。主线迁移测试验证共用库，Mac 联调测试另行运行。

| 区域 | 主线参考 | Mac 已接入 | 范围与差异 |
| --- | --- | --- | --- |
| 窗口与导航 | `GlassLauncherView.xaml` | SwiftUI 轮廓、六个主入口、原稿图标、分层壁纸磨砂、侧栏展开、动效、返回栈 | 窗口控制使用原生红黄绿按钮。右上为主题、任务与全屏。Mac 没有经典界面切换 |
| 启动 | `GlassLauncherView.xaml.cs` | 当前实例、启动前依赖检查、Java 匹配、内存建议、启动日志、最近世界、单人及服务器 Quick Play | 依赖检查可拦截错误，缺失组件仍需自行选择安装。试玩账号受游戏权限限制 |
| 账号 | `GlassAccountWorkspace.cs` | Microsoft 设备代码授权、凭据刷新、账号切换、钥匙串、试玩 | 需获批的公共客户端 ID，未实现完整皮肤工作室、第三方登录与多种账号卡片 |
| 自动安装 | `GlassInstallComponentCard.cs` | 版本清单、原版、Fabric、Forge、NeoForge、指定加载器版本、安装后修复 | 针对现代 arm64 客户端。Forge 系修复限工作台管理的实例。原始安装器的真实执行需单独验证 |
| 整合包 | `GlassResourceBrowserPage.cs` | Modrinth 搜索、版本选择、本地及线上 .mrpack、可选文件、覆盖层、校验和取消 | 仅支持 Modrinth 官方 CDN 依赖。未实现完整 CurseForge、MMC 导入、整合包更新和回滚界面 |
| 下载与收藏 | `GlassResourceDetailPage.cs` | 模组、资源包、光影包、兼容版本、翻页、收藏、安装前确认 | 仅接入 Modrinth。依赖计数用于提示，未自动安装完整依赖图 |
| 实例 | `GlassInstanceWorkspace.cs` | 单独的 Java 与内存、修复、克隆、按键冲突处理、模组依赖与启停 | 克隆调用主线 InstanceCloneEngine。未实现完整的导出、迁移、历史版本与 MMC 组件编辑 |
| 本地内容 | `GlassLocalResourcesPage.cs` | 资源包、光影、截图、投影文件的导入、排序、筛选与访达定位。截图支持 Quick Look | 投影只校验文件头并管理文件，未接入三维预览 |
| 存档 | `GlassWorldExplorerPage.cs` | 世界元数据、手动备份、恢复到新目录 | 未移植地图渲染、完整探索器或后台自动备份 |
| 设置 | `GlassSettingsSidebar.cs` | 游戏设置选择性同步、Java、游戏目录、下载与资源、备份入口、个性化及通用开关 | 同步限同一游戏目录中的两个已有实例。没有后台同步 |
| 个性化 | `GlassPersonalizationPage.cs` | 三档视觉效果、深浅主题、壁纸布局与模糊度、磨砂不透明度、侧栏和动画 | 未接入视频壁纸、音频频谱与全部自定义项 |
| 联机与更多 | `GlassTerracottaPage.cs`、`GlassTaskManagerPage.cs` | 服务器地址簿、Quick Play 直连、任务、日志与帮助 | 未接入陶瓦联机、LivingAgent、应用自更新与全部实验功能 |

## 验证界限

`InstallChecks/` 在临时目录构造版本、加载器、下载和外部安装处理器的替身，调用实际安装、修复和启动参数构造流程。`Tests/` 通过随包发布的 C# 子进程检查真实读写、失效目录、备份和克隆，通过离屏窗口检查导航与辅助功能降级。网络元数据查询和模拟安装均不代表已进入实际游戏。
