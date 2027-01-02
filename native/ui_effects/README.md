<!-- SPDX-License-Identifier: MPL-2.0 -->

# UI 渲染实验

普通构建沿用 WPF，直接跳过这十种自定义着色器。开发时可以把同一套字节码分别嵌入工作台与经典界面的 WPF 程序集。窗口、控件、输入和文字仍由各自的界面管理。实现与验收范围见[界面特效与渲染优化设计总图](../../docs/design-maps/UI_RENDERING_DESIGN_MAP.md)。

## 在本机试用

使用 Windows x64、PowerShell 7.2 或更高版本、.NET 10 Desktop SDK 和已还原的项目依赖。实验构建另需 MSVC x64 及 Windows SDK 中的 `fxc.exe`。在仓库根目录执行以下命令。它们使用独立输出目录，不覆盖平时的 Release。

```powershell
./native/ui_effects/Test-Local.ps1 -Build -Suite Core
```

启动 `src/WPF/Modern/Main/bin/ui-prototype/Release/net10.0-windows/LivingPCL.exe`。在任一界面的「设置 → 实验功能 → 界面效果渲染」中选择「优先 GPU」。自动模式沿用 WPF。「强制 CPU」关闭内嵌的自定义着色器，并启用对应的 CPU 处理或基础绘制。该选项独立于地图与投影。系统桌面合成、常规 WPF 绘制和视频解码仍可能调用显卡。

如遇画面异常，以 `LivingPCL.exe --ui-effects=cpu` 启动一次，两套界面和启动日志均跳过这些着色器。参数不改写偏好。已知的单项配置错误只影响对应窗口的相关效果。设备或内存错误会暂停整个窗口的实验后端，再次失败则锁定至 CPU。关闭窗口会释放其会话。

| 源码 | 处理内容 | 回退 |
| --- | --- | --- |
| [GlassComposite](GlassComposite.hlsl) | 预乘染色、亮度与饱和度、四角、描边和高光 | 共享模糊图、主题画刷和几何裁剪 |
| [SceneBlur](SceneBlur.hlsl) | 私有错误报告快照、兼容播放器的小图，以及 Dev 模式的弹窗背景 | 普通模式沿用 WPF，强制 CPU 时对冻结小图做后台卷积 |
| [SpectrumBars](SpectrumBars.hlsl) | 每个频带上传一个纹素，绘制柱形 | CPU 维护频带，WPF 绘制 |
| [SpectrumLine](SpectrumLine.hlsl) | 每段一列曲线系数，生成渐变和辉光 | 复用原曲线及控制点 |
| [RailReveal](RailReveal.hlsl) | 现代侧栏与账户卡片开合时的圆角、描边和裁剪 | WPF 保留的矩形几何 |
| [MotionFade](MotionFade.hlsl) | 实时页面进退场、启动徽标和现代窗口交接的纵深采样及方向性透明遮罩 | WPF 原位移、缩放和淡入淡出 |
| [BubbleDissolve](BubbleDissolve.hlsl) | 经典启动和关闭时的气泡溶解与边缘泡沫 | WPF 几何遮罩 |
| [ClassicWater](ClassicWater.hlsl) | 经典启动页的两层斜向水面、深度渐变与三条波纹共用一个绘制通道，烟花和文字另绘 | WPF 水面几何与渐变画刷 |
| [Tide](Tide.hlsl) | 加载竖栏、登录、游戏启动和任务面板共用的水波进度。以逻辑像素计算两条正弦波，按显示缩放抗锯齿，进度满时停表 | WPF 路径，性能模式按低帧率更新 |
| [AmbientGlow](AmbientGlow.hlsl) | 复用更新卡片时钟，合成两层径向光 | WPF 径向画刷，停用装饰时静止 |

[构建脚本](Build.ps1) 将以上十种着色器编译为 `ps_2_0`。只有 `EnableUiEffectsPrototype=true` 时，[项目配置](UiEffects.targets) 才会嵌入这些资源。构建脚本核对 [加载器](../../src/WPF/Shared/ModernCore/Glass/Effects/GlassCompositeEffect.cs) 的 SHA256，加载器在使用前再次校验。若更换编译器或改动着色器导致校验不同，应重新核对字节码、像素和耗时。启动器不编译用户提供的着色器。

选择「优先 GPU」时，状态检查只读取禁用标记与已有加载结果。各效果首次使用时才加载、校验并缓存对应的着色器对象。两个界面的 WPF 程序集各自缓存。着色器数量不代表一次渲染的绘制次数。查看开销时要同时检查活动图层数、绘制面积、更新频率以及每帧采样次数。

## 本地验证

[测试脚本](Test-Local.ps1) 启动隔离的测试进程。使用 `-Build` 先构建，需要已还原的依赖。省略时直接使用相应目录里现有的二进制。加 `-Standard` 选择不含实验资源的 `ui-standard` 构建。日志位于 `artifacts/ui-rendering-local/checks/<构建>/<套件>/`，同名测试再次执行会替换该测试日志。

```powershell
./native/ui_effects/Test-Local.ps1 -Standard -Build -Suite Core
./native/ui_effects/Test-Local.ps1 -Suite Gpu
./native/ui_effects/Test-Local.ps1 -Suite Motion
./native/ui_effects/Test-Local.ps1 -Suite Media
./native/ui_effects/Test-Local.ps1 -Suite Idle
./native/ui_effects/Test-Local.ps1 -Suite Sleep -Rounds 5
./native/ui_effects/Test-Local.ps1 -Suite FirstSwitch -Rounds 5
./native/ui_effects/Test-Local.ps1 -Suite Profile -Rounds 5
```

| 套件 | 验证内容与前提 |
| --- | --- |
| Core | WPF 基础回归，进程内软件渲染，强制 CPU，快照、缓存、滚动、调度和经典卡片 |
| Gpu | 使用本机刚构建的可信探针及着色器。校验十种资源、像素、双窗故障恢复、声谱与调色。要求支持共享表面的显卡 |
| Motion | 新旧壳生命周期、引导、停帧、切换、竖栏、弹窗最后一帧和回收。测试进程只使用自己的合成画面 |
| Media | 需要本地合成的 `artifacts/idle-investigation/perf-video.mp4`（1080p、30 fps）和 `perf-uhd.mp4`（4K、24 fps）。同时测独立日志与音频设备。设备只输出零值，不改变系统音量 |
| Idle | 实际工作台在同一进程切换设置页 3 轮，每轮 32 次，检查退场引用、未显示列表的回收，稳定后静置 60 秒、隐藏 10 秒。记录进程 CPU 毫秒、累计分配、托管堆、工作集、私有字节、句柄和刷新次数 |
| Sleep | 需要 Media 中的 4K 文件。复现最小化、隐藏、模拟游戏运行后失焦、恢复和窗口关闭。POWER 行包括进程 CPU、内存、帧回调以及视频队列和缓冲池长度 |
| FirstSwitch | 两个方向各用新进程，先渲染来源窗口再建目标页，保留经典侧栏和个性化页的实际加载事件，交错比较同一构建有无方法预热。另验实例选择先于或晚于启动页显示、账号轮询和重复切换。SWCOST 行按阶段记录毫秒、累计毫秒、UI 分配字节、JIT 方法数和编译时间。预热另计，未接入真实登录或磁盘扫描 |
| Profile | 5 轮交错测量约需 1 小时。A 为自动，B 为强制 CPU，C 为优先 GPU，D 为性能模式。记录静置、竖栏、滚动、换页及最小化的 CPU、分配、GC、帧回调、进程和 DWM 引擎计数 |
| Composition | 需可见桌面、支持 D3D11 共享纹理与 DirectComposition 的设备和 Media 套件片源。分别测试视频和退出页实验。用 `-Upload` 单测内存上传 |
| Package | 用 `-Bundle` 指定已构建、未压缩的 Windows x64 LF 单文件包。[只读检查](../../tests/PCLLF.Native.Facade.Tests/RenderingBundleChecks.cs) 会解析清单和两套 WPF 资源，确认实验包字节一致，常规包未带着色器与原生合成组件。两种包均不得夹带探针 |

### 在桌面上对比流畅度

已构建实验版后，用以下命令快速对照四种模式。前台测试会显示独立的 1200 × 720 DIP 测试窗口，请保持窗口可见。去掉 `-Short` 可恢复完整时长，去掉 `-OnScreen` 可恢复屏幕外回放。两种选项会给日志目录加上对应后缀，避免覆盖原始对照。

```powershell
./native/ui_effects/Test-Local.ps1 -Suite Profile -Rounds 1 -OnScreen -Short
```

- 先检查 `PROFILE` 行。C 组必须支持自定义着色器，且测试列表中实际挂载玻璃着色器的数量 `cardPlanes` 必须大于零。窗口的 `backend=1` 仅表示请求优先 GPU。回退时测试失败，不能把该轮当作 GPU 样本。
- 对照 A 和 C 的 `STRESS` 行。第 14 至 17 列依次是相邻 WPF 渲染回调的间隔 P50、P95、P99 和最大值（毫秒），相同渲染时间戳只计一次。短测用于排查，正式对比应多轮交错运行。回调间隔不能直接换算为显示器实际帧率，仍需用呈现跟踪工具核实。

### Dev 视频、退出页、侧栏与弹窗

在包含实验组件的 Windows x64 构建中，从正常入口启动，在「设置 → 实验功能 → 界面效果渲染」选择「优先 GPU」即可按需使用以下四项。切换设置即时生效。现代工作台使用 WPF 的 Direct3D 着色器通道对实时页面做进退场，避免在点击时截取页面并复制像素。切回「自动」或「强制 CPU」会取消合成。性能模式和硬件能力检查仍然优先。

以下 `PCLLF_D3D` 覆盖值用于开发对照，每次启动读取一次，不能绕过窗口的 GPU 设置。

| 值 | 生效范围 |
| --- | --- |
| `rail` | 现代导航栏和账户卡片的背景轮廓 |
| `modal` | 现代与经典界面的普通弹窗背景 |
| `motion` | `rail` 与 `modal` |
| `video`、`page`、`both` | 两套界面的视频磨砂、现代工作台退出页或这两项 |
| `all` | 以上四项 |
| `static` | 单独测试现代 GlassSurface 的静态壁纸缓存，与 `all` 分开。选择「优先 GPU」时，共享 WPF BitmapCacheBrush 和高斯模糊效果。仅处理冻结位图，排除视频、私有快照与跨窗口共享。WPF 决定实际加速方式，尚待真机对照 |
| 不设置 | 「优先 GPU」开启视频磨砂、实时页面转场、启动和关闭特效、侧栏与弹窗，保留进程外视频解码 |
| `off` | 关闭视频、切页、侧栏及弹窗合成对照项，保留基础 HLSL 以及启动和关闭效果 |

```powershell
$env:PCLLF_D3D = 'motion'
& ./src/WPF/Modern/Main/bin/ui-prototype/Release/net10.0-windows/LivingPCL.exe
Remove-Item Env:PCLLF_D3D -ErrorAction SilentlyContinue
```

- 两套界面共用[视频播放路径](../../src/WPF/Shared/ModernCore/Glass/VideoWallpaperPlayback.D3D.cs)。首帧仍由原路径提交。需要磨砂时，后台在同一适配器上创建 D3D11 与 D3D9Ex 共享表面。支持的 Media Foundation RGB32 纹理直接在显存中复制，其他来源退回内存上传。DXGI 实验需要在进程内打开本地视频，使用可信测试片源。设置 `PCLLF_D3D_DECODE=upload` 可跳过该步骤。
- 视频成对提交始终等待 DXGI 完成事件。默认不创建或轮询 D3D11 时间戳查询，诊断记录显示 `gpuSamples=0 gpuMs=-1`。`Test-Local.ps1 -Suite Composition` 会为测试进程设置 `PCLLF_D3D_TIMINGS=1`，此时 `gpuMs` 累计有效样本的耗时。
- [DirectComposition 退出页对照](../../src/WPF/Shared/ModernCore/Glass/Effects/ComposedPageExit.cs)仅用于显式指定 `page`、`both` 或 `all` 的现代工作台。设备在后台创建，仍需在界面线程上截取旧页面。常规「优先 GPU」直接合成可交互的 WPF 页面，`retainedIn` 和 `retainedOut` 记录进入和退出次数，`captureMs` 应为零。用户输入、焦点和页面回收按实时控件的位置处理。
- 侧栏和账户卡片在展开、收起时保留固定布局宽度，WPF 像素着色器按可见范围处理圆角与描边。绘制沿用原有主题色、透明度和可读性保护。收尾移除着色器。复杂画刷和非均匀描边保留原路径。
- 两套界面复用 SceneBlur 处理实时弹窗背景。正文内容层做横向高斯模糊，外框做纵向高斯模糊，每个方向通过 9 次双线性采样合并 17 个权重。弹簧进度和 DPI 共同控制取样间距。视频和错误报告沿用各自的磨砂源。弹窗前景、焦点、键盘导航和点击继续由 WPF 处理。
- 「优先 GPU」切换页面时，卡片按当前位置和缩放取景，使用与普通 WPF 路径相同的坐标变换。拖动窗口时，静态壁纸使用原图按锚点实时裁切。平铺只更新绘制范围，只有明确选择「拉伸」才改变图像比例。
- 普通构建不嵌入原生组件和着色器。自动、强制 CPU、性能模式与不支持的设备均跳过上述实验。`--ui-effects=cpu` 可临时关闭实验。

`-Suite Core` 校验两套构建的开关、CPU 回退及清理，实验版在 5 种 DPI 下额外检查 25 帧侧栏像素。软件像素校验无法证明硬件收益。`-Suite Gpu` 还要求在真实工作台展开和收起时看到两张背景使用着色器，并验证两套界面的弹窗反向、输入隔离和资源释放。

视频和退出页对照需在 Windows x64 可见桌面上准备与 Media 套件相同的两段视频。测试先检查共享表面和合成层的挂载与取消，再在优先 GPU 模式下交错跑关闭两项、仅视频、仅切页、同时开启四组。

```powershell
./native/ui_effects/Test-Local.ps1 -Suite Composition -Short -Rounds 1
./native/ui_effects/Test-Local.ps1 -Suite Composition -Short -Rounds 1 -Upload
```

正式对比去掉 `-Short -Rounds 1`。查看 `COMPOSITION` 中的实际提交数、DXGI 帧数、上传字节、丢帧和快照耗时。默认对照中没有成功导入 DXGI 帧时该组失败，可单独测试上传方案。`WPF-GAPS` 反映回调间隔，实际呈现、视觉一致性与输入延迟需另行核实。

### 原生性能对照

[bridge.cpp](bridge.cpp) 与 [Frost.hlsl](Frost.hlsl) 供两种目标共用。只有 Dev 构建嵌入带 [page.cpp](page.cpp) 的 `pcllf_composition.dll`。本地探针 `ui_effects.dll` 独立运行，包含像素读回校验、[Variants.hlsl](Variants.hlsl) 的 Dual Kawase 和有序四边形。两个 DLL 及清单位于 `artifacts/ui-rendering-local/native/`。

```powershell
$runner = 'tests/PCLLF.Modern.Wpf.Tests/bin/ui-prototype/Release/PCLLF.Modern.Wpf.Tests.exe'
$manifest = Get-Content ./artifacts/ui-rendering-local/native/manifest.json -Raw | ConvertFrom-Json
& $runner "$PWD" --ui-effects-probe $manifest.probe.sha256
```

在单独的进程环境中设置 `PCLLF_LOCAL_VIDEO_PROBE=4k` 或 `1080p` 可读上述本地视频，每条路径 5 轮，每轮 12 秒。设置 `PCLLF_UI_VARIANTS=1` 可比对滤波方案及批绘。设置 `PCLLF_UI_RECOVERY=1` 可在真实共享表面上注入失败并验证恢复，不会重置系统驱动。每次只使用一类探针。普通 WPF 测试可使用 `--ui-pixels`、`--ui-software` 或 `--ui-effects-session --ui-effects=cpu`。

### 单独运行一个场景

从仓库根目录用实验版测试宿主运行。例如这段命令只测试混合 DPI，要求 Windows 上存在两个不同 DPI 的有效显示区域，窗口会隐藏、禁用输入且不激活。不会抓取桌面内容。

```powershell
$hostTests = 'tests/PCLLF.Native.Facade.Tests/bin/ui-prototype/Release/PCLLF.Native.Facade.Tests.exe'
$env:PCL_NATIVE_REPOSITORY_ROOT = "$PWD"
$env:PCLLF_RENDER_DISPLAYS = '1'
try { & $hostTests --groups glass-window } finally { $env:PCLLF_RENDER_DISPLAYS = $null }
```

| 组 | 进程环境变量 |
| --- | --- |
| `glass-modal-lifecycle` | `PCLLF_RENDER_BENCH` 取 `shader`、`scene`、`resize`、`palette`、`decor`、`audio`、`audio-device`、`faults`、`alloc`、`page` 或 `stress`。弹窗专用的 `A`、`B`、`immediate`、`small`、`fallback` 分别测原路径、当前路径、同步抓图、较小尺寸和模拟失败 |
| `glass-window` | `PCLLF_MODAL_PROBE=edges` 验证普通和警告弹窗的收尾，`immediate` 或 `deferred` 测首次可见回调。`PCLLF_RENDER_HANDOFF` 设为本地测试视频完整路径可回放 30 轮双向交接 |
| `glass-window` | `PCLLF_VIDEO_OPENING` 设为视频路径可测试首帧。使用 `PCLLF_VIDEO_WALLPAPER_SAMPLE` 设定视频，搭配 `PCLLF_VIDEO_SOAK=quick`、`matrix`、`loop` 或 `idle` 分别跑短测、组合场景、5 分钟循环或 30 分钟静置。可用 `PCLLF_CLOSE_REPLAY=1` 追加退出取消 |
| `shell-switch-memory` | `PCLLF_CLASSIC_MATERIAL=1`、`PCLLF_MOTION_REPLAY=1` 分别验证经典材质、生命周期。配合 `PCLLF_RENDER_SWITCH_SOAK=1` 与 `PCLLF_SHELL_MEMORY=1` 做 30 轮回收测试 |
| `glass-low-opacity-contrast` | `PCLLF_RENDER_PALETTE=1` 检查壁纸亮度变化下的文字可读性 |

WPF 回调、像素读回和离屏抓图只能说明相应的实现与组件行为。实际显示间隔、焦点与点击穿透、跨显卡恢复仍需单独验收。显卡引擎分别记录，DWM 覆盖整个桌面，不能把它的全部占用归给启动器。
