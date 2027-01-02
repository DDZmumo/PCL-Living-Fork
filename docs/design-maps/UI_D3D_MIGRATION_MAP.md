<!-- SPDX-License-Identifier: MPL-2.0 -->

# PCL-LF 双界面 D3D11 与 DirectComposition 迁移实施图

> [Avalonia 三、四阶段导航](AVALONIA_MIGRATION_MAP.md) · 本图保留 WPF 技术路线和测量记录。Avalonia 独立入口使用 [Windows/Composition](../../src/Avalonia/Windows/Composition) 和 [Windows/Graphics](../../src/Avalonia/Windows/Graphics)，通用帧和 CPU 回退由[共享预览会话](../../src/Avalonia/Backend/Worlds)维护。

[跟踪 Issue #159](https://github.com/DDZmumo/PCL-Living-Fork/issues/159) · [前置优化 PR #160](https://github.com/DDZmumo/PCL-Living-Fork/pull/160) · [渲染设计总图](UI_RENDERING_DESIGN_MAP.md) · [实验构建与复测](../../native/ui_effects/README.md)

**目标**　在现代工作台和经典界面减少操作后的等待、滚动和转场中的长帧。保持两套界面的样式、控件、染色规则、动画曲线和键鼠行为。首轮限 Dev 实验，沿用现有选项。默认渲染策略、地图和投影后端独立演进。

**Dev 实现进度**　阶段 2 至 5 已有可独立启用的实验。双界面共用[视频与磨砂成对提交](../../src/WPF/Shared/ModernCore/Glass/VideoWallpaperPlayback.D3D.cs)，现代工作台通过 [MotionFade](../../native/ui_effects/MotionFade.hlsl) 对实时页面进行进退场合成，保留[退出页截图路径](../../src/WPF/Shared/ModernCore/Glass/Effects/ComposedPageExit.cs)作为显式对照。两套界面启动时复用纵深着色器，经典窗口通过 [BubbleDissolve](../../native/ui_effects/BubbleDissolve.hlsl) 绘制气泡开合。[四组对照脚本](../../native/ui_effects/Test-Local.ps1)会检查实际挂载与 DXGI 导入。现代侧栏和账户卡片试用[动态圆角和描边](../../native/ui_effects/RailReveal.hlsl)，双界面普通弹窗背景复用 [SceneBlur](../../native/ui_effects/SceneBlur.hlsl)。实验构建中，选择「优先 GPU」时上述四项按需启用，无需设置环境变量。默认「自动」保留 WPF。DXGI 进程内解码与静态壁纸缓存仍单独测试。后两项通过 WPF 的 HLSL 通道处理背景，交互控件仍使用原动画时钟。

**静态磨砂和频谱**　双界面调整窗口尺寸期间，透明度变化沿用[正在生成的背景](../../src/WPF/Shared/ModernCore/Glass/WallpaperBlurCache.Work.cs)，尺寸或来源改变时放弃过期计算。普通版也使用这项修复。Dev 版现有的[频谱着色器](../../src/WPF/Shared/ModernCore/Glass/Effects/GlassCompositeEffect.cs)复用绘制区域，跳过相同的频带和曲线系数写入。装饰粒子、实际呈现收益和高负载设备的回退仍待测量。

**进度水波和滚动**　[水波着色器](../../native/ui_effects/Tide.hlsl) 复用卡片的主题画刷与固定边界。动画帧只提交水位和相位，文字、进度值、弹簧和按钮保留在控件上。满进度时使用纯色填充并停止波浪时钟。高对比度、性能模式和无着色器时使用原几何路径。两套界面的列表边缘渐隐复用已有遮罩，跳过相同的 18 个渐变点。视频时间戳只在启用性能采样时读取。

**加载预算**　GPU 状态检查不再预加载所有字节码。未显示的频谱、水面和气泡保持延迟加载。经典启动页的 [ClassicWater](../../native/ui_effects/ClassicWater.hlsl) 在一个平面内绘制前后水面、渐变与三条波纹，采用程序化波形，CPU 路径保留原有随机几何。烟花复用四组几何，只为当前有粒子的分组打开绘制上下文。现代账号页只对卡片背景应用阴影，切换时避免给头像和操作控件重复投影。

**本机短回放**　Windows x64，WPF Tier 2，125% 缩放，1200 × 720 DIP 离屏窗口，视频壁纸、50 张卡片，优先 GPU。旧版为首次关联设置的截图路径，新版为实时图层。每版独立启动 3 次，顺序为旧新、新旧、旧新。每次 4 次切页，以下取每轮指标的中位数。日志保存在本地构建目录 `artifacts/livepages/verified`。

| 指标 | 截图路径 | 实时图层 |
| --- | ---: | ---: |
| 四次切页的同步截图合计 | 70.50 ms | 0 ms |
| 切页 WPF 回调间隔 P95 | 17.32 ms | 17.14 ms |
| 切页最长 WPF 回调间隔 | 63.05 ms | 24.58 ms |
| 切页 UI 线程 CPU 时间 | 156.25 ms | 93.75 ms |
| 切页 UI 线程分配 | 9,003,320 B | 4,478,160 B |
| 滚动 WPF 回调间隔 P95 | 16.57 ms | 15.83 ms |
| 滚动进程 CPU 时间 | 1,437.50 ms | 1,687.50 ms |

本轮主要改善偶发切页长帧。滚动期间进程 CPU 时间升高，需拆分视频上传、合成和列表取景后再判断。滚动回放直接设置偏移，不覆盖真实滚轮输入。WPF 回调间隔无法代表屏幕实际呈现帧率。

**下一步**　在同一台 Windows 机器上完成阶段 1，先比较自动与优先 GPU 的实际呈现。若瓶颈是页面构建或同步 I/O，先处理 UI 线程阻塞。若瓶颈集中在画面拷贝和材质合成，再推进共享表面实验。各阶段进度以 #159 的勾选和关联 PR 为准。

<a name="route"></a>

## 路线与依赖

```mermaid
flowchart TD
    S1["1 基线与长帧定位"] --> S2["2 单窗互操作验证"]
    S1 --> U["记录页面构建、布局和输入阻塞"]
    S2 --> S3["3 视频与磨砂同帧"]
    S2 --> S4["4 静态玻璃与弹窗"]
    S3 --> V["核对动态玻璃取景"]
    S4 --> V
    S2 --> S5["5 合成动画"]
    U --> S5
    S1 --> S6["6 频谱与装饰按需评估"]
    V --> S7["7 双界面验收与设备恢复"]
    S5 --> S7
    S6 --> S7
    S2 --> F["无法可靠共享时保留 WPF 路径"]
    F --> S7
```

每阶段单独提交。静态玻璃可独立于视频推进，现有频谱也可单独测量。新原生批绘需要先通过阶段 2。阶段 7 汇总各路径的采用或保留决定，不要求所有效果都改用同一个后端。

<a name="baseline"></a>

## 已知事实与未验证项

| 证据 | 当前结论 | 还需确认 |
| --- | --- | --- |
| [实验资源](../../native/ui_effects/UiEffects.targets)与[窗口策略](../../src/WPF/Shared/ModernCore/Glass/Effects/UiEffectSession.cs) | 实验版有玻璃、场景模糊、柱状与曲线频谱、环境光、侧栏轮廓、纵深淡入、气泡遮罩、进度水波和经典启动水面十种 WPF 像素着色器。自动沿用 WPF，强制 CPU 会关闭自定义着色器 | WPF 仍可能使用硬件加速。逐窗口核对实际挂载效果和回退原因 |
| [共享取景](../../src/WPF/Shared/ModernCore/Glass/GlassSurface.Preparation.cs)与[切页回放](../../tests/PCLLF.Native.Facade.Tests/RailAllocationChecks.cs) | #160 在 Wine 下对比 `c392a0b8` 与 `ed7f74a7`。50 张卡片、80 个位置，自动模式每版 3 个进程各 6 次，整段中位耗时 63.01 → 51.56 ms | 测量包含布局及坐标校验。尚无真机显示帧率结论 |
| [视频提交对照](https://github.com/DDZmumo/PCL-Living-Fork/blob/c392a0b844e5b727ec4ad4db2a18bb1ffd472ac2/UI_RENDERING_DESIGN_MAP.md?plain=1#L71-L74)与[原生探针](../../native/ui_effects/bridge.cpp) | 既有单机 CPU/GPU 提交中位耗时为 1080p 片源 2.019/1.960 ms，4K 片源 2.014/2.058 ms。两种片源均按 1920×1080 原画、320×180 磨砂输出 | 原型仍需从内存上传原画。先量化硬件解码表面复用能减少多少传输和等待 |
| [桌面背景宿主](../../src/Shared/WindowsGraphics/Composition/GlassCompositionHost.cs)与[合成树](../../src/Shared/WindowsGraphics/Composition/GlassDesktopComposition.cs) | Windows 11 路径已在 WPF 窗口下方维护无激活伴随窗口，使用 `Windows.UI.Composition`。Windows 10 有[独立兼容入口](../../src/Shared/WindowsGraphics/Composition/GlassWin10AccentHost.cs) | 现有宿主只证明桌面背景的可行性。应用内视频、任意控件层级和独立动画尚需验证 |

<a name="steps"></a>

## 分阶段交付

### 1　定位长帧

**入口**　[压测场景](../../tests/PCLLF.Native.Facade.Tests/RenderingProfile.cs) · [窗口位置](../../tests/PCLLF.Native.Facade.Tests/RenderingMapChecks.cs) · [动画时钟](../../src/WPF/Shared/ModernCore/Motion/SpringMotion.cs)

- 用同一构建、内容、DPI、窗口尺寸和电源状态，交错跑 A 自动、B 强制 CPU、C 优先 GPU、D 性能模式。D 会抑制部分动效，只用于定位开销。A 与 C 是主要对照。
- 先测静态壁纸，再分别增加视频、音乐和独立日志窗口。对齐输入、首次 UI 回调、布局、提交与实际呈现时间。把冷启动、首次切页和热回放分开。
- 同时记录过程中的效果数、按效果回退原因及窗口状态。#160 已检查测试卡片在预热后和滚动后的挂载情况。后续补充切页过程中采样，避免把短暂回退误归到稳定 GPU 组。

**交付**　一份可复现的长帧记录，注明瓶颈属于 UI 线程、解码、拷贝、同步还是合成。没有有效 GPU 样本时保留诊断结果，暂缓判断收益。

### 2　单窗验证 WPF 与合成器如何共存

**入口**　[背景窗口控制](../../src/WPF/Shared/ModernCore/Glass/GlassWindowBackdrop.cs) · [共享表面探针](../../native/ui_effects/bridge.cpp) · [窗口恢复](../../src/Shared/WindowsGraphics/Composition/GlassBackdropRecovery.cs)

| 候选 | 最小实验 | 停止条件 |
| --- | --- | --- |
| WPF 内嵌共享表面 | 在同一适配器上用 D3D11 生成纹理，经兼容的 D3D9Ex 表面交给 `D3DImage`，测锁等待、复制、前缓冲丢失与恢复 | 必须逐帧读回、阻塞 UI 或无法正确恢复时回到原材质 |
| 独立合成层 | 先复用现有伴随窗口验证单块可裁剪背景，再评估是否需要新增 DirectComposition 目标。记录跨窗口同步与层级代价 | 遮住 WPF 前景、抢焦点、弹出层错位或出现不可消除的同帧偏差时停用该层 |

两条路线共用一张棋盘背景、带字按钮、可输入文本框和一个跨边界弹窗。检查拖动、缩放、置顶、最小化、全屏遮挡和恢复。WPF 保留实时文字、焦点、输入、命中测试及辅助功能。独立背景窗口不能任意插入 WPF 子控件之间。

**交付**　按窗口能力选择路径的对照表。先验证静止、移动及中断恢复，再接视频。原生测试 DLL 继续隔离于产品进程。

### 3　视频原画与磨砂同帧提交

**入口**　[解码](../../src/WPF/Shared/ModernCore/Glass/MediaFoundationVideoReader.cs) · [播放与提交](../../src/WPF/Shared/ModernCore/Glass/VideoWallpaperPlayback.cs) · [缓冲池](../../src/WPF/Shared/ModernCore/Glass/VideoWallpaperBuffers.cs) · [磨砂对照](../../native/ui_effects/Frost.hlsl)

```mermaid
flowchart LR
    A["解码帧与时间戳"] --> B{"同一适配器可导入纹理？"}
    B -->|是| C["D3D11 转色与降采样"]
    C --> D["原画与低分辨率磨砂"]
    B -->|否| E["既有 CPU 配对路径"]
    D --> F{"同一代次、帧号一致且可提交？"}
    E --> F
    F -->|是| G["发布一对画面"]
    F -->|否| H["丢弃该对，维持上一完整帧"]
```

- 先测 Media Foundation 实际输出格式与适配器。分别计量解码、色彩转换、上传字节、缩采样、模糊、同步及呈现。CPU 上传对照与显存内导入分组记录。
- 同一份输入派生清晰面与磨砂面。按宿主、尺寸与设备代次复用有限数量的槽位。渲染线程拥有图形上下文，UI 线程只接收已就绪结果。常规播放不做逐帧 GPU 读回，像素核验单独运行。
- 跳转、换壁纸、换窗口或重建设备时作废旧代次。消费者释放前不得重写槽位。隐藏、最小化、播放暂停时停止无效工作，恢复后先显示完整帧。

**验收**　使用带帧号的 1080p、4K 素材循环至少 5 分钟。分别记录成对跳帧和单边更新，单边更新必须为零。核对行填充、透明边缘、黑白分界、色差和首帧恢复。未达门槛继续使用 CPU 配对。

### 4　玻璃、染色与弹窗

**入口**　[共享模糊图](../../src/WPF/Shared/ModernCore/Glass/WallpaperBlurCache.cs) · [玻璃合成](../../src/WPF/Shared/ModernCore/Glass/Effects/GlassCompositeEffect.cs) · [经典卡片](../../classic/presentation/Controls/ClassicFrost.cs) · [现代弹窗](../../src/WPF/Modern/Main/Glass/GlassModalEffects.cs)

- 静态图按宿主、来源版本、尺寸、DPI 和半径共享。滚动和换页仅更新可见表面的取景与常量。保留复杂画刷、小尺寸、非均匀描边的 WPF 绘制。
- 沿用现有染色及可读性保护，统一预乘透明度、物理像素坐标和圆角半径。普通弹窗复用已有材质，私有错误报告只在必要时抓取背景，替换或关闭即取消旧任务。

**验收**　1、10、50 张卡片，同源同半径滚动无额外静态重建。核对两个半径、隐藏后恢复、换父容器、负坐标弹窗与混合 DPI。连续开合普通和警告弹窗各 30 次，检查输入释放、首个可见帧和收尾跳动。

[缩放回放](../../tests/PCLLF.Native.Facade.Tests/RenderingMapChecks.cs)使用 50 张卡片，连续调整 21 次宽度并移除 9 张卡片。随后占用两个像素工作线程，连续调整 8 次宿主透明度，检查同一任务和上一张磨砂是否保留。再次改变宽度必须替换旧任务，完成后所有卡片共用新尺寸的图像。

### 5　合成动画与交互

**入口**　[工作台转场](../../src/WPF/Modern/Main/Glass/GlassLauncherView.PageTransitions.cs) · [平滑滚动](../../src/WPF/Shared/ModernCore/Motion/SmoothScroll.cs) · [动画回归](../../tests/PCLLF.Native.Facade.Tests/GlassMotionChecks.cs)

先试独立背景层的平移、透明度和缩放，再逐项判断侧栏、换页、弹窗是否适合迁移。由 WPF 维护选中项、目标布局、键盘导航与焦点。合成层只接收可独立呈现的视觉状态。不得用每帧整窗截图替代实时控件。

- 同一动作发出新目标时，按当前进度接续。取消或反向时废弃前一次完成回调，确保旧动画不会覆盖新页面状态。
- 若视觉位置与可点击位置无法同步，交互层保持 WPF 动画。分别测页面构建、列表布局、图片解码和同步 I/O，避免合成层移动时前景仍无法操作。

**验收**　覆盖连续反向展开、快速切页、滚动中点击、键盘切换、窗口失焦与减少动效偏好。检查文字清晰度、点击位置、焦点归还及最后一帧。

### 6　频谱与装饰

**入口**　[频谱绘制](../../src/Shared/Desktop/Main/Glass/GlassAudioVisualizer.Frame.cs) · [更新卡片](../../src/WPF/Modern/Main/Controls/LauncherUpdateCardBackground.cs) · [装饰回放](../../tests/PCLLF.Native.Facade.Tests/DecorationChecks.cs)

CPU 保留音频采样和 FFT。柱状和曲线频谱以最后一次成功写入的数据为准，纹理忙时在下一帧重试。颜色和透明度常量独立更新。[组件检查](../../tests/PCLLF.Modern.Wpf.Tests/DevCompositionChecks.cs)覆盖重复静音、各行变更和恢复，[像素回放](../../tests/PCLLF.Modern.Wpf.Tests/GlassPixelChecks.cs)核对幅度和染色。[启动器回放](../../tests/PCLLF.Native.Facade.Tests/RenderingAudioChecks.cs)在着色器实际挂载后检查同一绘制区域内的变化和恢复。

分开测试 0、12、16、256 粒子，记录批绘准备和合成时间。低密度星点没有稳定收益时保留原实现。经典主页保持原有功能范围。

**验收**　暂停、换歌、跳转、隐藏、最小化和关停动效后没有残留绘制订阅。空闲 60 秒无新增周期性上传、读回或模糊图重建。

### 7　双界面整合与恢复

**入口**　[窗口会话](../../src/WPF/Shared/ModernCore/Glass/Effects/UiEffectSession.cs) · [场景校验](../../tests/PCLLF.Native.Facade.Tests/RenderingSceneChecks.cs) · [单文件检查](../../tests/PCLLF.Native.Facade.Tests/RenderingBundleChecks.cs)

各窗口独立持有资源和恢复状态，避免跨 Dispatcher 共享可变 WPF 对象。单个效果失败先局部回退。设备移除时停止旧提交、撤下失效表面、释放引用并切回可显示的 WPF 材质，随后按新适配器重建。连续失败时停用本窗口实验路径，不改写用户偏好。保留 `--ui-effects=cpu` 安全启动。

**验收**　在 Win10/11、集显/独显、60 Hz/高刷、100%–200% 缩放及混合 DPI 下交叉验证。双界面往返 30 次，复测跨屏、息屏唤醒、高对比度、透明关闭及软件渲染。分别记录模拟故障和真实设备恢复。检查普通包、实验包的资源清单和冷启动。未测组合明确列出。

<a name="verify"></a>

## 复测、判断与记录

使用 Windows x64、PowerShell 7.2+ 和已还原依赖的工作区，工具链与本地测试素材要求见[实验说明](../../native/ui_effects/README.md)。`-OnScreen` 将测试窗口放在桌面工作区内，运行时保持窗口可见。

```powershell
# 构建实验版并检查基础行为
./native/ui_effects/Test-Local.ps1 -Build -Suite Core

# 先排查 GPU 组是否有效，再正式交错测量
./native/ui_effects/Test-Local.ps1 -Suite Profile -Rounds 1 -OnScreen -Short
./native/ui_effects/Test-Local.ps1 -Suite Profile -Rounds 5 -OnScreen

# 四组对照，分别验证 DXGI 导入和内存上传
./native/ui_effects/Test-Local.ps1 -Suite Composition -Rounds 1 -Short
./native/ui_effects/Test-Local.ps1 -Suite Composition -Rounds 1 -Short -Upload

# 按阶段运行专项验证
./native/ui_effects/Test-Local.ps1 -Suite Gpu
./native/ui_effects/Test-Local.ps1 -Suite Motion
./native/ui_effects/Test-Local.ps1 -Suite Media
./native/ui_effects/Test-Local.ps1 -Suite Idle
./native/ui_effects/Test-Local.ps1 -Suite Sleep -Rounds 5
```

1. **选样。** 保存 `artifacts/ui-rendering-local/checks/ui-prototype/` 下的日志，按提交和设备分目录归档。C 组检查 `PROFILE` 行的 `eligible=True` 和 `cardPlanes>0`。仅有 `backend=1` 不足以确认。短测和屏幕外回放单独标注。
2. **量化。** `STRESS` 行第 14–17 列记录 WPF 回调间隔的 P50、P95、P99 和最大值。用 PresentMon 或 ETW/WPA 核对应用与桌面合成的呈现事件。按显示器刷新周期统计超预算帧，60 Hz 约 16.67 ms，144 Hz 约 6.94 ms。没有可归属呈现事件时记录未测。点击到实际可见的延迟另用同步录制核验。
3. **判断。** 测试前为每个场景选主指标。转场看呈现间隔 P95 和长帧，弹窗看首次可见延迟，视频看同质量下持续处理成本及掉帧。沿用原设计建议，主指标相对最佳有效基线改善至少 15% 且超过轮间波动，再考虑采用。其他关键指标持续退化超过 5% 时先定位。接近零的开销报告绝对量。
4. **回退。** 错帧、闪黑、文字发虚、焦点丢失、点击错位或恢复失败均阻止该路径默认启用。独立记录各路径结论，允许保留现有实现。单机实验通过后仍需跨设备验证。

### 提交到 #159 的阶段记录模板

```text
阶段、场景与关联 PR
对照提交 / 候选提交 / 构建开关
系统、显卡及驱动、DPI、刷新率、窗口尺寸、片源与输出尺寸
请求模式 / 实际生效效果数 / 回退原因
轮数、有效样本、排除原因、主指标与轮间波动
呈现间隔 P50 / P95 / P99、超预算帧、首次可见延迟
UI 线程、GPU 时间、显存峰值、上传与读回字节、成对丢帧与单边更新
画质、键鼠与焦点、空闲、设备恢复、未覆盖环境
结论（采用 / 继续实验 / 保留原路径）、依据与下一步
```
