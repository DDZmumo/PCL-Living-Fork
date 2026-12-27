<!-- SPDX-License-Identifier: MPL-2.0 -->

# PCLLF 界面特效与渲染优化设计总图

> 本分支仅保留现代工作台。文中涉及经典界面及双界面切换的设计和测试记录保留作历史对照，相关源码链接指向移除前的版本。

后续开发见 [D3D11 与 DirectComposition 迁移实施图](UI_D3D_MIGRATION_MAP.md)，进度和真机验收记录汇总至 [#159](https://github.com/DDZmumo/PCL-Living-Fork/issues/159)。

最初审查基线为 2026-12-16 的 `main` 分支 `4c855623`。本轮测试以 `a1799a80` 为对照基线，包含随后合入 `main` 的控件库 [#148](https://github.com/DDZmumo/PCL-Living-Fork/pull/148)。下方按时间倒序记录验证结果。

## 当前进度（2026-12-20，本地实验）

**本地实现与完整验收分开记录。** P0、P1、P4 与本机首轮 P2 已完成。A（本地基线）、B（CPU 与调度）、C（共享玻璃）和 E（频谱与环境动效）已按各自范围验证。P3 涉及真实设备恢复，P5 涉及其他机器和发行包。D、F 保留未验项。每个勾只对应该行列明的工作。

普通构建不包含实验着色器。实验构建通过“设置 → 实验功能 → 界面效果渲染”选择自动、优先 GPU 或强制 CPU，设置独立于地图和投影。自动沿用原渲染路径。两个工程使用各自的 WPF 程序集，直接共享 HLSL 源码和策略，绝不跨 Dispatcher 借用可变控件。启动器未加载原生测试 DLL。

| 工作包 | 本轮实施与验证 | 决策 |
| --- | --- | --- |
| R1 动态壁纸 | 1080p 和 4K 片源已做独立计时、短时停用磨砂、复合回放与首帧恢复。备用播放器能用 CPU 小图或 [SceneBlur](native/ui_effects/SceneBlur.hlsl)。 | [原生视频方案](native/ui_effects/Frost.hlsl) 未达 15% 门槛，保留 CPU 配对。Dual Kawase 画质对照未通过。 |
| R2 弹窗 | 现代工作台先接管输入并显示弹窗，再合并抓取私有快照，关闭或替换取消旧任务。普通弹窗继续取用已有材质。静态错误报告增加 [SceneBlur](native/ui_effects/SceneBlur.hlsl) 选项。 | 事件到首次可见 WPF 回调数据见下。未取得桌面实际显示时间。 |
| R3 共享玻璃 | 两端按宿主、尺寸、DPI、来源和半径复用静态图，调整尺寸时合并后台任务。负坐标下的浮层平移与两屏窗口切换验证通过。 | 每宿主最多 6 张、800 万像素。前台仍持有的图、输入与临时缓冲不在该数字内。 |
| R4 染色 | 冻结纯色画刷在 [GlassComposite](native/ui_effects/GlassComposite.hlsl) 合成，中性可读性保护可折入常量。40.5% 面板不透明度滑块位置下，20 组壁纸、主题及性能模式组合，80 个文字采样最低 4.79∶1。 | 动态画刷、非均匀描边或无法安全合并时回 WPF。视频不持续跟色。 |
| R5 频谱 | 共用采样历史、播放位置与帧节奏。[柱状](native/ui_effects/SpectrumBars.hlsl) 和 [线式](native/ui_effects/SpectrumLine.hlsl) 均能通过像素着色器绘制。60 秒静音设备验证，暂停后停止绘制。 | FFT 保留 CPU，普通启动不加载自定义着色器。经典主页在有音乐播放且启用可视化时挂载频谱。 |
| R6 环境光 | [AmbientGlow](native/ui_effects/AmbientGlow.hlsl) 合成更新卡片的两层径向光，复用原生动画时钟。星点和更新卡片改成可见性、最小化、主题、速度及动画偏好事件驱动。 | 稀疏星点仍用 WPF。未加入默认高密度粒子。 |
| R7 圆角 | 五档 DPI 合成对照覆盖直角、独立四角、超限半径、描边与中心颜色。经典 MyCard 与现代设置页均实测启用着色器。 | Windows 的两个显示区域分别为 120、144 DPI，已测隐藏窗口取景与尺寸。可见桌面的抗锯齿和跨显卡表现仍需验证。 |

### 后续整合与后台开销

- [x] **统一控件库**　对照 [#148](https://github.com/DDZmumo/PCL-Living-Fork/pull/148) 的 `134bd6b8`，验证工作台控件、主题、样式检查及页面与 HLSL 材质和性能模式的兼容性。
- [x] **实验功能页**　新旧界面分别在 [现代工作台](modern/Main/Glass/GlassExperimentsPage.cs) 与 [经典设置](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Pages/PageSetup/PageSetupExperiments.xaml) 提供单独入口。显式实验构建提供效果渲染选项，启动加速和计时保留原键、风险确认与默认关闭。启动选项、实例和实验功能的重置互不覆盖。
- [x] **面板透明度**　复用原有取色，按平均亮度、通道能量和明暗变化调整中性遮罩。浅色主题配白底或深色主题配黑底时附加遮罩为 0。深色主题纯红背景初测 3.17∶1，修正饱和色估计后最小为 6.08∶1。两种主题及性能模式联合 80 个采样最低 4.79∶1。见 `phase2/ui-combined-contrast.log`。
- [x] **自动休眠**　[共用窗口策略](modern/Main/Application/LauncherBackground.cs) 处理隐藏、最小化、游戏进程存续时失焦，移除原开关。视频长暂停后归还多余预读和暂存缓冲。地图、投影、动效和流式文本停止刷新，日志、游戏、下载与音乐保留各自的业务状态。详见 [启动性能总图](LAUNCH_PERFORMANCE_DESIGN_MAP.md) L2。
- [x] **前台静置**　[主计时器](presentation/Shell/MainTimerRuntime.cs) 合并任务、拖动与消息唤醒，保留约 7.5 秒的窗口检查。工作台无交互超过 15 秒时放慢兜底刷新。换页或调整大小停止 8 秒后，单次清理离场实例卡片、日志卡片与旧尺寸缓存。按托管内存与分配门槛限频申请非阻塞回收。见 `phase2/ui-quiet-background-replay.log`。
- [x] **换页监听**　两套玻璃表面共用相对路径计算。相同祖先只订阅一对属性通知，滚出裁剪区的卡片跳过取景更新。试验中额外订阅可变变换的 Changed 事件会使 80 帧分配从约 217 KB 增到约 601 KB，已移除此重复订阅。嵌套变换、更换变换对象、视频纹理与卸载复测通过。见 `phase2/ui-tuned-map-page.log` 与 `phase2/ui-tuned-glass-shell.log`。
- [x] **首次切换**　[按需准备](modern/Main/Application/ShellPreparation.cs) 只在进入个性化、CPU 条件允许且没有运行中的游戏时预编译目标界面的部分入口。切换不等待预编译，也不预建另一扇窗口。新旧界面在显示前准备目标设置页，经典页仍会初始化实例选择。最终 5 轮交错，保留经典侧栏和个性化实际加载事件。未预热与已预热的目标首帧中位数，切到经典为 644 → 606 ms，切到工作台为 591 → 527 ms。准备任务分别用了 53 和 62 ms，已从切换计时中分列。测量不含完整动画、真实登录和实例目录扫描。见 `phase2/window-times.csv`。
- [x] **音乐交接**　首次切换时复现经典个性化页读取空引用。改为按当前播放列表的数量更新控件，接管后重新显示，省去一次 UI 线程目录枚举。实际 Loaded 在未接管、已有空列表时均通过，接入 2 首再清空也通过。见 [切换回放](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/ShellCostChecks.cs)、`phase2/ui-errbefore-direct-return.log` 和 `phase2/ui-hotfix-direct-return.log`。
- [x] **静置时钟**　两端装饰离场时移除循环时钟并保留进度。12 和 16 个星点初始化分配为 17040 与 21312 字节。经典账号、启动选项、Java 和联机刷新只跟随可见页及所在窗口的唤醒状态。Java 列表只在搜索状态或数据变化时重建，账号控件恢复时立即刷新。见 [窗口状态](PCLLF.WPF.Core/Motion/WindowActivity.cs) 与 `phase2/ui-active-map-decor.log`。

- [x] **休眠与唤醒回放**　[独立测试](tests/PCLLF.Native.Facade.Tests/LauncherBackgroundChecks.cs) 对应 4K / 24 fps 片源，5 个新进程各验证 16 种状态组合和 12 次唤醒。主进程播放时 5 秒中位工作集 386.5 MiB，模拟游戏运行后失焦 214.0、隐藏 214.0、最小化 224.7 MiB。15 段休眠样本的帧回调、队列和暂存缓冲池均为零，恢复后 5 秒中位数为 120 帧。独立日志保持接收能力。见 `phase2/power.csv`，未启动真实游戏。
- [x] **工作台静置回放**　[设置页测试](tests/PCLLF.Native.Facade.Tests/WindowIdleChecks.cs) 连续切换 32 次并检查退出页引用。单轮静置 60 秒的进程 CPU 时间为 46.88 ms，分配约 40 KiB，工作集由稳定前的 233.5 降至 224.4 MiB，随后隐藏 10 秒主窗口刷新 0 次。内存读数受运行时复用和系统缓存影响。详见 `phase2/window-and-power.md`。

- [x] **下拉框文字**　[统一模板](modern/Main/Glass/GlassPresentationResources.xaml) 让选中值与下拉项继承控件前景。实测旧的隐式文本样式把选中值固定成 `#404861`。修复后浅色与深色分别为 `#242424` 和 `#F4F4F4`，见 `phase2/ui-rechecked-colors.log`、`phase2/experiments-light.png` 和 `phase2/experiments-dark.png`。

- [x] **同进程 96 次换页**　连续三轮各 32 次，停留后主进程工作集为 216.77、215.29、210.83 MiB。再静置一分钟为 210.73 MiB，开始时为 193.23 MiB。最后一分钟进程 CPU 时间为 62.50 ms，累计分配 26.3 KiB。未手动强制回收，未观察到逐轮增长。另测 30 轮切壳，闲置时工作集 213.5 MiB，测试末强制回收后无残留窗口或视图。见 `phase2/active-idle.csv` 与 `checks/ui-prototype/Motion/switches.log`。

- [x] **交替切换壁纸与界面**　在 30 轮新旧界面往返中交替静图、视频，同时运行独立日志窗口与静音输出。经典个性化页每次都经过真实加载，并核对启动主页没有被多余挂载。静图前、中、后各五次的工作集中位数分别为 285.4、299.2、298.6 MiB，视频为 405.2、404.4、403.0 MiB。回收检查没有遗留经典窗口。窗口载入计时和播放切换动画耗时分别记录，见 `phase2/handoff.csv`。

### 本机对照与边界

第二轮测试以 `artifacts/ui-rendering-local/phase2/` 为根目录。比对数据只来自本机进程，按需触发。文末保留尚未通过的原始验收要求。

- [x] **竖栏优化前后对照**　[压力测试](tests/PCLLF.Native.Facade.Tests/RenderingProfile.cs) 用 40 个独立进程，两个二进制各 5 轮，4 种模式、200 个阶段共取得 509751 个 WPF 回调时间戳。50 张卡片下，自动模式每轮 30 对竖栏开合的进程 CPU 中位数为 12594 → 5297 ms，UI 分配为 163.43 → 114.83 MiB。回调间隔 P95 为 17.12 → 17.10 ms。各阶段均无新增静态模糊图。换页进程 CPU 此时增长 7.9%，后续改为一次提交变换矩阵。两组并行时段有其他测试，原始数据及方法见 `phase2/comparison.md`。
- [x] **联合优化对照**　4 版各 5 轮，每轮 4 个进程。80 个进程、400 段和 1,009,847 个回调时间戳通过校验。自动模式连续换页 30 秒，进程 CPU 时间中位数从 8453 降到 5313 ms，UI 线程分配从 140.11 降到 65.69 MiB。30 对竖栏开合进程 CPU 时间从 12594 降到 3734 ms。静态模糊无额外重建。本机离屏回调 P95 在换页时从 5.84 增至 6.32 ms，竖栏从 17.12 增至 17.28 ms，部分轮次有其他负载。GPU 进程忙碌时间与真实上屏帧率均未取得。详见 `phase2/rendering.html` 和 `phase2/final-comparison.md`。末组对应 `ui-quiet`，后续切壳与歌单修复另测。

- [x] **交错复测**　暂停其他测试及编译，用 `ui-measured` 和原目录测试副本 `ui-rechecked` 轮换先后顺序，共 6 对自动模式短回放。每段 4 次换页，UI CPU 中位数 257.81 → 78.12 ms，进程 CPU 为 890.62 → 867.19 ms，UI 分配 9.20 → 4.50 MiB。换页回调间隔 P95 为 15.06 → 14.93 ms，P99 为 16.83 → 17.00 ms，各自范围重叠。短时间窗口无法证明真实显示帧率改善。见 `phase2/paired.md`。

**专项验收记录**　下表按第 5 节的原编号对应。这里列出的是本地测试覆盖范围，跨设备、前台和系统会话的验收条件仍保留在原清单。

| 场景 | 本地已验证 | 证据或仍需实测的边界 |
| --- | --- | --- |
| T01 同源扇出 | 50 张卡片、侧栏、频谱、独立浮层、两个半径及最后读者退出 | `ui-prototype-map-scene.log`、`ui-prototype-map-resize.log` |
| T02 取景与分层 | 五次嵌套报告、72 次普通及警告弹窗收尾、快照替换与取消 | `ui-prototype-edges.log`。前台焦点与合成最后一帧仍待验 |
| T03 脏区 | 双壳共 28 张动态高反差测试图与全图重建一致 | 单独跑混合 DPI 对齐，未测亮点穿过两块物理屏的实际显示 |
| T04 安全启动 | 强制 CPU、缺库、摘要错误、软件渲染及两套壳的着色器延迟加载检查 | `safe-*.log`、`ui-software.log`。完整主程序桌面冷启动仍待验 |
| T05 故障 | 已知效果局部停用、整窗回退、共享表面失效和恢复、音频与滚动保持 | `recovery.log`、`ui-prototype-map-faults.log`。未制造真实驱动故障 |
| T06 多窗口 | 120/144 DPI 隐藏窗口六次交接，独立日志、浮层与窗口释放 | `ui-prototype-display.log`。Windows 同时列出虚拟适配器，不能推断跨显卡表现 |
| T07 低配 | 2 个计算名额、6 项缓存、分配失败、性能模式与恢复 | `force-session.log`、`wpf-test-ui-prototype.log`。未改变系统高对比度设置 |
| T08 时钟 | 24/30 fps 视频、静音设备 60 秒、144 Hz 模拟时钟、停用与释放 | 组合场景按本机 WPF 回调运行，未使用 144 Hz 物理扫描作时间基准 |
| T09 现代启动 | 正常、跳过入场、性能模式、减少动效、停帧、引导停留与途中改变偏好 | `ui-prototype-motion-usability.log`。真实桌面冷、热启动待验 |
| T10 经典启动 | 正常、慢加载、提前关闭、动效中断与停帧 | 使用隔离的经典主窗和实际加载控件，未触发线上启动公告 |
| T11 双壳退出 | 取消、重入、计时器终止，取消退出后恢复视频、输入与遮罩 | `ui-prototype-compatible-close.log`。系统结束会话和驱动中断仍待验 |
| T12 双向切换 | 30 轮交替静态和视频，日志及静音设备持续运行，另测首帧失败 | `ui-prototype-pair-stress.log`。取当前视频帧交接，不覆盖跨屏连续解码 |
| T13 经典页面 | 收藏多选、子页重入、嵌入页、消息队列与卡片材质 | `ui-prototype-final-classic-shell.log`、`ui-prototype-classic-limited.log`。系统透明度关闭和真实前台连贯交互待验 |
### 第一轮单机数据

- 设备为 Windows 11、RTX 5070 Laptop，WPF Tier 2，120 DPI。1080p 和 4K H.264 片源均在实际 Media Foundation 解码后以 1920×1080 原画和 320×180 磨砂面作比较。每种后端 5 轮，每轮 12 秒，交替顺序。首帧初始化、解码及公共暂存复制单独计时。提交包括工作线程调度、上传、GPU 完成同步和 WPF 交接。没有将 GPU 时间戳当作整帧时间。
- 直写共享表面时，1080p 素材 CPU/GPU 提交中位数分别为 2.019/1.960 ms，P95 为 3.372/3.108 ms，60 秒进程 CPU 时间为 31.67/28.84 秒。4K 素材相应为 2.014/2.058 ms、3.259/3.258 ms、88.59/91.17 秒。两种素材各遇到 1 次非阻塞锁忙，整对跳帧。比较前的校验使用奇数尺寸、带填充行与随机第四字节，原画与模糊面都通过逐像素对照。显示循环没有 GPU 读回。D3DImage 每次 TryLock 超时也平衡 Unlock，失锁时仍按播放时钟调度。
- 同步 CPU 播放 300.5 秒，50 次循环、7212 次成对更新、0 次单边更新，队列峰值 2 帧。常规 4K 首帧 675、123、143 ms。注入首选读取阻塞时第 2.07 秒恢复，主进程和备用进程工作集为 166 和 231 MiB，私有字节合计约 305 MiB。工作集相加可能重复计算共享页。独立待机测试中，视频工作集 488 MiB，换回静态后第 5 秒 299 MiB，第 30 分钟 229 MiB。私有字节分别为 185.4 和 184.9 MiB，托管堆从 34.2 增至 39.6 MiB。没有主动清理工作集或强制 GC。
- 同尺寸半分辨率错误报告，30 次热开合，路由 Click 到首次可见 WPF 回调中位数从 134.23 降至 96.09 ms，P95 从 171.90 降至 122.91 ms。此数值不包括物理鼠标、DWM 与屏幕扫描。普通确认框 30 次均无整窗抓图。长测和原生对照使用独立测试进程，与打包产品的实机验收分开。
- [构建及复测方法](native/ui_effects/README.md)。原始数据保存在本地忽略目录 `artifacts/ui-rendering-local/`。未验证 Windows 10、集显、混合 DPI 真机、设备重置或单文件发布包。没有对外发布或上传实验结果。

## 首轮记录（2026-12-18）

当时已完成 P0 和部分 P1。以下是第一轮 WPF / CPU 对照。

| 工作包 | 已接入与本机观测 | 待验证 |
| --- | --- | --- |
| R1 视频 | 画面和磨砂同帧提交，预读队列由 4 帧减到 2 帧。横屏上限 1920 × 1080，竖屏 1080 × 1920。最小化或隐藏超过 5 秒可释放读帧器。新增首帧超时恢复和分段计时。 | 长视频循环 5 分钟、不同编解码器及显卡驱动、跨屏、兼容播放器的独立计时 |
| R2 弹窗 | 大背景快照默认宽高各取一半，逻辑取景不变。静态崩溃报告开合中位耗时从 66.8 降到 21.9 毫秒。现代普通弹窗沿用已有主体材质，未测得明确提速。 | 真正点击到首个可见帧、普通弹窗快速反向开合和混合 DPI |
| R3 共享磨砂 | 经典居中填充的静态图片按宿主和半径共享。50 张卡片、30 次滚动只构建 1 份卡片背景，滚动重建 0 次。强制离屏绘制中位耗时从 233.1 降至 42.0 毫秒。平铺、动态及复杂背景沿用实时取景。 | 更多样式、多窗口、1 和 10 张卡片的独立对照 |
| R4 取色 | 对冻结位图按对象弱缓存，保留视频黑场重试策略。重复取色中位耗时从 0.076 毫秒降到 0.001 毫秒以下。 | 多主题对比度矩阵、色域与动态跟色实验 |

R2–R4 的数据来自 Windows 11、125% 缩放、1200 × 720 DIP 的独立 WPF 窗口。每组排除 1 次冷启动后测 30 次。统计的是 UI 线程同步工作，不能换算为实机帧率。原始数据放在本地忽略目录 `artifacts/render-map/`，测试入口见 [RenderingMapChecks](tests/PCLLF.Native.Facade.Tests/RenderingMapChecks.cs)。

### R1 首帧与资源释放

- [同步播放器](PCLLF.WPF.Core/Glass/VideoWallpaperPlayback.cs) 在首选读取超过 1.5 秒时发起一次 [独立软件解码](PCLLF.WPF.Core/Glass/WallpaperReaderWorker.cs)。先取得有效帧的路径继续播放，另一条路径不得再次提交。总等待上限为 6 秒，保留原有 WPF 兼容播放器。只调整备用进程允许使用的处理器，不改变主程序或游戏的处理器设置。
- 备用进程通过管道接收指令，复用一个有大小上限的共享画面。替换、关闭和超时均取消过期请求。已进入系统的同步读取只能等原生调用返回后由所属线程释放，限制同时挂起的读取数。
- 首轮 4K H.264 24 FPS 测试出现过首帧超时。新旧构建都能复现，定位在首个样本返回之前。最终一轮在默认进程设置下连续打开三次，首帧分别为 1.81、0.18、0.14 秒。延迟首选读帧的模拟场景在 2.06 秒恢复，取消、迟到回调和两条路径都超时的检查通过。原生首次读取偶发阻塞的根因仍待确认。
- 完整窗口复测中备用进程在 2.07 秒给出首帧。输出 1820 × 1024，10 秒内画面和磨砂各更新 242 次，暂停恢复通过。备用进程只在恢复时启动，按继承的处理器范围和空闲采样选择最多 8 个处理器。未取得可用采样时保留继承的范围。
- 单独验证原目录 Release 中的备用进程时，直接启动且不执行处理器选择曾超时。采用生产调用方的选择策略后连续三轮均返回了 6 帧递增时间戳，第一帧数据分别用时 365、363、335 毫秒，进程退出码均为 0。该时间只覆盖发送解码参数到收到帧，不含 1.5 秒的首选等待和窗口呈现。备用进程工作集单次采样约 226 MiB。
- 同一窗口从 4K 动态壁纸切回静态壁纸 3 次，等待 4.5 秒后主进程工作集分别为 344、301、318 MiB。已检查两种播放器均解除绑定。此组只统计主进程，不能据此推断同时播放时的进程总占用或所有机器的内存下限。
- 复测使用 `glass-window` 组。设置 `PCLLF_VIDEO_OPENING` 为本地样本路径可执行首帧和超时注入。常规播放测试使用 `PCLLF_VIDEO_WALLPAPER_SAMPLE` 指定文件，分别启用 `PCLLF_VIDEO_STEADY=1` 或 `PCLLF_VIDEO_SWITCH=1`。清除测试变量后运行常规回归。

**实施主线**　R1 提供视频帧，R2 提供受限的界面快照，R3 管理共享采样，R4 和 R7 负责最后的颜色与形状。五项组成同一套玻璃效果处理流程。R5 音频和 R6 环境动效各自生成绘制数据，复用这套流程的调度、资源管理、合成与降级机制。CPU 是从第一天就能独立运行的基准实现。七个编号表示可分别验收的功能，不要求建立七套后端。

**首个里程碑要回答一个问题：在同样的画质下，改进共享采样、缓存和提交时机后，自研 GPU 通道还能带来多少收益？** 先测弹窗首次打开、经典界面多卡片滚动、动态壁纸这三个场景。现有 WPF 实现作为可随时切回的对照组。每种效果允许独立选择实现。

相关约定见 [程序集边界](docs/ARCHITECTURE.md)、[工作台 UI](docs/GLASS_UI.md)、[构建与测试](docs/BUILDING_MODERN.md) 及 [许可审计](docs/licensing-audit.md)。

## 1. 代码审查与优先级

| 编号 | 现有实现与可核对的事实 | 待验证的瓶颈 | 第一项改动 |
| --- | --- | --- | --- |
| R1 动态壁纸实时磨砂 | [GlassVideoWallpaper](modern/Main/Glass/GlassVideoWallpaper.cs) 支持同步播放与 MediaPlayer。同步路径的 [VideoWallpaperPlayback](PCLLF.WPF.Core/Glass/VideoWallpaperPlayback.cs) 在解码侧对每个输出像素四点采样，磨砂图最多 320×240，使用缓冲池和 CPU 模糊。呈现时同时取得两张位图的非阻塞锁 | 原画写入、解码、模糊、提交谁最贵尚未测定 | 先分别计时，再比较 CPU 路径和一次上传后生成两张纹理的方案 |
| R2 弹窗背景模糊 | [现代弹窗](modern/Main/Glass/GlassModalEffects.cs) 的静态背景路径会按物理尺寸构造 RenderTargetBitmap。普通弹窗与崩溃报告对主体的处理不同。现代缓存比例为 0.6，[经典项目中的对应实现](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Glass/GlassModalEffects.cs) 为 1，两者峰值半径均为 6 | 截取整个主体、布局刷新、切换 CacheMode 都可能影响首帧 | 先拆开测量背景捕获与模糊耗时，试验缩小捕获和复用 |
| R3 多层玻璃合成 | [GlassSurface](PCLLF.WPF.Core/Glass/GlassSurface.cs) 使用 [WallpaperBlurCache](PCLLF.WPF.Core/Glass/WallpaperBlurCache.cs)，按来源、修订号、布局尺寸、DPI、拉伸和半径缓存。已有 6 项缓存上限、4096 最大边和 800 万像素限制。[ClassicFrost](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/presentation/Controls/ClassicFrost.cs) 每个实例持有 VisualBrush、BlurEffect 和 0.5 倍缓存，卡片半径 24，侧栏 36 | 经典界面同源多卡片可能重复采样，现代界面可能在尺寸变化时频繁重建 | 先给经典卡片试接共享背景，保留局部取景和裁剪 |
| R4 染色、亮度、饱和度 | [侧栏调色](modern/Main/Glass/GlassSidebarPalette.cs)、[频谱调色](modern/Main/Glass/GlassVisualizerPalette.cs)、[GlassMaterial](PCLLF.WPF.Core/Glass/GlassMaterial.cs) 与主题资源分别参与配色 | 取色、画刷更新和逐像素调色容易被混为同一项成本 | 按来源修订缓存取色，优先更新颜色参数，批量像素操作再合并进最终采样 |
| R5 音乐频谱与波形 | [现代可视化](modern/Main/Glass/GlassAudioVisualizer.cs) 已处理可见性与重复渲染时间，波形绘制会创建 StreamGeometry。另有[经典项目实现](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Glass/GlassAudioVisualizer.cs) | 音频数据处理、几何分配和透明覆盖绘制的占比未知 | 先量每帧分配与隐藏后回调次数，再试验窄区域批量绘制 |
| R6 动态光效和粒子背景 | [经典星空](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Controls/ThemeStarfield.cs) 使用透明度动画时钟与 300 ms 状态检查。[更新卡片](modern/Main/Controls/LauncherUpdateCardBackground.cs) 也有动效生命周期 | 少量星点搬到全窗着色器可能增加填充和耗电 | 优先停掉隐藏层和无变化的轮询，密集效果单独评估 |
| R7 圆角、渐变、边缘高光 | [玻璃表面](PCLLF.WPF.Core/Glass/GlassSurface.cs) 已缓存几何。[窗口区域](PCLLF.WPF.Core/Glass/GlassWindowRegionClip.cs) 负责原生点击边界 | 高 DPI 缩放、半像素错位、重复描边易出现锯齿和亮边 | 先校准像素对齐，仅在大面积、可合批的玻璃表面试验距离场 |

### 容易误判的入口

- [现代壳](modern/Main/Glass/GlassShellIntegration.cs) 请求同步视频，失败后还可以走 [LiveVideoFrost](PCLLF.WPF.Core/Glass/LiveVideoFrost.cs) 的缩小画面加 WPF 模糊。代码搜索中 [VideoWallpaperSampler](PCLLF.WPF.Core/Glass/VideoWallpaperSampler.cs) 的显式构造位于 [GlassShellChecks](tests/PCLLF.Native.Facade.Tests/GlassShellChecks.cs)。只改采样器无法证明生产路径受益。测试必须记录实际播放后端。
- [经典主窗](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/FormMain.xaml.cs) 由 ClassicFrost.SetBackdrop 连接 ImgBack。[经典主窗布局](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/FormMain.xaml) 将侧栏与 PanMsg 分层。要从真实入口跟踪，避免只改同名 Glass 类。经典项目在 [WPF Core 工程](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/PCLLF.WPF.Core/PCLLF.Classic.WPF.Core.csproj) 中链接部分共享源码，同时单独编译 GlassSurface 和 GlassMaterial。链接同一源文件也会生成两份静态状态。
- [桌面合成](PCLLF.WPF.Core/Glass/GlassDesktopComposition.cs) 使用系统背景画刷。[弹出层](PCLLF.WPF.Core/Glass/GlassPopupBackdrop.cs) 已能共享宿主缓存。[场景磨砂](modern/Main/Glass/GlassSceneFrost.cs) 另有局部视觉取样。桌面、壁纸、窗口内已绘制内容是三种不同来源，不能相互冒充。
- [体素渲染器](PCLLF.WorldPreview.Wpf/Gpu/D3D11VoxelRenderer.cs)、[原生桥](native/world_d3d11/bridge.cpp) 和 [编译脚本](native/world_d3d11/Build.ps1) 可参考 D3D11、D3D9 表面和 D3DImage 的交接方式。体素着色器、渲染线程和设备故障状态不直接供 UI 使用。不要让启动器依赖用户打开过地图，也不要在 UI 线程照搬阻塞式 Lock。

## 2. 实现边界与数据流

保留 WPF 控件树、文字排版、命中测试、键盘焦点、无障碍、窗口区域及弹簧动画。自研后端只输出装饰层。现代和经典共享同一套效果参数与失败语义，各自决定布局和主题。

```text
静态图片 ── 来源修订与解码结果 ─┐
视频 ───── 带时间戳的同源帧 ───┼─ 每窗口调度 ─ CPU / D3D11 ─ 只读帧 ─ 局部采样、调色、裁剪
弹窗 ───── 不含弹窗的主体快照 ─┘                                  │
音频数据、装饰图元 ────────── 可见性与帧预算 ──────────────────────┤
系统桌面 ── 继续使用 Windows 合成或主题底色 ─────────────────────┤
                                                          WPF 叠加文字与交互
```

### 2.1 复用清单与所有权

| 组件及范围 | 可以共用什么 | 必须隔离什么 | 接入点 |
| --- | --- | --- | --- |
| 玻璃 R1/R2/R3/R4/R7 | 来源标识、采样坐标、降采样层、模糊核、颜色参数、圆角覆盖率 | 背景内容不同的快照、不同半径的最终帧、不同窗口的可变控件 | GlassSurface、ClassicFrost、GlassSceneFrost、GlassModalEffects |
| 音频 R5 | 每个播放会话一份带采样时间的频带数据，柱状、曲线以及有需要的光效都从这里取值 | 播放控制、音频缓冲、不同视口的平滑状态。关闭光效不得停止音乐 | 两端 GlassAudioVisualizer 的 MusicSamples.Snapshot、Analyse、PrepareBands |
| 环境动效 R6 | 星点、光尘、脉冲的时间步长、可见性、调色与批量绘制 | 主题启停条件、随机种子、各控件的局部范围 | [UpdateAmbience](modern/Main/Glass/UpdateAmbience.cs)、ThemeStarfield、LauncherUpdateCardBackground |
| 调色 R4/R5/R6/R7 | 同源一次取色，按消费者派生侧栏、频谱、装饰、高光颜色 | 手动选色、文字对比度、警告色与独立强度 | [GlassSidebarPalette.Read](modern/Main/Glass/GlassSidebarPalette.cs)、[GlassVisualizerPalette.Resolve](modern/Main/Glass/GlassVisualizerPalette.cs) |
| 图片与缓冲 R1/R2/R3 | [图片解码尺寸限制](PCLLF.WPF.Core/Glass/WallpaperImageDecoder.cs)、像素格式描述、裁剪换算、池化和预算统计 | [视频原生缓冲](PCLLF.WPF.Core/Glass/VideoWallpaperBuffers.cs)、托管数组、GPU 纹理分别归还各自的池。敏感快照不可交给其他消费者 | WallpaperBlurCache、VideoWallpaperPlayback、WallpaperPopupContext |
| 子窗口与弹层 R2/R3/R4/R7 | 主窗、日志、工具提示和菜单共享静态图像、色板与取景算法 | [日志窗口](modern/Main/Glass/MinecraftLaunchLogWindow.Modern.cs) 有自己的壁纸宿主、标题栏和最低底色要求。窗口移动、DPI、焦点、关闭时机单独处理 | GlassPopupBackdrop、WallpaperPopupContext、GlassMaterial |
| 帧时钟与设备 R1–R7 | 按需唤醒、帧时间、后台任务预算、诊断、设备故障通知 | 视频解码时钟、音频时钟、弹簧积分和 DWM 桌面合成各自保留。设备共享不等于所有窗口共享一个帧号 | [SpringMotion 与 CompositionMotionClock](PCLLF.WPF.Core/Motion/SpringMotion.cs)、[GlassBackdropRecovery](PCLLF.WPF.Core/Glass/GlassBackdropRecovery.cs) |

首期在现有工程内按职责拆分。共享算法可以通过链接源码接入两端。**需要保证全进程只有一份的对象必须有一个真正的所有者**。先核对两套壳的程序集加载上下文，由启动器宿主显式传递会话或共享服务。跨程序集只传共同契约里的数据，不强转两份同名类型。若运行时暂时无法共用，则限定为当前壳持有设备，切换时交接已冻结的末帧并释放旧设备，记录峰值重叠时间。

### 2.2 分层依赖与取样边界

```text
壁纸源 W ── 缩小与模糊 ── W24、W36 ── 侧栏、卡片、同源浮层
    └── 主体内容与场景内装饰 ── 主体 B
                                 └── 必要时捕获 B ── B6 ── 弹窗背景
                                             └── 局部磨砂 ── 弹窗材料
弹窗前景、文字、按钮、焦点框 ────────────────────────────── 最终合成
桌面合成画刷 ──────────────────────────────────────── 独立系统通道
```

- **同一张图可以复用，不同画面只复用算法。** 两张卡片都看壁纸，直接采同一个 W24。需要看见下层列表文字轮廓的弹窗必须取 B。视频弹窗沿用现有视频磨砂时直接取对应视频帧，只有产品明确要求模糊实际页面才增加 B 捕获。桌面合成不要求获得桌面像素。
- 以固定的层次顺序收集需求，禁止一层读取自己的输出。嵌套弹窗仅在栈变化时生成下层快照。关闭上层时按来源修订检查旧快照是否仍有效。若存在循环依赖或无法可靠捕获，退回已知安全的背景与中性遮罩。
- 明确 R5/R6 位于玻璃前方还是后方。仅位于取样层下方、且确实参与背景效果的动效才能使该层失效。默认让纯装饰绘制在共享壁纸模糊之后，避免一颗星闪动就让所有卡片重新算磨砂。变更原有层序须做视觉对比。
- 弹窗私有快照只活到相应消息关闭，禁止跨对话、账号、游戏日志窗口或崩溃报告复用。清空敏感缓冲再归还，禁用快照持久化。设备丢失或关闭途中不允许异步结果把已释放的背景重新挂回去。

### 2.3 分辨率金字塔和内存预算

下面以 1920×1080 的 32 位输入为例。表中用途是候选方案，不能直接由层级推算模糊半径。W24、W36 仍按逻辑像素定义，实际卷积考虑 DPI、裁切和降采样倍率。

| 层级 | 尺寸 | 单份约占 | 生成条件 |
| --- | --- | ---: | --- |
| L0 | 1920×1080 | 7.91 MiB | 优先借用已有原画，无需额外复制 |
| L1 | 960×540 | 1.98 MiB | 轻度模糊或高精度局部取景 |
| L2 | 480×270 | 0.49 MiB | 常规卡片候选 |
| L3 | 240×135 | 0.12 MiB | 大半径背景候选 |
| L4 | 120×68 | 0.03 MiB | 仅在大半径且观感合格时申请 |

1. **从需求反推所需层。** 同源同帧可共享降采样前缀，分叉处保留各自半径的上采样或 CPU 卷积输出。没有磨砂消费者时跳过整个分支。同步视频已经有最多 320×240 的小图路径，CPU 先直接利用它，不再生成一条全尺寸金字塔。性能模式默认跳过磨砂。
2. **分开建键。** 源键包含内容域、宿主或可共享来源、修订号和色彩格式。采样键增加裁切、物理尺寸、拉伸、DPI 与边缘规则。模糊键增加半径、核、层级和质量。材质只保存颜色、强度、圆角、UV 和透明度。GPU 资源还必须绑定适配器与设备代次。CPU 输出与 GPU 输出不可误命中。
3. **按峰值计费。** 示例 L1–L4 单份合计约 2.63 MiB。独立 L0 加双份中间层约 13.16 MiB，尚未计上采样分支、帧槽、行对齐、共享表面和 WPF 副本。CPU 按实际租用长度或 stride×高度计量，GPU 按实际分配估算，借用对象标注来源并避免重复相加。
4. **按顺序释放。** 先淘汰无人使用的旧来源和过时代次，再释放高精度临时层，最后减少动态效果质量。池内仅回收引用计数为零且对应计算已结束的资源。达到软上限时拒绝新增可选装饰；达到硬上限时保留当前可用帧并切到低成本路径。P1 测量后分别给出 CPU、GPU、每窗口和全进程预算。

### 2.4 失效规则与局部更新

| 变化 | 需要更新 | 保持不变 |
| --- | --- | --- |
| 鼠标移动、按钮悬停 | 旧、新高光范围的并集，仅对应材质 | 壁纸解码、色板、模糊层 |
| 竖栏开合、卡片滚动 | 可见表面、UV、裁剪与旧新覆盖范围 | 取景基准未变时的背景和卷积 |
| 切换主题、颜色、面板透明度 | 色彩映射、画刷和可读性遮罩 | 同一原图、同一半径的模糊层。主题同时更换图片时另行失效 |
| 新视频帧 | 当前视频依赖的清晰面和磨砂面 | 无关静态缓存、弹窗冻结快照 |
| 主体局部变动 | 有实时采样者时更新相交区域 | 局部变化以外的卡片，按设计冻结的弹窗 |
| 新弹窗或层栈变化 | 新来源或对应的下层内容快照 | 下层未变化的壁纸及色板 |
| 壁纸源、DPI、适配器变化 | 更新相应来源、采样或设备代次 | 不相关窗口和独立音频状态 |
| 切壳、切账号、关闭窗口 | 取消对应任务，解绑呈现、释放私有快照 | 仍被其他宿主明确持有的只读资源 |

脏区先在来源坐标系合并旧、新边界，向外扩展该层滤波核实际覆盖范围，再逐级映射，左上取整向下、右下向上。局部计算需从相邻有效像素读取边缘，禁止直接对脏区边界做镜像。旋转、未知变换、全画面视频、无法推断依赖或脏区总成本超过整图时，回到整层重绘。先做来源级跳过，再做局部像素更新。CPU 与 GPU 使用同一失效判定，局部结果对照整层重绘验证接缝。

### 2.5 统一调度与生命周期

每个 Dispatcher 只给**新效果**保留一个按需渲染订阅。现有 WPF 控件动画逐项接入，保留 [启动与切壳动画](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/modern/Main/Glass/GlassLauncherView.ShellSwitch.cs) 和 [加载图标](PCLLF.WPF.Core/Glass/BlockCurveLoader.cs) 的既有开关语义。不同效果只共享时间读数，不互相强制刷新。

| 场景 | 唤醒来源 | 建议处理 |
| --- | --- | --- |
| 静态待机 | 属性或内容变化 | 无待处理作业时解除订阅，新增持续刷新为 0 |
| 视频 | 新帧可用、播放状态和布局变更 | 播放时钟决定输入，显示时钟选帧，避免 24 fps 视频在 144 Hz 屏上重复模糊 |
| 频谱 | 新音频采样或未结束的衰减 | 先比较 30/60 Hz，音频线程不等待 UI；无变化时跳过 |
| 星点与装饰 | 可见且允许动效 | 先比较 15/30 Hz，复用上一次结果；隐藏或减少动效时停止 |
| 交互和弹窗 | 输入、动画、布局结束 | 变换跟随屏幕节奏，背景只在源变化时重算 |
| 游戏中隐藏、最小化、其他虚拟桌面 | 恢复可见通知 | 不提交该窗口的额外效果。仍在前台的日志窗口独立运行 |

- 每次调度合并失效原因，先校验宿主和代次，再选择可见消费者、排出依赖顺序、分配预算、提交任务、采用已完成帧、释放旧帧。相同 RenderingTime 不重复提交。窗口尺寸变化只保留最新请求。
- 优先保证文字、交互和完整视频帧，其次是背景和弹窗材质，最后是音频与粒子。过载时先丢弃过期装饰，禁止阻塞输入、暂停音频或积压待办帧。使用连续采样与恢复迟滞，避免画质来回跳动。
- 无活跃动画时，后台完成事件只排一次 Dispatcher 回调来发布结果。解除渲染订阅后仍需能收到新帧、主题和可见性事件。切壳时先转移必要状态，再撤销旧回调。销毁、反复卸载、取消与异常都必须能重复执行清理。

### 2.6 拟新增的模块与接口

| 位置 | 职责 | 生命周期 |
| --- | --- | --- |
| `PCLLF.WPF.Core/Glass/Effects/` | 首期放策略、不可变参数、CPU 适配、帧调度、诊断。经典工程显式链接所需文件 | 每个真实窗口一个会话，壳切换后释放旧会话，禁止静态强引用界面 |
| `modern/Main/Glass/` 与 `classic/presentation/Controls/` | 现代 GlassSurface、经典 ClassicFrost 与弹窗适配。沿用现有取景、主题和生命周期 | Loaded/Unloaded 成对订阅。不同 Dispatcher 只共享不可变数据或各自建立呈现资源 |
| `native/ui_effects/` | P1 通过后再建立。设备选择、纹理池、着色器、GPU 计时、设备恢复和资源释放 | 原生上下文按适配器、设备代次管理，UI 与世界预览资源各自计账 |
| `tests/PCLLF.Modern.Wpf.Tests/` 与 `tests/PCLLF.Native.Facade.Tests/` | 可重复输入、故障注入、实际页面集成、回归和基准 | 合成配置，结果写入已忽略的 `artifacts/ui-rendering/` |

建议的最小契约如下，命名仅供实施时对齐。

```csharp
// EffectRequest 包含宿主、设备代次、来源修订、帧号、物理尺寸、DPI、取景、参数和质量档。
internal interface IUiEffectBackend : IDisposable
{
    BackendCapabilities Capabilities { get; }
    bool TrySubmit(EffectRequest request, IFrameLease input);
    bool TryAcquireLatest(FrameKey expected, out IFrameLease? completed);
    void Trim(TrimReason reason);
}
```

1. UI 线程只提交已有数据，绝不等待 GPU 围栏或异步任务完成。提交成功时后端接管输入引用，拒绝时由调用方释放。一个宿主每个动态来源最多保留一帧在处理、一帧待处理，新输入替换旧待处理帧时立即归还旧引用。
2. 采集 WPF 视觉树必须在所属 Dispatcher。后台只接收冻结图像、拥有明确寿命的像素缓冲或原生纹理引用。CPU 阶段可取消，旧帧即便完成也必须检查宿主、来源和设备代次。只接受比已展示帧更新且不超过当前请求帧号的结果。
3. 静态背景按现有缓存键扩展设备代次、采样格式和质量档。保留目前容量上限，另加按字节核算的软上限。控件位置、主题着色、圆角和透明度不进入原始模糊键。只有输入或卷积参数变化时重算。动态帧使用固定槽位，避免逐帧塞入静态缓存。
4. WPF 合成时取最近完整输出。先试非阻塞获取呈现表面，失败保留上一对画面，首帧没有可用结果时显示可读的主题底色。WPF 解绑、原生完成信号和最后一个读者释放后，纹理才能回池。
5. 缩放、移动或换屏时，用控件到背景宿主的变换计算物理像素取景，再映射为 UV。处理裁剪、居中、拉伸、镜像延边、负屏幕坐标与非整数 DPI。保留预乘 alpha，明确视频 Bgr32 的 alpha 处理，避免双重预乘和边缘黑线。
6. WPF 与 D3D11 跨设备共享需先做最小实测。D3DImage 只承接可兼容的呈现表面。记录拷贝、同步和适配器选择的成本。无共享能力时退回 CPU，避免用每帧 GPU 读回维持“硬件加速”。未来可将纯参数和像素算法抽到跨平台库，本期不引入 Linux 图形依赖。

### 2.7 GPU 原型的最小实现

建议先只做一个后台纹理处理队列和一个 WPF 输出，不接收用户提供的着色器。P1 先确认现有 CPU 输出可作为逐像素参考，再实现以下实验路径。

| 拟议着色器或步骤 | 输入 | 输出与检查 |
| --- | --- | --- |
| Upload / Import | 已解码帧、行跨度、格式、可见矩形、帧号 | 以同一个输入产生清晰原画和磨砂源。带填充行的测试图不能错行 |
| `FrostDown.hlsl` | 原图或上一级纹理、源纹素尺寸、偏移、边缘模式 | 每级宽高减半向上取整，最小 1×1。第一次尝试 2 级，逐级与现有降采样结果比对 |
| `FrostUp.hlsl` | 下一级纹理、输出尺寸、偏移 | 回到所需的低分辨率磨砂平面。采样偏移按显示空间半径校准，避免把 24 DIP 直接当 24 个小图像素 |
| `GlassComposite.hlsl` | 磨砂纹理、宿主到局部的 UV、颜色参数、可选边缘参数 | 输出预乘 BGRA。只画需要自定义合成的区域，常规矩形可直接由 WPF 采样共享平面 |
| Present | 已完成的同代次输出槽位 | WPF 可访问的共享表面。记录提交时间、实际采用帧号与跳帧原因，设备忙时不在 UI 线程等结果 |

原型里每次绘制的输入与输出纹理分离，按尺寸复用中间层。每帧记录实际创建、上传、复制和读回的字节数。若 4K 视频每帧都要重新上传完整 32 位原画，60 fps 的原始传输量约 1.85 GiB/s，还未计格式转换和表面交接。此时优先比较现有缩小图路径，不能只用着色器执行时间证明加速。

**原生交付检查**　使用仓库可复现的构建脚本离线编译 HLSL，保留源码、编译参数、目标架构和产物摘要。定义带版本的原生入口与错误码，释放函数允许重复调用。若采用新组件，在 [现代工程](modern/Main/PCL-Living-Fork.Modern.csproj) 和 [经典工程](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/PCLLF.Classic.csproj) 核对嵌入与加载归属。以实际单文件发布包验证缺库、校验失败、加载版本不符时可用 CPU 启动。同步来源、许可与离线声明，避免把开发机上的工具链变成用户运行依赖。

## 3. CPU 回退和设置

**必须在不加载任何自研图形 DLL 的情况下显示完整界面并能启动游戏。** 先实现可独立工作的 CPU 路径，再启用 GPU 试验。

- 在 [设置定义](PCLCS/Settings/LegacySettingsDefinitions.cs) 增加共享设置 `UiEffectsBackend`，建议持久值为 0 自动、1 优先 GPU、2 强制 CPU。未知值回到自动，旧配置不重写。原型阶段自动沿用现有路径，GPU 可显式试用。达标后按效果逐个放开自动选择。
- 两端均放在设置的「实验功能」页。见 [现代工作台](modern/Main/Glass/GlassExperimentsPage.cs) 与 [经典界面](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Pages/PageSetup/PageSetupExperiments.xaml)，检查各自绑定、同步与重置。显示“当前实际使用”和最近一次降级原因。已有 `UiPreviewForceCpu` 只影响投影与地图，保持独立。
- “强制 CPU”限定为启动器自研界面效果，绕过原生 GPU 后端与需要实时 GPU 模糊的装饰路径。WPF 最终绘制、Windows 桌面合成与视频解码仍可能使用显卡。若需要整窗软件渲染，另行评估，不能将该选项宣传成整机零 GPU。

| 条件，按优先级判定 | 执行方式 | 恢复策略 |
| --- | --- | --- |
| 高对比度、系统限制透明或减少动态效果 | 分别关闭不允许的透明、模糊或运动，使用系统/主题底色 | 系统设置变更时重评，不覆盖用户偏好 |
| 最小化、切到其他虚拟桌面、窗口不可见或已卸载 | 停止装饰提交、采样、渲染时钟和旧帧排队，按现有语义暂停视频 | 恢复可见时重新检查尺寸和代次，只补最新帧 |
| 极致视觉（`UiVisualProfile=0`） | 提高静态磨砂采样精度，保留完整入场动画，前台同步视频与频谱最高 60 Hz | 切页时视频最高 30 Hz，遵守设备与系统限制 |
| 均衡模式（`UiVisualProfile=1`，默认） | 保留磨砂、切页和可见项动效，前台同步视频与频谱最高 30 Hz | 同步视频在窗口失焦时最高 12 Hz，游戏运行且启动器仍在前台时最高 15 Hz |
| 性能模式（`UiVisualProfile=2`） | 冻结视频、关闭面板磨砂和频谱，保留进度与取消操作 | 回到其他档位时恢复原有偏好，音乐播放不受影响 |
| 强制 CPU | 静态背景复用缓存，视频按 CPU 配对，其他效果采用简化绘制 | 禁止后台反复探测或初始化自研 GPU |
| 自动或优先 GPU | 先显示基础界面，按能力、实测和功能开关启用通过验收的效果 | 缺库、设备或共享失败时自动转 CPU，优先 GPU 也可降级 |
| CPU 路径也失败 | 放弃对应装饰层，保持文字、弹窗、进度和操作可用 | 记录一次原因，避免重试循环 |

两套界面共用[视觉效果档位](PCLCS/Settings/VisualProfiles.cs)。没有新设置时，旧版 `UiPerformanceMode=True` 继续采用性能模式，其他情况默认均衡。上述视频上限适用于同步解码路径，兼容播放器由系统调度。软件渲染时同步视频最高 20 Hz，最小化或游戏运行且启动器失焦时暂停。

### 3.1 每种效果的 CPU 等价路径

CPU 是完整可选择的效果后端，和系统合成、性能模式分开判定。WPF 普通绘制仍可由系统加速；只有明确的 CPU 像素处理、缓存或静态替代才计为自研 CPU 回退。不能以挂回 WPF BlurEffect 作为纯 CPU 卷积已生效的证明。

| 编号 | CPU 路径与共享数据 | 算力或内存不足时的最后一级 |
| --- | --- | --- |
| R1 | 保留 [同步解码](PCLLF.WPF.Core/Glass/VideoWallpaperPlayback.cs) 的原画、缩小采样与配对呈现。GPU 丢失时从下一张可用解码帧重建，避免回读失效纹理。MediaPlayer 只有 VideoDrawing 时，先验证可否低频得到可读帧 | 可用时保持最后一对完整帧；没有可读源就保留播放并用中性底色保证前景可读，切换时不展示其他来源的末帧 |
| R2 | UI 线程按降采样尺寸捕获主体一次，后台模糊，前景始终使用 WPF。打开期间快照未就绪时先显示遮罩。恢复旧特效、输入与焦点的逻辑保持独立 | 纯遮罩加主题弹窗，无需实时模糊。关闭后迟到的快照必须丢弃 |
| R3 | 从已解码图或受控快照生成共享小图。复用 [BlurPbgra32](PCLLF.WPF.Core/Glass/WallpaperBlurCache.cs) 的三轮箱式模糊、横纵半径与 ArrayPool。经典和现代各自裁剪，位置改变只算 UV | 降低采样尺寸和半径档位，先保留主要表面；无有效缓存时改用可读底色 |
| R4 | 复用 CPU 侧的小图和色板。统一亮度、饱和度、透明度的参考函数，常规染色以单层画刷实现 | 用既有主题颜色和最低不透明度，尊重手动颜色选择，避免逐帧全图处理 |
| R5 | 用现有频带快照与平滑参数，复用 CPU 数组，降低采样或绘制频率，以 WPF 几何绘制 | 先减采样点、关闭辉光，再暂停可视化；音乐继续播放 |
| R6 | 共用时间戳、随机种子与参数，采用已有时钟或单个 DrawingVisual 批绘 | 减少粒子、降低刷新率、静态背景，按顺序降级 |
| R7 | 使用缓存的 WPF 几何、画刷和裁剪，保持相同物理边界与透明度参考 | 单一圆角加描边，关闭动态高光，原生命中区域保持独立 |

### 3.2 CPU 实施细节和切换协议

1. **先算负载再并行。** 首版每窗口每来源最多一个运行任务，全进程先用最多两个后台计算任务作为实验上限。多个窗口按可见性与交互优先级分配，视频解码已有的线程不再嵌套并行。按行块检查取消，缓冲在最后一次读取完成后归还。比较顺序、分块、SIMD 实现后再决定是否保留额外代码。
2. **CPU 数据来源必须独立。** 保留可重新解码的源描述、最近安全色板和必要的只读输入。静态图优先复用已有解码结果，视频按时间戳取下一帧，界面捕获按当前窗口重新计算。禁止为了随时回退常驻一份全分辨率视频副本或让 CPU 与 GPU 同时连续计算同一张磨砂图。
3. **把切换当作一次帧交接。** 正在工作 → 停止接收旧任务 → 增加代次 → 解绑损坏输出 → 采用同源安全帧或可读底色 → 提交 CPU 首帧 → 完整帧可用后替换。GPU 恢复时先在后台生成一帧，验证成功再切回。底层设备故障通知该设备的所有消费者，单个着色器失败只降级对应效果及其依赖。
4. **持续过载时保持稳定。** 初始实验可用连续 2 秒超出预算降一级、连续 10 秒低于预算恢复一级。每次只调整一个质量参数，记录调整时间与原因。强制 CPU、性能模式、高对比度和减少动效的限制优先于自动恢复。
5. **状态恢复。** 切换期间不修改界面主题、壁纸、窗体尺寸、音量、频谱样式或用户保存的后端偏好。切回 CPU 后不再新增 GPU 提交。窗口退出时取消待处理任务、释放纹理引用、解绑呈现表面，禁止 UI 线程等待持有 Dispatcher 回调的工作线程。

### 3.3 故障处理任务

- [x] 新旧界面接入三种渲染设置，验证实验构建切换和普通构建不嵌入着色器（`shader-switch.log`、`wpf-cpu.log`）。
- [x] 独立探针验证强制 CPU、缺库和 DLL 摘要错误时能挂载 CPU 材质（`final-cpu.log`、`final-missing.log`、`final-bad-hash.log`）。
- [x] 先给 WPF 底色与交互，窗口显示后以后台优先级准备内嵌着色器。独立探针覆盖缺库、错误位数、缺少 ABI、错误尺寸与步幅、上传参数拒绝、模拟格式和适配器不匹配。实际 WPF 宿主测试 50 个同时报告的分配错误只触发一次降级。见 `phase2/recovery.log`、`phase2/wpf-test-ui-prototype.log`。
- [x] [设备恢复探针](tests/PCLLF.Modern.Wpf.Tests/UiEffectsRecoveryChecks.cs) 在真实 D3D9Ex / D3D11 共享面上模拟中途绑定失败、短时前缓冲不可用和设备移除。先淘汰旧代次，在 UI 线程解绑两面，后台释放并切换至 CPU 后再重新成功挂载 GPU。运行时 WPF 另有失效合并和二次故障锁定。
- [x] 两端在加载着色器前识别 `--ui-effects=cpu`，不更改偏好。窗口收到着色器错误后暂停 HLSL，恢复前台、换 DPI 或手动选择时可重试一次。二次失败后本窗口保持 CPU。设置页显示生效路径及原因，日志窗单独订阅。见 [UiEffectSession](PCLLF.WPF.Core/Glass/Effects/UiEffectSession.cs) 和 [会话测试](tests/PCLLF.Modern.Wpf.Tests/UiEffectSessionChecks.cs)，记录在 `phase2/force-session.log`、`phase2/wpf-test-ui-prototype.log`。
- [x] WPF 错误日志只输出系统版本、渲染级别、预定义失败类别及回退方式，同一窗口同类错误一分钟内只记一次。测试注入两次拒绝并核对日志内容和次数。
- [x] 两套壳以 `--ui-effects=cpu` 启动独立测试进程，加载经典窗口、工作台、启动日志、切壳与 4K 播放，检查 5 种着色器均未初始化，图形探针未加载（`phase2/safe-*.log`）。备用 MediaPlayer 强制 CPU 时使用 320×180 小图在后台卷积，不挂 WPF BlurEffect，恢复同步播放无错帧（`phase2/ui-prototype-compatible2.log`）。
- [x] 后台两个计算名额同时占用时，排队作业可取消。模拟 CPU 位图复制抛出内存分配错误，60 次刷新未反复尝试，原图与文字仍可用（`phase2/force-session.log`）。
- [x] **可定位故障隔离**　同一窗口只停用报错的效果。静态快照和兼容视频共享背景模糊，柱状和线式独立。50 次玻璃报错与柱状频谱报错同时到达时，其他 3 项保持可用，经典 MyCard 的染色和裁剪恢复。若同批还有资源分配失败，则整窗回退。无法定位着色器的 WPF 渲染通道通知由各活跃会话独立响应。见 `phase2/wpf-test-ui-prototype.log` 与 `phase2/ui-prototype-classic-limited.log`。
- [x] **T05 交互中的故障**　[组合故障回放](tests/PCLLF.Native.Facade.Tests/RenderingSceneChecks.cs) 保持壁纸、滚动位置和文字选区，记录 60 个频谱节拍。仅发生故障的窗口回退，连续失败后锁定 CPU。另用独立进程设置 WPF 软件渲染，确认不会尝试着色器。见 `phase2/ui-prototype-map-faults.log` 与 `phase2/ui-software.log`。
- [x] **D3D11 双窗恢复对照**　在同一张真实 D3D9Ex / D3D11 表面上连接两个 WPF 窗口，验证单个读者断开不会清空另一端。注入整代失效 3 次，先同步挂回已冻结的 CPU 图，再后台销毁设备。两窗口共拒绝 6 个过期回调，2 次重建均恢复。CPU 图切换耗时 0.45–0.54 ms，不含重新绘制与桌面呈现（`phase2/recovery.log`）。
- [ ] 原生 D3D11 真实丢失及跨显卡迁移仍待实机验证。测试未重置显卡驱动。
- [x] [诊断限频](PCLLF.WPF.Core/Glass/Effects/UiEffectDiagnostics.cs) 使用固定类别、系统版本、HRESULT 和回退路径，日志不含用户选择的文件路径、私有图像或异常正文。重复类别一分钟只输出一次，校验失败测试也去除绝对路径。

## 4. 七项工作包

每个工作包独立提交，附基线、实验数据、画质对照和回退验证。开发期按 R1–R7 各自提供实验开关，面向用户只提供渲染方式和既有外观设置。下文的刷新率、误差和成本均为首轮实验目标。

### R1 动态壁纸实时磨砂

- [x] 对首帧读取设置有界恢复，验证迟到帧、取消及终止回退。
- [x] 接入低延迟解码、隐藏后释放与恢复、动态切回静态的资源回收。

- [x] 在 [MediaFoundationVideoReader](PCLLF.WPF.Core/Glass/MediaFoundationVideoReader.cs)、[播放缓冲](PCLLF.WPF.Core/Glass/VideoWallpaperBuffers.cs) 与同步播放器路径记录打开、首帧、读取、复制、取样、模糊、写入与跳帧计数。仅诊断模式开启。
- [x] 同步播放器记录逐帧排队、提交时间和帧号。5 分钟共 7212 对，零单边提交（`frames.csv`）。另测兼容播放器恢复到同步播放（`live-compat.log`）。
- [x] 兼容 MediaPlayer 分开统计等待打开、取得色板、播放位置变化、缓冲状态和渲染回调间隔（`phase2/ui-prototype-matrix.log`）。这次人为暂停同步解码，兼容播放器含 2.5 秒等待约 3.50 秒后可见。3 秒窗口内 328 次位置变化，回调间隔 P95 为 16.93 ms。WPF 播放器未暴露解码丢帧数，不能由位置变化反推。
- [x] CPU 保留四点缩采样、箱式模糊、租借缓冲和同帧提交，过期帧成对丢弃。按时间槽测 30/20/15 帧档位，1080p 实测 30.0/19.8/15.0 帧/s。暂停取用磨砂时清空输出，测试连续 10 帧只更新原画，恢复后才重新提供配对结果。生产路径仅在高对比度或冻结状态明确无需磨砂时跳过，正常播放不强制限帧。
- [x] D3D11 探针上传原画，补全 alpha，派生小图并按当前滤波算法对照 CPU。验证逐像素一致，锁忙时整对跳帧（`final-gpu.log`、`comparison.csv`）。
- [x] [原生核对照](tests/PCLLF.Modern.Wpf.Tests/UiEffectsVariants.cs) 在带行填充的 1080p 测试图上比较 CPU 小图与 GPU 派生，精确三轮箱式滤波均逐像素一致。两至四层 Dual Kawase 各试 5 档偏移。两层 0.25 纹素偏移时红色分界平均差约 0.06/255，但整图仍有 52/255 的最大差。保留精确核，不让近似结果进入默认播放。见 `phase2/variants.log`。
- [x] 清晰面每次显式上传 8294400 字节，复用 CPU 小图再增加 230400 字节。同步成本计入提交，校验读回独立计量。未证明上传或颜色转换是解码总成本主因，不继续引入解码表面直连。普通播放保留 CPU 小图。
- **验收**　用移动棋盘、黑白边界与带帧号视频检查暂停、循环、尺寸变化、切换壳和首帧失败。连续播放 5 分钟不出现错帧、边缘漏色及队列增长。隐藏后解码应按现有暂停策略收敛。

### R2 弹窗背景模糊

- [x] 接入物理像素上限、半分辨率背景和稳定尺寸去重，保留前景原分辨率。

- [x] 在 [GlassModalEffects](modern/Main/Glass/GlassModalEffects.cs) 记录抓取、恢复等阶段，分别测普通确认与静态错误报告。比较立即和延迟抓取各 30 次热开合（`bench-B.log`、`modals.csv`）。
- [x] 经典界面从真正的 `PanMsg` 队列进入 `MyMsgText` 和 `MessageTextController`，已测连续确认、120 行崩溃报告、关闭与输入释放，共 16 个弹窗。工作台另有长报告和视频背景回放（`phase2/ui-prototype-classic-material.log`、`phase2/ui-prototype-matrix-4k-v2.log`）。经典时间包含手动推进动画和 Dispatcher 排空，不能当作用户看到弹窗的等待时间。
- [x] 全尺寸、0.5 和 0.35 倍背景抓取的中位数分别为 67.76、19.88 和 10.57 ms（`bench-A.log`、`bench-B.log`、`bench-small.log`）。逻辑尺寸均为 1200×720。保留 0.5 倍默认值。纠正两边向上取整后可能超出 200 万像素的问题，45 组尺寸和 DPI 组合通过预算检查。
- [x] 强制 CPU 时对冻结的报告背景异步卷积，工作线程共用两个计算名额，中断后归还并清空私有像素缓冲。已验证源替换、取消和世代隔离（`phase2/force-session.log`）。
- [x] 现代工作台先接管输入，再合并静态快照请求。验证稳定尺寸复用、关闭后释放、普通弹窗复用背景。实验构建接入静态错误报告 SceneBlur。
- [x] 壁纸修订合并为一次刷新。验证消息替换、快速反向开合与视频接管 30 轮，未见迟到快照。窗口 DPI 变化复用真实宿主的事件，尺寸变更通过既有冻结快照测试（`phase2/ui-prototype-map-B.log`、`phase2/ui-prototype-glass-modal-lifecycle.log`）。
- [x] 在 Windows 的 120/144 DPI 两个显示区域使用隐藏、禁用输入的窗口往返 6 次。系统同时列出虚拟显示适配器，结果只证明每屏 DPI 切换有效。报告快照随 DPI 从 400×250 切到 480×300，每次恰好捕获一次。移动后浮层两角漂移不超过一个物理像素。关闭时释放快照，独立日志窗仍存在。详见 [屏幕测试](tests/PCLLF.Native.Facade.Tests/DisplayHandoffChecks.cs) 和 `phase2/ui-prototype-display.log`。未验证前台嵌套弹窗的实际显示。
- [x] 黑白分界处的半程亮度跳变量，固定模糊图交叉淡入为 153，动态半径为 101（`phase2/pixel-2.log`）。前者保留更强锐边，正常模式继续使用动态半径。强制 CPU 使用单张后台模糊并保持原有输入时序。复测弹窗输入、关闭和快照释放通过。
- [x] **普通弹窗收尾逐帧对照**　真实工作台模板各开合「今日人品」「清理游戏垃圾」30 次，优先 GPU 和强制 CPU 各追加 6 次。弹簧取 0.003 与 0 两个进度，主体平均通道差 0，恢复后和原页差 0。竖栏分别对比禁用与启用态，差值均为 0。警告色、背景输入恢复和缓存移除通过，未额外抓图。只用本地测试消息，未调用清理操作。见 `phase2/ui-prototype-edges.log`。
- [ ] 真机录屏验证警告色、焦点归还、竖栏清晰度和最后一帧是否跳动。
- **验收**　同一内容稳定显示时每次弹窗至多捕获一次。连续打开关闭「今日人品」「清理游戏垃圾」各 30 次，背景不得在最后一帧跳动，快速重开不闪黑。窗口改变大小后允许补捕获一次。若抓图耗时主导，停止继续优化卷积，优先消除同步抓图。

### R3 多层磨砂玻璃合成

- [x] 接入经典静态壁纸共享、24/36 半径区分、滚动复用及共享失败回退。

- [x] 两端缓存限制为每宿主 6 项、800 万输出像素。分别测 1、10、50 张同半径卡片的构建、命中与缓存字节数，每组只构建一次，滚动重建为零（`bench-B.log`）。
- [x] 新旧界面各用 50 张可见卡片（总面积 761600 DIP²），21 次连续改变宽度且移除 9 张，每端只生成 1 张替换图。随后每端缓存淘汰 3 次，保留 6 项、3765400 字节。最后一个读者移除后未发布新图（`phase2/ui-prototype-map-resize.log`）。
- [x] [真实经典宿主检查](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/ClassicMaterialChecks.cs) 验证 ImgBack 的不透明度和画刷透明度正确相乘，平铺与已有特效回退 VisualBrush，恢复后复用原始缓存。卡片与侧栏的取景、叠色、半径和卸载通过。
- [x] 共享半径和缩放请求。首次保持同步准备，调整窗口尺寸时沿用上一张图。两端只在 UI 线程抓取当前尺寸，冻结后交给限并发的后台任务，按实际订阅数取消。源、DPI、尺寸和半径仍匹配才显示结果。见 [缓存作业](PCLLF.WPF.Core/Glass/WallpaperBlurCache.Work.cs) 和 [共享准备逻辑](PCLLF.WPF.Core/Glass/GlassSurface.Preparation.cs)。
- [x] [组合回放](tests/PCLLF.Native.Facade.Tests/VideoMatrixChecks.cs) 同时挂载 50 张卡片、频谱、弹窗和独立日志窗口，竖栏往返和卡片平移 60 秒。1080p 和 4K 分别记录 1794 和 1441 对更新，均 0 单边更新、队列峰值 2、静态模糊额外重建 0。4K 首轮发现视口刷新会重开无消费者的磨砂，已修正。重复刷新后取消取用期间分别跳过 39、32 帧磨砂计算（`phase2/ui-prototype-matrix-v2.log` 和 `phase2/ui-prototype-matrix-4k-v2.log`）。
- [x] [WallpaperPopupContext](PCLLF.WPF.Core/Glass/WallpaperPopupContext.cs) 监听原窗口与浮层窗口位置、DPI 和关闭，解除原窗口保持的引用。菜单与提示复用同 Dispatcher 下的只读缓存，跨宿主保留各自的坐标代理。复测负坐标与 19×8 像素平移，原来整段偏移已消除。系统桌面仍使用既有恢复通道。
- [x] CPU 路径裁剪共享底图，调整窗口尺寸时批量替换。原生测试按原顺序一次绘制 50 张同源圆角卡片，用两层相交半透明色验证混合顺序，避免把 WPF 的文本和输入合并进纹理。该批绘仅用于对照，未接管实际窗口。
- **验收**　同源、相同半径的 1、10、50 张卡片在稳定视口只构建一份模糊内容。滚动时构建计数不随卡片数增长。多屏混合 DPI 下背景地标错位不超过 1 个物理像素。弹窗、提示、游戏日志和地图 HUD 单独检查。

### R4 壁纸染色、亮度与饱和度

- [x] 对冻结位图复用色板，保留动态内容原采样策略。

- [x] 分别计时色板、主题映射、透明度更新和离屏合成。1 万次主题映射中位 1.76 ms，93 次面板透明度变化未重建磨砂。GPU 模式的 WPF 离屏渲染包含软件着色器执行，不能当作实际显卡耗时。保留静态一次、视频最多三次的取色策略，不启用持续跟色。见 `phase2/ui-prototype-map-palette.log`。
- [x] 同一色种只做一次色调映射，再派生边栏、浮层与卡片。使用 sRGB 的预乘等价式计算亮度、饱和度与对比度，透明像素维持零值。自定义参数仅做对照，产品默认中性参数。普通壁纸面板与性能模式都增加可读性保护，整页壁纸不附加遮罩。
- [x] 将冻结实色面板的预乘染色合并到 GlassComposite 最终采样。验证双壳切换、低透明度可读性保护与不适用材质的 WPF 回退。
- [x] 96 组 CPU 参考与离屏像素着色器对照，最大通道差 1/255。40.5% 面板不透明度下，对红、蓝、黑、白、棋盘、双主题与普通/性能模式组合，采样标题、正文、说明和侧栏选中项共 80 个结果，最低 4.79∶1。以隐藏文字而保留标题底板的方式测量。见 [像素测试](tests/PCLLF.Modern.Wpf.Tests/GlassPixelChecks.cs) 与 `phase2/ui-prototype-palette-contrast.log`。
- **验收**　黑、白、强红、强蓝及明暗交替背景分别检查两种主题和性能模式。常规正文对比度以 4.5∶1 为设计目标，按实际合成结果取样。文字不可读时优先增加中性遮罩。视频禁止出现逐帧明暗跳变。

### R5 音乐频谱与波形

- [x] [公共绘制和计时](modern/Main/Glass/GlassAudioVisualizer.Frame.cs) 记录采样、分析、参数提交、失效与绘制。现代工作台与[经典主页](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/ClassicVisualProfile.cs)各自使用原有的分析算法，两边都按视觉档位控制采样和刷新。现代采样中位约 0.90 µs，分析约 252.40 µs，保留同步 FFT 避免增加一帧等待。
- [x] 两套采样器按曲目代次和播放位置去重，复用已有 FFT 结果。经典曲线复用控制点。
- [x] 两端共用 [音频采样](presentation/Shell/MusicSampleTap.cs)，设备时钟和数组复制在生产者锁外，按修订检查并发窗口，关闭时释放环形缓冲与旧设备时钟。控制点、画笔、画刷复用。测试固定播放头仅分析一次，暂停衰减后撤销订阅，无后续回调。
- [x] 实验构建接入 SpectrumBars，每频带一个纹理像素，保留 CPU 柱状与线式绘制。验证频带纹理、间隙与停用。
- [x] 补充 [曲线着色器](native/ui_effects/SpectrumLine.hlsl)，每段只上传一列三次曲线系数，保留渐变和发光。模拟 144 Hz 时，极致视觉上限 60 Hz，均衡模式和强制 CPU 上限 30 Hz，性能模式不采样。对比两端组件柱状和线式，GPU 选项下离屏平均 alpha 差小于 4/255，回到 CPU 与基线逐像素一致。详见 [音频回放](tests/PCLLF.Native.Facade.Tests/RenderingAudioChecks.cs) 和 `phase2/ui-prototype-map-audio.log`。绘制命令耗时不代表 GPU 或呈现总耗时。
- [x] 用系统默认共享音频设备静音输出 60 秒，分析信号只送本地采样器，未改系统音量。12 个区段交替柱形/曲线和三种后端，播放位置持续前进，暂停衰减后释放。2998 个分析窗口的中心与设备时钟偏差 P95 为 0.375 ms，最大 3.542 ms（`phase2/ui-prototype-map-audio-device.log`）。此数值未计入显示扫描和扬声器实际出声。
- **验收**　固定音频输入比较低频、扫频、静音、跳转、暂停、换歌和单曲循环。两端柱数一致，节拍偏移不超过一个显示周期。无播放且淡出结束后附加分析、提交、回调均为零，音乐播放不受后端切换影响。

### R6 动态光效与粒子背景

- [x] 核对 [现代星空](modern/Main/Controls/ThemeStarfield.cs)、[经典星空](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Controls/ThemeStarfield.cs) 和两端更新卡片。用可见性、主题、速度与动画偏好事件替换状态轮询。实验构建用 AmbientGlow 合成两层径向光。
- [x] 新旧壳更新页按可见性订阅绘制时钟。测试最小化、恢复、关停动效、卸载和 144 Hz 输入下的 15/30/60 Hz 节拍，停止时没有订阅。16 粒子单层离屏绘制命令中位 10.60 µs，256 粒子 73.80 µs。见 `phase2/ui-prototype-map-decor.log`。
- [x] [批量四边形](native/ui_effects/Variants.hlsl) 以固定种子跑 0、12、16、256 粒子，检查透明通道、覆盖与排序。256 粒子原生提交含同步约 0.16 ms，GPU 时间约 0.013 ms。WPF 单层绘制命令中位约 0.06–0.08 ms，口径不同，不能据此宣称 GPU 提速。12/16 颗星点沿用 WPF 动画，未增加常驻粒子效果。
- [x] [更新卡片](modern/Main/Glass/UpdateAmbience.cs) 对持续过载分级减少粒子、降低至 15 Hz、最终静止，10 秒稳定后逐级恢复，静止后等可见性或策略变化再唤醒。已验证性能模式、可见性重置和自动降级。固定种子，复用冻结画笔，没有按粒子创建定时器。
- **验收**　分别测 0、12、16 和 256 粒子，前两档现有星空负载不能升高。未显示装饰的主页、浅色主题禁用星空时、最小化后无粒子时钟。新效果不覆盖点击区域，不改变初始主题。

### R7 圆角、渐变与边缘高光

- [x] GlassComposite 按物理尺寸计算四角 SDF、描边与纵向高光。单机检查不对称圆角、中心颜色、透明边缘及强制 CPU 恢复（`wpf-hlsl.log`）。
- [x] 以相同 168×112 DIP 在 100%、125%、150%、175%、200% 比较 WPF 圆角与 SDF。修正边界采样偏移，覆盖直角、四角不等、超大半径和明暗底色。离边界超过 1.1 像素未检测到内侧孔洞或外侧漏色。抗锯齿带与 WPF 仍有像素差异（`phase2/pixel-2.log`）。
- [x] 已验证 125% 和 150% 两个实际显示器上隐藏窗口移动后的 DPI、弹窗对齐与缩放。窗口无前台激活时才测量。这些测试不包含 DWM 视觉呈现。
- [x] **经典卡片折叠**　[ClassicFrost](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/presentation/Controls/ClassicFrost.cs) 原来在页面折叠但未卸载时仍订阅布局和背景变化。已按实际可见性注册，最后一个读者退出时取消准备任务。原用例在旧代码上失败，修复后收起时纹理与订阅均释放，再展开复用同一张图。见 `phase2/ui-standard-classic-suspend-before.log`、`phase2/ui-standard-classic-suspend.log`。
- [x] **不可见面板释放订阅**　复现不透明材质仍留有 2 个变换监听器（`phase2/ui-standard-hidden-baseline.log`）。两套 [玻璃表面](PCLLF.WPF.Core/Glass/GlassSurface.Preparation.cs) 在关闭材质、隐藏和卸载时解除布局、宿主及变换监听，暂时隐藏的冻结图可复用，非冻结图在重新显示时重新取得最新修订。实测监听数归零，再显示时更新了隐藏期间修改的像素（`phase2/ui-prototype-map-scene.log`）。
- [x] **换页期间的玻璃取景**　[页面切换](modern/Main/Glass/GlassLauncherView.xaml.cs) 一次发布等价的缩放与位移矩阵。在 50 张卡片、相同 80 个位置下，三种后端都通过变换、透明度和代表性卡片壁纸坐标对照。每轮变换通知从 240 次降到 80 次，UI 线程累计分配从 609064 降至 217256 字节。自动模式 5 轮热测的中位用时为 111.74 → 36.03 ms，仅测参数和布局，未包含 DWM。见 `phase2/ui-pack-prototype-map-page.log`。
- [x] **竖栏与账号卡片**　[80 帧回放](tests/PCLLF.Native.Facade.Tests/RailAllocationChecks.cs) 下，50 张背景卡片的布局线程分配中位数从 4709224 降至 1699240 字节，布局时间中位数从 208.29 降至 53.19 ms。账号卡尺寸变化从 80 次降到 4 次，主内容区均未重排。更新参数本身的分配从约 138 KB 升至 175 KB，以上数字为 5 轮热测、每轮合计。见 `phase2/ui-prototype-alloc0.log` 和 `phase2/ui-prototype-alloc-final.log`。
- [ ] 动态缩放的前台画质、点击穿透和高光连续性待人工实测。
- [x] 经典真实 MyCard 的静态背景使用同一预乘合成通道，保留阴影、文字与控件层。取样中心 BGRA 均为 243/219/229/255，强制 CPU 可还原。现代设置页实测启用 9 个着色器面，最低对比度保护可合并进冻结中性底色（`phase2/ui-prototype-classic-material.log`、`phase2/ui-prototype-palette-live.log`）。
- [x] 实验材质在取景面内部合成覆盖率、渐变、描边与高光。小于 64×48 DIP 的表面或不支持的画刷继续复用 WPF 几何与画刷。五档 DPI 验证直边与曲边，控件前景保持原层级。
- [x] 保留 WPF 命中区域。玻璃高光使用局部静态梯度，不新增指针订阅或透明覆盖窗。竖栏与工具提示回归通过（`phase2/ui-prototype-glass-rail-layout.log`、`phase2/ui-prototype-glass-tooltip-hover.log`）。跨进程鼠标穿透仍需实际指针确认。
- **验收**　100%、125%、150%、175%、200% 缩放下检查深浅主题、黑白棋盘与透明窗口边缘。无黑边、方底、断线、闪边或高光残留。动态缩放时圆角只改变一次，不能重叠套用两层抗锯齿。

## 4A. 启动、加载、关闭和双壳切换

**这是贯穿 R1–R7 的必验流程。** 冷启动、加载完成后的交接、主动退出和切换界面分别处理。启动器窗口动效与 Minecraft 启动任务、独立游戏日志窗口各有生命周期。下文的“关闭”只指启动器获准退出后的视觉过程。

### 两套界面的实际入口

| 阶段 | 现代工作台 | 经典界面 |
| --- | --- | --- |
| 冷启动 | [GlassShellIntegration](modern/Main/Glass/GlassShellIntegration.cs) 调用 [BeginSplash](modern/Main/Glass/GlassLauncherView.xaml.cs)。窗体、竖栏、标题和标志按弹簧进度进入 | [ClassicFrontend](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/ClassicFrontend.cs) 在非切壳启动时调用 [ClassicStartupSplash.Attach](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/ClassicStartupSplash.cs)。有独立的全窗加载画面，没有现代竖栏入场 |
| 加载中 | [GlassTideProgress](modern/Main/Glass/GlassTideProgress.cs) 与阶段文字、加载图标，进度来自 [GlassStartupPreload](modern/Main/Glass/GlassStartupPreload.cs) 等现有启动逻辑 | [经典预加载](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Glass/GlassStartupPreload.cs) 配合黑白主题底、中央标志与阶段、右下角大百分比、双层水面、气泡、水纹和烟花 |
| 完成交接 | CompleteSplash → OnSplashFrame → FinishSplash。状态文字先退，标志放大淡出，工作台、账号与竖栏底色接续出现 | ClassicStartupSplash.UpdateReveal 与 Finish。烟花绽放、标志放大、气泡从中心向外揭开界面；释放加载层后才允许显示等待中的公告 |
| 主动退出 | [现代主窗](modern/Main/FormMain.xaml.cs) 经 [现代窗口关闭逻辑](presentation/Window/LegacyMainWindowAppearance.cs) 调用 BeginFarewell。窗控淡出、主体向左收至竖栏、竖栏收尾，磨砂区域与覆盖层随动 | [经典主窗](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/FormMain.xaml.cs) 调用 [ClassicFarewell.TryPlay](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/ClassicFarewell.cs)，以反向气泡遮罩和泡沫描边从外向内溶解。还要检查 [经典窗口关闭逻辑](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/presentation/Window/LegacyMainWindowAppearance.cs) 的历史后备动效 |
| 双向切壳 | [GlassLauncherView.ShellSwitch](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/modern/Main/Glass/GlassLauncherView.ShellSwitch.cs) 管理纵深、裁剪与背景区域 | ClassicFrontend 的 PrepareSwitchEnter、ResetSwitch、CloseForSwitch 负责交接。禁止重播冷启动或触发进程退出 |

### 动画策略与设置

| 条件 | 现代工作台 | 经典界面 |
| --- | --- | --- |
| 默认，系统允许动画 | 保留完整入场、真实进度、标志放大淡出和退出 | 保留经典加载、揭幕和反向气泡关闭，沿用各自时序 |
| 已开启 UiSkipWindowAnimations | 跳过窗口入场，直接显示加载，保留完成时的标志放大淡出。退出立即完成 | [经典设置](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Pages/PageSetup/PageSetupUI.xaml) 显示“跳过关闭动画”。保留经典加载画面，退出直接调用完成回调并声明已处理，防止再次触发旋转淡出 |
| 性能模式 | 当前 BeginSplash 会跳过入场。保留加载进度和完成交接，停用非必要实时磨砂、故障装饰与背景动效 | 当前 Attach 入口独立判断系统动画与 CI。若经典端接入性能策略，保留标志、进度、完成交接，优先简化水面和烟花。不要假定当前已有同等开关 |
| 强制 CPU 或 GPU 失败 | 保留弹簧、变换、进度文字和竖栏回弹；背景用 CPU 小图或主题底色 | 保留已有 WPF 水面与气泡路径，按预算减少粒子数量。故障不得让整窗遮罩一直为零 |
| 系统禁用动画、高对比度 | 尊重系统允许的动效范围，必要时直接呈现可读进度或最终界面 | Attach 当前检查 ClientAreaAnimation，实施时补核高对比度。不得因禁用某个动效而遗漏预加载完成通知 |

两端共享 [UiSkipWindowAnimations](PCLCS/Settings/LegacySettingsDefinitions.cs)，但受控阶段不同。保持 [现代设置](modern/Main/Glass/GlassPersonalizationPage.cs) 与经典设置的说明准确。渲染方式决定特效怎样计算，跳过动画开关决定播放哪些阶段。若多个限制同时存在，先应用系统无障碍约束，再决定是否跳过阶段，最后选择可用渲染实现。

### 串联方式与可复用部分

1. **首帧与进度**　先用现有主题底色和 WPF 标志呈现第一帧。GPU 初始化、壁纸解码、色板采样和模糊生成不得阻塞首帧。阶段与比例只读现有启动任务，按画面时间平滑追赶；超时只解除视觉等待，不伪造任务成功。分别记录窗口可见、首个有效加载帧、任务就绪、开始交接、主界面可输入五个时间点。
2. **加载装饰**　两端复用进度平滑、百分比字形缓存、时间步长、曲线采样、随机种子和 R6 粒子池。按字体、字号、DPI、文字和样式缓存字形；只有文字变化才重建。现代竖栏水位与经典全窗斜向水面使用各自坐标与时间曲线。经典已有逐帧步长上限，不能把步长上限误当作显示帧率上限。
3. **完成交接**　任务已完成且允许交接时，先确保下层已布局并有可绘制背景。标志放大淡出、加载层透明度、内容显现、竖栏和账号头像使用同一份交接进度。即使跳过现代入场，也必须进入完成阶段。GPU 切换只替换材质，不重置加载进度、弹簧速度或动画起点。
4. **关闭与磨砂同步**　通过退出确认后停止新的视频、取色与装饰请求，保留当前已呈现的同源画面。每帧从同一姿态计算主体、竖栏、账号卡、音乐卡片、遮罩、原生背景区域及透明度。经典界面的卡片磨砂必须跟随被溶解的主体，不能留在气泡孔洞里。WPF 内容和系统合成无法逐像素共用遮罩时，先将可采样背景固定在主体内，协调系统层淡出，禁止截取外部桌面。
5. **退出可靠性**　沿用现有窗口退出与任务确认流程。重复点关闭、加载中关闭、最小化、系统结束会话、前缓冲丢失或渲染回调停发时，退出完成回调只能执行一次。为已获准退出但收不到帧的情况提供独立于渲染时钟的超时收尾。取消关闭时恢复输入、焦点、遮罩、缓存、透明度和仍可见的背景。先解绑旧表面再释放 GPU 资源。
6. **切壳**　切换前保留来源、取景矩阵、色板及可安全共享的末帧。新窗口接管前使用自己的 DPI 重算取景，准备好第一帧再交接可见性。失败时恢复原壳。沿用原有音乐交接和窗口所有权，避免重复解码、双时钟、黑帧和背景在磨砂层内跳动。

### 经典界面专项目录与实施清单

| 专项 | 接入与复用 | 必须保留 |
| --- | --- | --- |
| 主窗、侧栏、卡片 | [FormMain](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/FormMain.xaml) 的 ImgBack、SidebarFrost 与 [ClassicFrost](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/presentation/Controls/ClassicFrost.cs) 接 R1/R3/R4/R7。先用共享 CPU 小图替换重复背景计算，失败时回主题色 | 侧栏与卡片不同半径、标题栏星空、滚动裁剪、主题描边、经典卡片布局 |
| 消息框、菜单、工具提示 | 从 PanMsg 和 [经典消息框](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Controls/MyMsg/MyMsgText.xaml.cs) 跟踪实际父层。仅在使用 [经典 Glass 适配](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/Controls/ClassicGlassBridge.cs) 的页面共享其材质参数 | 原按钮顺序、键盘操作、输入阻断、焦点归还、悬浮提示不抢鼠标 |
| 收藏、下载、实例管理与嵌入页面 | 用 R3 的共享表面、收敛后的脏区和 R7 裁剪。切换子页时解绑离场控件，复用仍有效的背景 | 经典页面自身进出动画、加载提示、选择状态、虚拟化与滚动位置 |
| 音乐、星空与加载气泡 | R5 复用频带，R6 复用装饰调度，R7 可试验气泡边缘覆盖率。按真实挂载入口记录消费者 | 经典主题下的显示差异。不得为了复用而新增原本没有的工作台控件 |
| 关闭与日志窗口 | 经典主窗退出只控制自己的材质会话。日志窗口继续按独立宿主处理，测试游戏启动隐藏与返回 | 关闭时不残留模糊、顶层透明窗口或输入遮挡；隐藏启动器不误关游戏、日志或清空音乐状态 |

- [x] 本地组件测试覆盖启动竖栏、音乐交接与 30 轮双壳视图创建和回收。静态壁纸下空闲时工作集 213.5 MiB，随后强制 GC 检查未保留测试窗口或视图（`phase2/ui-prototype-switch-soak.log`）。未覆盖 T12 的跨屏、视频联动和首帧故障。
- [x] **L1 本地基线**　[共用计时](modern/Main/Glass/WindowMotion.cs) 与 [离屏回放](tests/PCLLF.Native.Facade.Tests/WindowMotionChecks.cs) 覆盖现代正常、跳过入场、性能模式、减少动效及停帧，经典正常、慢加载、加载中关闭与停帧。经典不增加独立的跳过入场或性能模式。见 `phase2/motion-before.log`。
- [x] **中途改变动画偏好**　[共用过渡逻辑](modern/Main/Glass/WindowMotion.cs) 只在过渡期间监听系统动效和高对比度变化。向实际加载、退出和切换组件注入偏好变更，完成通知各触发一次。首次引导停留 520 ms 时加载帧与水面均已停止，重复结束引导只恢复一次。测试同时覆盖性能模式保留加载反馈。见 `phase2/ui-prototype-motion-usability.log`。
- [ ] 系统禁用动画与高对比度尚需系统级验证，组件减少动效测试不替代系统开关。
- [x] **L2 时间和生命周期**　共用进度、步长与独立超时。测试按 CPU 启动、完成、取消、重复关闭、跳过入场与快速反向切壳。经典启动结束解除 Closed 引用。模拟渲染事件停发，经典退出约 3 秒收尾一次；现代使用超时分支注入验证取消及恢复。切换重置不再留下未完成的任务。
- [x] **T11 视频退出与 T12 首帧交接**　[交接逻辑](modern/Main/Application/LauncherShellSession.cs) 在目标窗口可用且报告内容渲染后提交切换。实际离屏 HWND 覆盖正常首帧、尚未就绪及提前关闭。退出过程中冻结最后一对视频帧，取消后恢复遮罩和播放。见 `phase2/ui-prototype-motion-ready.log`、`phase2/ui-prototype-compatible-close.log`。
- [x] **T12 双向交接回放**　[30 轮离屏往返](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/WindowPairChecks.cs) 交替使用静态和视频壁纸，传给经典窗口的是冻结的当前帧。两套实际窗口模板完成 120 段进退动画，无冷启动及进程退出重入，独立日志始终打开，静音设备位置持续推进。强制收集后 30 个经典窗口无残留。未修改真实的界面选择，未测跨屏连续解码与前台焦点。见 `phase2/ui-prototype-pair-stress.log`。
- [ ] 新壳实际创建失败、跨屏后台视频接管和设备不可用时的交接仍待实机验证。
- [x] **L3 GPU 候选决策**　经典首轮水面、烟花、气泡遮罩 UI 耗时 P95 分别为 0.10、0.13、0.16 ms，先保留 WPF。文字、标志与弹簧继续由 WPF 管理。此处只测 UI 处理，不代表完整合成耗时。
- [x] **L4 离屏时序**　记录两套界面请求到首个可见回调、交接、退出、帧间隔 P95、阶段耗时 P95 及异常收尾。测试窗口和加载层经回收检查无残留。首轮现代与经典普通入场帧间隔 P95 分别为 6.09、5.30 ms。详见 `phase2/motion-before.log`。
- [x] [百分比和线程计数](modern/Main/Glass/WindowFigure.cs) 按宿主和 DPI 复用数字轮廓，进度数字最多 60 次/s，最终值立即更新。60 组字形边界与旧实现相比最大差 0.0067 px。现代普通入场数字更新 P95 由 3.29 降至 1.62 ms，经典由 2.16 降至 1.16 ms。仅为单机离屏 UI 计时，参照 `phase2/ui-prototype-motion-after.log` 和 `phase2/ui-prototype-motion-glyph.log`。
- [x] **T13 经典页面组件**　[实际收藏页](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/OriginalClassicFrontendChecks.cs) 覆盖带多选卡片的退出与重入、快速切换分类、渲染未完成时返回。另跑跨壳收藏、浮层、嵌入页和 [备注动效](tests/PCLLF.Native.Facade.Tests/GlassFeedbackChecks.cs)，修正测试未传入新增的兼容提示参数。见 `phase2/ui-prototype-final-*.log`。完整前台页面链和系统透明度关闭仍待验。
- [ ] **L4 实机时序**　真实进程冷启动、DWM 显示、系统结束会话与硬件故障下的时序待验。

## 5. 实验与验收

### 对照设计

同一提交、同一资源、同一屏幕、同一电源方案、同一窗口位置和像素尺寸下分别采集 A 现有路径、B 优化后 CPU/WPF、C GPU 候选、D 性能模式。每次只开启一个新效果，最后再测全部组合。A/B/C 保持画质和刷新目标一致，D 只对照自身。记录 GPU 型号和驱动、屏幕刷新率、DPI、是否跨显卡、远程会话与系统透明设置。

| 场景 | 操作与样本 | 判断依据 |
| --- | --- | --- |
| 空闲 | 静态壁纸、无音乐、无装饰，预热 10 秒后取 60 秒；另测最小化和切换虚拟桌面 | 新后端无持续提交、轮询或额外渲染订阅；区分启动器自身与 DWM |
| 视频 | 相同本地 1080p 和 4K 视频各 60 秒，切换暂停、恢复、窗口缩放 | 解码、缩小、模糊、传输、呈现独立计时；核对帧号和画质 |
| 交互 | 首次弹窗和热开合分开，随后连续 30 次；竖栏展开收起 30 次；页面往返与滚动各 30 秒 | 输入到首个可见变化、主线程最长阻塞、P95/P99 帧间隔与掉帧比例 |
| 复合 | 视频、频谱、50 张卡片、弹窗、游戏日志窗口同开 60 秒 | 纹理高水位、线程排队、长尾与透明覆盖成本 |
| 故障 | 禁用 DLL、模拟初始化失败、共享失败、设备丢失、前缓冲丢失、内存不足，连续切主题/壳/显示器 30 次 | 无黑屏、失焦、不可点击、无限重试或资源单调增长，基础界面可继续启动游戏 |

每组至少 5 次，交错 A/B/C 顺序。冷启动测试用独立进程，热路径统一预热。保留逐帧数据，按轮次报告中位数、P95、P99、最大值与异常原因。运行期间不采集用户真实账号、图片和日志。

- **CPU**　用进程 CPU 时间增量除以墙钟时间与逻辑处理器数，同时报告 UI 线程毫秒、每帧分配、GC 暂停、Measure/Arrange 次数。CPU 采样曲线不能替代逐帧计时。
- **GPU**　按适配器、进程、3D/Copy/Video Decode 引擎分别展示，DWM 单列。同一时间窗不能直接叠加各引擎百分比。GPU 时间戳延迟读取，缺失或无效时标注不可用。
- **流畅性**　用 WPF 渲染回调定位应用阶段，用 ETW 或可用的呈现跟踪确认显示间隔。区分输入处理、提交和真正显示。60 Hz 一帧约 16.67 ms，120 Hz 约 8.33 ms。无动画时无需追求固定帧率。
- **资源**　记录工作集、私有字节、专用与共享显存、纹理池字节、每帧上传/读回、缓存命中、资源创建和释放数量。1920×1080 的一张 32 位图约 7.9 MiB，3840×2160 约 31.6 MiB。必须把双缓冲、临时纹理和跨 API 共享表面分开计入预算。
- **取色**　分开记录像素获取、颜色计算、UI 应用和从收到新帧到新色板显示的延迟，附每秒调用数。静态源未变化时，展开收起竖栏不应重新取图。

### 共享与回退专项验收

| 编号 | 操作 | 必须观察到的结果 |
| --- | --- | --- |
| T01 同源扇出 | 同一壁纸连接 50 张卡片、侧栏、频谱和一个浮层，先同半径再加第二档 | 同源同代次只解码一次，降采样共享到分叉点，模糊输出由有效档位决定。关闭浮层不清空主窗仍在使用的纹理 |
| T02 取景与分层 | 视频上方放带文字的卡片，打开普通弹窗、嵌套弹窗、崩溃预览，再快速关闭 | 每层使用约定来源，文字前景清晰，没有反馈叠影、跨弹窗旧内容或关闭后残留。取消预览不遗留私有快照 |
| T03 脏区正确性 | 让亮点穿过卡片边缘、模糊边界和 DPI 分界，逐帧对比全图参考 | 核覆盖区无接缝，旧位置清干净，超出局部计算能力时切整层绘制。悬停不触发背景重建 |
| T04 强制 CPU 冷启动 | 移除测试包中的自研 UI 图形库，分别打开新旧界面、视频、日志和弹窗，再切壳 | 日志证明未尝试加载自研 GPU，全部基础交互可用。单独切换投影 CPU 选项不改变 UI 后端 |
| T05 热故障 | 对初始化、上传、绘制、呈现、换屏分别注入失败，保持音频和滚动进行中 | 旧代次无提交，首个可见替代层可读。无跨源帧、输入中断和重建风暴，当前曲目、对话和滚动状态不变 |
| T06 多窗口 | 主窗和日志位于不同 DPI 屏幕，反复打开菜单，最小化主窗并关闭日志 | 仅可见宿主保留活动任务，关闭最后一个读者后池容量收敛，旧 Dispatcher 不被静态事件保活 |
| T07 低配压力 | 限制后台并发与缓冲预算，模拟 CPU 内存分配失败，依次切换性能模式和高对比度 | 按 R1–R7 表逐级降低装饰成本，保留焦点、文字和必需加载状态。退出性能模式恢复用户偏好 |
| T08 时钟与唤醒 | 24 fps 视频、60 Hz 音频可视化和 144 Hz 屏幕同时运行，再全部暂停 | 记录新输入数、处理数、丢帧原因、唤醒与订阅数。每个视频帧每个质量档最多处理一次，停止后无新增渲染循环 |
| T09 现代启动 | 冷启动、热启动、跳过入场、性能模式、瞬间完成、慢加载、首帧 GPU 初始化失败 | 系统允许时出现真实加载画面和标志放大淡出；默认入场有竖栏回弹，跳过时无窗口入场。无黑帧、灰框残留或头像提前闪现 |
| T10 经典启动 | 在非 CI Windows 桌面双主题运行，分别快慢加载、禁用系统动画、强制 CPU、加载期间关闭 | 默认可见水面、进度、烟花与气泡揭幕。加载完成后标志交接、公告顺序正确，未重复创建主界面，关闭后无渲染订阅残留 |
| T11 双壳退出 | 现代竖栏展开与收起、经典气泡关闭、跳过关闭、取消确认、重复关闭、最小化和设备中断 | 磨砂、遮罩和主体同步消失，无残影与点击阻挡。取消后可继续使用。允许退出时完成回调恰好一次，跳过时不触发旧版后备动画 |
| T12 双向切壳 | 静态和视频壁纸、混合 DPI、音乐播放、日志窗口可见时连续往返 30 次，注入新壳首帧失败 | 不播放冷启动和进程退出动画。壁纸在磨砂中不跳动，焦点、音乐位置与播放状态连续，失败后原窗口可操作 |
| T13 经典页面 | 从实例管理返回收藏，保留多选切换子页，打开下载详情、普通弹窗、工具提示和嵌入页面 | 页面不空白，原加载与入场动画正常，卡片磨砂跟随滚动，文字保持清晰。强制 CPU 与关闭透明度各测一次 |

建议基准额外记录 `sourceRevision`、`deviceGeneration`、`hostId`、`dirtyPixels`、`fullPixels`、`filterBuilds`、`copies`、`bytesUploaded`、`bytesReadBack`、`activeLeases`、`frameAgeMs` 和 `fallbackReason`。宿主与来源只用进程内编号。至少输出一次完整的“GPU 正常 → 设备故障 → CPU 接管 → GPU 恢复”事件序列及其每阶段耗时。

### 初始决策门槛

以下数值供首轮实验使用，不能作为已经实现的性能承诺。

1. **正确性优先。** 错帧、闪黑、点击阻塞、丢失焦点、文本发虚、禁用后仍启动 GPU、设备恢复失败，任一出现就不默认启用相应候选。
2. **比较端到端成本。** R1/R3/R5 优先看持续 CPU 工作和 GPU 时间，R2 优先看首次可见延迟及开合 P95。候选相对最佳已验证基线的主要指标改善建议至少 15%，且超过重复测试自然波动。其余关键指标若持续退化超过 5%，查明原因后再决定。接近零的指标使用绝对增量。
3. **空闲不得倒退。** 静态 60 秒里，新增的重复背景生成、着色器提交、GPU 读回必须为零。空闲进程 CPU 变化建议控制在 0.2 个百分点内。循环测试后资源数回到可解释的池容量。
4. **兼容性分级。** 至少覆盖 Windows 10/11、集显/独显、混合 DPI、透明关闭及软件路径。没有对应硬件时标记未验证。单机通过只允许该路径试用。画质接近且成本差异在噪声内时，保留维护成本更低的实现。

### 测试入口与交付文件

[本地验证入口](native/ui_effects/Test-Local.ps1) 可在已还原的检出目录独立构建实验版和普通版。[渲染实验说明](native/ui_effects/README.md) 包含故障回放、性能计时、媒体样本要求与单文件检查。仓库通用的 [本地 CI 脚本](scripts/Test-LocalCi.py) 和 [实际主程序测试注册表](tests/PCLLF.Native.Facade.Tests/Program.cs) 仍可单独使用，以下命令适用于 .NET 10 SDK。

```powershell
python scripts/Test-LocalCi.py --suite quick --suite wpf --config Release
python scripts/Test-LocalCi.py --suite facade --config Release --facade-group glass-shell --facade-group classic-frost --facade-group glass-modal-lifecycle
python scripts/Test-LocalCi.py --suite facade --config Release --facade-group glass-window --facade-group glass-rail-layout --facade-group glass-startup-rail --facade-group glass-tooltip-hover
python scripts/Test-LocalCi.py --suite facade --config Release --facade-group glass-low-opacity-contrast --facade-group theme-transition --facade-group shell-music-handoff
python scripts/Test-LocalCi.py --suite facade --config Release --facade-group classic-shell --facade-group shell-switch-memory --facade-group cross-shell-favorites
```

**测试覆盖边界**　[ClassicStartupSplash.Attach](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/classic/modern/Main/ClassicStartupSplash.cs) 在环境变量 CI 为 true 时直接返回。现有 [经典界面测试](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/OriginalClassicFrontendChecks.cs) 和 [切壳内存检查](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/ShellSwitchMemoryChecks.cs) 只能覆盖部分状态。新增可注入时钟的离屏时序测试，并在独立测试配置下用真实主程序录制启动、退出和双向切壳。保留冷启动首帧、标志最大缩放、最后一帧磨砂和退出后的窗口检查记录。禁止将组件测试通过记为 T09–T13 的实机验收通过。

| 扩展位置 | 新增断言 |
| --- | --- |
| [WallpaperBlurChecks](tests/PCLLF.Modern.Wpf.Tests/WallpaperBlurChecks.cs) | 同源共享、不同半径隔离、DPI 失效、alpha 边界和 CPU/GPU 测试图差异 |
| [GlassShellChecks](tests/PCLLF.Native.Facade.Tests/GlassShellChecks.cs) | 同步视频真实生产入口、失锁不拆帧、空闲无新增帧、CPU 模式不加载自研图形库 |
| [GlassModalLifecycleChecks](tests/PCLLF.Native.Facade.Tests/GlassModalLifecycleChecks.cs) | 捕获次数、快速开合、崩溃报告、关闭后效果与焦点恢复 |
| [GlassWindowIntegrationChecks](tests/PCLLF.Native.Facade.Tests/GlassWindowIntegrationChecks.cs) | 竖栏穿透、主题切换、混合 DPI、前缓冲丢失与旧回调隔离 |
| [ShellMusicHandoffChecks](https://github.com/DDZmumo/PCL-Living-Fork/blob/d74d83c3236cc0286043a399fea899125ed4fcd5/tests/PCLLF.Native.Facade.Tests/ShellMusicHandoffChecks.cs) | 暂停、切歌与切壳后可视化订阅唯一，播放位置与模式不变 |

本地逐轮记录位于 `artifacts/ui-rendering-local`，包括 `frames.csv`、`modals.csv`、`comparison.csv`、`resources.csv`、`comparison.md` 和 `phase2` 下的环境、故障与时间序列。历史数据按当时构建保留，后续回归另列。性能原始数据不纳入源码或公开附件。

### P5 本地包验证

- [x] 重新编译 5 种 WPF HLSL 和 8 个原生探针入口。构建时核对已批准的字节码摘要，输出本机工具链和资源清单 `native/manifest.json`。Windows SDK 10.0.26100.0、MSVC 14.44.35207。探针独立于启动器，本项未引入额外的运行时包。
- [x] 分别生成本地 Windows x64 运行时依赖版和自包含实验版单文件。两者均通过原有身份检查，标识为 `dev_edition`。用 [单文件检查](tests/PCLLF.Native.Facade.Tests/RenderingBundleChecks.cs) 只读遍历真实包，普通版两套 WPF 程序集各含 0 项自研着色器，实验版各含 5 项，逐字节核对一致。两包均无独立的着色器文件或 `ui_effects.dll`（`phase2/ui-prototype-map-bundle*.log`）。
- [x] 两个单文件各自冷启动真实壁纸读取进程，4K 片源成功产出 1172×660 帧并正常退出。独立打包的 WPF 测试程序另通过无 DLL 回退、CPU 安全参数及五档 DPI 像素对照（`phase2/pack-smoke-*.log`、`phase2/bundle-*.log`）。没有使用日常启动配置进行主窗口冷启动。
- [x] [离线构建与测试说明](native/ui_effects/README.md) 覆盖新旧界面选项、单次强制 CPU、编译工具、探针与单文件资源核验。保留原生探针隔离、内嵌字节码校验和现有的包身份校验。发布用的第三方许可审阅、正式包与跨硬件结论仍归 F。
- [x] **本地回归**　普通版和实验版均通过 WPF 组件、经典界面、工作台、音乐交接与实验设置重置测试。原目录实验版的 41 组回归通过，设置迁移 21/21，离线快速检查通过。另做 6 次 120 与 144 DPI 隐藏窗口切换，浮层在 1 像素误差内。见 `phase2/ui-rechecked-end-*.log`、`phase2/ui-rechecked-display.log`、`phase2/quick-finish.log`、`phase2/settings-after.log`。
- [x] **组合场景复测**　复用 [离线入口](native/ui_effects/Test-Local.ps1) 的 Media 套件。静音设备运行 60 秒取得 2922 个采样窗口，中心偏差 P95 为 0.312 ms，最大为 3.000 ms。1080p / 4K 各回放约 60 秒得到 1792 / 1440 对画面，均无单边提交或额外模糊重建。切壳再跑 30 轮，回收后无残留经典窗口。见 `checks/ui-prototype/Media/`。
- [x] **产物留存**　本地实验构建和测试目录的 8 个二进制逐个核对 SHA256。`phase2/local-builds.json` 共 21 份摘要，包含备份、分目录构建、单文件本地测试包与当前原目录。独立探针未打入包内。`phase2/fallback.jsonl` 保存真实共享面上 15 步异常注入和恢复记录。

## 6. 开发顺序与停止条件

| 阶段 | 依赖 | 可交付成果 | 进入下一步的条件 |
| --- | --- | --- | --- |
| P0 审查与计划 | 无 | 本文档，已完成 | 复查实施时的分支差异 |
| P1 基线与 CPU 保底（本地通过） | P0 | 两套界面 CPU 优先级、低成本回退、计时、压力及失效测试 | 其他系统及显示设备组合列入 P5 |
| P2 单窗 GPU 原型（首轮对照完成，视频保留 CPU） | P1 | R1 同帧预览、R3 局部取景、R4 最终采样。只在实验开关下运行 | 含上传和同步的 C 组有收益，否则停止引入原生依赖 |
| P3 双壳与多窗口（部分完成） | P2 成功，或 P1 的 WPF 优化独立推进 | 接入主窗、经典卡片、弹窗、浮层、日志窗口。R2 的 GPU 分支单独决定 | 混合 DPI、设备恢复、关闭和性能模式验证通过 |
| P4 可选装饰（本地通过） | P1，GPU 候选另需 P2 | 频谱、环境光与边缘采用按需绘制。现有五种着色器只在实验构建且请求 GPU 时生效 | 实际 GPU 成本和兼容性结论前保留 WPF 默认 |
| P5 上线前验证（本地包检查通过，未完成实机验收） | 选定的实现 | 双壳开发包、无 DLL 启动、恢复测试、资源清单、回退说明 | 发布用的许可、实测矩阵和风险须审阅，未确认前不改变自动选择 |

### 拆分提交与依赖

- [x] **A · 本地可观测基线**　已有 A/B 弹窗、1/10/50 张卡片、视频提交、取色、复制、模糊、WPF 回调及独立 GPU 时间戳。只在测试或显式开启计时时记录。实际屏幕扫描延迟归入 L4 与 F 验收。
- [x] **B · CPU 与调度的本地实现**　T04 两端独立进程强制 CPU，T06 不同 DPI 下的独立宿主和资源回收，T07 限并发与内存失败，T08 频谱节拍、视频配对与停用。首次帧、冻结图和不可见控件的释放均通过。系统限制、硬件及完整联动测试保留在 D/F。
- [x] **C · 共享玻璃**　T01 同源壁纸挂载 50 张卡片、侧栏、频谱与独立浮层，关闭浮层后共享底图仍有效；T02 连续 5 次嵌套错误预览，关闭后保留上一层输入和视频来源；T03 新旧表面各 14 次高对比亮块移动，与完整重建逐字节一致。修正经典组件未先登记变更计数导致读回上一帧。跨 DPI 另见双屏回放。可单独运行 `PCLLF_RENDER_BENCH=scene`（`phase2/ui-prototype-map-scene.log`）。
- [ ] **D · GPU 对照**（已做本机对照，缺跨设备验证）　依赖 C 的测量结果。只处理有瓶颈的路径，交付可独立关闭的原生桥、同画质 C 组结果以及 T04–T08 的设备切换实测。失败时保留 B。
- [x] **E · 音频与环境动效**　完成共享时钟、按播放位置去重、两个壳的组件回放、真实设备静音长测、可见性与性能回退。柱状、曲线、双层光仅实验启用。稀疏星点保留 WPF，原生高密度绘制只用于对照。
- [ ] **F · 组合回归**（已跑部分组件回归，缺完整实机和发布包验收）　依赖 C、E 和所有入选后端。L1 在 A 记录，L2 与 B/C 一起实施，L3 依赖 D 的收益结论，L4 在 F 独立验收。执行 T01–T13、新旧壳真实交互与发布包检查，按单项给出保留、默认启用、仅实验、撤回四种结论。

**下一步**　保留 WPF 默认路径。优先在更多设备上验证 4K 首帧、混合 DPI 跨屏、前缓冲丢失与实际显示延迟，分别验证每个实验着色器的画质、CPU 和 GPU 成本。原生同步视频路径在获得可复现的端到端收益前不进入启动器。用真实窗口检查冷启动、退出、切壳和错误回退，之后才考虑调整自动选择策略。
