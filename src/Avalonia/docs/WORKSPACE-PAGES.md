# 工作台页面与生命周期

[三、四阶段功能映射](../../../docs/design-maps/AVALONIA_MIGRATION_MAP.md) · [页面组装](../Modern/Shell/WorkspacePages.cs) · [按功能查找页面](../Modern/Views)

路由以 [Modern/Shell/ShellNavigation.cs](../Modern/Shell/ShellNavigation.cs) 的 `Group.All` 为准。每个工作台只绑定一个模型。导航、刷新或切换实例引起重绘时，先取消当前文档，再创建与窗口寿命关联的令牌。异步回调要捕获开始工作时的令牌，返回时核对令牌及实例。下载和游戏任务由运行时持有，离页只结束页面观察。

| Route | 入口 | 状态与异步工作 | 离页或返回 | 局部检查 |
|---|---|---|---|---|
| Home | BindCustomHome、CreateLivingPanel | 首页内容、对话流、工具审批 | 关闭浮层、撤销审批、停止流，保存草稿 | AgentHelpParity |
| Accounts、Login、Skins | ShowAccountWorkspace | 账号选择、设备登录、皮肤上传 | 取消页面回调，离开账号组后不再更新卡片 | AccountLayout |
| Install | InstallPage | 版本筛选、加载器查询、安装计划 | 取消查询，后台安装归任务队列 | LoaderChoices |
| Mod、Modpack、Map、ResourcePack、Shader、Datapack | SearchPage | 搜索条件、分页、缩略图 | 取消请求，保留当前目录的查询状态 | Lists |
| Favorites、Detail | FavoritesPage、DetailPage | 收藏夹、详情、笔记 | 保存笔记，按来源返回 | ProjectNotes |
| Instances | InstancesPage | 目录、选择与虚拟行 | 释放行缩略图和筛选回调 | InstanceFolders |
| Overview、GameOptions、GameJava、GameModify、GameAccount、GamePersonal | InstancePage | 当前实例、Java 优先级、组件和账号 | 重查实例身份，取消旧表单回调 | InstanceFields、InstanceJavaPage、ManagedInstanceParity |
| PackUpdate、Export、Clone、Keybindings | InstancePage | 资源来源、导出目录、按键捕获 | 退出选择，松开捕获 | InteractionMotion、ModernPages |
| Mods | LocalModsPage | 批量选择、依赖、更新、虚拟列表 | 取消列表读取，停止旧行更新 | ResourceLayout |
| Packs、Shaders、Screenshots、InstanceSchematics、Schematics | FilesPage | 资源列表、预览、投影材质 | 释放选择及预览，返回原滚动位置 | ResourceLayout、SchematicTextures |
| Saves、Backups、Worlds | SavedWorldsPage、BackupsPage、SeedExplorerPage | 世界、还原点、GPU 会话、抽屉 | 返回先关抽屉，再退出预览，等待绘制结束后释放 | WorldPreviewParity、VoxelRendering |
| Tasks | TasksPage | 队列进度、取消与重试 | 解除页面订阅，任务继续执行 | TaskParity |
| Link、Join、Component | RoomPage | 会话快照、诊断、组件更新 | 停止页面观察，会话归运行时 | WindowsMultiplayer、DesktopMultiplayerTests |
| Launch、Sync、BackupSettings、DownloadSettings | SettingsPage | 启动偏好、同步、备份与带宽 | 保存偏好，取消页面检查 | Settings |
| Java、JavaDownload | JavaPage、JavaDownloadSettings | 搜索、检测、下载与返回位置 | 离开 Java 及任务流程后丢弃返回位置 | JavaParity、JavaDiscoveryTests |
| Appearance、System、Language、Experiments、Updates | SettingsPage | 主题、壁纸、音乐、导入与更新检查 | 页面订阅随令牌结束，窗口播放器随窗口关闭 | WpfSettings、MediaTests |
| Agent、Tools | LivingPage.AgentSettings、ToolPages.ToolboxPage | 服务商配置、工具任务 | 取消页面回调，保留已确认任务 | AgentHelpParity |
| Help | HelpPage.Show | 目录、搜索词、展开项和详情栈 | 返回先退详情，再清查询，切离时清详情栈 | ModernPages、AgentHelpParity |
| Logs | LogsPage | 日志选择、读取和导出 | 离页停止呈现，导出期间禁止重复刷新 | GameLogWindowChecks |
| Links、About | LinksPage.Show、AboutPage.Show | 内置图标、说明、通知和外链 | 结束文档，释放图像引用 | WorkspaceLayout |

## 代码归属

- `Shell/WorkspaceHost.cs` 挂载与移除工作台。每次绑定只创建一组 `WorkspacePages`，释放时先移除模型事件，取消文档令牌，随后关闭预览、对话、主页读取和播放器。
- `Shell/WorkspaceLayout.cs` 处理标题、侧栏、滚动、返回和路由分派。`WorkspaceLayout.Motion.cs` 在动画期间暂存退出场景，只有当前场景能响应输入。`PageSurface` 保存当前文档的控件引用。
- `Shell/PageContext.cs` 提供导航、提示、工作台模型和当前文档令牌。页面通过 `Views/Common/WorkspacePage.cs` 使用这些能力。无状态控件构造器放在 `Controls/WorkspaceControls.cs`，页面之间只通过具名方法和只读状态交互。
- `ViewModels/Workbench.Navigation.cs` 持有导航和选择。实例扫描、Java、启动及账号逻辑分别由同目录的 Instances、Java、Launch、Identity 分部维护。窗口级服务、交互和订阅仍在 `Shell/MainWindow.*`。
- `Views/Living/LivingView.*` 与 `Views/Mods/ModPage.*` 各自维护交互与选择。`WorldViewer` 的地图、投影动画、材料面板分布在 Worlds 和 Schematics，关闭时等待在途绘制结束，再释放预览会话。

运行 `python3 scripts/Check-AvaloniaLayout.py` 可检查项目关系、主题、字体和页面边界。无窗口的 `ShellTests` 覆盖导航历史、连续切换、窗口取消和实例隔离。Windows 可执行测试覆盖真实控件和交互。
