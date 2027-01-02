# PR #265 · Windows 现代版交接清单复核

对应[原评论](https://github.com/DDZmumo/PCL-Living-Fork/pull/265#issuecomment-8285143032)在 `dd3f264d` 列出的 28 项。工程已移到 [src/Avalonia](../src/Avalonia)，测试在 [tests/Avalonia](../tests/Avalonia)。[功能映射](design-maps/AVALONIA_MIGRATION_MAP.md)按新目录查服务，[页面清单](../src/Avalonia/docs/WORKSPACE-PAGES.md)按界面查两端实现。

**7 项待接入都有代码，28 项尚未全部验收。** 下表按原分组记录最相关的提交。通过范围以中栏为准。右栏列出仍缺的验证，特别区分模拟服务和真实账号、软件渲染和显卡、局部复现和完整用户路径。经典版及现代 WPF 入口保留，未切换稳定渠道。

## 原清单中的 7 项待接入

| 编号及入口 | 已交付与验证 | 仍需验证 |
| --- | --- | --- |
| **A3-01** [随包导出与权限](../src/Avalonia/docs/BUNDLES.md) | `c1a6d316`、`0e31d3c4`。仅内容、附带启动器、整合包模式。Windows 自包含包、Linux 和 Apple Silicon 本地应用[实测三种导出](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53282145039)。校验清单、玩家权限、隐私样例、取消和失败清理，解压启动两个带程序的 ZIP | 发布前逐个核对第三方内容的分发权。任意模组的二进制隐私无法靠文本过滤保证 |
| **A3-02** [随包启动](../src/Avalonia/Backend/Modpacks/DesktopBundle.Session.cs) | `47588abf`、`94022bbe`。模式标题、按包隔离、首次确认、写入检查、临时或永久解除与安装回执恢复。`6a1a5b5f` 三端两个包能并存并各自唤回，普通配置不变。Windows 首次取消后未提交安装。`2007fdab` 修复禁止切换时的重启选择，Linux 完成[联网安装、回执恢复和试玩](#a3-02-受限包首次准备与恢复) | Windows 实窗从确认安装到进游戏、真实断电恢复 |
| **A3-03** [MMC 来源、升级与修复](../src/Avalonia/Backend/Modpacks/DesktopPackUpdate.Managed.cs) | `2c301d45`、`de0cddf3`。原 ZIP 可按 Modrinth 摘要查找，也可按 Modrinth 或 CurseForge 的项目和版本编号在本机比对。核验后才允许绑定、显示差异、确认与回滚。另测缺失投影和损坏恢复。受控 Prism 包实际启动 Java，核对源包、工作目录、参数、锁和退出 | 外部整合包的在线多版本升级及真实账号进游戏 |
| **A3-04** [普通包更新](../src/Avalonia/Backend/Modpacks/CurseForgePackFiles.cs) | `5fdd996f`、`af4b5c35`。Modrinth 和 CurseForge 的项目、文件、摘要与初装来源记录。用相同副本验明错误项目、过期、离线、缺文件、无来源和新实例分流。`9286ffa1`、`2a590adf`、`9cd4200c` 在 Linux 实测[跨版本更新与中断恢复](#a3-04-普通包在线更新与恢复) | 真实 CurseForge 授权接口和第三方下载权限。未绑定 ZIP 不能获得原地更新权限 |
| **A3-06** [授权配置及会话](microsoft-account-storage.md) | `da1db49b`、`dd70449d`。公共客户端 ID、可选持久化、刷新令牌轮换、切换、失效、取消及注销。Windows DPAPI、临时 Linux 密钥环和 macOS 测试钥匙串均有读写记录 | 有游戏授权的 Microsoft 账号、真实外置服务、多角色和远端撤销。模拟令牌不会算作登录成功 |
| **A3-12** [LivingAgent 与 MCP](../src/Avalonia/Modern/Views/Living/LivingPage.Mcp.cs) | `6271d3a3`、`8b5bdbf8`。Linux 实窗用本机真实模型和独立 MCP 进程完成两次授权、预览、切换目录取消、再次对话和断开。[Windows 实窗](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53278565379)覆盖权限窗、预览、拒绝与切换目录取消 | Windows 同模型与远程 HTTP MCP 组合、第三方服务授权 |
| **A7-01** [升级回退](../src/Avalonia/docs/INSTALL.md) | `506c42a7`、`5f311b3d`、`cf58cc18`。Windows 依赖系统运行时 → 自包含 → 回退，每次均重开。Linux 两份独立包验证锁、写满失败、切换中断恢复和用户目录保留 | 真实生产版本之间的升级、发行签名与公开渠道。当前是用户手动选择并校验预览包 |

## 原清单中的 5 项补对齐

| 编号及入口 | 已交付与验证 | 仍需验证 |
| --- | --- | --- |
| **A2-01** [控件与输入](../tests/Avalonia/Windows/UI) | `1779155d`。预编辑时保护 Enter 和 Esc，实窗测可编辑下拉、滚动关闭提示、弹层、拖动和焦点。预编辑事件由测试注入 | Windows 真实中英文输入法切换、读屏和两版同条件录屏 |
| **A2-02** [资源行和任务](../src/Avalonia/Modern/Views/Resources) | `ac357e99`。千项模组与实例、过滤滚动后行身份和选择、首尾页、窄任务、失败、取消、重试和移除。截图含 `windows-mods`、`windows-tasks-failed` | 两版全部资源类型的长文本、混选、异步图标和实机鼠标对照 |
| **A3-13** [双向页面清单](../src/Avalonia/docs/WORKSPACE-PAGES.md) | `7589e7be`。54 条路由及嵌套入口对照 WPF、目标视图和测试。主窗口内管理账号、世界和投影，日志独立开关。目录检查核对注册表和链接 | 真实登录失败或游戏崩溃后逐条返回、视觉差异复核 |
| **A4-01** [历史主页和安全动作](../src/Avalonia/docs/CUSTOM-HOME.md) | `4a1048e7`、`1b97563b`。读取原历史样例的 14 张卡片，支持旧标签、令牌、折叠与主题。危险类型、命令、越权路径和未确认联网更新均被拒绝 | 更多作者样例在两版同条件下的布局对照 |
| **A4-02** [异常与恢复](../tests/Avalonia/Windows/UI/CustomHome.cs) | `aa56547f`。行列及属性定位、脱敏预览、缺图、重试和空白回退。Windows 深浅色实窗见 `windows-home-missing-dark`、`windows-home-missing-light`，保留源文件 | 扩展历史样例和真实环境的无动画对照 |

## 原清单中的 3 项待排障

| 编号及入口 | 已定位和处理 | 仍需验证 |
| --- | --- | --- |
| **A3-08** [OptiFabric 复现](../src/Avalonia/docs/OPTIFABRIC.md) | `95375f06`。Linux、Java 21、1.20.1 试玩。Loader 0.16.10 就绪，0.18.4 和 0.20.1 停在重映射。绕开启动器直接运行 0.18.4 同样阻塞。提供新建兼容组合提示，不自动降级 | Windows 两版相同副本复测。结论只覆盖所列组合 |
| **A3-14** [切页与窗口动画](../tests/Avalonia/Windows/Integration/HandoffChecks.cs) | `1779155d`、`ac357e99`。复现已离开帮助页的点击抢回导航，增加失效检查。Windows 隔离桌面四轮切页、日志退出中重开三次、关窗被拒后继续操作。Linux 动画开关均复核 | 正常有人操作的桌面、多显示器及长时间交错输入 |
| **A5-01** [原生磨砂恢复](../src/Avalonia/Windows/Composition/WindowsGlass.Visibility.cs) | `22c9994c`。区分主窗被系统隐藏与底板丢失，过期恢复任务退出，失败时降级。Windows Server 26100 原生合成反复最小化、立即恢复及后一次最小化优先均通过 | Windows 10、11 实际虚拟桌面、节能、透明关闭和混合显示环境 |

## 原清单中的 13 项补验收

| 编号及入口 | 已有验证 | 仍需验证 |
| --- | --- | --- |
| **A1-01** [同机采样及原始数据](PHASE3-PERFORMANCE.md) | `9fbfd704`、`94c673a8`。两轮各三对。外观单页重复分配从 14.48 降到 6.46 MiB。最新一轮导航后静置 10 秒私有提交为 224.79 MiB，同机 WPF 为 118.64 MiB | 热启动、内存和导航开销仍高。开机冷启动及真实游戏失焦与切回未覆盖 |
| **A1-02** [依赖与许可](licensing-audit.md) | `3ea3b993`。干净 CI 还原、构建、打包，按实际发布文件生成 `.dependencies.json`。57 个组件、离线许可及三档内嵌字体可核查 | 6 项既有证据待补，最低 Windows 客户端版未实测，清单不能替代锁定全部传递依赖 |
| **A2-03** [缩放和文字](../tests/Avalonia/Windows/UI) | `ac357e99`、`f164cfe8`。虚拟桌面 100%，448 组模拟布局含负坐标和切屏。过去 125% / 150% 实机见[历史记录](PHASE3-PROGRESS.md) | 实体 100% / 200% 显示器、拔屏、多语言、读屏与字体回退 |
| **A3-05** [托管启动与命令](../src/Avalonia/Backend/Launch) | `f8ed5a35`。JDK 21 托管实例夹具、一次性命令审阅、拒绝、取消、输出脱敏、进程退出与锁。未授予旧版命令自动执行权限 | 正版游戏与真实第三方包装器退出时的收尾故障 |
| **A3-07** [账号与皮肤](../src/Avalonia/Modern/Views/Accounts) | `dd70449d`、`2fa08ecb`。[Windows 实窗](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53275572726)验证实例登录方式、取消和保存冲突、离线角色切换、UUID、皮肤及披风、返回实例页。`54026f2f`、`b619c2a1` 接入本机服务，[三端安装包](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53280615808)实测回环纹理、Prism 试玩参数和退出。`6b963c60` 外置角色按需刷新头像并导入皮肤，模拟响应覆盖取消与迟到 | 正版授权、XSTS 恢复、在线皮肤披风、外置站点多角色实测 |
| **A3-09** [Java 管理](../src/Avalonia/Backend/Java) | `b570d6f6`、`7b15336a`。Windows 官方 Temurin MSI 保存、摘要、签名、错误发布者拒绝。`msiexec /a` 隔离解包探测到 8.0.514 x64。Linux 受管 21.0.13.1+2 安装、重扫、拒绝删除已编辑目录和卸载 | Windows 系统安装、UAC 拒绝和安装后重新发现。旧版正版游戏主菜单与正常退出另验 |
| **A3-10** [下载与事务](../src/Avalonia/Backend/Downloads) | `6a8ddf81`、`6b3ed136`、`22ba75b2`。换源、另存、双平台收藏、前置审查、暂停和重试。修复更新后游戏仍引用旧文件名及过早显示 100% 的问题。两端 7 组资源包操作的[逐文件哈希](evidence/avalonia/22ba75b2-resources.json)一致。`a571e115` 支持按次选源，已测 Modrinth 实际批量更新 | CurseForge 真实接口、低空间断点及从补齐前置、收藏、备份还原到再次启动的整轮双端实窗对照 |
| **A3-11** [陶瓦联机](../src/Avalonia/Backend/Multiplayer) | `1f9d4625`。校验正式 0.4.2 归档。Linux 隔离网络中两次本地握手、退出、释放并卸载。端口和进程生命周期另有模拟测试 | 两台获准设备进入同一世界、直连、回退和重连均未验证 |
| **A5-02** [媒体生命周期](../tests/Avalonia/Windows/Integration/MediaLifetime.cs) | `df828e85`。阻塞解码器夹具 8 次创建、3 次恢复、0 重叠。Windows 真实 Media Foundation 对静音片段解码 9 帧，验证方向、循环及退出 | 物理音频设备与热拔插、长时间游戏遮挡、频谱和句柄趋势 |
| **A5-03** [三维渲染](../tests/Avalonia/Windows/Worlds/VoxelRendering.cs) | `00df45dc`、`7b15336a`。私有测试构建用 WARP 执行 D3D11。每类 6 帧，各比较 155897 像素。超出 24/255 容差的像素，Anvil、Sponge 分别 0，种子 4。超宽场景回退、释放与两端拾取通过 | 不同物理 GPU、驱动重置、真实大存档与材质包 |
| **A6-01** [启动与托盘](../tests/Avalonia/Windows/Integration/WindowsSessionChecks.cs) | `3092e38f`、`cf58cc18`、[`c4161f8b`](../tests/Avalonia/Windows/Integration/RestartHandoff.cs)。二次唤回、多配置、worker、语言延后、任务否决关窗和重启失败回退。第二进程按新语言启动，保留实例、主题和日志偏好，退出后能重新取得锁。模拟游戏状态，调用托盘图标和菜单的命令恢复 | 系统通知区实际鼠标输入、游戏与关窗交叠的长时间实机操作 |
| **A6-02** [独立发布](../.github/workflows/avalonia.yml) | `34612c49`、`cf58cc18`。Windows x64 两类包启动及已加载模块检查，Linux x64 和 macOS arm64 原生包在目标系统安装、唤回和退出。`6e1217de` 完成 WPF 三种分发及后台进程检查 | 全新 Windows 客户机的真实下载、任务与日志串联，三个 WPF 主界面完整操作复测 |
| **A7-02** [WPF 共存与回退](../src/Core/PCLLF.Core/Source/Minecraft/InstanceProcessLocks.cs) | `6d50971e`、`bad518a4`。配置导入取消、变化后拒绝、重复导入、重载和故障回滚。不同进程争用同一目录，正常退出和强制终止后均可再次取得锁 | 真实账号与历史收藏往返。互斥限采用这套协议的同用户进程，旧二进制、其他启动器和脱离宿主的游戏仍应避免并发写入 |

## A3-02 受限包首次准备与恢复

Linux x64 用导出的受限包，包名含中文和空格，版本 1.7，覆盖文件为一个本地测试配置。从空目录用 `DesktopBundle.PrepareAsync` 联网安装原版 1.20.1，经官方索引校验和下载支持库、原生文件与资源。去重后共 3,563 项，沿用现有音乐和唱片排除规则。实例写入完成后移走 `bundle-state.json`，重读随包信息，确认原实例、覆盖配置、安装回执和作者限制仍有效。此处模拟提交后丢失状态文件，没有强制断电。

用相同目录和 `DesktopRuntime.LaunchAsync` 在断网的 Xvfb 桌面启动试玩，JDK 21，子进程带 `--demo`。12.57 秒报告就绪，确认纹理图集和 854 × 480 游戏窗口，发送系统关窗请求后 16.03 秒退出，退出码为 0。此轮通过后端入口执行。首次确认窗口与取消由三端随包检查另测。

[策略回归](../tests/Avalonia/Backend/Content/BundlePolicyTests.cs)另测禁用切换时，临时解除后重启从随包目录选回原实例。原实例缺失时不选择可启动的相邻实例。选中后移除回执也会在启动前拒绝，刷新及重开后不覆盖无回执的同名目录。

## A3-04 普通包在线更新与恢复

在 Debian 13 x64 以 [Simply Optimized](https://modrinth.com/modpack/sop) 的公开 Modrinth 项目 `BYfVnHa7` 为样例，游戏版本 1.20.1。使用后端下载、预览、提交和启动入口。首次安装复用了已校验的游戏资源与支持库。没有使用个人实例。

- 12.1 `sMozHnhu` 与 12.2 `j0M8sHri` 都用 Fabric 0.15.11，两个归档附带相同的 `options.txt`。修复前此文件会阻止所有更新。现仅在两版平台来源、同名默认文件摘要和位置均可核实时，将玩家设置排除出写入范围。已有修改和主动删除都保留。新增、变动或来源不明的受保护路径继续只读。
- 12.2 更新后，18 个模组的 SHA-512 和 12 份普通配置的内容均与新版一致。确认玩家设置、存档标记及更新备份，重读项目和版本。12.3 `MSICaFbr` 换用 Fabric 0.16.0，提示安装到新实例，未改动 12.2。用升级后的独立副本、JDK 21 和 Xvfb 断网试玩，19.49 秒报告就绪。确认纹理图集及 1366 × 768 游戏窗口，关窗退出码 0。
- 再取 12.2 副本，向 12.1 的文件事务提交到 60% 时结束测试进程，确认一项模组替换已生效，下一项只写入了 128 KiB。重开时拦截查询和启动。恢复后[37 个文件的路径与哈希](evidence/avalonia/9cd4200c-modrinth.json)全部一致，比较时排除 `PCL/PackUpdateBackups/`。之前这一步会在 `mods/` 留下半个文件。现按日志内的标识处理暂存副本，未完整写入的数据校验留存在该次事务的备份内。旧日志不猜测文件名，不清扫未登记的同名文件。

本机复测可选 `DesktopPackUpdateTests` 和 `dotnet run --project tests/PCLLF.Migration.Tests -c Release -- --group pack-update`。后者本轮 134 项通过。此记录不涵盖 CurseForge 的真实授权。

## A3-07 离线角色外观

`5f4b627d` 的三个已装宿主分别通过 [进程与纹理检查](../tests/Avalonia/Backend/Launch/DesktopSkinTests.cs)和 [Prism 进程检查](../tests/Avalonia/Backend/Content/ManagedInstanceChangeTests.cs)。前者核对单个 UUID、细手臂标记、签名字段、两份 PNG 及游戏退出后停止监听。后者用 JDK 21 本地类检查进程实际接收 `--demo` 和宿主组件，原 ZIP 保持不变。微软和外置账号不走这条服务。

Linux x64 另用 1.20.1 原版试玩和测试皮肤启动，隔离环境只开放回环，看到纹理图集及 854 × 480 窗口。进程创建后直接请求本地服务，确认自定义 UUID 可取回细手臂皮肤和披风，其他 UUID 无内容。关窗后退出码为 0，端口和原生库目录已清理。没有检查第三人称画面，也未登录在线账号。Linux 的 `Process.StartTime` 在不同进程中可相差几毫秒，现按内核启动时刻关联工作进程。运行记录与实例维护也使用同一判断。旧记录缺少内核时刻且 PID 仍存在时继续保护目录。

## A3-07 外置账号头像

在已选角色的验证站点按「刷新头像」，或首次从皮肤库导入该角色的皮肤。[读取逻辑](../src/Avalonia/Backend/Accounts/ExternalSession.Appearance.cs)独立请求公开资料，核对角色及纹理来源。[局部检查](../tests/Avalonia/Backend/Preferences/ExternalAppearanceTests.cs)用延迟响应核对后发请求优先，取消、角色不一致、跨站、重定向、损坏或超限图片均不替换旧头像。高清图可作头像，导入皮肤库仍需 64×32 或 64×64 PNG。只在当前会话缓存头像。真实外置站点与账号尚待授权后验证。

## A3-10 同副本磁盘对照

[Windows 配对运行](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53274777303)在 WPF 现代客户端和 Avalonia 中分别执行实际扫描、匹配、锁检查和文件提交。用[同一个样例](../tests/Avalonia/Fixtures/ResourceDiskSample.cs)生成三份内容相同、名称不同的 ZIP，固定 `options.txt` 指向本地 A 和 B。C 锁定更新。平台回复和下载字节来自本地夹具，避免查询用户资料。Avalonia 原件进入隔离的模拟回收站。WPF 采用原有的直接替换策略。

| 操作 | 传输次数 | 两端相同的落盘结果 |
|---|---|---|
| 单项更新 | 1 | 仅 A 改为新内容 |
| 批量更新 | 2 | A、B 改为新内容，C 仍被锁定 |
| 传输中取消 | 1 | A、B、C 全部保留 |
| 第二份校验错误、模拟磁盘满、传输中锁定 A、独占打开 A | 各 2 | 原件全部保留，新增的锁继续生效 |

七组均检查配置原文、文件名、摘要、锁及资源目录无暂存残留。新旧文件 SHA-256 分别以 `35f72ffee754`、`d54d5cb50e3c` 开头。可在 Windows 构建 Release 的 `tests/PCLLF.Native.Facade.Tests` 与 `tests/Avalonia/Backend` 后运行 [compare_resources.py](../tests/Avalonia/Scripts/Windows/compare_resources.py)。CI 只在最后一个提交标题带 `[resource-sample]` 时做这项对照。

### 公开平台批量更新

2027-01-02 在 Debian 13 x64 的独立目录通过 `LocalModUpdates.Check`、`Apply` 访问 Modrinth 及其 CDN。使用 1.20.1、Fabric Loader 0.16.10 实例描述。Mod Menu 先在本地更名，Lithium 禁用，Fabric API 锁定。以下为完整校验通过后的 SHA-512 前 16 位。下载共两份，备份目录接收两个原件后才报告完成。再查一次无候选，未启动这些模组。回收站使用隔离目录代替桌面服务。

| 项目 | 文件版本 | 原件 | 落盘结果 |
|---|---|---|---|
| Mod Menu | `eTCL1uh8` → `lEkperf6` | `bcf9f30825d51e55` | `9a7837e04bb34376`，7.2.2 |
| Lithium | `vuuAe7ZA` → `iEcXOkz4` | `dc9bc65146f41cf9` | `31938b7e84960989`，0.11.4，保留 `.disabled` |
| Fabric API | `rvI2dfzR` | `de9da2344043b3e9` | 哈希、文件名及锁定不变 |

[CurseForge 专项](../tests/Avalonia/Backend/Content/CurseForgeUpdateTests.cs)使用模拟接口，覆盖同指纹但摘要不同、多项目歧义、版本与加载器、作者禁用分发、下载地址错误、检查中上锁、回收站失败和保留资源包或光影本地文件名。未使用真实密钥。

## A3-12 本地模型和工具权限

2027-01-02 在 Debian 13 x64、Xvfb 和仅有回环网络的临时环境中，运行 llama.cpp `b13895` 及 [Qwen3-0.6B Q8_0](https://huggingface.co/Qwen/Qwen3-0.6B-GGUF/tree/23749fefcc72300e3a2ad315e1317431b06b590a)。模型和推理服务都在启动器进程之外。标准输入输出 MCP 工具只返回固定的合成标记。未提供账号、密钥或真实游戏文件。模型权重和服务未加入安装包。

| 操作 | MCP 读取 | 后续发送给模型的工具结果 |
|---|---|---|
| 拒绝调用 | 0 次 | 拒绝状态，无标记 |
| 允许调用，拒绝发送 | 1 次 | 拒绝状态，无标记 |
| 允许调用并确认预览结果 | 1 次 | 只读预览中的标记出现在请求和模型回答中 |
| 实窗在结果预览时更换游戏目录 | 1 次 | 取消本轮，没有第二次请求。返回原目录后可另发新消息 |

前三项使用实际的 `AgentProviderFactory`、`AgentLocalTools.ConnectTurn` 和 `ReviewedMcpServers`，在回环转发处核对后续请求中的标记和拒绝状态。另在实窗的「扩展」页审阅并连接，完成表中最后一项后重新提问，允许发送成功，手动断开后子进程退出。[实窗回归](../tests/Avalonia/Windows/UI/AgentHelpParity.cs)使用离线服务，不依赖模型下载。

## A6-02 WPF 共存

[Windows 专项](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53281103488)用 `python scripts/Test-LocalCi.py --config Release --suite shells` 从同一提交和固定子模块分别构建三个干净目录。ModernOnly、ClassicOnly、Both 发布文件数分别为 78、78、84，资源键数分别为 134、196、330。默认入口仍选择 Both。三种宿主分别执行皮肤服务和壁纸进程，验证协议、生命周期、无意外 UI 或配置变更。[发布清单](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53281103488/artifacts/18459726330)预计 2027-01-09 到期。该专项未逐个操作三种 WPF 主窗口。

## 复现和证据

- [下载暂停与跨进程语言重启](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53273106332)使用 `c4161f8b`。可在[该轮实窗截图](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53273106332/artifacts/18455841429)查找 `windows-language-restart` 和任务页，预计 2027-01-09 到期。
- [Windows 专项及三端 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53270136158)使用 `7b15336a`，包含 D3D11 WARP 和 Java MSI 专项。[实窗截图](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53270136158/artifacts/18454802290)是临时制品，预计 2027-01-09 到期。Windows Server 2025 x64 10.0.26100，普通窗口检查用 Avalonia 软件绘制。原生合成、视频和 WARP 是独立检查。
- [整合包初装后的三端 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53271274661)使用 `af4b5c35`。后续提交按该分支最新检查结果追踪。Linux 和 macOS 的运行环境及系统集成见[第四阶段矩阵](../src/Avalonia/docs/PHASE4-PROGRESS.md)。
- 普通变更按[功能映射](design-maps/AVALONIA_MIGRATION_MAP.md)筛选相关后端测试。独占 Windows 测试桌面可在完成 Release 构建后执行下列实窗子集。依赖和环境变量见[构建说明](../src/Avalonia/README.md)。

```powershell
$env:PCLLF_AVA_HANDOFF = '1'
dotnet run --project tests/Avalonia/Windows -c Release --no-build -- --software
```

可选的同机性能、WARP 和 MSI 验证分别由最后一个提交标题中的 `[window-sample]`、`[voxel-sample]` 和 `[java-sample]` 触发。WARP 使用测试专用临时 DLL。MSI 检查不注册系统 Java。日常页面变更无需重复这些专项。
