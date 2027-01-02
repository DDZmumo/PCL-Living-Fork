# PCL Living Fork · Avalonia 现代工作台

这份预览跟进上游 [avalonia-migration](https://github.com/DDZmumo/PCL-Living-Fork/tree/avalonia-migration) 的 C# 运行时。Linux、Windows 和 macOS 宿主共用 Avalonia 12.2.2 现代界面、.NET 10 和仓库里的 PCLLF.Core 与 PCLLF.Agent.Core。预览工程位于 `src/Avalonia/`。Linux x64（glibc）已验证 Minecraft 1.20.1 的原版、Fabric、Forge 和 NeoForge 试玩。Windows x64 已验证 Win32 窗口、独立 JVM 夹具和多种加载器的真实试玩，macOS arm64 已在 Apple Silicon 的 CI 环境打开本地 .app 并验证唤起与退出。Finder 人工操作、正式签名与公证另验。

[第三阶段进度](../../docs/PHASE3-PROGRESS.md) 记录 Windows 现代版的控件、启动和列表验证。在有 JDK 21 的 Windows 桌面运行 `python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release` 可复测。各端覆盖范围见[跨平台矩阵](docs/PHASE4-PROGRESS.md)。稳定 WPF 入口仍保留。

[Windows 28 项交接](../../docs/PHASE3-HANDOFF.md) · [实验版 32 组复核](docs/MAC-PARITY.md) · [随包导出](docs/BUNDLES.md) · [三、四阶段功能映射](../../docs/design-maps/AVALONIA_MIGRATION_MAP.md) · [自定义主页](docs/CUSTOM-HOME.md) · [迁移 Mac 实验设置](docs/MAC-MIGRATION.md) · [安装、升级与回退](docs/INSTALL.md) · [OptiFabric 重映射排障](docs/OPTIFABRIC.md)

## 运行时边界

- 三个入口负责选择窗口系统和渲染后端。Avalonia.Modern 创建一个 `DesktopRuntime`，页面从它读取当前目录和实例，提交选择、启动及取消操作。Avalonia.Shared 提供动画、基础控件和可回收的列表容器。
- `Backend/Runtime/DesktopRuntime.cs` 将桌面模型绑定到上游 `LauncherSession`。实例列表来自 `InstanceCatalogService`，目录切换、选择和过期扫描由 `InstanceSelectionApplicationService` 与 `LauncherSelection` 仲裁。每次启动绑定已选实例、有效游戏目录和本次启动设置。
- Avalonia 和 Headless 直接调用同一套 C# 服务，无需另开 CLI 进程。`JavaCatalog` 探测和筛选 Java，`GameManifestRules` 解析版本规则和参数，`DependencyReview` 检查模组。启动前检查目录身份、未完成的安装和整合包事务，并按清单校验实际使用的依赖、客户端、资源索引和日志配置文件。
- `LauncherTaskRegistry` 记录任务和取消状态。`GameProcessRunner.RunAsync` 负责启动、读取两个输出流、识别就绪、停止和退出。桌面适配层保留试玩限制、登录参数、逐行日志脱敏、窗口标题和优先级。
- 普通游戏目录遵循原有结构。完整的 `InstalledGameService.LaunchAsync` 需要专门初始化的 `LauncherWorkspace`。桌面端复用其中的只读校验，不给现有目录写入 `.pcllf-headless` 标记。三端均可预检本地 MMC/Prism ZIP，使用可信 Java 导入新实例。启动前核对实例身份、文件摘要和 JVM 架构。更改组件、修复投影、应用更新前先预览，保留回退记录。外部命令需要单独授权。
- `tests/Avalonia/Backend` 可在无图形环境运行。发布时 `package.py` 遍历每个宿主的运行时依赖，发现业务层间接引用 Avalonia 或宿主时会中止打包。

## 运行

解压自包含的测试包，在 PCLLF 目录下运行。包内不含 Java、Minecraft 或游戏资源。

```sh
tar -xzf PCLLF-linux-x64.tar.gz
cd PCLLF
./PCLLF.Linux
```

Windows 自包含预览包随附 .NET 10，解压后双击 PCLLF 文件夹中的 PCLLF.Desktop.Windows.exe。保留同目录的 DLL 和许可文件。普通 Windows 预览包和 macOS 框架依赖包需要安装对应架构的 .NET 10 Runtime。分别解压到独立目录，进入对应的 PCLLF 文件夹后运行下列命令中的一条。可另选自包含 macOS .app 测试包，尚无正式分发签名或公证。

```sh
.\PCLLF.Desktop.Windows.exe
dotnet PCLLF.Desktop.MacOS.dll
```

Windows 预览的配置和数据位于 `%APPDATA%\PCLLF\ModernPreview`，缓存、日志和运行时文件位于 `%LOCALAPPDATA%\PCLLF\ModernPreview`。macOS 以 `~/Library/Application Support`、`~/Library/Caches`、`~/Library/Logs` 下的 `PCLLF/ModernPreview` 为根目录。两端默认都使用预览目录内的 game 文件夹。三端均可通过绝对路径环境变量 `PCLLF_PREVIEW_HOME` 指定独立的配置、数据、缓存、日志、运行时和默认游戏目录。手动选择的游戏目录仍然生效。

### 沿用 Windows 启动器设置

检测到本机 PCL-LF 的可用配置时，预览版会询问是否导入。也可在「设置 → 通用 → 设置文件 → 导入设置」选择「从本机 PCL-LF 导入」，或选择原启动器程序及其旁边的 `PCL/Setup.ini`。导入前会列出配置项、游戏目录和 Java 候选数量。原有注册表和配置文件保持不变。设置了 `PCLLF_PREVIEW_HOME` 时跳过自动检测，手动选择文件也不会读取系统注册表和用户的 Java 配置。

导入只复制支持的设置。游戏目录指向原位置，之后对实例、模组和存档的操作会作用于这些文件。请先确认目录。未验证的 Java 路径需要手动确认。在「设置 → Java」可调整优先级，点击「下载 Java」进入独立页面，按 Esc 返回原列表。Windows x64 可选择安装到启动器目录、仅保存 ZIP 或获取受支持发行版的官方 MSI。MSI 会验证发布者签名，只有用户勾选静默安装并确认后才会请求系统安装。使用自动选择或版本范围却没有匹配项时，启动器会先重新搜索，再尝试校验和安装 Mojang 运行时。指定 Java 和实例目录模式不会被自动替换。

Windows 的「启动选项」提供最大化游戏窗口和游戏就绪后立即关闭启动器的选项。立即关闭后，启动器不再监视崩溃或继续修改游戏窗口标题。MMC、联机和有后台任务的会话仍会保留必要的进程管理。

Windows 默认保留 GPU 渲染。显卡驱动不兼容或希望减少图形内存时，可用 `PCLLF.Desktop.Windows.exe --software` 测试软件渲染。软件渲染可能增加滚动和动画的 CPU 开销。游戏就绪且启动器失焦后会暂停动态壁纸，延迟回收可重建的缓存，切回后恢复。

### Windows 现代界面预览

请从解压目录运行 EXE，保留旁边的 DLL 和资源文件。按实例列表中的齿轮进入实例管理。在「设置 → 内存分配」切到「自定义」后可以拖动滑块，选择「跟随全局」可恢复继承。实例「导出」提供 ZIP 和 MRPACK 两种格式，暂不附带启动器。私人备份可能包含账号信息，请勿对外分享。

### Windows 三界面对照预览（可选）

仅供本地对照。安装 .NET 10 SDK 和 Windows 桌面运行时后，从仓库根目录执行以下命令。重新构建时可用 `--output` 指定另一个新目录。

```powershell
python -B src/Avalonia/windows_preview.py
& .\src\Avalonia\artifacts\WindowsWorkbenchPreview\PCLLF.Desktop.Windows.exe --workbenches
```

`--workbenches` 直接进入「设置 → 个性化 → 界面样式」，省略后从主页启动。选择 WPF 现代版或 PCL 经典版，待窗口就绪后 Avalonia 隐藏。从 WPF 的「界面样式」选择 Avalonia 即可返回。再选同一界面会恢复原窗口。两种 WPF 界面继续沿用原有的切换和偏好设置。直接关闭 WPF 会结束该次 WPF 会话。

请保留预览目录中的 `Wpf` 子目录。两个进程各有一套会话，账号、未完成任务和配置不会跨进程传递。游戏、任务、登录或联机占用期间请先完成操作再切换。普通发布脚本 `package.py` 保持 ModernOnly。随整合包导出的独立启动器不启用跨工作台切换。按照[第三阶段方案](../../PHASE3-WINDOWS-AVALONIA.md)，经典版继续使用 WPF。

在 WPF 窗口中再次启动同一配置的 Avalonia 时，会唤回当前 WPF 窗口。只转发唤回请求，文件路径和页面参数不会传给另一个进程。要打开整合包或跳到指定页面，请先切回 Avalonia 再操作。

仅在 `WorkbenchPreview=true` 时，Windows 宿主才编译 `WindowsWorkbenchLink`。Avalonia 现代工作台与 WPF 的经典版、现代版共用 [ShellStyleLayout.cs](../Shared/Desktop/Main/Glass/ShellStyleLayout.cs) 中的缩略图几何数据，各自使用本端控件绘制。

切换前请先处理弹窗，退出种子、存档或投影预览，并等待读取和渲染任务结束。Avalonia 会在 WPF 就绪时再次检查。若此时弹出重命名等对话框，Avalonia 会保留输入和焦点，空闲的 WPF 窗口会自动收起。若两边都有待处理的操作，两个窗口都会保留。处理完成后，从 WPF 的「界面样式」选择 Avalonia 即可恢复正常切换。

在 Windows 桌面将 `JAVA_HOME` 指向 JDK 21 后，运行 `python -B src/Avalonia/windows_preview.py --test` 即可独立复测，无需预先打包。测试使用临时数据，覆盖两套 WPF 个性化页、跨进程往返、等待期间的弹窗、预览取消与资源释放。目标页面恢复失败时，Avalonia 保留当前页面和键盘焦点，可再次选择。

### 实例资源页

模组、资源包、光影包及投影共用搜索栏、筛选、排序和分页控件。默认每页 30 项，可以在底部切换显示数量或选「全部」。需要检查更新时，点击工具栏的刷新图标。仅向 Modrinth 查询未锁定文件的版本，不会自动安装。

批量删除前请检查所选文件。各文件依次交给系统回收站，取消或失败时，已经完成的项目留在系统回收站，未处理的项目留在原处。更新替换成功时，旧版原件会按批次打包在同一个目录中交给系统回收站。若更新无法回滚，按提示检查暂存目录，再决定保留哪一份。

## Linux 操作

1. 点击启动卡片左下角的方格，选择含有 `versions`、`assets`、`libraries` 的可信游戏目录。默认扫描 `~/.minecraft`。从 Windows 沿用的实例还需要 Linux 版原生库。
2. 在「设置 → Java」选择与实例匹配的 x64 Java，或输入可信的 `bin/java` 绝对路径并验证。扫描会执行 JAVA_HOME、PATH 和 /usr/lib/jvm 下的候选 Java。右下角齿轮打开当前实例的设置，可单独指定 Java、内存和全屏。
3. 回首页点击「启动游戏」或按 Enter。准备阶段按 Esc 取消启动。实机验收基准为 1.20.1 和 Java 17。离线登录沿用 WPF 的启动判断。当前系统或 UI 区域为中文，或此预览档案有成功的 Microsoft 正版登录记录时，使用离线角色。其余情况先显示「正版验证」，点「试玩」才会启动受限的单人试玩，点「返回」不启动。预览版不会导入 WPF 的登录记录、令牌或离线登录授权。点击加号展开检查模组依赖、自动补全依赖和启动日志。正常退出请使用游戏菜单，强制停止可能丢失进度。
4. 点击头像打开「游戏账号」。用拖动、滚轮、圆点或箭头翻页，点击后排卡片可预览，选择「使用此账号」才会切换。最后一张卡片可添加账号。卡片左上角可选择背景，右键还原。点击 UUID 可复制完整值，离线档案的铅笔可修改或还原 UUID。离线档案的默认 UUID 按玩家名生成，变更可能影响存档中的玩家数据。左侧衣服按钮打开皮肤库，可旋转预览、导入并为离线角色选择皮肤或披风。用 Java 8 及以上启动普通或 MMC 实例时，启动器会为已选外观开启临时本机服务，随游戏退出。仅对这个离线角色生效，试玩限制不变。外置登录可按站点记住一个角色并手动恢复，不保存密码。皮肤操作取决于站点提供的能力。
5. 按 Ctrl+1 至 Ctrl+7 分别打开主页、资源中心、收藏、联机、设置、更多和账号。Esc、Alt+左箭头和两个鼠标侧键可返回，F5 刷新。主栏目返回首页，嵌套页面返回来源页。在原版游戏或实例列表按 Ctrl+F 定位搜索框，实例搜索框内按 Esc 先清空搜索。F11 切换隐藏实例的显示，F12 临时显示隐藏内容。点击侧栏底部箭头展开导航。拖动壁纸或左上角标志移动窗口，双击可最大化或还原。拖动边缘调整大小。「设置 → 个性化」可关闭页面切换动画。
6. 在「选择实例」单击实例进入首页，齿轮打开实例管理，右键正常实例进入设置，右键异常实例打开目录。心形按钮切换收藏，删除先确认完整路径，再由 `gio trash` 移入桌面回收站。可从概览隐藏实例。文件夹右键菜单支持打开、刷新、改名、复原名称和移出列表。新建文件夹时输入绝对路径并回车。
7. 「设置 → 启动选项」可调内存、窗口尺寸、进程优先级和可见性。自定义游戏标题依赖 X11 或 XWayland 和 `/usr/bin/xdotool`。系统不允许提高优先级时保留原值并记录日志。勾选「显示启动日志」会打开独立窗口。
8. 首页切换到「Living」后，点击予生可互动，点击快捷提问会填入草稿。Enter 发送，Shift+Enter 换行。回复时可追加问题或停止回复。完整回复会排版标题、列表、表格和代码块，代码可单独复制。右上角可新建、切换或删除对话。「更多 → LivingAgent」提供服务预设、本地部署和自定义 OpenAI 兼容或 Anthropic 接口。密钥默认仅供当前会话使用，可手动存入系统凭据服务。聊天记录仅保留在当前进程。地址、模型、推理强度、形象开关和附加指令随配置保存。上下文用量是估算值。
9. 用加号或行首、空格后的 @ 选择附件。每条消息最多四个附件，支持 UTF-8 日志和配置文件（每个 128 KiB 以内）及 PNG、JPEG、WebP 图片（每个 4 MiB 以内）。当前对话中的文字、指令和附件会随请求发给所选服务。默认询问附件发送权限，选择「帮我批准」可直接发送手选文本，「完全访问」可直接发送所有手选附件。批准模式会保存。请先移除文件中的凭据和个人信息。

## 使用范围

- 资源中心列出 Mojang 的版本清单，按正式版、预览版、远古版和愚人节版分组。支持原版、Fabric、Forge、NeoForge、Quilt、LiteLoader 和部分 OptiFine 版本。切换 Minecraft 版本会重新核对加载器。添加 Fabric API 或把 OptiFine 作为模组安装时使用独立实例。Forge 与 NeoForge 使用校验过的官方安装器，在临时目录中生成支持库。安装器使用临时启动器配置。若 `HTTPS_PROXY` 为不含凭据的 HTTP 代理，且 `NO_PROXY` 是可转换的主机列表，安装器会使用对应的 Java 代理参数。证书校验失败时请检查安装器所用 Java 的信任库。缺少已记录的生成文件时可以重新补全，已有同名文件内容冲突时保留原件。部分历史版本、特殊版本和组合仍不支持自动安装。预览版默认跳过游戏音乐和唱片资源。
- 社区资源默认使用 Modrinth。可在启动前设置 `PCL_CURSEFORGE_API_KEY`，再选择 CurseForge 或全部平台。密钥只用于官方接口，预览版不将它写入设置、分享码或游戏环境。没有密钥时，地图搜索可打开 CurseForge 网页，下载的 ZIP 可从存档管理导入。浏览项目会加载相应平台的图标。
- 本地 Mod、资源包和光影的更新检查会跳过锁定项。Modrinth 查询会发送文件 SHA-512 和游戏版本。已配置密钥时可单次选择 CurseForge，提交文件指纹和游戏版本。两个平台各自查询，不自动转发给另一方。确认更新前请核对平台及文件，旧版将移入回收站。
- 可按版本、加载器和分类筛选，查看文件和依赖，批量安装或分享收藏。取消收藏后保留备注，分享前请检查导出的备注。自动补全 Modrinth 前置会把本机模组的 SHA-512 交给该平台查询。CurseForge 文件从项目记录核对编号和摘要。只安装信任的内容。
- Mojang 为默认目录和文件源。目录和文件可分别选择 BMCLAPI。可单独另存支持的组件。在「任务管理」可以暂停、继续或取消正在传输的文件。暂停仍占用目标实例，系统安装器和文件提交阶段不能暂停。
- 支持预检 Modrinth、CurseForge、MMC 和 Prism 的包。核对 MMC 或 Prism 原包时，自动匹配会向 Modrinth 发送原 ZIP 的 SHA-512。也可手填 Modrinth 或 CurseForge 项目和版本编号，只在本地比对原件。来源、版本和本地修改会影响可用的更新方式。Quilt 变更只可安装为新实例。导出模式、随包程序和权限见[随包说明](docs/BUNDLES.md)。
- 游戏目录可切换、搜索和记住实例。实例页的「修改」把新配置安装到单独的实例，原实例不变，存档和模组不会自动复制。「基础设置同步」以当前实例为目标，保存前需确认。实例页还提供备注、收藏、Mod 启停与依赖检查、文件导入、按键、存档、截图、备份、克隆和导出。存档与实例还原会生成副本。共用游戏目录的存档和 Mod 也会共享，备份这种实例时请单独备份存档。资源包和光影更新保留本地文件名，以免游戏丢失已启用的选择。删除模组和资源会请求系统回收，失败时停止。旧预览产生的 `.pcllf-trash` 目录不会自动清理，若需找回旧文件，请在文件管理器中显示隐藏文件。
- 联机页可选装 Terracotta 0.4.2。Windows、Linux x64 和 macOS arm64 按平台选择组件，校验压缩包和可执行文件的 SHA-256。上游新版需确认后安装。macOS 只取 arm64 可执行文件，使用独立的临时 HOME，不运行 .pkg、不注册系统服务。创建或加入房间需显式操作。点击网络诊断后会连接公共节点及 STUN 服务。试玩模式不启用多人游戏。光环进场后停止旋转，准备或连接时持续旋转。关闭界面动画可跳过动效。
- Java 按主版本分组。可调整启动优先级或手动指定路径，刷新会重新发现仍存在的 Java。预览版能补全官方运行环境，也可按发行商和架构搜索。Linux x64 和 macOS arm64 可安装经核验的受管归档，删除前复核文件。Windows 安装系统 Java 需要验证安装包与发布者，安装和提权由系统处理。
- Microsoft 设备码登录需提供获授权的公共客户端 ID。在登录页选择「配置 Microsoft 应用」，或留空并在启动前设置 `PCL_MS_CLIENT_ID`。登录时尝试从 Minecraft 官方纹理服务读取当前皮肤。默认使用会话登录，可选择将刷新令牌保存在 [系统凭据服务](../../docs/microsoft-account-storage.md) 中并手动续期。服务不可用时仍能进行会话登录。未验证的账号不能快速进入指定世界或服务器。
- Living 输入框的「＋ → 本地检查」可查看当前实例的日志错误摘要、模组依赖或目录计数，无需配置模型。日志检查读取最近崩溃报告开头及 latest.log 末尾各最多 128 KiB，只摘取部分错误行。自动过滤可能遗漏隐私内容，加入草稿前请检查。「＋ → 排错技能」可选内置指南或自定义技能。在「更多 → LivingAgent → 扩展」打开技能目录，每个子目录存放一份 `SKILL.md`，目录名与文件头中的 `name` 一致。手动选择、预览并加入草稿后，文本随对话发送。MCP 服务需要审阅配置并确认连接，工具调用需另外确认。
- 「工具百宝箱」提供今日人品、启动器内存整理、清理 30 天前的压缩日志和自定义文件下载。清理先确认，然后使用桌面回收站。Windows 专属彩蛋不可用。更多页还提供种子与存档元数据和投影文件。三维世界和投影编辑器尚未移植。英文沿用 Core 翻译，尚未覆盖所有 Linux 文案。更新页仅查看上游发布信息。
- 「更多 → 帮助与信息」可以搜索随程序附带的帮助、按分类浏览友情链接、查看鸣谢与离线许可。帮助正文支持常见卡片、图片和站内跳转，仅解析受支持的标记。部分示例中的启动游戏、下载文件等操作尚未接入。
- 「日志」分开显示上次游戏运行和本次及此前四次启动器日志。异常退出后可点击「本地分析异常退出」，只读取该次运行记录中的游戏输出、游戏日志、崩溃报告和 JVM 错误，不发送给模型。选择对应的导出按钮可在本地保存 ZIP。提交反馈前请检查压缩包内容，自动脱敏可能漏掉模组输出中的个人信息。

在虚拟机上可用 `./PCLLF.Linux --software` 强制启动器以软件方式渲染，不会改变游戏的渲染方式。桌面需提供 X11 或 XWayland、Fontconfig、libICE、libSM、中文字体和可运行游戏的 OpenGL 环境。文件选择优先使用 XDG Desktop Portal，打开目录和网站使用 xdg-open。实验性的 `./PCLLF.Linux --wayland` 要求可用的 Wayland 会话，游戏本身仍可能需要 XWayland。

## 三端桌面能力

- 仅使用当前预览配置。再次启动会唤起已有窗口。`pcllf-preview://open/help` 等已登记的路由可打开对应页面，`.mrpack` 只转到预检。关联与安装方式见[安装说明](docs/INSTALL.md)。
- 系统通知默认关闭。在「设置 → 通用」可测试通知，启用后只在隐藏或最小化时报告队列结果。Linux 使用 notify-send 或会话总线，macOS 使用系统通知脚本，Windows 使用系统托盘提示。桌面服务不可用时仍可查看任务页。
- 选定本机 Java 和离线角色后，在实例概览导出 `.bat`、`.sh` 或 `.command`。请先退出同一配置的桌面，再运行脚本。脚本仅携带宿主路径和本次导出的标识，不存账号或 JVM 参数。配置变化后需重导，试玩限制继续生效。
- 音乐使用 Windows WaveOut、Linux SDL2 和 macOS AudioQueue。Linux 可选 libsndfile，Mac 可用系统解码器。视频壁纸使用 Windows Media Foundation 或用户自行安装的 FFmpeg（Linux 的 `/usr/bin`、`/usr/local/bin`，Mac 的 `/opt/homebrew/bin`、`/usr/local/bin`）。解码器缺失或超时时恢复静态背景。预览包没有捆绑 FFmpeg。
- 世界与投影共用 CPU 渲染和材质解析。Windows 可用 D3D11，三端提供对应架构的 cubiomes 种子预测库，缺少该库时仍可查看存档及史莱姆区块。种子预测结果仅供参考。需要实际地形时，可在三维预览中确认「生成真实区块」。这会使用本地原版游戏文件和 Java，缺失的映射文件需联网获取。取消或失败时保留原预览。

## 文件位置

| 内容 | 遵循 XDG 的默认路径 |
| --- | --- |
| 游戏目录、Java 路径、试玩名称和主题 | ~/.config/pcllf/settings.json |
| 实例选项、收藏、账号和界面偏好 | ~/.config/pcllf/workspace.json |
| 最近一次游戏输出 | ~/.local/state/pcllf/logs/latest.log |
| 游戏运行记录及启动器日志 | ~/.local/state/pcllf/logs/ 下的 LastGameRun.json、LF_log1.txt 至 LF_log5.txt |
| 还原点与导出 | ~/.local/share/pcllf/backups、~/.local/share/pcllf/exports |
| 皮肤与联机组件 | ~/.local/share/pcllf/skins、~/.local/share/pcllf/Terracotta |
| 临时原生库和整合包缓存 | ~/.cache/pcllf/ |
| 联机组件握手文件 | $XDG_RUNTIME_DIR/pcllf/runtime/Terracotta，未设置时使用 ~/.cache/pcllf/runtime/Terracotta |

## 从源码构建

在仓库根目录准备 .NET 10 SDK，初始化 MeloongCore 子模块。首次还原需要 NuGet 网络访问。打包脚本需要 Python 3.10 或以上版本。独立解决方案保留原来的文件名。

```sh
git submodule update --init MeloongCore
dotnet build src/Avalonia/PCLLF.Avalonia.slnx
dotnet run --project src/Avalonia/Linux
dotnet test tests/Avalonia/Backend
bash src/Avalonia/build.sh
```

单独构建自包含的 Windows x64 预览包可运行 `python src/Avalonia/package.py --rid win-x64 --windows-self-contained`。生成的 ZIP 与校验清单带有 `-standalone` 后缀。HarmonyOS Sans SC 已作为未修改的字体资源嵌入现代界面，完整协议见[字体许可](../../licenses/HarmonyOS-Sans.txt)。游戏输出保留等宽字体。

macOS 本地测试应用使用 `python3 src/Avalonia/package.py --rid osx-arm64 --macos-app`。Linux x64 默认自包含。三端包内都有 `preview.json` 校验清单。

运行 `python3 src/Avalonia/package.py` 一次发布三个预览宿主，也可传入 `--rid linux-x64`、`--rid win-x64` 或 `--rid osx-arm64` 生成单端包。脚本检查平台后端、运行时类型和各包中的共享程序集哈希，输出预览包及校验清单到 `src/Avalonia/artifacts/`。已有发布目录可用 `--published 目录` 校验，目录结构为 `<目录>/<rid>/PCLLF/`。

设置 `PCLLF_TEST_JAVA=/绝对路径/bin/java` 可额外实测 Java 17。设置 `PCLLF_CATALOG_TEST=1` 会连接 Mojang、Fabric 和 Modrinth 进行目录测试。`bash src/Avalonia/build.sh` 执行测试并生成 `src/Avalonia/artifacts/PCLLF-linux-x64.tar.gz`，输出 SHA-256。构建产物用于本地验证，分发前应核对仓库许可和各依赖声明。

## 维护与验收

Backend 还使用 Core 的 McVersion、OfflineLoginPolicy 和 SkinLibraryStore。Platform 提供系统目录、Java 位置、原生库选择及桌面能力。陶瓦组件按操作系统和架构选择，未支持的平台不会运行其他平台的程序。账号页的「登录网络诊断」复用 Core 的 MicrosoftLoginNetwork，按需探测 Microsoft、Xbox 和 Minecraft 服务，无需登录。

界面回归需要 xdotool、xprop、ImageMagick 和 Python Pillow。workbench_x11.py 使用临时 XDG 目录和空白实例，不启动游戏、登录或创建房间。普通回归覆盖账号、设置和导航。联网回归按 125% 缩放访问 Mojang 和 Modrinth。外观回归检查人物预览、旋转、应用、重命名及还原。需要额外测试登录网络诊断时，为外观回归添加 `PCLLF_LOGIN_DIAGNOSTICS_UI=1`。

Living 回归使用本机回环地址上的临时模拟接口，不需要模型密钥。它验证空白页、快捷操作、流式回复、排队、取消、历史记录、设置及联机光环进场的连续帧。

在当前 X11 前台运行时，将 `PCLLF_FOREGROUND_VT` 设为该桌面对应的终端名。脚本会移动鼠标并发送按键，窗口失去焦点或活动终端改变时会停止后续输入。未指定该变量时，CI 使用独立的 Xvfb。

```sh
export PCLLF_FOREGROUND_VT="$(cat /sys/class/tty/tty0/active)"
python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
PCLLF_INFORMATION_UI=1 python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
PCLLF_RESOURCE_UI=1 python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
PCLLF_LIVING_UI=1 python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
PCLLF_APPEARANCE_UI=1 python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
```

`PCLLF_INFORMATION_UI=1` 检查帮助详情和返回、搜索及清空、日志空状态、友链分类和离线许可展开。

要在资源回归里实际下载并安装原版 1.20.1，可执行以下命令。请将 `/path/to/game` 替换为可信的本地缓存目录。脚本把该目录的 `assets` 和 `libraries` 复制到临时目录，再联网补齐文件。它会检查重名提示、改名安装、暂存文件清理和首页自动选中，结束后清理临时副本。该测试不启动游戏。

```bash
PCLLF_INSTALL_CACHE=/path/to/game PCLLF_RESOURCE_UI=1 python3 tests/Avalonia/Scripts/Linux/workbench_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux src/Avalonia/artifacts/screens
```

真实试玩检查使用同一前台终端变量。运行 `python3 tests/Avalonia/Scripts/Linux/demo_x11.py src/Avalonia/Linux/bin/Release/net10.0/PCLLF.Linux /path/to/.minecraft /path/to/java17/bin/java src/Avalonia/artifacts/screens`，脚本仅复制原版 1.20.1 的 JSON、JAR、依赖及资产到临时目录，验证游戏进程、试玩参数、主菜单截图和退出。退出后核对运行记录中的进程、版本、结果及退出码，再截取日志页。运行前请确认有足够的复制空间。

在 GNOME、KDE Plasma 和 Xfce 上分别检查明暗切换、缩放、中文输入、文件选择和 Java 检测。使用完整的 1.20.1 原版实例，分别检查符合离线条件的启动和选择试玩后的主菜单，正常退出后应能再次启动。缺少依赖或选择 Java 21 时应显示错误。原生 Wayland 与 XWayland 的结果分开记录。
