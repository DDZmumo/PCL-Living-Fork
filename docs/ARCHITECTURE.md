# 共享业务、Windows 宿主与两个 WPF 模块

Windows 发布入口仍为 `LivingPCL.exe`。进程入口按构建选项装配现代、经典或两个模块。无窗口入口在 Linux、macOS、Windows 上使用同一组业务程序集。现代和经典两个 Windows 模块保留 WPF。跨平台预览由[独立的 Avalonia 解决方案](../src/Avalonia/PCLLF.Avalonia.slnx)构建，共用业务程序集。

## 项目与依赖方向

```mermaid
flowchart TD
    Host[LivingPCL] --> Modern[PCLLF.Modern]
    Host --> Classic[PCLLF.Classic]
    Host --> Win[PCLLF.Platform.Windows]
    Host --> Shared[PCLLF.Wpf.Shared]
    Modern --> ModernViews[现代 Presentation 与 WPF.Core]
    Classic --> ClassicViews[经典 Presentation 与 WPF.Core]
    Modern --> Shared
    Classic --> Shared
    Modern --> Preview[WorldPreview.Wpf 与 SchematicKit]
    Classic --> Preview
    Preview --> Data[WorldPreview.Core 与 SchematicKit.Core]
    Modern --> Agent[Agent.Core]
    Classic --> Agent
    Agent --> Core[PCLCS]
    Shared --> Core
    Win --> Core
    Headless[PCLLF.Headless] --> Core
    Headless --> Data
    Core --> MMC[PCLLF.MMCC.Core]
    Core --> LF[MeloongCore]
```

| 工程 | 框架 / 程序集 | 源码职责 |
| --- | --- | --- |
| [主程序](../src/WPF/Host/PCLLF.WpfHost.csproj) | `net10.0-windows` / `LivingPCL.dll` | 唯一进程入口、两个 worker 子命令、Windows 服务与前端装配、主程序身份及退出清理 |
| [WPF 协调器](../src/WPF/Shared/HostContracts/PCLLF.Wpf.Shared.csproj) | `net10.0-windows` / `PCLLF.Wpf.Shared.dll` | 窗口工厂契约、切换、定位和回退，不引用两个实现 |
| [现代](../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) / [经典](../src/WPF/Classic/Main/PCLLF.Classic.csproj) | `net10.0-windows` / `PCLLF.Modern.dll`、`PCLLF.Classic.dll` | 各自的窗口、导航、样式、首帧、动画和展示订阅 |
| [Core](../src/Core/PCLLF.Core/PCLLF.Core.csproj) | `net10.0` / `PCLCS.dll` | 业务规则、引擎、事务、会话、跨界面数据与平台契约 |
| [Windows 服务](../src/Shared/Platform/Windows/PCLLF.Platform.Windows.csproj) | `net10.0` / `PCLLF.Platform.Windows.dll` | 凭据、注册表、作业对象、系统信息、Java 发现、更新替换。无 WPF 依赖 |
| [Headless](../src/Headless/PCLLF.Headless.csproj) | `net10.0` / `PCLLF.Headless.dll` | 只引用 Core 和两个预览数据项目。开发用命令与临时工作区见[构建说明](BUILDING_MODERN.md) |
| [现代 WPF 适配](../src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj) / [经典适配](../src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj) | `net10.0-windows` | 页面控制器、界面契约与图像显示 |
| [现代 Presentation](../src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj) / [经典 Presentation](../src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj) | `net10.0-windows` | 控件、主题、动画和窗口表现层 |

核心业务源码由各自项目编译一次。`src/Shared/Desktop/Main`、`src/Shared/Desktop/Features`、`src/Shared/Desktop/Presentation` 是按编译方选用的界面源码和资源目录，包含 WPF 专用代码。两套 WPF 模块各编译一份需要本地控件类型的适配代码。此处的静态字段不会跨程序集共享。跨壳状态必须由宿主传入的同一个 `LauncherSession` 持有。

`ShellFlavor` 只在主程序选择入口。单端构建过滤缺席端的项目引用，不提示切换，也不覆盖原来保存的另一端偏好。只有主程序装配和双端测试使用程序集别名。内置图像运行时按当前模块限定 pack URI，实例图标仍按原约定存储。每个模块都生成自己的五个原始负载和 WPF 资源。完整的构建矩阵与验收边界见[第二阶段记录](PHASE2-PROGRESS.md)。

保留 `PCLCS` 命名空间及 Core 程序集名，避免把组织调整扩大为数据与资源迁移。Windows/WPF 类型移入 `PCLLF.WPF.Core.dll`，不提供旧程序集的全类型二进制兼容承诺；外部按反射定位这些类型的工具应按新归属加载。当前 Main、Presentation 和测试均显式引用适配工程。

`PCLLF.WPF.Core` 位于 `src/WPF/Shared/ModernCore/`，工程和对应源码按 Downloads、Instances、Resources 等领域一起归入该目录。历史 net48 工程通过源码链接保留原合并编译图；现代 Core 工程不包含这些适配源码。许可清单随文件移动更新，既有文件的来源与许可保持不变。

Core 不允许引用 Main、Presentation、WPF 适配层或 WindowsDesktop。WPF 适配层只使用公开 Core API，不借助 `InternalsVisibleTo` 访问内部实现。现有白盒测试单独取得 `PCLLF.Migration.Tests` 的内部可见性，从而对实际产品 DLL 保留既有回归检查。

两个原有跨层调用边界现在明确为公开契约：

- `LegacyMinecraftListOrder.SortByComparison` 保留原选择顺序、同值顺序和消耗输入列表的行为，供实例引擎和列表适配器共同使用。
- `InstanceResourcePackageRules.OpenRead(Stream, bool)` 统一 ZIP 条目名称解码；默认随 archive 关闭输入流，`leaveOpen: true` 将流生命周期留给调用者。入口不替代调用者的路径、条目名和读取大小检查。

## 投影、存档和种子共用的预览控件

在现代工作台中，点击实例存档的名称可以预览世界，勾选框保留多选操作。「更多 → 种子探索器」可输入种子，也可以从存档工具栏带入种子。投影页保留方块统计和分层，地图页单独提供坐标、群系、结构、标记与自由飞行。

| 层 | 入口与职责 |
| --- | --- |
| [PCLLF.WorldPreview.Core](../src/Components/WorldPreview/Core/PCLLF.WorldPreview.Core.csproj) | 纯 `net10.0`。通过 `IWorldTileSource` 和 `IVoxelChunkSource` 读取地图数据。`BoundedVoxelVolume` 用于投影，`ChunkedVoxelVolume` 用于随视角移动的世界，两者由 `IVoxelFrameRenderer` 绘制。 |
| [SchematicKit](../src/Components/SchematicKit/Wpf/Rendering/VoxelPreviewSurface.cs) | 投影和地图共用 `VoxelPreviewSurface`，合并过期帧、处理静止精绘和图形资源释放。`VoxelMaterialLibrary` 从客户端、模组和 KubeJS 资源读取材质。 |
| [PCLLF.WorldPreview.Wpf](../src/Components/WorldPreview/Wpf/HybridMapViewport.cs) | `HybridMapViewport` 继承共用控件，叠加俯视瓦片、区块调度、点选和相机。可用时通过 D3D11 和 WPF 共享表面绘制，图形设备不可用时自动回退 CPU。 |
| [Main](../src/Shared/Desktop/Features/WorldPreview/GlassVoxelStage.cs) | `GlassVoxelStage` 统一场景裁剪和磨砂浮层。[宿主桥接](../src/Shared/Desktop/Features/WorldPreview/LauncherWorldApplication.cs)负责定位实例、Java 和贴图，管理生成子进程。 |

存档文件只读。种子叠层只填补未生成的区域，已经生成又被玩家挖空的位置保留原状。结构标记是预测位置。缺少对应客户端、运行库、映射或 Java 时，种子 3D 仍能显示估算地形。首次使用混淆版客户端可能需要联网下载并校验 Mojang 映射文件。

原版生成在独立临时目录内运行，关闭预览会回收 Java。加载世界生成数据与运行第三方模组是两个独立选项。后者需要用户当次确认，临时工作目录不能隔离模组访问本机文件的权限。标记位于 `%APPDATA%/PCL Living Fork/WorldPreview/pins.json`，地图缓存位于 `%LOCALAPPDATA%/PCL Living Fork/WorldPreviewCache`。

## 应用服务与状态归属

[主程序](../src/WPF/Host/LauncherEntryPoint.cs)在创建窗口前构造一次 [LauncherSession](../src/Core/PCLLF.Core/Source/Application/LauncherSession.cs)。[现代适配](../src/WPF/Modern/Main/Application/LauncherApplicationServices.cs)与[经典适配](../src/WPF/Classic/Main/Application/LauncherApplicationServices.cs)分别绑定本地 Loader、McInstance 和设置投影，不在模块之间转换同名页面或实例类型。

| 职责 | 会话状态与完成条件 |
| --- | --- |
| 任务、下载和安装 | `Tasks` 以操作 ID 和代次关联原生产者。`CancellationRequested` 表示取消已受理，只有终态且 `WorkloadActive == false` 才是收尾完成。界面退订不撤销文件操作。实例租约覆盖写入、回滚及迟到的旧工作线程 |
| 登录、皮肤和账号 | `Accounts` 在同一个代次锁内检查请求并提交资料。设备挑战、故障与选角只交付给活动窗口一次。快照只含状态和任务元数据。原有设置事务继续保存凭据，切壳不复制令牌 |
| 实例与设置 | `Selection` 发布一致的目录、卡片、实例与版本，拒绝旧扫描和错误游戏根。`Settings` 共享缓存和实例写入边界。偏好保存失败不得提前关闭原窗口 |
| 启动与游戏 | [LaunchRequest](../src/Core/PCLLF.Core/Source/Application/LaunchRequest.cs)绑定实例、游戏根、账号引用、Java 偏好、尺寸和目标。启动操作与游戏进程分别结算。`Games`、`ManagedGames` 和 `GameNotifications` 负责运行、终止、退出与效果归属，MMC 另等退出归档与 pin 收尾 |
| 备份、历史和克隆 | `Backups` 与 `Instances` 共用路径租约，恢复、迁移和克隆在文件提交前重新核对目录身份。失败优先保留原数据与无法确认归属的外来文件 |
| Agent、联机与更新 | 宿主持有一个 Agent 会话和 `Multiplayer`。原界面离开时移除订阅，保留对话、审批、房间和异步结果。更新策略、通道和下载校验共用 `Updates`，Windows 平台服务负责最后的替换 |
| 内容与预览 | `Content` 提供受限下载和图像校验。投影格式由 [SchematicKit.Core](../src/Components/SchematicKit/Core/SchematicKit.Core.csproj) 读取。受限标记解析、WebP 显示、渲染设备和返回导航由界面负责 |

[ShellSnapshot](../src/Core/PCLLF.Core/Source/Application/ShellSnapshot.cs)只包含可序列化的路由、选择、编辑对象、显示器、逻辑尺寸、焦点和滚动比例。未知页面回退首页。宿主保留原窗口和资源，等目标窗口已显示、内容渲染且页面挂载后再保存偏好、切换活动归属、释放原订阅。故障或超时恢复原窗口。业务交接信号在回退和成功时都会发出。

壁纸与本地皮肤服务在初始化 Application 前分流。LF 正常关闭可能直接终止进程，宿主在 `LegacyMainTermination.BeforeLogFlush`、`ProcessExit` 和返回路径共用幂等清理逻辑。

## 给两个界面增加同一项功能

先确定数据和操作归谁管理。文件校验、索引、缓存失效和事务放在 Core。两端如果能使用相同的流程，就让两个工程编译同一份控制器。控件类型、主题、导航与对话框不同的部分由各自的宿主绑定。

| 需要改什么 | 两端共用的入口 | 界面差异放在哪里 |
| --- | --- | --- |
| 游戏启动 | [启动流程](../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs) | [现代版](../src/WPF/Modern/Main/Modules/Minecraft/ModLaunch.Shell.cs) 和 [经典版](../src/WPF/Classic/Main/Modules/Minecraft/ModLaunch.Shell.cs) 的 `BindLaunchShell` |
| 资源列表、筛选和存档备份 | [资源页控制器](../src/WPF/Shared/ModernCore/Resources/ResourcePageController.cs) | [现代版](../src/WPF/Shared/ModernCore/Resources/ResourcePageController.Modern.cs) 和 [经典版](../src/WPF/Shared/ClassicCore/Resources/ResourcePageController.Classic.cs) 的提示与布局 |
| 模组搜索、筛选、批量选择和行操作 | [筛选与计数](../presentation/Mods/LegacyModPage.Filters.cs)、[按钮与依赖检查](../presentation/Mods/LegacyModPage.Commands.cs) | [现代版](../presentation/Mods/LegacyModPage.cs) 按页显示，[经典版](../classic/presentation/Mods/LegacyModPage.cs) 保留面板中的控件 |
| 模组文件 | [安装](../presentation/Mods/LegacyModPage.Install.cs)、[启用、禁用与删除](../presentation/Mods/LegacyModPage.FileActions.cs)、[更新](../presentation/Mods/LegacyModPage.Update.cs) | `LocalModPageRuntime` 绑定实例、弹窗、任务和列表。后台提交后回到调度器，先确认仍为原实例和原列表 |
| 模组依赖关系与检查结果 | [关系图](../src/WPF/Shared/ModernCore/ModDependencies/ModDependencyGraphController.cs)、[检查页](../src/WPF/Shared/ModernCore/ModDependencies/ModDependencyCheckViewController.cs) | [现代样式](../src/WPF/Shared/ModernCore/ModDependencies/ModDependencyDialogStyle.Modern.cs) 和 [经典样式](../src/WPF/Shared/ClassicCore/ModDependencies/ModDependencyDialogStyle.Classic.cs) |
| 启动器更新 | [版本选择与更新](../src/Shared/Desktop/Main/Modules/ModLauncherUpdate.cs)、[延后更新](../src/Shared/Desktop/Main/Modules/ModLauncherUpdate.Deferred.cs) | `ModLauncherUpdate.Shell.cs` 对接本界面的按钮、提示和进度 |
| 背景音乐 | [播放、歌单与切换界面时的交接](../src/Shared/Presentation/Shell/MusicRuntime.cs) | [经典版](../classic/presentation/Shell/MusicRuntime.cs) 连接原来的按钮，[现代版](../src/Shared/Desktop/Main/Glass/GlassMusicCapsule.cs) 显示播放器和歌单 |

例如，新增模组操作时可以先在 `LegacyModPage.Commands.cs` 中绑定行为。现代版的[工具栏](../src/WPF/Modern/Main/Glass/GlassResourceToolbar.cs)按标题实测宽度切换文字和图标，行内操作在可用宽度不足时由同一个按钮打开菜单。经典版使用自己的按钮与布局。用 [resource-toolbar](../tests/PCLLF.Native.Facade.Tests/ResourceToolbarChecks.cs) 检查长标题、隐藏后恢复、窄窗口和两端间距。

通过 MSBuild 的 `Compile` 和 `Link` 引用共享文件时，两个程序集各有自己的静态字段。跨窗口或跨进程必须一致的状态应显式交接或在共享存储中校验。比如 [资源更新锁](../src/Core/PCLLF.Core/Source/Resources/ResourceUpdateLocks.cs) 允许列表使用短期快照，替换前则必须取得目录写入权并重读配置。

增加共用功能时，在 [实际主程序回归注册表](../tests/PCLLF.Native.Facade.Tests/FacadeTestRegistry.cs) 对应的领域文件注册用例，使用两个宿主验证同一行为。无 WPF 依赖的规则可直接加入 [Core 测试](../tests/PCLLF.Migration.Tests/Program.cs)。若拆分了已有选组规则覆盖的文件，记得核对 [CI 路由](../scripts/Select-MigrationChecks.py)。

## 当前仍存在的宿主约束

- 两端保留兼容层的泛型 Loader、McInstance 和旧配置入口。主程序与预览控件继续使用 `Window`、`Dispatcher`、`ResourceDictionary`、BAML、WebP、视频和 D3D。无窗口程序不加载这些类型。
- 文件系统身份、排他替换、安全删除和受管进程证明按操作系统选择实现。平台不支持时显式拒绝操作。现有 MMC 正式执行需要 Windows，其他系统可核验已导入的计划。
- 命令行只在显式开发工作区写入数据。离线身份不写用户账号。微软授权、需要人为选择的修复、包命令和不支持的平台分别返回明确状态。详细范围见[第一阶段进度](PHASE1-PROGRESS.md)。

## 必须保持的行为

- 账号仍使用现行注册表隔离与事务规则，`Setup.ini`、游戏目录、备份位置和用户偏好保持兼容。
- 任务取消后，等待实际写入、流关闭、回滚及 worker 收尾完成，才能释放实例占用；界面关闭或进度停止不等于业务结束。
- 实例切换不改变正在执行操作的目标；游戏退出后的备份、个人设置与 Quick Play 收尾仍以真实进程状态为准。
- 七个 Core 嵌入资源继续由 `PCLCS.dll` 持有。各模块保留 WithEvents 绑定和自己的资源字典。
- 完整新 UI 上线时需整体核对功能入口、键盘操作、深浅色、最小窗口尺寸、任务进度、错误反馈和取消恢复，不能仅凭编译通过替代验收。

详细行为契约见 [文件任务与导航](file-task-progress-and-navigation.md)、[账号存储](microsoft-account-storage.md)、[整合包更新](modpack-update-ownership.md)和 [主题与更新](theme-and-update-channels.md)。

## PR #265 迁移对照

以下旧路径以 [dd3f264d](https://github.com/DDZmumo/PCL-Living-Fork/tree/dd3f264dc6a75c6760bf9862b5c53093baf9e1a4) 为准，仅供查找历史文件。当前命令见 [Avalonia 预览](../src/Avalonia/README.md) 和 [WPF 构建说明](BUILDING_MODERN.md)。[交付记录](PR265-REFACTOR.md) 列出验证范围和回退点。

### Avalonia 工程入口

三端在各自入口创建服务，经过 App 和主窗口传给工作台与运行时。Modern 与 Shared 负责界面，见[工作台页面与生命周期](../src/Avalonia/docs/WORKSPACE-PAGES.md)。Backend 与 Platform 保持无 UI 依赖。测试夹具归 `tests/Avalonia/Fixtures/`，平台脚本归 `tests/Avalonia/Scripts/`。九个项目保留原有程序集名。

| 旧入口 | 当前入口 |
| --- | --- |
| `avalonia/App/PCLLF.Linux.csproj` | [`src/Avalonia/Linux/PCLLF.Avalonia.Linux.csproj`](../src/Avalonia/Linux/PCLLF.Avalonia.Linux.csproj) |
| `avalonia/Avalonia.Modern/PCLLF.Avalonia.Modern.csproj` | [`src/Avalonia/Modern/PCLLF.Avalonia.Modern.csproj`](../src/Avalonia/Modern/PCLLF.Avalonia.Modern.csproj) |
| `avalonia/Avalonia.Shared/PCLLF.Avalonia.Shared.csproj` | [`src/Avalonia/Shared/PCLLF.Avalonia.Shared.csproj`](../src/Avalonia/Shared/PCLLF.Avalonia.Shared.csproj) |
| `avalonia/Backend/PCLLF.Desktop.Backend.csproj` | [`src/Avalonia/Backend/PCLLF.Desktop.Backend.csproj`](../src/Avalonia/Backend/PCLLF.Desktop.Backend.csproj) |
| `avalonia/Desktop.MacOS/PCLLF.Desktop.MacOS.csproj` | [`src/Avalonia/MacOS/PCLLF.Avalonia.MacOS.csproj`](../src/Avalonia/MacOS/PCLLF.Avalonia.MacOS.csproj) |
| `avalonia/Desktop.Windows/PCLLF.Desktop.Windows.csproj` | [`src/Avalonia/Windows/PCLLF.Avalonia.Windows.csproj`](../src/Avalonia/Windows/PCLLF.Avalonia.Windows.csproj) |
| `avalonia/Platform/PCLLF.Desktop.Platform.csproj` | [`src/Avalonia/Platform/PCLLF.Desktop.Platform.csproj`](../src/Avalonia/Platform/PCLLF.Desktop.Platform.csproj) |
| `avalonia/Tests/PCLLF.Linux.Tests.csproj` | [`tests/Avalonia/Backend/PCLLF.Avalonia.Backend.Tests.csproj`](../tests/Avalonia/Backend/PCLLF.Avalonia.Backend.Tests.csproj) |
| `avalonia/Tests.Desktop/PCLLF.Desktop.Tests.csproj` | [`tests/Avalonia/Windows/PCLLF.Avalonia.Windows.Tests.csproj`](../tests/Avalonia/Windows/PCLLF.Avalonia.Windows.Tests.csproj) |
| `avalonia/PCLLF.Linux.slnx` | [`src/Avalonia/PCLLF.Avalonia.slnx`](../src/Avalonia/PCLLF.Avalonia.slnx) |

### 公共组件、WPF 和命令行入口

下表按最长前缀匹配，数量不含后面的 13 个单独迁出文件。根解决方案保留原 GUID。`PCLCS/` 中的历史工程也随目录迁移，现代 Core 保持原程序集名和资源逻辑名。

| 旧前缀 | 当前前缀 | 文件数 |
| --- | --- | ---: |
| `modern/Core/` | `src/Core/PCLLF.Core/` | 2 |
| `PCLCS/` | `src/Core/PCLLF.Core/Source/` | 536 |
| `PCLLF.Agent.Core/` | `src/Core/PCLLF.Agent.Core/` | 39 |
| `PCLLF.MMCC.Core/` | `src/Core/PCLLF.MMCC.Core/` | 40 |
| `PCLLF.Headless/` | `src/Headless/` | 6 |
| `PCLLF.Platform.Windows/` | `src/Shared/Platform/Windows/` | 19 |
| `desktop/Host/` | `src/WPF/Host/` | 3 |
| `desktop/Wpf.Shared/` | `src/WPF/Shared/HostContracts/` | 7 |
| `desktop/Shared/` | `src/Shared/Desktop/` | 302 |
| `presentation/Shell/` | `src/Shared/Presentation/Shell/` | 9 |
| `PCLLF.WPF.Core/` | `src/WPF/Shared/ModernCore/` | 121 |
| `classic/PCLLF.WPF.Core/` | `src/WPF/Shared/ClassicCore/` | 23 |
| `modern/Main/` | `src/WPF/Modern/Main/` | 263 |
| `modern/Presentation/` | `src/WPF/Modern/Presentation/` | 1 |
| `classic/modern/Main/` | `src/WPF/Classic/Main/` | 368 |
| `classic/modern/Presentation/` | `src/WPF/Classic/Presentation/` | 1 |
| `PCLLF.WorldPreview.Core/` | `src/Components/WorldPreview/Core/` | 33 |
| `PCLLF.WorldPreview.Wpf/` | `src/Components/WorldPreview/Wpf/` | 8 |
| `SchematicKit/` | `src/Components/SchematicKit/Wpf/` | 11 |
| `SchematicKit.Core/` | `src/Components/SchematicKit/Core/` | 8 |

### 共享源码例外

查找文件时先匹配本表。每行只有一份物理源码，编译方保留各自的条件、分部类型与逻辑路径。WPF 的 `TextureAtlas.cs` 和渲染表面留在各自的 WPF 项目中。

| 原文件 | 当前文件 | 编译方 |
| --- | --- | --- |
| `SchematicKit/Assets/BlockColors.cs` | `src/Components/SchematicKit/Materials/BlockColors.cs` | SchematicKit Wpf、Backend |
| `SchematicKit/Assets/BlockNames.cs` | `src/Components/SchematicKit/Materials/BlockNames.cs` | SchematicKit Wpf、Backend |
| `SchematicKit/Assets/BlockModelLoader.cs` | `src/Components/SchematicKit/Materials/BlockModelLoader.cs` | SchematicKit Wpf、Backend |
| `SchematicKit/Assets/SchematicAssets.cs` | `src/Components/SchematicKit/Materials/SchematicAssets.cs` | SchematicKit Wpf、Backend |
| `SchematicKit/Assets/TextureAtlas.Rules.cs` | `src/Components/SchematicKit/Materials/TextureAtlas.Rules.cs` | SchematicKit Wpf、Backend |
| `SchematicKit/Assets/VoxelMaterialLibrary.cs` | `src/Components/SchematicKit/Materials/VoxelMaterialLibrary.cs` | SchematicKit Wpf、Backend |
| `desktop/Shared/Main/Application/WindowsGameResourceSampler.cs` | `src/Shared/WindowsGraphics/Diagnostics/WindowsGameResourceSampler.cs` | Classic Main、Modern Main、Avalonia Windows |
| `PCLLF.WorldPreview.Wpf/Gpu/D3D11Native.cs` | `src/Shared/WindowsGraphics/D3D11/D3D11Native.cs` | WorldPreview Wpf、Avalonia Windows |
| `PCLLF.WPF.Core/Glass/GlassCompositionHost.cs` | `src/Shared/WindowsGraphics/Composition/GlassCompositionHost.cs` | ClassicCore、ModernCore、Avalonia Windows |
| `PCLLF.WPF.Core/Glass/GlassDesktopComposition.cs` | `src/Shared/WindowsGraphics/Composition/GlassDesktopComposition.cs` | ClassicCore、ModernCore、Avalonia Windows |
| `PCLLF.WPF.Core/Glass/GlassWin10AccentHost.cs` | `src/Shared/WindowsGraphics/Composition/GlassWin10AccentHost.cs` | ClassicCore、ModernCore、Avalonia Windows |
| `PCLLF.WPF.Core/Glass/GlassWindowCloakWatch.cs` | `src/Shared/WindowsGraphics/Composition/GlassWindowCloakWatch.cs` | ClassicCore、ModernCore、Avalonia Windows |
| `PCLLF.WPF.Core/Glass/GlassBackdropRecovery.cs` | `src/Shared/WindowsGraphics/Composition/GlassBackdropRecovery.cs` | ClassicCore、ModernCore、Avalonia Windows |

`modern/BuildEvents/`、`modern/BuildResources/`、`modern/ThirdParty/`、`modern/Java/`、`Plain Craft Launcher 2/Resources/`、`classic/presentation/`、`MeloongCore/`、`native/`、`licenses/` 和既有脚本继续使用原位置。迁移清单工具保留旧路径映射，便于与 `docs/migration/source-inventory.baseline.json` 和 `docs/phase2/verification.json` 中的历史记录对照。

## 验证入口

新 WPF 工作台的内部壁纸材质、独立呈现树、命令与状态适配及检查入口见 [工作台界面](GLASS_UI.md)。

```powershell
python scripts/Test-LocalCi.py --suite headless --suite portable --suite architecture
python scripts/Test-LocalCi.py --suite shells
dotnet build PCL-Living-Fork.Modern.slnx --configuration Debug -nr:false
dotnet run --project tests/PCLLF.Migration.Tests --configuration Debug --no-build
dotnet run --project tests/PCLLF.Modern.Wpf.Tests --configuration Debug --no-build -- $PWD
$env:PCL_NATIVE_REPOSITORY_ROOT = $PWD.Path
dotnet run --project tests/PCLLF.Native.Facade.Tests --configuration Debug --no-build
```

纯业务测试现在引用 Core 工程，避免测试用源码副本与产品程序集脱节。`foundation` 组约束 Core 依赖和资源归属；WPF 组件测试核对适配库单向引用、真实图像解码和资源原始字节；Native facade 使用实际 Main 与新依赖图验证页面、任务和业务适配。

Core 的六个兼容资源通过[编译器响应文件](../src/Core/PCLLF.Core/CoreResources.rsp)声明，保留原始反斜线名称及大小写，防止构建工具在 Linux 上将逻辑名称改为路径分隔符。英文语言包由[工程文件](../src/Core/PCLLF.Core/PCLLF.Core.csproj)作为第七个资源嵌入。更换兼容资源时应同时核对响应文件及增量编译输入。清单核对使用实际 DLL 中的精确名称。

普通本地测试使用自有临时数据。`PCL_NATIVE_REPOSITORY_ROOT` 必须指向真实源码工作树，供 facade 的 `review-fixes` 组检查当前工作流。`account-ui` 需单独选择，默认 facade 不运行它；真实注册表迁移的 `registry-data`、冷启动与升级 smoke 仍要求其声明的隔离 CI 环境，不能通过伪造环境变量运行。GUI 组件、冷启动、真实账号、游戏启动和发布包的证据分别报告，命令存在不表示某次提交已通过这些检查。
