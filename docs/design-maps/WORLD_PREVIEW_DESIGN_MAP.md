<!-- SPDX-License-Identifier: MPL-2.0 -->

# PCLLF 地图存档预览 & 种子探索器 设计总图（Design Map）

> [Avalonia 三、四阶段导航](AVALONIA_MIGRATION_MAP.md) · 当前 WPF 工作台接线在 [Features/WorldPreview](../../src/Shared/Desktop/Features/WorldPreview)。Avalonia 的[世界](../../src/Avalonia/Modern/Views/Worlds)和[投影](../../src/Avalonia/Modern/Views/Schematics)共用[预览会话](../../src/Avalonia/Backend/Worlds)与[中立体素核心](../../src/Components/WorldPreview/Core)。Windows 在[宿主](../../src/Avalonia/Windows/Graphics/WindowsVoxelRenderer.cs)接入 D3D11。

本文档是 **PCL Living Fork (PCLLF)**「**地图存档 2D↔3D 预览**」与「**地图种子 2D↔3D 探索器**」的统一技术蓝图与多 Agent 协作规范，用于指导 **Gemini (Antigravity)、GPT (Codex) 与 Claude** 并行开发、接口对齐与阶段验收。

所有设计与实现均遵循仓库现有 [架构边界](../../docs/ARCHITECTURE.md)、[现代构建说明](../../docs/BUILDING_MODERN.md)、[公开发布约定](../../docs/PUBLISHING.md)、[来源与许可审计](../../docs/licensing-audit.md) 与 [Agent 设计总图](AGENT_DESIGN_MAP.md)。

---

## 1. 产品愿景与核心体验标准

以 `wkd.gg/minecraft/world-explorer` 的交互体验为产品标杆，结合 **PCLLF 本地启动器优势** 与已实现的百万级体素预览底座（[SchematicKit](../../src/Components/SchematicKit/Wpf/SchematicKit.csproj)），实现以下体验目标：

| 维度 | 目标与硬性约束 |
| :--- | :--- |
| **统一视觉交互** | 同一视口内无缝支持 **「拉远 2D 俯视地图 ↔ 拉近 3D 体素查看」**；带迟滞缩放阈值、「距 3D 还剩 N 格」进度引导、高俯角地图式 3D 相机、罗盘一键回北、全局 `Y (-64..320)` 实时横切滑条 |
| **本地存档预览** | 直接读取玩家本地存档 `.mca` 区块与 `level.dat`（复用 [WorldMetadataReader.cs](../../src/Core/PCLLF.Core/Source/Minecraft/WorldMetadataReader.cs)），2D 秒览全图、3D 100% 真实还原玩家建筑/红石/地下洞穴与矿脉，并支持在外围未探索区域一键「叠加原始种子群系与结构」 |
| **地图种子预览** | **2D 层**：基于 MIT 协议 `Cubitect/cubiomes` 原生库，0ms 冷启动支持 Java 1.0~1.21.11+ 多尺度群系、地下 Y 层群系、20+ 结构定位与筛选、史莱姆区块、Pin 收藏。<br>**3D 层（双级引擎）**：L0 用 `cubiomes` 近似高程秒出 3D 地形沙盘占位；L1 按需拉起「本地无头 MC 区块生成 Worker」流式吐出 **100% 原版真方块（真实村庄、树木、野花、矿脉、洞穴、古代城市、试炼密室）**，未来可原生兼容整合包/数据包地形（Terralith 等） |
| **共享体素内核（一鱼两吃）** | **同步升级现有 [SchematicKit](../../src/Components/SchematicKit/Wpf/SchematicKit.csproj) 百万级投影预览**：将 [SchematicViewer3D.VoxelScene.cs](../../src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D.VoxelScene.cs) / [SchematicViewer3D.VoxelFrame.cs](../../src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D.VoxelFrame.cs) 中的静态光追抽离至纯 `net10.0` 共享体素内核（`PCLLF.WorldPreview.Core.VoxelEngine`），统一小/中/大投影与地图 3D 渲染管线，补齐 **方块角 AO、方向太阳阴影、发光方块自发光、水深透视、Y 切面高亮、按需分页 `16×16` 纹理库** 与 **未来 D3D11 `D3DImage` 加速口**——绝不重复造两套光追 |
| **零 Airspace 融合** | 沿用 `SchematicKit` 纯 WPF `<Image>` 合成路线（未来 GPU 加速也限定使用 D3D11 + WPF `D3DImage`），确保 `GlassSurface` 磨砂浮层、坐标卡、结构浮标与 Y 轴滑条可无遮挡叠加在地图视口上，绝不引入 WebView2 或 `HwndHost` 透明穿透坑 |
| **范围与非目标** | 聚焦 **Minecraft Java Edition**（与 PCLLF 启动器定位一致）；**不做基岩版（Bedrock LevelDB/种子）**、不做服务端实时在线多人地图、不做世界方块写入/编辑器（只读预览，零存档损坏风险） |
| **许可与安全红线** | 全部原创代码使用 `MPL-2.0`；外部依赖仅允许 `MIT / BSD / Apache-2.0 / MPL-2.0` 并登记进 [manifest.json](../../licenses/manifest.json)；**严禁参考或拷贝任何 GPL-3.0 源码**（如 `cubiomes-viewer`、`Amidst`、`Chunky`） |

---

## 2. 多 Agent 协作铁律（Gemini / GPT / Claude 必读）

> **开始任何编码前请务必核对以下 5 条约束：**

1. **Git 与分支边界**：
   - 始终直接在 `E:\Project\PCL2` 的 `main` 分支协作；**禁止切换分支、创建 worktree、stash 或回退其他 Agent 的未提交改动**。
   - 未经用户明确要求，不执行 `git commit` / `git push`；不创建 `RELEASE_NOTES*.md`。
2. **文件所有权与并行防冲突**：
   - 跨模块必须严格通过第 4 节定义的接口协作，禁止擅自改写已有公开签名导致并行中的模块编译失败。
   - **禁止破坏现有 `SchematicKit` 公开 API 与百万级投影回归行为**；若需复用到地图预览，仅通过新增 `internal` / `public` 扩展入口或抽取无破坏共享类实现。
3. **构建、单文件发布与工程文件规范**：
   - 统一使用 `.NET 10` SDK。以下示例使用 `%USERPROFILE%\.codex\tools\dotnet10`，可将 `DOTNET_ROOT` 改为本机的 SDK 目录。
   - 每次构建前后均执行 `dotnet build-server shutdown --vbcscompiler`，并传 `-nr:false -p:UseSharedCompilation=false` 避免 `VBCSCompiler` 卡死。
   - **单文件精简发布红线**：[Build-SlimRelease.ps1](../../scripts/Build-SlimRelease.ps1) 硬校验发布目录内**只允许存在 `LivingPCL.exe`（与 `.pdb`）**，任何平铺原生 `.dll` 或散落 `.jar` 都会导致打包失败！因此 `cubiomes_pcl.dll` 与 `WorldGenWorker.jar` **必须作为托管 `EmbeddedResource` 嵌入程序集**，运行时按 SHA256 内容哈希原子释放到 `%LOCALAPPDATA%\PCL Living Fork\Native\<hash>\` 后再经 `NativeLibrary.Load` 加载（首发平台聚焦 `win-x64`）。
   - **`src/WPF/Modern/Main` 手工编译清单约束**：[PCL-Living-Fork.Modern.csproj](../../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) 设置了 `EnableDefaultCompileItems=false` 且全局 `Nullable=disable`。凡在 `src/WPF/Modern/Main` 新增子目录（如 `Application/WorldPreview/*.cs`），必须显式补写 `<Compile Include="..." />`，且每个新建 `.cs` 顶部加 `#nullable enable`。
   - 验证 WPF 入口时构建 [WpfHost](../../src/WPF/Host/PCLLF.WpfHost.csproj) 的 **Release** 到 `src/WPF/Host/bin/Release/net10.0-windows/LivingPCL.exe` 并验证对应测试集全部通过。
4. **许可与 CI 门禁**：
   - 每新增一个 `.cs` / `.c` / `.h` / `.java` 源码文件，顶部必须加 `// SPDX-License-Identifier: MPL-2.0`（第三方源码按其原许可），并追加到 [MPL-COVERED-FILES.txt](../../licenses/MPL-COVERED-FILES.txt)。
   - **新增自研程序集白名单同步**：[Check-Licenses.py](../../scripts/Check-Licenses.py) 在 `--deps` 模式下通过硬编码 `own` 集合识别自研程序集。新增 `PCLLF.WorldPreview.Core` / `PCLLF.WorldPreview.Wpf` 并被 `src/WPF/Modern/Main` 引用时，**必须同步把程序集名加入 `scripts/Check-Licenses.py` 的 `own` 集合**，并用 `python scripts/Check-Licenses.py --deps src/WPF/Host/bin/Release/net10.0-windows/LivingPCL.deps.json` 实测通过！
   - 每引入新第三方组件（如 `cubiomes`），必须同步更新 [manifest.json](../../licenses/manifest.json)、放入 `licenses/texts/`、运行 `python scripts/Build-LicenseNotices.py`，并确保 `python scripts/Check-Licenses.py` 与 `python scripts/Check-Documentation.py` 均输出 `PASS`。
5. **诚实汇报与降级原则**：
   - 只报告真实执行并通过的测试/命令结果；当本机无目标 MC `.jar` 或区块损坏时，必须走清晰降级路径而非抛未处理异常。

---

## 3. 总体分层架构与工程落点

```mermaid
flowchart TD
    subgraph Host["src/WPF/Modern/Main (Glass UI 宿主层)"]
        SaveEntry["GlassLocalResourcesPage<br/>存档列表 -> GlassWorldPreview"]
        SeedEntry["GlassShellIntegration.More<br/>更多·工具 -> GlassWorldExplorerPage"]
        AgentHook["PCLLF.Agent.Core (可选联动)<br/>找结构 / 一键打开预览"]
    end

    subgraph WpfKit["PCLLF.WorldPreview.Wpf (net10.0-windows)"]
        Viewport["HybridMapViewport<br/>统一视口 + 磨砂 HUD + Y滑条 + 罗盘"]
        TileCanvas["TilePyramidLayer<br/>2D 瓦片绘制 + 结构/群系/网格叠加"]
        WpfPresenter["WpfVoxelPresenter<br/>BitmapSource / 未来 D3DImage 呈现"]
    end

    subgraph SchemKit["SchematicKit (net10.0-windows, 投影预览 + 资源提取)"]
        SchemViewer["SchematicViewer3D<br/>全尺寸投影统一走共享 VoxelRayRenderer"]
        SchemAssets["VoxelTextureBank (16x16按需分页) + TextureAtlas<br/>BlockModelLoader / BlockColors / JAR+Mods 提取"]
    end

    subgraph CoreKit["PCLLF.WorldPreview.Core (net10.0, 零 WPF 依赖 · 纯 SIMD 数学)"]
        VoxelCore["VoxelEngine (System.Numerics float)<br/>IVoxelVolume / Bounded & Chunked / VoxelRayRenderer<br/>Vertex AO / 太阳阴影 / 自发光 / 水深 / Y切片"]
        Camera["HybridMapCamera<br/>连续对数缩放 + 迟滞状态机 (纯数学可单测)"]
        Interfaces["IWorldTileSource / IVoxelChunkSource<br/>ChunkColumnData / WorldCoord"]
        Anvil["AnvilRegionReader<br/>流式 .mca (1.12~1.21+ / LZ4Block) + 增量缓存"]
        Cubiomes["CubiomesBridge<br/>内嵌 MIT cubiomes_pcl.dll 按哈希释放 + 句柄池"]
        WorkerClient["HeadlessWorldGenClient<br/>二进制 IPC 客户端 + 缓存回写"]
    end

    subgraph External["原生托管与运行时"]
        JobObj["PCLLF.WPF.Core<br/>WindowsChildProcessJobObject"]
        JavaWorker["modern/Java/WorldGenWorker (内嵌 JAR)<br/>本地无头 MC 区块生成守护进程"]
    end

    SaveEntry --> Viewport
    SeedEntry --> Viewport
    AgentHook -.-> SeedEntry
    Viewport --> TileCanvas
    Viewport --> WpfPresenter
    Viewport --> Camera
    WpfPresenter --> VoxelCore
    WpfPresenter --> SchemAssets
    SchemViewer --> VoxelCore
    SchemViewer --> SchemAssets
    TileCanvas --> Interfaces
    Interfaces --> Anvil
    Interfaces --> Cubiomes
    Interfaces --> WorkerClient
    WorkerClient --> JobObj
    WorkerClient --> JavaWorker
```

### 工程与目录规划（严格无环单向 DAG）

> **依赖方向**：`PCLLF.WorldPreview.Core (net10.0)` ← `SchematicKit (net10.0-windows)` ← `PCLLF.WorldPreview.Wpf (net10.0-windows)` ← `src/WPF/Modern/Main`（零循环引用，纯数学与体素光追核心完全脱离 WPF，支持毫秒级无头单测）。

| 工程 / 目录 | 目标框架 | 职责与边界 | 纳入方案 |
| :--- | :--- | :--- | :--- |
| **`PCLLF.WorldPreview.Core`**（新建） | `net10.0` | 纯逻辑与纯体素数学核心（**零 WPF 依赖**）：① `VoxelEngine`（基于 `System.Numerics.Vector3` 的 `IVoxelVolume`、`BoundedVoxelVolume`、`ChunkedVoxelVolume`、`VoxelRayRenderer`、`IVoxelFrameRenderer`、`VoxelTextureBank`、Vertex AO / 太阳阴影 / 自发光 / 水深 / Y 切片）；② `HybridMapCamera` 状态机；③ `AnvilRegionReader`（三代格式 + `LZ4Block` + 增量缓存）；④ `CubiomesBridge`（内嵌 `cubiomes_pcl.dll`）；⑤ `HeadlessWorldGenClient` IPC 协议 | [PCL-Living-Fork.Modern.slnx](../../PCL-Living-Fork.Modern.slnx) `/Product/` |
| **`SchematicKit`**（核心升级与复用） | `net10.0-windows` | 引用 `PCLLF.WorldPreview.Core`：将 [SchematicViewer3D.cs](../../src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D.cs) 接入共享 `VoxelRayRenderer` + `BoundedVoxelVolume`（**小投影与百万级大投影统一享 AO / 太阳阴影 / 自发光 / 水深透视**，保留出场动效与全部公开 API）；新增按需分页的 `VoxelTextureBank` 适配器供流式大世界动态加载原版与模组贴图，原有 `TextureAtlas` 图标 API 零破坏 | 补入 `.slnx` `/Product/` |
| **`PCLLF.WorldPreview.Wpf`**（新建） | `net10.0-windows` | 引用 `PCLLF.WorldPreview.Core`、`SchematicKit`、`PCLLF.WPF.Core`：`HybridMapViewport` 控件、2D `TilePyramidLayer`、结构/群系浮标层、`WpfVoxelPresenter`（`BitmapSource` / 未来 `D3DImage`） | `/Product/` |
| **`modern/Java/WorldGenWorker`**（M4 新建） | Java 17/21 | 参照 `modern/Java/ModKeybindPatch` 方式独立构建并嵌入，负责在无头模式下调用本机 MC `.jar` 生成指定 `(seed, dim, cx, cz)` 的完整方块区块 | M4 引入 |
| **`src/WPF/Modern/Main`**（接入） | `net10.0-windows` | 新增 `GlassWorldPreview`（嵌入 [GlassLocalResourcesPage.cs](../../src/WPF/Modern/Main/Glass/GlassLocalResourcesPage.cs) 的存档行预览）与 `GlassWorldExplorerPage`（挂载到 [GlassShellIntegration.More.cs](../../src/WPF/Modern/Main/Glass/GlassShellIntegration.More.cs)「更多 → 工具」）；实现本地实例 `.jar`/`mods/` 路径、Java 路径与 `level.dat` 元数据桥接 | 已存在 |
| **`tests/PCLLF.WorldPreview.Tests`**（新建） | `net10.0` | 纯业务单元测试：合成 `.mca` 读写与三代 `DataVersion` 解码、负坐标换算、增量时间戳缓存、`cubiomes` 已知种子回归、流式 LRU 淘汰与相机迟滞状态机 | `/Tests/Pure/` |
| **`tests/PCLLF.Native.Facade.Tests`**（扩展） | `net10.0-windows` | 新增 `--groups world-preview` 真实 WPF UI 冒烟与布局/释放测试 | 已存在 |

---

## 4. 核心子系统详细设计（接口契约）

### 4.1 坐标体系与负坐标防坑约定

全部代码统一采用 **算术右移（Floor Division）**，严禁对可能为负的世界坐标使用 `/` 或 `%`：

- 方块坐标 `(bx, by, bz)` → 区块坐标：`cx = bx >> 4`，`cz = bz >> 4`；区块内坐标：`lx = bx & 15`，`lz = bz & 15`。
- 区块坐标 `(cx, cz)` → Region 文件坐标：`rx = cx >> 5`，`rz = cz >> 5`（对应 `r.{rx}.{rz}.mca`）；Region 内索引：`index = (cx & 31) + ((cz & 31) << 5)`。
- 8×8×8 Brick 坐标（区块列内）：每 `16×16×16` Section 划分为 `2 × 2 × 2 = 8` 个 Brick，局部坐标 `(bx & 7, by & 7, bz & 7)`，与现有 [SchematicViewer3D.VoxelScene.cs](../../src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D.VoxelScene.cs#L85) 的 `LocalIndex` 位序完全一致。
- 高度范围：`MinY` / `MaxY` 不硬编码（1.18+ 主世界 `-64..319`，下界 `0..127`，末地 `0..255`，旧版 `0..255`，自定义维度按 Section 实际范围动态适配）。
- **大坐标浮点精度防抖红线（`±30,000,000` 世界边界安全）**：世界绝对坐标在外部始终使用 `long` / `double` 表示；进入 3D `VoxelRayRenderer` 时**必须先减去当前窗口原点**（`originBlockX = centerChunkX << 4`、`originBlockZ = centerChunkZ << 4`），确保光追内部所有 `float`（`System.Numerics.Vector3`）坐标严格落在 `[-512, +512]` 区间内，即使玩家传送到千万格远也零抖动、零 UV 撕裂。

### 4.2 统一数据源接口（`PCLLF.WorldPreview.Core`）

```csharp
public enum WorldDimension { Overworld = 0, Nether = -1, End = 1 }

public readonly record struct TileKey(WorldDimension Dimension, int ZoomLevel, int TileX, int TileZ, int SliceY);
public readonly record struct ChunkKey(WorldDimension Dimension, int ChunkX, int ChunkZ);

/// <summary>2D 俯视瓦片数据源（存档 / 种子 / 融合模式共用）。</summary>
public interface IWorldTileSource : IDisposable
{
    string SourceId { get; }
    int TilePixelSize { get; } // 建议统一 256 或 512
    bool SupportsYSlice2D { get; } // 种子模式支持 3D 地下群系 Y 切片；存档模式可选洞穴切片

    /// <summary>返回预乘 BGRA32 像素缓冲；无数据时返回 null。</summary>
    Task<WorldTilePixels?> RenderTileAsync(TileKey key, TileRenderOptions options, CancellationToken ct);

    /// <summary>查询可视范围内的结构/出生点/标记图标。</summary>
    Task<IReadOnlyList<WorldFeaturePin>> QueryFeaturesAsync(
        WorldDimension dimension, int minBlockX, int minBlockZ, int maxBlockX, int maxBlockZ,
        FeatureFilter filter, CancellationToken ct);

    /// <summary>鼠标悬停时的实时点查（群系名、高度、方块 ID）。</summary>
    WorldPointProbe? ProbePoint(WorldDimension dimension, int blockX, int blockZ, int sliceY);
}

/// <summary>3D 近景流式区块数据源（存档 .mca / 种子 L0 高程 / 种子 L1 真方块共用）。</summary>
public interface IVoxelChunkSource : IDisposable
{
    ChunkFidelity Fidelity { get; } // ApproximateHeightmap | FullBlocks
    Task<ChunkColumnData?> LoadChunkAsync(ChunkKey key, CancellationToken ct);
}
```

> **融合模式（Save + Seed Overlay）设计**：实现一个轻量组合装饰器 `CompositeWorldTileSource(saveSource, seedSource)`——像素级合成：若存档瓦片该像素 `Alpha > 0`（已探索区块）显示真实存档像素；若为透明（未探索区域），按可调不透明度（默认 55%~75%）叠印 `seedSource` 的群系与结构图标。

### 4.3 流式 Anvil `.mca` 读取器（`AnvilRegionReader`）

1. **文件并发安全**：
   - 必须使用 `new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)` 打开 `.mca`，确保 Minecraft 运行期间预览存档**绝不阻断游戏存盘，也不因锁文件崩溃**。
   - 单区块解压或 NBT 解析异常（例如游戏正在半写入某个区块）时，捕获并标记该区块为 `TransientCorrupt`，仅跳过该区块并在下次刷新重试。
2. **文件头、维度路径与压缩格式（含 `LZ4Block` 防坑）**：
   - 维度 Region 路径映射：`Overworld` → `region/`、`Nether` → `DIM-1/region/`、`End` → `DIM1/region/`；同步从 `level.dat` 读取 `Data.Player.Pos` 与 `Data.Player.Dimension`（以及 `SpawnX/Y/Z`），打开存档时**默认居中到玩家上次下线位置与维度**，并支持一键跳回世界出生点。
   - 读取前 8,192 字节：`[0..4095]` 为 1,024 个大端 4 字节位置项（高 3 字节为 4KB 扇区偏移，低 1 字节为扇区数），`[4096..8191]` 为 1,024 个大端 4 字节 Unix 秒级时间戳。
   - 支持压缩标志：`1 = GZip`、`2 = Zlib`（`ZLibStream`）、`3 = Uncompressed`、`4 = LZ4`（**关键防坑**：MC 1.20.5+ 使用的是 `lz4-java` 的 **`LZ4BlockInputStream` 格式**——8 字节魔数 `"LZ4Block"` + token + 压缩/解压长度 + xxHash32 校验，**并非标准 LZ4 Frame `0x184D2204`**！在 `PCLLF.WorldPreview.Core` 内置约 50 行零依赖纯 C# `Lz4BlockDecoder`，不引入多余 NuGet；另若遇到外置大区块标志 `>= 128`，按协议读取同目录 `c.{cx}.{cz}.mcc`）。
3. **三代 `DataVersion` 解码分支**（全部走单遍流式读取，跳过 `Entities` / `block_entities` / `TileTicks` 等渲染无关大节点以减少 GC）：
   - **Modern `>= 2844`（1.18+）**：顶层 `sections[]` → `Y`、`block_states.palette[]`（`Name` + `Properties`）+ `block_states.data`（`long[]`，不跨 `long` 边界位打包，单格位数 `max(4, ceil(log2(paletteLen)))`）；顶层 `Heightmaps.WORLD_SURFACE` / `OCEAN_FLOOR`；`biomes`（4×4×4 调色板）。
   - **Flattened Legacy `1451..2843`（1.13 ~ 1.17.1）**：`Level.Sections[]` → `Palette[]` + `BlockStates`；注意 **`DataVersion < 2529`（1.16 前）位打包跨 `long` 边界，`>= 2529` 不跨 `long` 边界**！
   - **Pre-Flattening `< 1451`（1.12.2 及以前）**：`Level.Sections[]` → `Blocks`（`byte[4096]`）+ `Data`（`byte[2048]` 4-bit nibble）+ 可选 `Add`，经轻量静态映射表转标准方块 ID。
4. **两档解析模式与 2D 瓦片缓存**：
   - **FastSurface 模式（2D 瓦片专用）**：从最高非空 Section 向下扫至首个非空气方块（遇水记录水面高度并继续向下探查海底深度，用于水深渐变着色），结合邻居西/北像素高度差计算 **Hillshade 坡度阴影**。
   - **增量磁盘缓存**：落盘于 `%LOCALAPPDATA%\PCL Living Fork\WorldPreviewCache\saves\<worldPathHash>\<dim>\r.{rx}.{rz}.tilecache`，文件头存 1,024 个区块时间戳 + 缓存格式版本号；再次打开世界时只对比 `.mca` 时间戳，未变动区块 0ms 直接复用像素。

### 4.4 MIT `cubiomes` 原生桥接（`CubiomesBridge`）

1. **为什么必须加一层极薄 C ABI 封装（`cubiomes_pcl_bridge.c`）**：
   - `cubiomes` 内部的 `Generator` 和 `SurfaceNoise` 结构体包含多层嵌套数组与版本条件字段，直接在 C# 里写 `[StructLayout]` 极易因对齐差异或升级 `cubiomes` commit 导致内存破坏崩溃。
   - **正确做法**：维护一个 < 250 行的 C 桥接文件 `native/cubiomes_bridge/cubiomes_pcl_bridge.c` 与可复现构建脚本 `native/cubiomes_bridge/Build.ps1`（参照 [Build.ps1](../../modern/Java/ModKeybindPatch/Build.ps1) 固定上游 `Cubitect/cubiomes` commit SHA 并输出 SHA256），首发编译 `win-x64` 的 `cubiomes_pcl.dll` 并作为 `EmbeddedResource` 嵌入 `PCLLF.WorldPreview.Core`（运行时按 SHA256 释放到 `%LOCALAPPDATA%\PCL Living Fork\Native\` 后由 `NativeLibrary.Load` 加载，满足单文件精简发布门禁），只向 C# 暴露不透明句柄和 POD 数组：
     - `void* pcl_cb_create(int mc_version, uint32_t flags, int dim, uint64_t seed);`
     - `void  pcl_cb_destroy(void* handle);`
     - `int   pcl_cb_sample_biomes(void* handle, int scale, int x, int y, int z, int w, int h, int* out_ids);`
     - `int   pcl_cb_sample_approx_height(void* handle, int x4, int z4, int w4, int h4, float* out_y, int* out_biome_ids);`
     - `int   pcl_cb_find_structures(void* handle, int struct_type, int rx0, int rz0, int rx1, int rz1, PclStructurePos* out_buf, int max_count);`
     - `int   pcl_cb_get_spawn(void* handle, int* out_x, int* out_z);`
     - `int   pcl_cb_is_slime_chunk(uint64_t seed, int cx, int cz);`
2. **并行与生命周期**：
   - C# 侧使用 `[LibraryImport("cubiomes_pcl")]` + `SafeHandle`，并用线程安全句柄池（池容量 = `Math.Clamp(Environment.ProcessorCount, 2, 8)`）管理多个同 `(version, dim, seed)` 的 `Generator` 实例，实现多瓦片**完全无锁并行生成**；切换种子/版本时销毁旧池。
3. **版本映射**：
   - 将 MC 版本字符串（如 `1.20.1`、`1.21.1`、`1.21.4`、`1.21.11` 等）映射到 `cubiomes` 的 `MCVersion` 枚举；对超过当前编译版 `cubiomes` 的最新快照/版本，回退到最近的已支持主版本并在 UI 温和提示「群系近似对齐至最新支持版本」。

### 4.5 共享体素渲染内核与投影预览同步升级（`PCLLF.WorldPreview.Core.VoxelEngine` + `SchematicKit`）

现状诊断：当前 [SchematicViewer3D.VoxelFrame.cs](../../src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D.VoxelFrame.cs#L189-L199) 已具备 8×8×8 Morton Brick + Octant 跳空、5 级 Mipmap 与 `RayTriangle` 精细方块模型，但存在 **四处关键瓶颈**：① `VoxelScene` 紧耦合在 `SchematicViewer3D` 内部且写死单一有限包围盒并依赖 WPF `Point3D/Vector3D`；② `CubePixel` 仅使用 4 档纯平面方向亮度（`top=1.0 / Z=0.88 / X=0.78 / bottom=0.68`），缺乏 AO 与阴影层次；③ 小于 12 万方块的投影仍走旧 WPF `Viewport3D`（`MeshGeometry3D`），无法享受新画质升级；④ [TextureAtlas.cs](../../src/Components/SchematicKit/Wpf/Assets/TextureAtlas.cs#L17) 要求加载前穷举全部方块 ID 且将 `16×16` 纹理 4 倍放大为 `64×64`（占用 16 倍冗余内存），无法适应流式大世界动态遇到新模组方块。

因此采取 **「纯 `net10.0` 体素内核抽离 + 按需分页纹理库 + 全尺寸投影统一渲染」** 的升级设计：

1. **统一体素卷与流式纹理库（零 WPF 耦合）**：
   - `IVoxelVolume` + `BoundedVoxelVolume`（**供 `SchematicViewer3D` 投影预览使用**）：保留 Morton 排序 Brick 数组 + 扁平 `_directory` 缓存，百万级静态投影构建与遍历零回退；**将小/中/大投影统一默认走 `VoxelRayRenderer`**（保留出场旋转升起动画与原有交互手感），确保任意尺寸 `.litematic` / `.schem` 都能享受 AO、太阳阴影与水深透视。
   - `ChunkedVoxelVolume`（**供 `PCLLF.WorldPreview.Wpf` 地图/种子 3D 使用**）：围绕相机焦点的 `ChunkSlot` 稀疏表 + 环形 LRU 窗口（默认 `15×15 = 225` 区块，高配 `21×21 = 441` 区块），全程以窗口原点做相对坐标偏移；每列按 `16×16×16` Section 拆为 8 个 8×8×8 Brick，记录 `ColumnMaxY[256]` 与 `ChunkFidelity`（支持 **L0 高程区块被 L1 真方块区块原子热替换**）。
   - **按需分页 `VoxelTextureBank`（解决流式动态方块与内存浪费）**：光追内部改用原生 `16×16`（+ Mip `8, 4, 2, 1`）按 Tile 独立存储的追加式 `int[]` 表（单张纹理仅约 `1.4 KB`，较原 `64×64` 图集降 **15 倍内存** 且大幅提升 CPU L1/L2 缓存命中率）；流式漫游遇到新原版/模组方块时从 `SchematicAssets` 按需解析并 O(1) 追加，**永不重建整张图集**（原有 `TextureAtlas` 图标接口保持兼容供方块统计栏使用）。
2. **投影预览 & 地图预览同步享受的 5 项画质与交互升级**：
   - **面角环境光遮蔽（Vertex AO）**：击中方块某面时，读取 UV 落点相邻 3 个角邻居的不透明占用状态做双线性 AO 衰减（`1.0 / 0.84 / 0.70 / 0.56`），让投影建筑的屋檐/门洞/红石分层与地图里的草地台阶/洞穴立刻立体起来。
   - **方向光太阳阴影（Fast Shadow Ray，可按需开关）**：从命中点沿太阳方向（如归一化 `(0.45, 0.82, 0.35)`）发射最多 20 步极简占用 DDA 射线（仅查不透明 Brick，不采贴图），命中遮挡时叠加柔和阴影（约 `0.68`）；移动拖动（`MotionScale` 降采阶段）可自动跳过或减步数，静止精绘帧全开，兼顾流畅与惊艳。
   - **发光方块自发光**：识别熔岩、萤石、海晶灯、红石灯、灯笼、火把、菌光体等发光方块，不受方向暗面与太阳阴影压暗（投影看红石/夜景建筑、地图看村庄灯柱观感大幅提升）。
   - **水体深度透视与群系染色**：半透明水体按穿透厚度指数衰减并结合群系调色（`grass_color` / `foliage_color` / `water_color`），在地图模式下还原森林/沼泽/温暖海洋色差，在投影模式下透出清晰水底结构。
   - **零开销 Y 轴实时横切 + 切面强化**：沿用 `FrameView.Top` 上限裁剪，0ms 响应零重建；支持在投影逐层查看或地图地底切片时对截断顶面做轻微亮边区分。同时在 [GlassSchematicPreview.cs](../../src/Shared/Desktop/Features/WorldPreview/GlassSchematicPreview.cs) 顶部悬浮工具栏新增轻量的「阴影/AO」画质开关，默认开启且可在低配机一键关闭。
3. **渐进帧率保障与统一 GPU 升级口**：
   - 保持 `MotionScale` 动态降分辨率 + 静止 55ms 后精绘全分辨率的机制；内核全面采用 `System.Numerics.Vector3` (`float`) 与 `int[]` BGRA32 输出，既加速 CPU 光追又可在 `PCLLF.WorldPreview.Tests` 内无头像素单测；后台线程池并发上限 `Math.Clamp(Environment.ProcessorCount - 2, 2, 8)`。
   - 抽象 `IVoxelFrameRenderer`（输入 `FrameView` + `IVoxelVolume` → 输出帧画面）：M2 交付共享 CPU 实现；**M5 接入 D3D11 + WPF `D3DImage` Compute/Pixel Shader 后端后，百万级投影预览与地图/种子 3D 预览同时原地升级至 144fps**，且全程零 Airspace 透明遮挡问题。

### 4.6 连续 2D ↔ 3D 相机与过渡状态机（`HybridMapCamera`）

```text
Zoom Out (拉远) ◄─────────────────────────────────────────────► Zoom In (拉近)

BlocksPerPixel:  64.0 ──────── 1.5 ──── 0.65 ══ 0.45 ──── 0.25 ──── 0.12
                  │             │        │       │         │         │
显示模式:          ├── 2D 俯视瓦片金字塔 ─┤ 迟滞带 ├─ 高俯角 3D 体素视口 ──┤
相机 Pitch:       └──── 固定 90° ────────┘       │ 84° ──► 58° ──► 44°
3D 预热区:                      └─ 开始后台预加载焦点周边 9×9 区块 ────────┘
进度条提示:        "距 3D 还剩 N 格"（点击自动动画飞至 0.35 bpp）
```

- **自动 / 锁定模式**：默认 `Auto`（随缩放无缝切换），右上角提供 `自动 | 锁定 2D | 3D` 磨砂胶囊；进入 3D 后支持两种操作子模式：
  - **地图模式（默认，对标 WKD）**：左键水平平移、滚轮缩放（联动俯角）、`Shift + 左键` 或右键旋转 Yaw、点击罗盘或按 `N` 平滑回正北。
  - **自由模式（存档看建筑专用）**：左键环绕旋转（含自由俯仰）、右键平移、`WASD / Q / E` 飞行，沿用 `SchematicViewer3D` 手感。
- **3D 边缘地平线衔接**：当 3D 光线超出已加载区块窗口边界或尚未加载完成时，不返回透明空洞，而是与 `y = seaLevel / groundY` 地平面求交并采样 **2D 瓦片像素 + 距离大气雾渐变**，使 3D 窗口自然融入 2D 大世界背景。

### 4.7 双级种子 3D 引擎与本地无头 MC Worker（M4）

1. **启动与降级流**：
   - 用户在种子模式下进入 3D：
     - **0ms**：立即显示 L0 占位区块（`cubiomes` `mapApproxHeight` 1:4 线性插值成体素高度场，按群系铺草/雪/沙/陶瓦/水/岩浆，并显示 3D 锚定的结构浮标）。
     - **后台预热**：检测用户本机是否已有目标版本的 MC `.jar` 与适配 Java；若有，显示 WKD 同款轻量顶部进度胶囊（`正在准备真实 3D 地形…`），拉起 `WorldGenWorker`；若无，保留 L0 沙盘并提供温和提示。
     - **流式替换**：按距视口中心由近及远的螺旋顺序请求区块，Worker 返回完整 Section 后写入本地磁盘缓存并原子替换对应 `ChunkSlot`。
2. **进程守护与二进制 IPC 协议**：
   - 进程必须绑定到 [WindowsChildProcessJobObject.cs](../../src/Shared/Platform/Windows/Agent/WindowsChildProcessJobObject.cs)，防止主程序异常退出残留孤儿 `java.exe`。
   - 内存上限默认 `-Xmx1536m`（可按主机剩余内存动态缩放，低内存机器降至 `-Xmx1024m`），无请求 120 秒自动发送 `SHUTDOWN` 并回收；关闭预览页立即回收。
   - **IPC 帧格式**（经 `stdin/stdout` 或本地匿名管道，日志强制重定向到 `stderr` 避免污染二进制流）：
     - `REQ_INIT(protocolVer, seed, dimension, versionId, datapacks/modsPath?)` → `ACK_READY(minY, maxY, paletteMode)`
     - `REQ_CHUNKS(batchId, [(cx, cz), ...])`（支持发送 `REQ_CANCEL(batchId)` 随时打断已移出视口的生成队列！）
     - `RES_CHUNK(batchId, cx, cz, status, zstdOrZlibCompressedSectionPayload)`
3. **跨版本实现与邻域生成策略（避开混淆地狱与孤立区块缺陷）**：
   - **不硬编码混淆类名**。对 `1.20.1 / 1.21.1 / 1.21.4` 等混淆版原版客户端，启动时解析 Mojang 官方版本清单自带的 `client_mappings.txt` / `server_mappings.txt` 定位约 12 个引导与 `ChunkGenerator` 符号（26.x 无混淆版本直调）；对 Fabric / NeoForge 整合包实例，加载极小只读临时引导组件，直接调用 Loader 映射后的区块生成 API——顺带解锁**整合包/数据包种子 3D 预览**。
   - **3×3 ~ 5×5 邻域状态缓存（必做）**：Minecraft 生成 `ChunkStatus.FULL`（跨区块树木、村庄拼装、洞穴、矿脉）依赖周边邻域的 `STRUCTURE_STARTS` / `FEATURES` 阶段；`WorldGenWorker` 必须在 JVM 内存维护约 256 个区块的轻量状态缓存池，严禁单区块孤立生成导致村庄缺房、树木被切半，且一切临时工作文件限定在专属临时目录（不污染玩家实例目录，也不写多余存档）。
   - 任何未覆盖版本或本机未下载对应 `.jar` 时，始终无痛回退到 L0 `cubiomes` 高程沙盘，绝不报错阻断。

---

## 5. Glass UI 布局与交互规范

整体视觉语言严格对齐 PCLLF 现有 Glass 磨砂体系（复用 [GlassSchematicPreview.cs](../../src/Shared/Desktop/Features/WorldPreview/GlassSchematicPreview.cs) 的 `GlassSceneFrost` / `GlassSurface` / `SpringMotion` 规范）：

### 5.1 入口挂载点
1. **存档预览入口（`GlassWorldPreview`）**：
   - 挂载在 [GlassLocalResourcesPage.cs](../../src/WPF/Modern/Main/Glass/GlassLocalResourcesPage.cs)（`kind == InstanceResourceKind.Saves`），与 `GlassSchematicPreview` 采用一致的「列表行点击 → 整页弹簧展开预览舞台 → 关闭恢复原滚动位置」交互。
   - 顶部工具条展示：存档名称、MC 版本、维度切换（主世界 / 下界 / 末地）、**「叠加未探索种子」开关**、视角切换（`自动 / 2D / 3D / 自由飞行`）、刷新存档变更按钮、关闭按钮。
2. **独立种子探索器入口（`GlassWorldExplorerPage`）**：
   - 挂载在 [GlassShellIntegration.More.cs](../../src/WPF/Modern/Main/Glass/GlassShellIntegration.More.cs)「更多 → 工具」分组（与 `LivingAgent`、`投影管理` 并列，枚举项 `Sub.OtherWorldExplorer`）。
   - 支持从任意存档预览一键「用此种子打开探索器」，自动带入 `Seed`、`Version`、出生点坐标与该实例的客户端 `.jar` 贴图源。

### 5.2 视口悬浮 HUD 清单（对标 `wkd.gg` 并适配毛玻璃）
- **左侧可折叠磨砂工具栏**（图标轨 + 抽屉面板）：
  - `群系`：搜索、高亮指定群系（非高亮区域暗化）、一键查找最近
  - `结构`：预设（默认 / 全部 / 清空）+ 20+ 种结构独立开关
  - `查找`：按当前中心或选中点搜索最近群系（感知当前 Y 层）或最近结构，点击结果平滑飞往并选中
  - `标记 (Pins)`：本地持久化收藏坐标（存 `%APPDATA%\PCL Living Fork\WorldPreview\pins.json`），支持备注与一键跳转
  - `显示`：3D 自动切换开关、群系标签、群系边界、区块网格、史莱姆区块、未探索种子叠层透明度
  - `前往`：输入 `X / Z`（可选 `Y`）坐标直达
- **右侧竖向 Y 轴切片滑条**：范围 `-64..320`（按维度动态调整），标出 `地表` 与 `地下 (Y=0)` 快捷刻度；点击数值弹出精确数字输入；非地表高度时顶部显示轻量胶囊 `当前 Y=<N> | 回到地表`；支持 `PageUp / PageDown` 按 10 格步进。
- **左下角状态区**：
  - 2D 状态下显示「`距 3D 还剩 <N> 格`」进度胶囊（带主题色进度条，点击平滑飞入 3D）；
  - 实时坐标与比例尺：`X <x> · Y <y> · Z <z>` + 悬停群系/方块名 + 动态比例尺条；
  - 选中结构/点位时弹出操作卡：`聚焦 (3D 居中)`、`复制 /tp 坐标`、`收藏标记`、`清除`。
- **右下角导航柱**：动态旋转罗盘（点击或按 `N` 回正北）、保存截图（可选叠加种子与坐标水印）、放大 `+`、缩小 `-`、重置视图。

---

## 6. 分期里程碑与多 Agent 验收标准

| 里程碑 | 核心交付范围 | 主要修改 / 新增位置（协作划界） | 必过验证标准 |
| :--- | :--- | :--- | :--- |
| **M1：纯核解析与存档 2D 瓦片引擎** | 搭建 `PCLLF.WorldPreview.Core` 与 `tests/PCLLF.WorldPreview.Tests`；实现 `AnvilRegionReader`（三代 `DataVersion`、只读防锁、单区块容错）、FastSurface 2D 渲染（Hillshade + 水深着色）与 Region 增量磁盘缓存 | `src/Components/WorldPreview/Core/**`、`tests/PCLLF.WorldPreview.Tests/**`、`PCL-Living-Fork.Modern.slnx` | 纯单元测试全绿（含合成 1.12 / 1.16 / 1.18+ `.mca`、负坐标、半损坏区块容错、增量缓存命中率验证）；实测 500MB+ 真实存档 2D 首屏 < 500ms、二次打开 < 100ms |
| **M2a：共享体素引擎抽离 + 投影预览画质升级** | 在 `PCLLF.WorldPreview.Core` 落盘纯 `net10.0` `VoxelEngine`（`IVoxelVolume`、`BoundedVoxelVolume`、`VoxelRayRenderer`、`IVoxelFrameRenderer`、`VoxelTextureBank`），`SchematicKit` 接入并统一小/中/大投影至 `VoxelRayRenderer`；实装 **Vertex AO、方向太阳阴影、发光方块自发光、水深透视与 Y 切面增强**；在 [GlassSchematicPreview.cs](../../src/Shared/Desktop/Features/WorldPreview/GlassSchematicPreview.cs) 增加轻量画质开关 | `src/Components/WorldPreview/Core/VoxelEngine/**`、`src/Components/SchematicKit/Wpf/Rendering/SchematicViewer3D*.cs`、`src/Components/WorldPreview/Core/VoxelEngine/Materials.cs`、`src/Shared/Desktop/Features/WorldPreview/GlassSchematicPreview.cs` | 小投影与百万级 `.litematic` / `.schem` 投影零破坏、交互帧率不退化、静止精绘帧呈现清晰 AO 与太阳投影；`PCLLF.WorldPreview.Tests`（含纯像素 AO/阴影无头测试）、`PCLLF.Modern.Wpf.Tests` 与 `glass-shell` 全通过 |
| **M2b：流式区块 3D 与存档 2D↔3D 预览** | 搭建 `PCLLF.WorldPreview.Wpf`；实现流式 `ChunkedVoxelVolume`（窗口原点相对坐标 + LRU 区块列）、`HybridMapCamera` 迟滞状态机与远景 2D 地平线雾化衔接；在存档页接入 `GlassWorldPreview`（默认定位至玩家上次下线坐标 `Player.Pos`） | `src/Components/WorldPreview/Wpf/**`、`src/WPF/Modern/Main/Glass/GlassWorldPreview.cs`、`GlassLocalResourcesPage.cs`、`scripts/Check-Licenses.py`、`tests/PCLLF.Native.Facade.Tests` | `PCLLF.WorldPreview.Tests`、`PCLLF.Modern.Wpf.Tests`、`PCLLF.Native.Facade.Tests`（含 `world-preview` 与 `glass-shell`）及 `Check-Licenses.py --deps` 全通过；实机拉远 60fps 俯视、拉近顺滑切 3D、拖 Y 滑条实时看地下矿洞、关闭后内存完全回落 |
| **M3：MIT `cubiomes` 接入与种子探索器** | 引入 `cubiomes`（MIT）+ C 桥接库与 `Build.ps1` 编译出 `win-x64` `cubiomes_pcl.dll` 并作为 `EmbeddedResource` 嵌入；实现 `CubiomesBridge` 句柄池、种子 2D 瓦片/地下群系/20+ 结构查找/史莱姆区块、L0 近似高程 3D 沙盘、存档叠加未探索种子视图、以及「更多 → 工具」`GlassWorldExplorerPage` | `native/cubiomes_bridge/**`、`src/Components/WorldPreview/Core/Seed/**`、`src/Shared/Desktop/Features/WorldPreview/GlassWorldExplorerPage.cs`、`GlassShellIntegration.More.cs`、`licenses/**` | `cubiomes` 已知种子回归测试（主世界/下界/末地群系与村庄/要塞/试炼密室坐标对齐）；`Check-Licenses.py --deps`、`Check-Documentation.py` 与 `Build-Release.ps1 -Slim` 全绿；Release 实机 2D 秒刷、3D 沙盘零冷启动 |
| **M4：本地无头 MC 区块生成 Worker（真方块 3D 种子）** | 实现 `modern/Java/WorldGenWorker`（含 3×3~5×5 邻域状态缓存与官方 mappings 符号解析，内嵌 JAR）与 `HeadlessWorldGenClient`；接入 `WindowsChildProcessJobObject` 托管、螺旋优先级队列、取消打断、磁盘缓存与 L0→L1 原子替换；优先覆盖主流版本 + 模组实例探索 | `modern/Java/WorldGenWorker/**`、`src/Components/WorldPreview/Core/Worker/**`、`src/Shared/Desktop/Features/WorldPreview/**`、`src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj` | 实机在种子模式下飞到平原村庄并拉近 3D，完整渲染真实木屋/农田/树/野花及 Y=0 矿脉与洞穴；无本地 `.jar` 时自动降级 L0 沙盘不报错；关窗后 0 残留 `java.exe` |
| **M5（可选进阶）：统一 GPU 加速与 Agent 联动** | 实现 D3D11 + WPF `D3DImage` 后端（注入 `IVoxelFrameRenderer` 给 `SchematicViewer3D` 与 `HybridMapViewport` 共用），让**百万级投影预览与地图/种子 3D 预览同时升级至 144fps 超大视距**；为 `PCLLF.Agent.Core` 增加只读 `world_find_structure` / `world_open_preview` 工具 | `src/Components/WorldPreview/Wpf/Gpu/**`、`src/Core/PCLLF.Agent.Core/Tools/**` | 投影与地图高视距 3D 旋转稳态 60~144fps 且磨砂浮层无遮挡穿透；`PCLLF.Agent.Tests` 回归全绿 |

---

## 7. 风险控制与内存/许可检查清单

| 风险项 | 应对策略 |
| :--- | :--- |
| **大世界内存暴涨** | 硬限制 LRU 预算：2D 瓦片池 ≤ `128 MB`，3D 区块列窗口 ≤ `192 MB`（按实测区块字节数计费，而非固定条数），贴图图集随页面卸载 `Dispose()` |
| **UI 卡顿 / 取消失效** | 一切 `.mca` IO、`cubiomes` 采样、区块构建、光追渲染全部在后台线程池执行并透传 `CancellationToken`；拖动或缩放产生新帧版本号时立即取消过期精绘任务 |
| **游戏运行中并发读存档** | 强制 `FileShare.ReadWrite \| FileShare.Delete`；检测 `.mca` 文件头异常或未刷新完的区块时静默跳过并标记可重试 |
| **单文件发布与 `Check-Licenses --deps` 失败** | `cubiomes_pcl.dll` 与 `WorldGenWorker.jar` 严禁平铺到输出目录，必须嵌入为 `EmbeddedResource` 运行时按哈希释放；新增自研程序集必须同步加入 [Check-Licenses.py](../../scripts/Check-Licenses.py) `own` 白名单，并跑通 `scripts/Build-Release.ps1 -Slim` |
| **千万格坐标浮点抖动** | `ChunkedVoxelVolume` 与 `VoxelRayRenderer` 全程使用窗口原点相对坐标（`local = world - (centerChunk << 4)`），在 `±30,000,000` 世界边界仍保持 `float` 最高精度 |
| **模组方块缺贴图 / 动态遇新方块** | 使用按需分页 `VoxelTextureBank`（原生 `16×16` + Mipmap）对接 `SchematicAssets`（自动扫描实例 `.jar`、`mods/*.jar`、`kubejs/`），动态追加不重建图集；未知方块回退 [BlockColors.cs](../../src/Components/SchematicKit/Materials/BlockColors.cs) 近似色 |
| **许可审计不通过** | 引入 `cubiomes`（MIT）时必须固定上游 commit SHA、放入 `licenses/texts/cubiomes-MIT.txt`、登记 `licenses/manifest.json`、重建离线许可文本并跑通 `Check-Licenses.py --deps` |
| **Agent 并行改冲突** | M1（Core）与 M2（Wpf）严格按 `IWorldTileSource` / `IVoxelChunkSource` 接口分头推进；合并前执行全量构建与 `PCLLF.WorldPreview.Tests` + `PCLLF.Agent.Tests` + `PCLLF.Modern.Wpf.Tests` + `PCLLF.Native.Facade.Tests` |

---

## 8. 标准校验命令速查（供所有 Agent 执行）

```powershell
# 1. 文档与许可门禁（含 Release 依赖图覆盖检查）
python scripts/Build-LicenseNotices.py
python scripts/Check-Licenses.py --deps src/WPF/Host/bin/Release/net10.0-windows/LivingPCL.deps.json
python scripts/Check-Documentation.py

# 2. 安全构建（禁用 VBCSCompiler 共享编译，防止挂死）
$env:DOTNET_ROOT = Join-Path $env:USERPROFILE '.codex\tools\dotnet10'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
& $dotnet build-server shutdown --vbcscompiler
& $dotnet build src/WPF/Host/PCLLF.WpfHost.csproj -c Release --no-restore -nr:false -p:UseSharedCompilation=false
& $dotnet build-server shutdown --vbcscompiler

# 3. 回归测试
& $dotnet run --project tests/PCLLF.WorldPreview.Tests/PCLLF.WorldPreview.Tests.csproj -c Debug
& $dotnet run --project tests/PCLLF.Agent.Tests/PCLLF.Agent.Tests.csproj -c Debug
& $dotnet run --project tests/PCLLF.Modern.Wpf.Tests/PCLLF.Modern.Wpf.Tests.csproj -c Debug -- E:\Project\PCL2
$env:PCL_NATIVE_REPOSITORY_ROOT = 'E:\Project\PCL2'
& tests/PCLLF.Native.Facade.Tests/bin/Debug/net10.0-windows/PCLLF.Native.Facade.Tests.exe --groups world-preview
```
