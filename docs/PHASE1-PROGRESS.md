# 第一阶段进度 · 业务与 WPF 解耦

2026-12-30 · [方案与验收口径](../PHASE1-WPF-DECOUPLING.md) · [程序集边界](ARCHITECTURE.md) · [本地构建](BUILDING_MODERN.md)

| 里程碑 | 本轮交付 | 后续验证 |
|---|---|---|
| M1 | 双端编译归属、平台入口和五条业务流程已建档。七个项目逐项复核关注范围内的导入，详见[语义清单](phase1/boundaries.md) | 每次调整项目引用、共享源码或宿主后重跑两份清单 |
| M2 | 共用实例目录读取、分类、排序与候选选择。两个 Main 的发布和缓存与独立入口对照通过。同一份 DLL 已在 Windows 和 Linux 验证 | 继续核对不同文件系统上的运行结果 |
| M3–M10 | 未实施。现有启动、登录、取消、安装与退出路径保留 | 先统一任务的取消请求、工作线程收尾与锁释放 |

## Mac 开发机交接

此分支在 [#263](https://github.com/DDZmumo/PCL-Living-Fork/pull/263) 的基础上包含开发机原有的 224 项改动。主线和本分支的代码归属有所不同。下文基线清单中的经典启动与工具箱历史链接指向 `3ee790ff`，当前分支由[经典 Main](../classic/modern/Main/PCLLF.Classic.csproj)链接[共享启动源码](../modern/Main/Modules/Minecraft/ModLaunch.cs)，两边保留各自的 `ModLaunch.Shell.cs`。经典 Presentation 也链接了[工具箱实现](../presentation/Pages/Auxiliary/LegacyToolboxPageRuntime.cs)。

在 Mac 上使用 .NET 10 SDK、Git 和 Python 3，从仓库根目录验证无窗口入口。

```sh
git submodule update --init --recursive
python3 scripts/Test-LocalCi.py --suite headless
python3 scripts/Test-LocalCi.py --group foundation
```

接下来按[第一阶段](../PHASE1-WPF-DECOUPLING.md)的 M3 统一任务、取消和实例锁，按 M4–M10 继续迁移其他业务。[第二阶段](../PHASE2-WPF-SHELL-ISOLATION.md)再实现双 WPF 前端独立构建。Windows 的三种构建组合、窗口切换和资源验证仍需在 Windows 上运行。Mac 本机尚未验收。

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

- [现代](../modern/Main/Modules/Minecraft/ModMinecraft.cs)与[经典](../classic/modern/Main/Modules/Minecraft/ModMinecraft.cs)保留原 `InitMcInstanceList*` 入口。原先置于[桌面适配入口](../PCLCS/Minecraft/LegacyMinecraftInstances.cs)的目录批处理、冷扫描、排序与选择候选算法已提取到[产品读取器](../PCLCS/Minecraft/InstanceCatalogReader.cs)。缓存路径复用批处理，仍按已保存顺序取数。冷扫描按 Star、API、OriginalLike、Rubbish、Fool、Error、Hidden 分组。
- 读取器把按序排列的有效候选交给 [InstanceSelectionApplicationService.ResolveCatalog](../PCLCS/Application/InstanceSelectionApplicationService.cs)。它优先使用已保存的有效名称，找不到时取第一条可自动选择的记录，返回[既有选择快照](../PCLCS/Application/ApplicationSnapshots.cs)，不发布窗口事件。桌面继续通过 [SelectInstance](../PCLCS/Minecraft/LegacyMinecraftFolders.cs) 更新选择、最近存档及原有登录状态。取消在枚举、批处理与发布前检查，目录缓存标记放在卡片写完之后。已经完成的单实例缓存写入不回滚。
- [查询入口](../PCLCS/Application/InstanceCatalogService.cs)每次扫描独立装配只读上下文，在同一 `PCLCS.dll` 内复用[真实解析器](../PCLCS/Minecraft/LegacyMcInstance.cs)、[普通实例校验](../PCLCS/Minecraft/LegacyMcInstance.Load.cs)和 [MMC 身份校验](../PCLCS/Minecraft/LegacyMcInstance.Mmc.cs)。不注册活动配置、不写缓存、不修复投影、不替换桌面选中项。带 `.pclignore` 的普通目录由三个入口一致跳过，包括 WPF 首次加载。扫描不能证明安装已经结束，移除标记由安装或恢复流程负责。目录缓存键采用冷扫描中实际决定可见性的标记状态，避免安装在缓存查询与读取之间开始时把缺少实例的列表写到旧键下。原目录新增或移除标记后，下次普通扫描即可刷新。损坏或未决的受管实例保留诊断入口。
- [开发入口](../PCLLF.Headless/Program.cs)仅引用 [Core 工程](../modern/Core/PCLLF.Core.csproj)。未引入额外 Application 程序集、IPC、后台服务或新的可变全局注册表。版本身份取不含扩展路径前缀和尾部分隔符的完整逻辑路径，MMC 的已验证身份另列 `managedId`。输出含路径，分享前请脱敏。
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
dotnet build modern/Core/PCLLF.Core.csproj -c Release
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

[普通整合包安装](../PCLCS/Minecraft/ModpackInstallEngine.cs)原来先整目录复制，再改写解压出的 `PCL/Setup.ini`，然后复制第二遍。失败日志中的第二次复制在文件存在性检查后读取属性时抛出 FileNotFoundException，外层测试等待成功状态直到超时。日志没有记录具体哪个写入者替换了文件。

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
- Windows 干净构建发现调用方的 OutputPath 被资源生成器继承，既有产物会掩盖这一问题。[MainResources.targets](../modern/Main/MainResources.targets) 现在隔离工具与 WPF 的输出路径。使用全新配置并重定向应用目录后，生成器能从自己的 net10.0 目录运行，生成 5 项字节资源和 115 项 WPF 资源。

### 对照与排查

- 全量迁移基线先于产品改动启动。Java 组 19/19，其余组 1,263/1,264，整次基线返回非零。隔离删除的 LockedFiles 用例在准备临时隔离目录时遇到一次访问被拒，尚未进入被测的读写锁定步骤。同一构建保留原断言，单独重跑 `--group mmc-purge` 后 15/15 通过。未确定首次拒绝的原因，保留两次结果，详见 `baseline/migration.log` 与 `mmc-purge-baseline-replay.log`。
- 加入父版本样例时，旧桌面构建仍按当前选中的目录解析父版本。现代版把旧补丁排在应继承入口的实例位置，独立进程读取正确。改为以当前版本所在目录构造父路径后，普通 Release 连续两次通过。首次差异保存在 `m2-local/Release-facade-instance-list-scan.log`。
- 普通和 local-ci 两种构建并发写入 Core 的 obj 目录时发生一次 SourceLink 文件占用，相关构建改为串行后通过。另一次普通构建使用了本地 CI 为 LauncherMainAssembly 还原的测试依赖图，直接使用 --no-restore 会缺少项目引用。按发布工作流重新还原正常工程图后，分别使用 BuildProjectReferences=false 编译测试宿主与命令行入口，均为零警告、零错误，真实三端对照通过。日志保存在 `m2-release-smoke/`。
- 证据文件在本机 `artifacts/phase1/` 下。使用 `core-only-sdk-info.txt`、`core-only-build.log`、`core-only-smoke.log`、`cancel-probe.log` 核对隔离运行。使用 `m2-migration-direct.log`、`m2-final/status.txt` 和 `m2-validation/status.txt` 核对核心回归、普通 Release 对照和文档许可检查。带 `--output` 的脚本可保留两份扫描清单用于复核。

## 回退与后续

- M1 文档和两个检查脚本可独立移除，不影响启动器。M2 如需回退，先移除新增的命令行、测试与工作流入口，再一起恢复原目录读取、模型与配置访问实现，最后同步项目与许可清单。保留此前的工作区改动。无需要迁移或降级的用户数据。
- 共享工作区保留 `artifacts/phase1/m1-m2.patch`（39 个文件）和 `artifacts/phase1/completion/hmcl-setup.patch`（安装修复与回归，3 个文件）。`artifacts/phase1/completion/complete.patch` 是两者合计 42 个文件的完整差异。使用前先运行 `git apply --reverse --check artifacts/phase1/completion/complete.patch`，有冲突时逐文件核对。禁止整仓重置或覆盖后续工作。
- M3 优先核对两个 Main 的任务注册表、实例锁与结束通知，先补取消两次、回滚异常、迟到回调及切换界面的对照。业务代码和静态状态合并前，显示完成和实际收尾仍有时间差。
- 按剩余工作重新估算 M3–M10 约 40–75 人日。任务与启动目标 7–12，账号、启动和退出 10–18，安装与文件事务 7–13，平台实现及其余业务 11–22，跨平台回归与交付 5–10。估算考虑了两个 Main 仍各自持有的运行状态、MMC 文件事务以及其余业务在 Linux 和真实授权环境中的验证。
