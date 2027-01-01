# 第一阶段进度 · 业务与 WPF 解耦

2026-12-30 · [方案与验收口径](../PHASE1-WPF-DECOUPLING.md) · [程序集边界](ARCHITECTURE.md) · [本地构建](BUILDING_MODERN.md)

| 里程碑 | 本轮交付 | 后续验证 |
|---|---|---|
| M1 | 双端编译归属、平台入口和五条业务流程已建档。七个项目逐项复核关注范围内的导入，详见[语义清单](phase1/boundaries.md) | 每次调整项目引用、共享源码或宿主后重跑两份清单 |
| M2 | 共用实例目录读取、分类、排序与候选选择。两个 Main 的发布和缓存与独立入口对照通过。同一份 DLL 已在 Windows 和 Linux 验证 | 继续核对不同文件系统上的运行结果 |
| M3 | 共享真实任务登记、代次取消、写入租约和最终收尾 | Windows 实际任务栏、MMC 提交边界 |
| M4 | 目录身份、选择投影、设置事务、Java 查找及普通和 MMC 启动输入 | Windows 注册表、系统 Java 和 DPI |
| M5 | 登录代次、设备授权、取消、回退与皮肤身份 | 真实授权另验 |
| M6 | 依赖决定、受控 JVM、普通及受管会话和退出通知 | 真实游戏、GTNH、Windows 进程组 |
| M7 | 资源检索、下载、整合包、确认后复查与文件回滚 | Windows 真实占用、两端 UI 操作 |
| M8 | 平台契约、无 WPF 的 Windows 实现和 Linux/macOS 文件保护 | Windows 系统能力实测 |
| M9 | 备份、克隆、历史、崩溃报告、更新、收藏、联机、Agent 与预览下沉 | 真实网络组件、窗口和图形设备 |
| M10 | CLI、真程序集检查、无界面回归与 Windows 检查入口 | [第二阶段](PHASE2-PROGRESS.md)记录双端发布与 Windows 缺口 |

> 最新实现见下文「Mac 交接后的实施记录」。其前各节保留交接时 M1/M2 的工作区、测试与估算，列出的 Windows 历史结果归原开发机。

## Mac 开发机交接（历史基线）

此分支在 [#263](https://github.com/DDZmumo/PCL-Living-Fork/pull/263) 的基础上包含开发机原有的 224 项改动。主线和本分支的代码归属有所不同。下文基线清单中的经典启动与工具箱历史链接指向 `3ee790ff`，当前分支由[经典 Main](../src/WPF/Classic/Main/PCLLF.Classic.csproj)链接[共享启动源码](../src/Shared/Desktop/Main/Modules/Minecraft/ModLaunch.cs)，两边保留各自的 `ModLaunch.Shell.cs`。经典 Presentation 也链接了[工具箱实现](../presentation/Pages/Auxiliary/LegacyToolboxPageRuntime.cs)。

在 Mac 上使用 .NET 10 SDK、Git 和 Python 3，从仓库根目录验证无窗口入口。

```sh
git submodule update --init --recursive
python3 scripts/Test-LocalCi.py --suite headless
python3 scripts/Test-LocalCi.py --group foundation
```

交接时下一步为 M3 统一任务、取消和实例锁。现行无窗口验证另需本地 JDK，运行范围见[构建说明](BUILDING_MODERN.md)。

## 工作区与基线

- 在仓库指定的共享 `main` 工作区实施。开始时本地和远端为 `3ee790ff3d450f2a259200593214abf8a4e140b0`，已有 224 条工作区变更。下文的本地统计和历史回归保留当时的测量结果。PR 以该提交为父提交，只包含本轮文件和审查修复，不带入先前的工作区变更。干净检出的编译归属与本地统计的差异见[程序集清单](phase1/assemblies.md)。没有创建额外工作树或操作用户游戏目录。
- SDK 10.0.403，Shared 子模块 `c774ae4c85fd94e0eaa171db21e78a65870df19b`。实验分支为 `58ee3737e3e42649b3974fc0ae5c957619085f18`，共同祖先 `c28029915cf46398ed93804426d98173a5674f8a`。主线与实验分支分别独有 10、12 个提交。仅用 Git 读取对照。
- 本机证据集中在 Git 忽略的 `artifacts/phase1/`。其中 `initial-status.txt`、`baseline.tree` 与 `pre-m1-work.patch` 标记起点。旧普通 Release 的 PDB 与本次改动前七个主体工程的 1,700 项非生成 C# 输入一致。八个过期的旧 local-ci 程序集未作为对照。

## M1 清单

| 入口 | 状态与副作用 | 主要迁移目标 |
|---|---|---|
| [工程与资源](phase1/assemblies.md) | 实际 Compile、Link、别名、程序集、生成源码和资源 | 分开维护编译图与运行时引用图。两个 Main 即使编译同一文件也各持一份静态状态 |
| [源码边界](phase1/boundaries.md) | M1 的 938 个物理文件中 237 个被多项目编译，1,175 份源码记录逐项核对 PDB | 316 处可重新赋值静态字段和 214 处原生入口按用途跟进。只读字段指向的可变对象也保留在清单中 |
| [启动](phase1/launch.md) | 选择、参数、Java、启动目标与游戏进程 | M4、M6 在请求创建时固定运行目标，区分窗口当前选择 |
| [账号](phase1/accounts.md) | 提供方、授权回调、刷新与凭据写入 | M5 用可控 HTTP 和延迟返回验证旧请求不会覆盖新账号，保留 #260 |
| [取消与任务](phase1/tasks.md) | 注册、进度、取消、实例锁与实际收尾 | M3 建立一个任务结束判据，验证重复取消和跨界面切换 |
| [下载与安装](phase1/installation.md) | 下载、校验、落盘、临时目录与刷新 | M7 模拟中断、占用及回滚，核对旧实例仍可用 |
| [退出](phase1/exit.md) | 子进程、崩溃报告、MMC 会话与窗口关闭 | M6、M9 核对关闭请求和最后一个会话并发退出 |
| [实验分支](phase1/mac-comparison.md) | 实验分支命令、业务差异、测试和许可 | 只吸收经过主线验证的业务行为，保留既有 MMC 事务和平台差异 |

扫描脚本的符号数量是待核查位置。页面名、设置键和静态字段需要结合真实调用链判读。M2 后同范围有 940 个文件，未归属文件为 0，UI 符号、原生声明及静态字段计数均未增加。Headless 在该统计范围以外，单独检查其项目引用、运行时依赖和执行行为。M2 的 local-ci Release 产物核对了 13 个程序集、1,845 项非生成 C# 输入，PDB 与磁盘内容一致。新增的两份业务源码只编译进 PCLCS。

## M2 共享实例目录

```mermaid
flowchart LR
    Modern[现代 ModMinecraft] --> Adapter[LegacyMinecraftService]
    Classic[经典 ModMinecraft] --> Adapter
    CLI[Headless scan] --> Query[InstanceCatalogService.Scan]
    Query --> Reader[InstanceCatalogReader]
    Adapter --> Reader
    Reader --> Metadata[LegacyMcInstance / MMC 检查]
    Reader --> Selection[InstanceSelectionSnapshot]
    Selection --> Desktop[桌面应用选择并持久化]
    Selection --> Snapshot[只读 JSON 快照]
```

- [现代](../src/WPF/Modern/Main/Modules/Minecraft/ModMinecraft.cs)与[经典](../src/WPF/Classic/Main/Modules/Minecraft/ModMinecraft.cs)保留原 `InitMcInstanceList*` 入口。原先置于[桌面适配入口](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftInstances.cs)的目录批处理、冷扫描、排序与选择候选算法已提取到[产品读取器](../src/Core/PCLLF.Core/Source/Minecraft/InstanceCatalogReader.cs)。缓存路径复用批处理，仍按已保存顺序取数。冷扫描按 Star、API、OriginalLike、Rubbish、Fool、Error、Hidden 分组。
- 读取器把按序排列的有效候选交给 [InstanceSelectionApplicationService.ResolveCatalog](../src/Core/PCLLF.Core/Source/Application/InstanceSelectionApplicationService.cs)。它优先使用已保存的有效名称，找不到时取第一条可自动选择的记录，返回[既有选择快照](../src/Core/PCLLF.Core/Source/Application/ApplicationSnapshots.cs)，不发布窗口事件。桌面继续通过 [SelectInstance](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftFolders.cs) 更新选择、最近存档及原有登录状态。取消在枚举、批处理与发布前检查，目录缓存标记放在卡片写完之后。已经完成的单实例缓存写入不回滚。
- [查询入口](../src/Core/PCLLF.Core/Source/Application/InstanceCatalogService.cs)每次扫描独立装配只读上下文，在同一 `PCLCS.dll` 内复用[真实解析器](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.cs)、[普通实例校验](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.Load.cs)和 [MMC 身份校验](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMcInstance.Mmc.cs)。不注册活动配置、不写缓存、不修复投影、不替换桌面选中项。带 `.pclignore` 的普通目录由三个入口一致跳过，包括 WPF 首次加载。扫描不能证明安装已经结束，移除标记由安装或恢复流程负责。目录缓存键采用冷扫描中实际决定可见性的标记状态，避免安装在缓存查询与读取之间开始时把缺少实例的列表写到旧键下。原目录新增或移除标记后，下次普通扫描即可刷新。损坏或未决的受管实例保留诊断入口。
- [开发入口](../PCLLF.Headless/Program.cs)仅引用 [Core 工程](../src/Core/PCLLF.Core/PCLLF.Core.csproj)。未引入额外 Application 程序集、IPC、后台服务或新的可变全局注册表。版本身份取不含扩展路径前缀和尾部分隔符的完整逻辑路径，MMC 的已验证身份另列 `managedId`。输出含路径，分享前请脱敏。
- 对照范围是实例标识、分组、顺序、选择和应用服务实际收到的发布结果。WPF 还验证缓存命中和重建。窗口折叠、页面筛选和本地化属于显示层，未以截图代替业务断言。命令行始终读磁盘，不复用桌面缓存。父版本按扫描目录定位，拒绝路径片段、自引用、循环及超过 64 层的继承。Unix 上 Shared 会把冒号和反斜线解释成 Windows 路径，因此这类根目录或版本名会返回扫描失败，避免误报空目录。

### 执行

从仓库根目录使用 .NET 10。下面的 smoke 脚本自动创建并回收临时样例。手动扫描时把最后一行的路径替换成包含 `versions` 的游戏根目录。

```sh
python scripts/Test-LocalCi.py --suite headless
dotnet run --project PCLLF.Headless -c Release -- --help
dotnet run --project PCLLF.Headless -c Release -- scan --root "<minecraft-folder>"
```

成功时标准输出只有一份 UTF-8 JSON，含 `root`、`selectedId`、`instances`。退出码 0 表示读取完成，单个损坏版本的 `state` 为 0。根目录不可用返回 1，参数错误返回 2，Ctrl+C 请求取消返回 130。错误写入标准错误流。空目录返回空数组。

### 测试与证据

```powershell
dotnet build src/Core/PCLLF.Core/PCLLF.Core.csproj -c Release
python scripts/Test-LocalCi.py --suite quick
python scripts/Test-LocalCi.py --suite migration
python scripts/Test-LocalCi.py --group foundation --group mmc-profile --group mmc-definition
python scripts/Test-LocalCi.py --suite headless --suite wpf --suite native --config Release --facade-group application-services --facade-group instance-list-scan --facade-group instance-loading --facade-group shell-instance-selection --facade-group mmc-selection-groups --facade-group instance-sidebar --facade-group classic-shell --facade-group instance-folder-menu
python scripts/Test-LocalCi.py --suite facade --config Release --facade-group application-services --facade-group instance-list-scan --facade-group shell-instance-selection --facade-group mmc-selection-groups --facade-group launch-process --facade-group account-ui --facade-group launch-dependencies --facade-group pack-root-install --facade-group launcher-lifecycle
python scripts/Test-LocalCi.py --suite headless --suite wpf --suite native --suite facade --config Release
python scripts/Inspect-Phase1Boundaries.py --semantic --output artifacts/phase1/completion/semantic-final
pwsh -NoProfile -File scripts/Inspect-Phase1Assemblies.ps1
```

| 范围 | 本机证据 |
|---|---|
| M1 | 变更前 Core Release、quick 及已有普通 Release 的 application-services、instance-list-scan、mmc-selection-groups、shell-instance-selection 通过。全量迁移的 MMC 复核见下文 |
| [核心行为](../tests/PCLLF.Migration.Tests/InstanceCatalogTests.cs) | foundation、mmc-profile、mmc-definition 合计 168 项通过。包括空目录、已取消、两个并发目录、选择回退、循环继承和 MMC 投影损坏 |
| [独立进程](../scripts/Test-Headless.py) | 本机隔离 dotnet 根只暴露 Microsoft.NETCore.App 10.0.14，无 WindowsDesktop 运行时和引用包。独立输出路径构建及实际扫描通过。GB18030 版本 JSON 曾被误报为损坏，复用原有解码后与 UTF-8 一同通过。独立控制台向扫描 240 条临时记录的子进程组发送 Ctrl+Break，退出码 130、标准输出为空且目录不变。Windows 临时卷不区分大小写，大小写差异由下方 Linux 测试覆盖 |
| [双 WPF 对照](../tests/PCLLF.Native.Facade.Tests/InstanceCatalogParityChecks.cs) | 两个真实 Main 通过 `InitMcInstanceList` 发布七条业务记录。分别检查预取消、首次发布、缓存命中、失效选项回退、增删安装标记及再次命中，核对选择对象和保存顺序。Core 及独立进程用同一临时目录对照，逐项检查文件和目录未被改动。保留原来的十三条缓存记录断言。[应用服务回归](../tests/PCLLF.Native.Facade.Tests/ApplicationServiceChecks.cs)还核对另一目录的后台扫描不会改变当前选择或触发 Changed。NTFS 枚举时间戳曾导致一次差异，逐项刷新后先对照未扫描的目录，再核对扫描前后的文件哈希和修改时间 |
| 首次定向 Release | `m2-serial/framework.log` 中 headless、wpf、native 和第一条 Windows 对照命令的八个 facade 组均通过，包含原生资源、MMC 导出和 LegacyLink。Core 及 Headless 各零警告、零错误。普通 Main 编译有 460 条警告，LegacyLink 有 464 条，均无错误。未对全部桌面测试组、真实游戏和真实账号授权作验收 |
| 补充验证 | `baseline/facade.log` 是全量迁移结束后才开始的九组回归，使用修改后的构建，不能当作 M1 起点。九组均通过，与前八组合并去重后共十三组，新增 launch-process、account-ui、launch-dependencies、pack-root-install、launcher-lifecycle |
| 原生依赖 | 普通与 local-ci 两份 Release 均通过 13 个程序集的 PDB 核对。使用 `scripts/Check-Licenses.py --deps` 核对命令行依赖和离线许可，现有六项许可材料待补的情况未变 |
| [自动化](../.github/workflows/build.yml) | Linux 独立运行 Headless，Windows 按实例目录组构建并传入真实 apphost。[发布工作流](../.github/workflows/native-main.yml)使用已构建的桌面宿主。GitHub 托管工作流未触发，Linux 的本次验证在本地虚拟机中完成 |

### 本次复核

- `artifacts/phase1/completion/semantic/imports.csv` 包含 1,655 条项目与导入的对应关系，覆盖全部 1,213 处关注的物理导入。共享文件按所在工程分别判定，1,079 条使用、492 条重复、84 条未使用。本次只分类，不批量删除引用。独立重跑的 `completion/semantic-verified/` 中四份清单（含摘要）与首次结果逐字节一致。下文安装修复后，`completion/semantic-final/` 的导入分类和摘要不变，`symbols.csv` 中只有 ModpackInstallEngine 的 Hint 行号从 153 变为 172，所有 940 个文件的哈希均与最终源码相符。
- `completion/parity-1/Release-facade-instance-list-scan.log` 和 `completion/parity-1/Release-facade-application-services.log` 记录两套 Main 的完整实例扫描和应用服务结果。测试使用临时安装目录和真实选择持有者，只替换窗口刷新等回调，未触碰真实账号。
- 在 `completion/control-152050/` 中固定测试程序、输入生成逻辑和其他依赖，仅替换 `PCLCS.dll`。修复前的核心在首次加载时把安装中的普通实例算入结果，返回 8 条而断言要求 7 条。修复后的核心通过相同断言、标记增删及缓存复测。`control.txt` 记录两份核心的 SHA-256 和进程退出码。
- `completion/isolated-build.log` 和 `completion/isolated-smoke.log` 记录隔离构建与 Windows 运行。另用无网卡、无主机共享目录的 QEMU 来宾运行同一份 DLL。Debian Linux x86_64，.NET 10.0.16 和 Python 3.11.2 已逐个核对 DLL、配置及脚本 SHA-256。`scripts/Test-Headless.py` 通过，包含大小写不同的同名目录和 Unix 特殊路径拒绝。串口证据在 `linux-lab/smoke-20261230-151703.log`。Linux 只运行 Windows 隔离 SDK 生成的可移植 DLL，未在 Linux 上编译源码。
- 如普通安装中断后遗留标记，条目将继续隐藏。先确认安装任务状态并通过对应安装或恢复流程处理，扫描器不擅自认定标记过期。

### 全量回归与安装修复

本节目录相对于 `artifacts/phase1/completion/`。保留首次运行的失败日志与修复后的复测日志，避免用定向重跑替代首次全量结果。

| 范围 | 结果与证据 |
|---|---|
| 迁移 | `migration/suite.log` 全量返回 0，`migration/migration-java.log` 为 19/19，`migration/migration.log` 为 1,272/1,272。首次基线遇到访问拒绝的 LockedFiles 也在整套中通过 |
| Windows | `desktop/suite.log` 中 Headless、WPF、原生资源和 14 个 MMC 导出用例通过。188 个独立桌面组的首轮结果为 187 个通过，1 个失败，命令返回非零。该轮发现并定位了下面的 HMCL 安装问题 |
| Linux | 修复后的 DLL 用同一 Debian 来宾再次验证，`linux-final.log` 及 `../linux-lab/smoke-20261230-160232.log` 记录输入哈希、大小写目录用例和退出码 0 |

[普通整合包安装](../src/Core/PCLLF.Core/Source/Minecraft/ModpackInstallEngine.cs)原来先整目录复制，再改写解压出的 `PCL/Setup.ini`，然后复制第二遍。失败日志中的第二次复制在文件存在性检查后读取属性时抛出 FileNotFoundException，外层测试等待成功状态直到超时。日志没有记录具体哪个写入者替换了文件。

修改后先把设置从批量复制中排除，在内存中应用隔离与置顶规则，再通过实例配置写入许可、临时文件替换与读回校验发布一次。保留包内自定义字段并更新缓存，不修改解压源文件。原有隔离安装分支和任务调度不变。[测试](../tests/PCLLF.Native.Facade.Tests/PackRootInstallChecks.cs)保留原超时和安装、取消、清理断言，增加源字节、缓存与自定义字段校验。旧核心可稳定触发源文件被改写的新断言，详见 `pack-control/pack-root-install.log`，修复后见 `pack-control/pack-fixed.log`。源文件断言没有模拟首次遇到的并发时序。

复测记录如下。安装修复后的验证采用相关测试组，没有将前后两批结果记成同一次全量通过。

- `release-final/suite.log` 中 Headless、WPF 及 7 个桌面组通过。包括 pack-root-install、instance-list-scan、application-services、shell-instance-selection、mmc-selection-groups、modpack-update、mmc-managed-import。
- `release-extra/status.txt` 中 modpack-mode 和 mmc-import-contract 都通过。另起三个独立进程运行 pack-root-install，三次均返回 0。未放宽超时、清理条件或文件内容校验。
- `inventory.json` 复核 13 个程序集的 1,845 条非生成源码输入，缺失和多余均为 0。
- `legacy-link-final.log` 的兼容构建通过，464 条警告、0 错误。安装修复后执行 `python scripts/Test-LocalCi.py --group foundation --group mmc-profile --group mmc-definition --group pack-update`，`migration-targeted.log` 为 299/299。

### PR 审查补充

- [三端对照](../tests/PCLLF.Native.Facade.Tests/InstanceCatalogParityChecks.cs)还覆盖了在缓存判断后、冷扫描前开始安装的情况。移除临时标记后再次扫描应找回原实例，再次读取才应命中缓存。
- [安装回归](../tests/PCLLF.Native.Facade.Tests/PackRootInstallChecks.cs)增加了短时间占用版本 JSON、持续损坏的版本 JSON 和设置文件被占用三条路径。重试前释放写入许可，再核对实例管理状态。持续失败须保留原文件，并清理本轮写入未能发布的临时文件。

- 两项新增断言在旧版分别复现了错误命中和临时文件残留。修复后本地 instance-list-scan、pack-root-install、application-services 和 modpack-mode 均通过，另跑 336 项迁移检查通过。
- Windows 干净构建发现调用方的 OutputPath 被资源生成器继承，既有产物会掩盖这一问题。[MainResources.targets](../src/Shared/Desktop/Main/MainResources.targets) 现在隔离工具与 WPF 的输出路径。使用全新配置并重定向应用目录后，生成器能从自己的 net10.0 目录运行，生成 5 项字节资源和 115 项 WPF 资源。

### 对照与排查

- 全量迁移基线先于产品改动启动。Java 组 19/19，其余组 1,263/1,264，整次基线返回非零。隔离删除的 LockedFiles 用例在准备临时隔离目录时遇到一次访问被拒，尚未进入被测的读写锁定步骤。同一构建保留原断言，单独重跑 `--group mmc-purge` 后 15/15 通过。未确定首次拒绝的原因，保留两次结果，详见 `baseline/migration.log` 与 `mmc-purge-baseline-replay.log`。
- 加入父版本样例时，旧桌面构建仍按当前选中的目录解析父版本。现代版把旧补丁排在应继承入口的实例位置，独立进程读取正确。改为以当前版本所在目录构造父路径后，普通 Release 连续两次通过。首次差异保存在 `m2-local/Release-facade-instance-list-scan.log`。
- 普通和 local-ci 两种构建并发写入 Core 的 obj 目录时发生一次 SourceLink 文件占用，相关构建改为串行后通过。另一次普通构建使用了本地 CI 为 LauncherMainAssembly 还原的测试依赖图，直接使用 --no-restore 会缺少项目引用。按发布工作流重新还原正常工程图后，分别使用 BuildProjectReferences=false 编译测试宿主与命令行入口，均为零警告、零错误，真实三端对照通过。日志保存在 `m2-release-smoke/`。
- 证据文件在本机 `artifacts/phase1/` 下。使用 `core-only-sdk-info.txt`、`core-only-build.log`、`core-only-smoke.log`、`cancel-probe.log` 核对隔离运行。使用 `m2-migration-direct.log`、`m2-final/status.txt` 和 `m2-validation/status.txt` 核对核心回归、普通 Release 对照和文档许可检查。带 `--output` 的脚本可保留两份扫描清单用于复核。

## M1/M2 原始回退与后续安排（历史）

- M1 文档和两个检查脚本可独立移除，不影响启动器。M2 如需回退，先移除新增的命令行、测试与工作流入口，再一起恢复原目录读取、模型与配置访问实现，最后同步项目与许可清单。保留此前的工作区改动。无需要迁移或降级的用户数据。
- 共享工作区保留 `artifacts/phase1/m1-m2.patch`（39 个文件）和 `artifacts/phase1/completion/hmcl-setup.patch`（安装修复与回归，3 个文件）。`artifacts/phase1/completion/complete.patch` 是两者合计 42 个文件的完整差异。使用前先运行 `git apply --reverse --check artifacts/phase1/completion/complete.patch`，有冲突时逐文件核对。禁止整仓重置或覆盖后续工作。
- M3 优先核对两个 Main 的任务注册表、实例锁与结束通知，先补取消两次、回滚异常、迟到回调及切换界面的对照。业务代码和静态状态合并前，显示完成和实际收尾仍有时间差。
- 按剩余工作重新估算 M3–M10 约 40–75 人日。任务与启动目标 7–12，账号、启动和退出 10–18，安装与文件事务 7–13，平台实现及其余业务 11–22，跨平台回归与交付 5–10。估算考虑了两个 Main 仍各自持有的运行状态、MMC 文件事务以及其余业务在 Linux 和真实授权环境中的验证。

## Mac 交接后的实施记录（2026-12-30）

在独立克隆的 `feature/shared-runtime-and-wpf-shells` 上续作，起点为干净的 `604b46d0`，含最新 `origin/main db4bd97a` 的全部提交。SDK 10.0.404，macOS arm64，MeloongCore `c774ae4c`。只读对照 `58ee3737`，与主线共同祖先 `c2802991`，主线、实验分支分别独有 13、12 个提交。以下结果均为该独立工作区的本机检查，日志根为 `artifacts/phase1/mac/`，不沿用上方 Windows 数据。

### M1/M2 复核及 M4/M7/M8 的测试前置修复

- 基线 `dotnet build src/Core/PCLLF.Core/PCLLF.Core.csproj -c Release`、`python3 scripts/Test-LocalCi.py --suite headless` 通过。quick 首次缺 PyYAML，安装到忽略的 local-ci/python 后通过。Windows 主工程交叉编译加 `-p:EnableWindowsTargeting=true -p:RuntimeIdentifier=win-x64` 为 460 警告、0 错误，未运行 Windows GUI。S1 入口和资源清单保存在 baseline 下。
- 默认临时目录经 /var 软链接导致 foundation 35/42。CI 只规范化自身的 macOS 临时根，仍由产品拒绝不可信链接。物理路径基线 foundation 42/42，legacy-java 15/18，其余可选组共 1108/1184。主要故障为 Unix 路径、macOS 缺少校验后删除和模组索引时间戳。大小写区分样例另用隔离的区分大小写 APFS 临时卷执行。
- 从实验分支 `58ee3737` 逐文件提取 Java.Folder、LegacyJavaRuntime.BaseDirectory、ModpackInstallEngine.ExtractModpackFiles 与安装目录组合（保留 LF LICENCE）、MacHandleDeletion、ModArchiveChangeStamp、WorldBackupEngine/Contracts（沿用原有文件许可，新增 macOS 文件 MPL-2.0）。保留 Windows 默认备份键和原始入口。非 Windows 仅向空目录逐项安全解压，拒绝链接、重复路径及越界条目。Darwin 句柄、时间戳查询在 Platform/Mac，删除前后校验身份和内容。MMC 遗留会话缺少活动宿主时，Unix 仅凭仍可读的进程元数据不能认领游戏，保持 Unknown 与写保护。
- `python3 scripts/Test-LocalCi.py --suite headless --suite quick --group foundation --group mmc-transactions --group legacy-java --group pack-update --group world-backups --group environment-history --group mod-dependencies` 通过，Java 18/18，其余定向 314/314。见 platform3-ci.log。回退以此独立兼容性提交为单位，回退后 Mac 的事务回归仍将失败。下一步按 M3 统一任务和租约。

### M3 任务、取消和占用

- [LauncherSession](../src/Core/PCLLF.Core/Source/Application/LauncherSession.cs) 持有 [任务登记](../src/Core/PCLLF.Core/Source/Application/LauncherTaskRegistry.cs)、[实例操作](../src/Core/PCLLF.Core/Source/Minecraft/LegacyMinecraftInstanceLocks.cs)和[启动生命周期](../src/Core/PCLLF.Core/Source/Application/LaunchLifetime.cs)。两套 LauncherApplicationServices 与 ModLoader 接同一会话，保留兼容任务栏和实际 Loader。任务行、工作线程、完成回调及尾部文件清理分别计时。观察者按操作 ID 和版本接收快照，最后一次收尾后停止轮询；取消通过真实 Loader 代次校验，UI 退订不取消任务。
- 同一实例或同一存档根的独占操作互斥。不同根可独立取锁；全局清理需同时没有占用和未结算任务。快照允许浏览；启动只允许本次依赖修复临时取得已预约的版本锁。克隆迁回通过一次多路径登记取代失败时启动空 Worker 解锁。备份、历史、整合包更新、清理都在启动失败时清理占用。启动阶段和进程退出分开，保存脚本不会伪造进程。
- [Core 用例](../tests/PCLLF.Migration.Tests/LauncherSessionTests.cs) 及 LegacyValidationLoaderTests 验证并发准入、提前取消、迟到回调、双界面观察、实际线程收尾、工作器启动失败、回滚异常和多游戏退出。补充实际 Main 的 ApplicationServiceChecks 与 FileTaskScenarios。运行 `python3 scripts/Test-LocalCi.py --suite quick --group foundation --group validation-loaders --group mmc-transactions --group environment-history --group world-backups --group instance-clone --group pack-update`，285/285 通过。串行交叉构建 Release 为 460 警告、0 错误（m3d.log、m3-desktop4.log）。并行构建曾遇 MSB4166，后续串行。
- 旧任务栏仍负责各自的显示、MMC 决策期间是否可取消仍由原生产者裁定。计划在 M4 复核目录身份，在 M7 覆盖安装及延迟清理，在 S5 接续任务显示与用户确认。回退时同时回退本提交的两个 Main 与 Core，避免只还原旧锁字段。

### M4 启动输入、目录和 Java

- [LaunchRequest](../src/Core/PCLLF.Core/Source/Application/LaunchRequest.cs) 固定游戏根、版本、存档、账号引用、Java 偏好、内存、窗口像素、附加参数、QuickPlay、服务器及脚本路径。两个 Main 在启动前获取真实输入，保留独立的登录 Loader 私有输入。窗口尺寸只在前端获取一次，旧 Java DPI 修正仍在参数生成时应用。已迁移的强制 Java 偏好发生变化时拒绝改用另一运行时；历史配置继续走原迁移流程。MMC 继续使用已有的偏好指纹和启动前重验。
- [DirectoryBinding](../src/Core/PCLLF.Core/Source/Application/DirectoryBinding.cs) 记录每次操作的逻辑路径、物理路径、卷与目录标识，识别目录重建和链接替换。启动、备份、恢复、历史在确认后和提交前复核；原 MMC 后代路径限制继续生效。[JavaCatalog](../src/Core/PCLLF.Core/Source/Application/JavaCatalog.cs) 复用产品 JVM 属性解析和有超时的探测进程，不把完整的 Java 系统属性写入日志。新增 `dotnet run --project PCLLF.Headless -c Release -- java [--executable <绝对路径>]`。本机显式探测 Temurin 25.0.5.1、ARM64、HotSpot 成功。未用用户游戏实例。
- 运行 `python3 scripts/Test-LocalCi.py --suite quick --suite headless --group foundation --group legacy-java --group world-backups --group instance-clone --group environment-history --group validation-loaders`，Java 18/18，其他 125/125。主工程 Release 交叉编译 460 警告、0 错误。日志 m4c.log、m4-desktop1.log、java-check.json。回退时一起还原双端输入及对应的 Core 消费点。本次没有更改配置键和账号存储格式。下一步为 M5 设备授权与会话提交。

### M5 账号与设备授权

- 开始前的 M3/M4 中间构建在隔离的大小写敏感 APFS 卷上运行 45 个可用迁移组，共 1192/1192 通过（m4-all.log）。legacy-java 另行运行 18/18。该轮在 WPF 输入装配和 M5 改动前编译，不作最终成果。
- [AccountRequests](../src/Core/PCLLF.Core/Source/Application/AccountRequests.cs) 按用户选择和请求代次互斥。双端 Settings、登录和引导使用同一存储事务锁，切换和注销令旧请求失效。持久化仍经 SaveMicrosoftSession，保留 LF 账号组与刷新后改名规则。新 [MicrosoftAccountProtocol](../src/Core/PCLLF.Core/Source/Network/MicrosoftAccountProtocol.cs) 来源为本仓 LegacyLaunchOAuth 和 LegacyLaunchAuthentication，保留 LF 许可与 #260 端点、分阶段重试、超时分类和诊断。授权成功前不提交缓存。旧的弹窗结果轮询已删除。
- [MicrosoftDeviceChallenge](../src/Core/PCLLF.Core/Source/Network/MicrosoftDeviceChallenge.cs) 只有过期时间、校验后的 URI、供用户输入的短码和取消动作。两个 WPF 弹窗与引导只负责显示、浏览器和复制。协议不向视图交付设备密钥或 OAuth 令牌；两种 JSON 序列化均排除短码。Headless `account --offline TestPlayer` 使用同一离线策略和默认 UUID，未提供授权的 Microsoft 请求以 3 退出。
- `python3 scripts/Test-LocalCi.py --group foundation --group settings --suite headless --suite quick` 通过，80/80。新增 [AccountRequestTests](../tests/PCLLF.Migration.Tests/AccountRequestTests.cs) 通过 HttpMessageHandler 模拟设备授权、刷新、取消和迟到的档案响应，覆盖用户拒绝、过期、失败与并发选择。更新 Windows 登录弹窗和设备取消测试，交叉编译 Main 460 警告、0 错误及 Native.Facade 0 警告、0 错误（m5b.log、m5-desktop2.log、m5-facade2.log）。真实授权及浏览器交互留作 Windows 验证。回退需包含授权协议、适配器和对照用例，用户账号无需迁移。

### M6 依赖决定、启动和进程

- [依赖审查](../src/Core/PCLLF.Core/Source/Application/DependencyReview.cs) 复用 ModDependencyInspection 的只读路径。双端保留数字弹窗，进入 Core 时已有明确的决定与选中修复 ID。1 且可修复才执行，2 取消，3 明确继续，其余返回管理；缺少决定、选择失效与重复修复都不能静默继续。确认后复核 mods 根和选择，再执行并重查。
- LegacyLaunchLifecycle 的登录页、进度、显示调度和日志窗口装配迁入 ModLaunch 桌面适配器。LegacyWatcher 发布活动状态，[共享监视器适配](../src/Shared/Desktop/Modules/Minecraft/ModWatcher.cs) 决定音乐和主窗行为，各端只保留不同控件绑定。会话区分启动阶段、真正就绪、普通或接力 JVM 的进程组及管道退出、最后一次业务回调。保留保存批处理时不启动游戏和原有 MMC 事务；不将访问令牌、客户端令牌写入进程诊断。
- [无窗口入口](../PCLLF.Headless/GameCommands.cs) 通过 `init --workspace <空目录>` 建立开发工作区。普通实例使用同一实例 JSON、继承、LF 支持库、离线身份、Java、QuickPlay 和游戏进程代码。plan 只校验，launch 实际创建子进程并等退出。没有确认依赖时返回 4。受管 MMC 不会降为普通游戏启动；现有 MMC/GTNH 启动仍经桌面受管入口，当前独立 CLI 缺少其 Windows 进程组及授权装配，返回 5。
- `python3 scripts/Test-LocalCi.py --suite quick --suite headless --group foundation --group validation-loaders --group mod-dependencies --group quick-play --group mmc-transactions --group mmc-runtime-environment --group mmc-java` 258/258。另执行 `python3 scripts/Test-HeadlessGame.py PCLLF.Headless/bin/local-ci/Release/net10.0/PCLLF.Headless.dll "$(/usr/libexec/java_home)"`。在临时目录编译并启动自有测试类，验证无授权、计划不执行、中文 QuickPlay 和空格、用户取消、Fabric 依赖缺失与明确放行、就绪、异常退出 23、客户端哈希损坏。无真实游戏或账号。Main 与 Native.Facade 交叉构建分别 460/0 及 0/0 警告/错误。日志 m6b.log、m6-jvm-final.log、m6-d3.log、m6-f3.log。回退以本次生命周期与前端适配提交整体为界，下一项 M7。

### M7 安装、下载与文件事务

- [InstanceInstaller](../src/Core/PCLLF.Core/Source/Application/InstanceInstaller.cs) 在隔离工作区计划、校验并发布完整的普通版本包。计划记录路径、源摘要、目标身份和替换范围。下载先校验后原子发布；HTTP 仅限本机回环，其他源要求 HTTPS，CLI 禁用重定向。拒绝越界、链接、重复条目和半成品。先在版本目录外解压，经产品目录读取器和客户端摘要校验，再原子移动；同名替换需明确选择并保留旧实例，失败回滚不覆盖外部写入。
- 双端的普通安装、整合包、新手引导、组件修改走同一占用表。原版安装计划、平台包、资源搜索、覆盖规则及 MMC 所有权事务仍由相应引擎负责。LegacyLoaderBase.OnWorkCompletion 按工作线程与 I/O 生命周期结算，UI 队列无人处理时也能安排收尾。业务提交及失败清理先于通知，任务进度到顶不代表实际完成。
- `python3 scripts/Test-LocalCi.py --suite quick --suite headless --group foundation --group pack-update --group world-backups --group environment-history --group instance-clone --group validation-loaders` 267/267 通过。执行 `python3 scripts/Test-HeadlessInstall.py PCLLF.Headless/bin/local-ci/Release/net10.0/PCLLF.Headless.dll`，真实回环截断重试、错误校验、SIGINT 清理、替换和备份通过。JVM 样例改为先调用 install-plan 和 install 再启动，测试通过。补充 [InstallBoundaryTests](../tests/PCLLF.Migration.Tests/InstallBoundaryTests.cs) 的文件占用、写故障、重入、取消、旧目录替换与回滚，未对真实磁盘制造空间不足。交叉构建 Main、Native.Facade 均为 0 错误。日志 m7c.log、m7http2.log、m7jvm.log、m7-d2.log、m7-f2.log。
- 需要回退时同时还原 LegacyLoaderBase、各安装工厂和会话跟踪，保留工作区 install-backups。无窗口包入口接受含同名 JSON 和 JAR 的本地版本 ZIP，不用于绕过 MMC 或 CurseForge 校验。下一步 M8 平台边界。

### M8 平台能力

- [契约](../src/Core/PCLLF.Core/Source/Platform/LauncherPlatform.cs) 由会话显式接收。[Windows 实现](../src/Shared/Platform/Windows/PCLLF.Platform.Windows.csproj) 只引用 Core 和 DPAPI 包，不依赖 WPF。迁出 Job Object、注册表存储与元数据、DPAPI、Java 注册表发现、MSI 签名校验与运行、系统物理内存、优化器、主窗激活和拖放、Explorer 及更新程序替换。沿用真实 MSI 发布前复核、旧版 EXE 身份检查、重启失败回滚和更新参数。日志导出改为注入环境数据，不反射 Main。剪贴板、文件选择、窗口显示留在 WPF。未发现单独的全局文件关联注册流程，未新增系统关联。
- 核心保留的文件级原生操作包括 MMC 的物理路径、事务和进程证明，以及文件元数据和安全删除。它们与原子操作绑定，平台缺失时拒绝相应操作。Windows 活动窗口检查仍用 LegacyWatcherHost 的平台回调。Headless 不引用 Windows 实现。Migration.Tests 作为独立测试宿主同时引用 Windows 的无 WPF 实现，验证适配器和模拟平台，未调用提权或更改真实系统设置。
- Mac 上 `dotnet build PCLLF.Platform.Windows -c Release -warnaserror`、`python3 scripts/Test-LocalCi.py --suite quick --suite headless --group settings --group legacy-java --group foundation --group local-data --group validation-loaders` 通过（18/18、148/148）。Main、WPF 组件测试和 Native.Facade 交叉编译均 0 错误，Main 460 警告。依赖许可检查 43 项通过，历史 6 条证据待补未变。见 m8plat5.log、m8c.log、m8-d5.log、m8-wpf.log、m8-f5.log。
- 修复 Python 3.9 对显式空 stdin 的处理。Roslyn 语义清单支持本机交叉编译，在 M8 内一次快照的 972 个文件中，234 个共享、0 个无归属，见 sem-m8。用临时、无网卡、无主机共享目录的 Debian 12 arm64 来宾，核对内核与 SDK 发布摘要，传入选定源码和本地 NuGet 包，独立还原、构建 Headless 与 Core，0 警告、0 错误。实际扫描大小写不同的两个实例、离线账号和 foundation、validation-loaders 85/85 通过，见 linux/build1.log。该次先于内存查询最后一轮整理。
- 回退时连同工程引用、设置值类型、平台适配、测试、许可清单一起还原。真实 Windows GUI、提权、系统凭据和 MSI 签名用例留给 Windows 运行。下一步 M9。

### M9a 文件与预览业务

- 对照 `58ee3737`，五个原 SchematicKit 格式文件与实验项目内容逐字节一致。同一个 Sponge v3 样本先在两份原始源码分别解码，两份结果同为 1×1×1、一块 minecraft:stone，位置 (1,0,0)，详见 readers。五个文件迁到 [SchematicKit.Core](../src/Components/SchematicKit/Core/SchematicKit.Core.csproj)，沿用原许可及 fNbt 1.0.0。实验 SchematicReader 入口改用独立类型名，WPF 的 SchematicKit.dll 保留查看器并转发原公开类型，方块统计共用。回退时恢复原工程与全部转发关系。
- 源自实验 AnvilRegionReader、ChunkDecoder、SaveAreaSurvey 的真实存档范围查询，补充维度、高度、边界和取消检查。未引入 Metal、Swift、渲染器或 macOS 二进制。WorldPreview.Tests 覆盖 Sponge、损坏文件、取消、四种压缩和负坐标区块、缺失与损坏区块。真实 Windows 查看器只交叉编译。SchematicKit 的原始源码未改许可，新增摘要及实验入口为 MPL-2.0。
- [WorkspaceBackups](../src/Core/PCLLF.Core/Source/Application/WorkspaceBackups.cs) 用产品 WorldBackupEngine、原有历史点、恢复日志与撤销机制；[崩溃分析](../src/Core/PCLLF.Core/Source/Application/CrashReportService.cs) 通过实验 LegacyCrashAnalyzer.AnalyzeText 复用主线检测器，大小和行数受限，先清洗再分析，仅输出原因类别。执行 `python3 scripts/Test-HeadlessData.py PCLLF.Headless/bin/local-ci/Release/net10.0/PCLLF.Headless.dll` 通过，含存档恢复及撤销、坐标错误和凭据脱敏。
- Agent 基线 11/13。已引入实验分支的 Darwin 文件句柄检查、工作区提交与回归样例（MPL-2.0）。保留 Windows 命令测试，Unix 使用相同语义的 printf。 `dotnet run --project tests/PCLLF.Agent.Tests -c Release` 13/13 通过，未使用真实模型或用户文件。世界数据测试 `dotnet run --project tests/PCLLF.WorldPreview.Tests -c Release` 通过。
- Linux 扩大回归首次 252/324。恢复成功后仍留旧目录，原因是原版不支持 Unix 文件校验删除。macOS 与 Linux 共用隔离、二次核对、排他回移和删除逻辑，Linux x64/arm64 要求 statx、openat2 及 renameat2，无能力时保留数据。第二轮 321/324。Linux 同一粗粒度时钟刻度内不能据 ctime 判断等长文件没被改写，现对刚写入的文件等到下个刻度或使用无可信时间戳的核验流程。第三轮包含存档撤销前目录清理断言，324/324，世界数据测试通过。Mac 同组 324/324。证据 linux/build2.log 至 build4.log、m9-check.log、m9-data2.log、m9-world1.log、m9-agent-2.log。下一步复核联机、主页内容和共享账号资源。


### M9b 其余业务归属

| 原入口 | 当前状态与副作用 | 成功与拒绝证据 |
|---|---|---|
| `WorldBackupsUi`、`MmcHistoryUi`、`InstanceClonerUi` | [Backups](../src/Core/PCLLF.Core/Source/Application/BackupApplicationService.cs) 和 `Instances` 原子预约同一组目录，真实 Worker 停止后解除。仅清理已核对身份和摘要的事务产物 | [临时存档](../tests/PCLLF.Migration.Tests/WorkspaceBackupTests.cs)、world-backups、environment-history、instance-clone、mmc-clone，包含同卷原地重建、恢复期间拒绝、克隆迁回和取消 |
| `ModCrash`、`LegacyCrashAnalyzer` | Core 读取、分析、脱敏和生成归档。文件选择、展示、打开文件夹归 [桌面适配](../src/Shared/Desktop/Modules/Minecraft/ModCrash.cs) | [崩溃报告测试](../tests/PCLLF.Migration.Tests/LegacyFoundationTests.CrashArchive.cs)、Test-HeadlessData.py。写失败和取消时原文件不变 |
| `ModLauncherUpdate` | [更新服务](../src/Core/PCLLF.Core/Source/Application/LauncherUpdateApplicationService.cs) 持有检查和延后提醒。外部替换、进程等待与失败恢复留在 Windows 服务。检查、传输可跨壳，决定与替换互斥 | [更新回归](../tests/PCLLF.Migration.Tests/LauncherUpdateTests.cs) 和 [真实模块替换](../tests/PCLLF.Updater.Tests/Program.cs) 检查身份、错误摘要、失败保留原字节和临时文件清理。用例显式关闭重启 |
| `ResourceFavorites`、`LegacySkinControl` | [资料库会话](../src/Core/PCLLF.Core/Source/Application/LauncherSession.Libraries.cs) 固定根目录。收藏写入、导入及微软皮肤和披风修改走共用事务。授权过期只重试一次，并复核原 UUID 和代次 | [收藏测试](../tests/PCLLF.Migration.Tests/ResourceFavoriteCommandTests.cs)、[皮肤测试](../tests/PCLLF.Migration.Tests/SkinLibraryTests.cs) 包含并发、401、取消和切号。已经发出的远端请求无法保证撤销 |
| `TerracottaLobbyController` | [Multiplayer](../src/Core/PCLLF.Core/Source/Application/LauncherSession.Multiplayer.cs) 持有连接、轮询、房间和辅助进程。最终退出时仅在游戏和房间都活跃时保留该辅助进程 | [受控进程](../tests/PCLLF.Migration.Tests/MultiplayerSessionTests.cs) 验证建房、掉线、取消、迟到启动及回收，无上游服务访问 |
| `LauncherAgentRuntimeHost`、`ClassicAgentSession` | [Agent.Core 会话](../src/Core/PCLLF.Agent.Core/Conversation/AgentApplicationSession.cs) 持有流、历史、草稿、队列和审批。适配层绑定活动窗口和视图，卸载不清空会话 | `conversation-handoff` 在本地模拟流式输出与 40 次观察者更换，含暂时无订阅、拒绝、取消、工具路由及队列。工作区用例验证链接、文件身份、权限及恢复，无模型请求 |
| `LauncherHomepage`、帮助、关于与链接 | [内容服务](../src/Core/PCLLF.Core/Source/Application/LauncherContentDownload.cs) 负责地址、重定向、下载和图片校验。共享受限解析器仍编译在 WPF 模块 | [内容测试](../tests/PCLLF.Migration.Tests/LauncherContentTests.cs)、[关于与链接](../tests/PCLLF.Migration.Tests/LauncherInformationTests.cs) 覆盖重定向拒绝、边界、取消和原始源码导出 |
| 世界、投影与探索 | [预览选择](../src/Core/PCLLF.Core/Source/Application/PreviewSelection.cs) 固定实例和资源身份。格式、范围和查询归两个纯数据项目 | WorldPreview.Tests 核对实际区域块、损坏输入、负坐标、取消和旧资源。Windows 另有 world-preview、schematic-preview、preview-navigation |

前述迁移在 `c2c07dc2` 之后分块完成，备份和锁见 `6cc2c3b4`、`ee90cb98`，崩溃分析和 Loader 见 `bfeacb4e`，资料库见 `4e464c99`，联机见 `cb5d43a9`，Agent 见 `a19d2f41`、`210a5768`。回退一个功能时须同时还原对应的共享服务、两端适配和项目输入。保留用户的存档、备份、账号、历史和未结束操作凭据。物理移动前后的路径见[处置索引](phase2/dependency-inventory.md)。

### M3–M8 在双端接入时的复核

- 注册真实任务和工作线程后，句柄按 ID 与运行代次验证取消。已完成的显示行、取消请求和写入线程退出是三个时点。快速失败保留可关闭的诊断。MMC 正在提交时两个壳都拒绝取消。锁表按规范化目录组一次取得，旧回调只能释放原租约。全局清理和备份目录迁移与所有占用互斥。不同目录允许并发。
- 目录与实例使用不可变选择行和代次。拒绝错误目录或尚未提交的实例，删除和重建同名 MMC 实例时区分 ID。启动入场固定 Java 和 GC、独立与全局参数、命令及等待策略、目录与安全占位符、内存和窗口。MMC 独立读取并复核配置摘要。普通和受管入口复用 Quick Play 单目标处理，覆盖 1.19.4、UTC 快照边界、IPv6、Unicode、Realms 冲突和入场时无服务器的情况。
- 登录在刷新失败后可转入设备授权。识别同 UUID 改名，拒绝异 UUID 或旧代次，保持 #260 诊断。离线临时授权完成也要结算请求，成功与失败不会再被记录为取消。WPF 线程检查位于 [WpfApplicationCommands](../src/WPF/Shared/HostContracts/WpfApplicationCommands.cs)，Core 的命令可在没有消息泵的线程使用。
- Java 文件选择与页面操作归各自界面。两端共用 [JavaSelectionSession](../src/Core/PCLLF.Core/Source/Application/JavaSelectionSession.cs) 的检查锁、版本索引和搜索 Worker。每次初始化都核验历史缓存，只合并首次空列表搜索。首次改造时历史坏缓存用例失败，修正后保留原来的 12 项异常与未知字段断言。
- 安装输入、更新预览和结果由会话按当前壳交付，旧答复无效，确认后重新核对包和目录。下载先写同目录暂存，校验通过才替换。命令行替换需要对应计划的 `confirmation`，不再接受脱离计划的肯定答复。安装流程与模组搜索的取消贯穿实际 HTTP 传输。

### M10 入口与持续检查

[CLI](../PCLLF.Headless/Commands.cs) 使用产品 DLL。读操作可选择目录，写操作使用显式、空目录初始化的开发工作区。命令、退出码、JDK 和暂存规则见[本地构建](BUILDING_MODERN.md)。`account --provider microsoft` 明确返回缺授权，协议测试使用受控 HTTP。普通游戏用自编 Java 主类、真实 JAR 和进程核验目录、参数、就绪、非零退出及清理。受管检查使用真实导入后端。Linux 和 macOS 不把受管计划通过记为执行成功。

[架构检查](../scripts/Check-SharedArchitecture.py) 对照求值项目、引用与别名、传递依赖、PE、公开签名和 PDB 内容摘要，检查生产程序集及 CLI 中的实际绑定。在真实无 UI 的 CLI 子进程里验证账号、安装、扫描、启动取消和清理。负例包括隐藏在泛型内的 UI 类型、调度器、反向引用、包地址和过期符号文件。编译期间变更受检源码会使 PDB 核验失败，应在同一固定快照重跑。

```sh
python3 scripts/Test-LocalCi.py --suite quick --suite tools
python3 scripts/Test-LocalCi.py --suite migration --suite headless --suite portable --suite architecture
python3 scripts/Inspect-Phase1Boundaries.py --semantic
```

首轮全量独立快照 `6e8ac948` 在 macOS 上通过 1339 项迁移用例和单独 18 项 Java 用例，CLI、Agent 和无图形预览通过。Linux ARM64 首次扩大测试时发现测试树缺共用用例、JVM 在不完整的 C.UTF-8 环境不能识别中文路径，以及 Agent 文件工具缺少 Linux 句柄支持。共享用例移入 tests/Shared，补齐隔离环境的系统区域数据，Linux 引入相对目录句柄与身份核验。快照 `62223f64` 的 Debian 12 独立来宾通过 1346 项迁移用例、18 项 Java、CLI、预览及 14 组 Agent，见 `artifacts/phase1/mac/linux/build10.log` 的 `STATUS=0`。Windows 本地事务 NTFS 的可选清理与长路径用例没有计入通过数。以上为整合过程中的阶段证据。

### 最终回归与交接

- `eac236db` 是本轮代码与测试快照。[验证清单](phase2/verification.json) 记录独立构建、平台与包摘要。Mac 原生 ARM64 的 45 个迁移分组通过 1351/1351，隔离运行的 legacy-java 为 18/18。CLI 五组、Agent 14/14、无渲染预览、架构检查全部通过。日志见 `artifacts/phase2/verification-eac236db`。按键和实例样例真实创建仅大小写不同的文件或目录。检查结束后已卸载临时测试卷。
- Debian 12 ARM64 来宾测试不共享主机目录、用户数据或外部网络。使用 Git 归档、固定子模块、已校验的 SDK 和离线 NuGet 包，还原并严格构建 Core 与 Headless。首次并发启动复测遇到一次 `MainModule` 暂不可用，见 `build11.log`。改为从 `/proc/<pid>/exe` 读取内核给出的实际映像，保留进程存活、规范路径和摘要检查。连续 12 次校验就绪之前、之后和退出后的受控子进程。两轮全量复测均通过。最终 `d07ceb32` 为 1353/1353 和单独 18/18，CLI、预览、Agent 14/14 均通过，`artifacts/phase1/mac/linux/build13.log` 记录 `STATUS=0`。与 `eac236db` 的差异只有 Windows 窗口测试和 CI 记录项。Linux 额外两项为大小写不同的实例租约与进程映像核对。
- 共享检查覆盖 8 个项目、679 份产品输入、16,719 项公开签名。CLI 的 6 份及桌面的 7 份产品符号均与实际源码一致，确认 LivingPCL 和两个 UI 模块使用产品会话。Roslyn 对 1,130 个关注范围内的 C# 文件标注编译归属，333 个共用、0 个未归属。两套检查的统计范围不同，详见 `artifacts/phase2/checks-d07ceb32`。
- macOS 能交叉编译 Windows 产品和测试程序。两个 UI 的启动、弹窗、主题、切换、原生进程及注册表仍需 Windows 验证。保留受控子进程与真实游戏、模拟 HTTP 与本人授权的区别。普通模组批量下载按文件提交，失败不会撤销先前已成功的项。原有许可审计的六项待核实资料保持原状。
- 后续从 [第二阶段记录](PHASE2-PROGRESS.md) 的 Windows 待验清单继续，保留现有业务事务和用户目录。未运行的场景不按通过统计。

### Windows 交接复核 · 4150e99b 之后

- 在启动前固定普通实例与游戏根，Java 探测前取得占用，探测后和创建进程前复核。命令行遇未完成的整合包事务或存档恢复记录会拒绝启动并保留记录。桌面保留交互式恢复流程。缺少 javaVersion 时按游戏版本与加载器推导 Java 范围，显式版本线索与加载器要求冲突时拒绝错误选择。
- [游戏目录](../src/Core/PCLLF.Core/Source/Application/InstalledProfile.cs)与[备份](../src/Core/PCLLF.Core/Source/Application/WorkspaceBackups.cs)复用隔离判定。没有桌面全局设置的工作区默认使用共享目录，旧设置及本地内容仍参与判断。删除唯一的实例存档后，按本实例的备份点恢复到原目录，避免替换同名共享存档。历史结果通过 scope 标注来源。
- [替换确认](../src/Core/PCLLF.Core/Source/Application/InstanceInstaller.cs)包含整个被替换目录的相对路径、条目类型和文件内容。移动前后均复核，改动会使旧确认失效。覆盖大实例时要读取完整目录，正常列举实例不触发此项。
- [普通进程](../src/Core/PCLLF.Core/Source/Application/GameProcessRunner.cs)在 Windows 创建时纳入本次专用作业，等待后继进程收尾。未观察到就绪标志即以 0 退出时，CLI 以 game_not_ready 报告。Unix 没有可证明归属的作业句柄时，不按进程名终止其他进程。若入口已退且管道仍未关闭，取消后保守保留本次原生库目录。主动关闭管道的独立后继仍需平台专项验证。
- Windows 首轮重放原来的失效确认、共享存档、Java 选择、未决事务与提前退出样例，均符合预期。定向回归包含 foundation、validation-loaders、legacy-java、world-backups、instance-clone 和 pack-update。使用合成账号、临时目录、模拟 HTTP 和本地受控 JVM，不视为真实授权或实际游戏验收。
