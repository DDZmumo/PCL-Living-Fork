// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLCS;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;
using SchematicKit;

namespace PCLLF.Desktop.Backend;

public readonly record struct WorldLocation(string Label, int X, int Z, WorldDimension Dimension, int Type = 0);
public sealed record WorldSurvey(string Summary, IReadOnlyList<WorldLocation> Places);
public sealed record WorldSample(int X, int Z, int? Y, string Block, string Biome, bool? Slime, bool Predicted);

// Units are blocks per rendered pixel, independent of monitor DPI.
public readonly record struct WorldView(double X, double Z, double Scale, int Width, int Height,
    WorldDimension Dimension = 0, int? Slice = null, bool ThreeD = false, double Yaw = 0)
{
    public const int Limit = 29_999_984;
    public bool SmoothLighting { get; init; } = true;
    public bool DirectionalShadows { get; init; } = true;
    public double PitchDegrees { get; init; } = 42;
    public bool FreeFlight { get; init; }
    public double ElevationOffset { get; init; }
    public bool SlimeOverlay { get; init; }
    public bool SeedOverlay { get; init; }
    public double OverlayOpacity { get; init; } = .65;
    public bool BiomeBorders { get; init; }
    public string? HighlightBiome { get; init; }

    internal HybridMapCamera FlightCamera()
    {
        var camera = new HybridMapCamera();
        camera.Move(X, Z, Scale);
        camera.Select(WorldCameraMode.Free);
        camera.Turn(Yaw, PitchDegrees - camera.Pitch);
        camera.Fly(0, 0, ElevationOffset);
        return camera;
    }

    public WorldView Look(double yaw, double pitchDelta)
    {
        if (!FreeFlight) return this with { Yaw = Math.IEEERemainder(yaw, 360),
            PitchDegrees = Math.Clamp(PitchDegrees + pitchDelta, 5, 89) };
        var camera = FlightCamera();
        camera.Look(yaw, pitchDelta, Width);
        return this with { X = camera.X, Z = camera.Z, Yaw = camera.Yaw, PitchDegrees = camera.Pitch };
    }

    public WorldView Fly(double right, double forward, double up)
    {
        var camera = FlightCamera();
        camera.Fly(right, forward, up);
        return this with { X = camera.X, Z = camera.Z, ElevationOffset = camera.ElevationOffset };
    }

    public WorldView Pan(double dx, double dy)
    {
        var (sin, cos) = Math.SinCos(ThreeD ? Math.IEEERemainder(Yaw, 360) * Math.PI / 180 : 0);
        double x = dx * Scale, z = dy * Scale / (ThreeD ? Math.Sin(Pitch) : 1);
        return this with { X = Math.Clamp(X + cos * x - sin * z, -Limit, Limit),
            Z = Math.Clamp(Z + sin * x + cos * z, -Limit, Limit) };
    }

    public WorldView Zoom(double scale, double dx, double dy) =>
        (Pan(dx, dy) with { Scale = scale }).Pan(-dx, -dy);

    internal double Pitch => ThreeD ? Math.Clamp(PitchDegrees, 5, 89) * Math.PI / 180 : Math.PI / 2;
}

public sealed record WorldFrame(int[] Pixels, int Width, int Height, string Detail, bool Empty = false);

/// <summary>One preview owns its own source and bounded caches. The viewer serializes frames before disposal.</summary>
public sealed partial class WorldPreviewSession : IDisposable
{
    private readonly IWorldTileSource? source;
    private readonly CompositeWorldTileSource? composite;
    private readonly SemaphoreSlim rendering = new(1, 1);
    private Dictionary<string, int>? materialColors;
    private BoundedVoxelVolume? model;
    private readonly DirectoryInfo? scratch;
    private readonly long? slimeSeed;
    private bool disposed;

    public string Title { get; }
    public string Description { get; }
    public long? Seed { get; }
    public string? Version { get; }
    public IReadOnlyList<WorldLocation> Locations { get; }
    public IReadOnlyList<SchematicMaterial> Palette { get; private set; }
    public SchematicMetadata? SchematicMetadata { get; private init; }
    public string? SchematicPath { get; private init; }
    public long SchematicLength { get; private init; }
    public string? SchematicSize { get; private init; }
    public int? MaterialColor(string blockName) =>
        materialColors?.TryGetValue(blockName, out int color) == true ? color : null;
    public string PinSource => source is SeedWorldSource ? source.SourceId + "/" + Version :
        source?.SourceId ?? SchematicPath ?? Seed.GetValueOrDefault().ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool CanOverlaySeed => composite != null;
    public bool IsSchematic => model != null;
    public bool IsSlime => slimeSeed.HasValue;
    public bool IsSave => source is SaveWorldSource;
    public static bool CanPredictTerrain => OperatingSystem.IsWindows() &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private WorldPreviewSession(string title, string description, IWorldTileSource? source = null,
        DirectoryInfo? scratch = null, long? seed = null, string? version = null,
        IReadOnlyList<WorldLocation>? locations = null, BoundedVoxelVolume? model = null,
        IReadOnlyList<SchematicMaterial>? palette = null)
    {
        Title = title;
        Description = description;
        Seed = seed;
        Version = version;
        this.source = source;
        if (source is SaveWorldSource save && seed.HasValue && CanPredictTerrain)
            composite = new(save, new SeedWorldSource(seed.Value, SeedWorldSource.ResolveVersion(version)));
        this.scratch = scratch;
        this.model = model;
        if (source == null && model == null) slimeSeed = seed;
        Locations = locations ?? [];
        Palette = palette ?? [];
    }

    private static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("请选择本地绝对路径。");
        for (string? entry = Path.GetFullPath(path); entry != null; entry = Path.GetDirectoryName(entry))
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("预览不读取符号链接，请选择原始文件。");
    }

    public static WorldPreviewSession OpenSave(string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckPath(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("没有找到存档目录。");
        WorldMetadataInfo? info = null;
        try
        {
            info = WorldMetadataFiles.Read(folder, true, (root, file) =>
                LibraryFiles.Child(root, Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or OverflowException or ArgumentException)
        {
            // A damaged level.dat should not make independently readable Anvil chunks inaccessible.
        }
        token.ThrowIfCancellationRequested();
        var locations = new List<WorldLocation>();
        void Add(string label, int? x, int? z, string? dimension)
        {
            if (x is null || z is null || Math.Abs((long)x.Value) > WorldView.Limit ||
                Math.Abs((long)z.Value) > WorldView.Limit) return;
            WorldDimension? dim = dimension switch
            {
                null or "0" or "minecraft:overworld" or "overworld" => WorldDimension.Overworld,
                "-1" or "minecraft:the_nether" or "the_nether" => WorldDimension.Nether,
                "1" or "minecraft:the_end" or "the_end" => WorldDimension.End,
                _ => null
            };
            if (dim.HasValue) locations.Add(new(label, x.Value, z.Value, dim.Value));
        }
        Add("玩家", info?.PlayerX, info?.PlayerZ, info?.PlayerDimension);
        Add("出生点", info?.SpawnX, info?.SpawnZ, info?.SpawnDimension);
        string title = info?.Name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var cache = Directory.CreateTempSubdirectory("pcllf-map-");
        try
        {
            var save = new SaveWorldSource(folder, legacy: info?.DataVersion is < 2844, cacheFolder: cache.FullName);
            return new(title, "存档实景 · 空白区域未生成或没有可见方块", save, cache,
                info?.Seed, info?.VersionName, locations);
        }
        catch { cache.Delete(); throw; }
    }

    public static WorldPreviewSession OpenSeed(string text, string version, bool slime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256) throw new ArgumentException("请输入数字或文本种子。");
        var value = SeedWorldSource.ParseSeed(text);
        if (slime)
            return new($"种子 {value}", "Java 版主世界 · 绿色为史莱姆区块，每格 16 × 16 方块", seed: value);
        if (!CanPredictTerrain) throw new PlatformNotSupportedException("地形预测需要 Windows x64。");
        if (!SeedWorldSource.Versions.Contains(version)) throw new ArgumentException("不支持的种子版本。");
        var generator = new SeedWorldSource(value, version);
        try
        {
            var spawn = generator.Spawn();
            token.ThrowIfCancellationRequested();
            return new($"种子 {value} · Java {generator.VersionLabel}",
                (generator.Experimental ? "实验性预测" : "种子预测") + " · 地形为近似结果，未读取实际存档",
                generator, seed: value, version: version, locations: [new("出生点", spawn.X, spawn.Z, 0)]);
        }
        catch { generator.Dispose(); throw; }
    }

    public static WorldPreviewSession OpenSchematic(string file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckPath(file);
        long length = new FileInfo(file).Length;
        // The shared reader also caps compressed bytes, decompressed bytes, NBT depth and block count.
        var (data, metadata) = SchematicReader.Read(file, token);
        token.ThrowIfCancellationRequested();
        if (data.Error != null) throw new InvalidDataException(data.Error);
        if (!data.TryGetBounds(out int x, out int y, out int z, out int maxX, out int maxY, out int maxZ))
            throw new InvalidDataException("投影中没有可见方块。");
        if (data.Blocks.Count > 2_000_000 || (long)maxX - x >= 4096 || (long)maxY - y >= 4096 ||
            (long)maxZ - z >= 4096) throw new InvalidDataException("预览上限为 200 万个方块，每个方向最多 4096 格。");
        var entries = new List<BoundedVoxelVolume.BlockEntry>(data.Blocks.Count);
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var materials = new FlatVoxelMaterials();
        List<VoxelMaterial?> states = [null];
        foreach (var block in data.Blocks)
        {
            token.ThrowIfCancellationRequested();
            if (!ids.TryGetValue(block.Name, out int id))
            {
                if (ids.Count >= 4096 || block.Name.Length > 256)
                    throw new InvalidDataException("投影的材质数量或方块名称长度超过预览上限。");
                ids[block.Name] = id = states.Count;
                states.Add(materials.Resolve(new(block.Name)));
            }
            entries.Add(BoundedVoxelVolume.BlockEntry.From(block.X - x, block.Y - y, block.Z - z, entries.Count, id));
        }
        var palette = SchematicReader.Count(data, token);
        data.ReleaseBlockPositions();
        var volume = new BoundedVoxelVolume(data.Width, data.Height, data.Length, entries, states.ToArray(), token);
        string author = string.IsNullOrWhiteSpace(metadata.Author) ? "" : $" · {metadata.Author}";
        string size = $"{data.Width} × {data.Height} × {data.Length}";
        return new(metadata.Name ?? Path.GetFileName(file),
            $"{metadata.Format}{author} · {size} · {entries.Count:N0} 个方块 · 简化材质",
            model: volume, palette: palette)
        {
            SchematicMetadata = metadata, SchematicPath = file, SchematicLength = length, SchematicSize = size,
            materialColors = states.OfType<VoxelMaterial>().ToDictionary(s => s.State.Name,
                s => s.Top.Sample(.5f, .5f, 0), StringComparer.Ordinal)
        };
    }

    public WorldHeight Height(WorldDimension dimension) => model != null ? new(0, model.Bounds.MaxY, model.Bounds.MaxY) :
        source is SaveWorldSource save ? save.Height(dimension) :
        WorldHeight.For(dimension, source is SeedWorldSource { LegacyHeight: true });

    public WorldView Initial(int width, int height)
    {
        if (width is < 1 or > 960 || height is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(width));
        if (model != null)
        {
            var bounds = model.Bounds;
            var span = Math.Sqrt(Math.Pow(bounds.MaxX + 1, 2) + Math.Pow(bounds.MaxZ + 1, 2));
            double scale = 1.12 * Math.Max(span / width, (span * .67 + (bounds.MaxY + 1) * .75) / height);
            return new((bounds.MaxX + 1) * .5, (bounds.MaxZ + 1) * .5, ClampScale(scale, true), width, height, ThreeD: true, Yaw: 35);
        }
        var location = Locations.FirstOrDefault();
        return new(location.X, location.Z, IsSave ? .4 : IsSlime ? .8 : 2, width, height, location.Dimension);
    }

    public double ClampScale(double scale, bool threeD) => IsSchematic ? Math.Clamp(scale, .001, 100) :
        threeD ? Math.Clamp(scale, .03, .18) : Math.Clamp(scale, .04, IsSave ? 2 : IsSlime ? 4 : 64);

    public async Task<WorldSurvey> SurveyAsync(WorldView view, CancellationToken token)
    {
        await rendering.WaitAsync(token).ConfigureAwait(false);
        try { return await SurveyAreaAsync(view, token).ConfigureAwait(false); }
        finally { rendering.Release(); }
    }

    private async Task<WorldSurvey> SurveyAreaAsync(WorldView view, CancellationToken token)
    {
        int ceiling = Validate(view);
        int x = (int)Math.Floor(view.X), z = (int)Math.Floor(view.Z);
        if (source is SaveWorldSource save)
        {
            var found = await save.SurveyAsync(view.Dimension, x, ceiling, z, 7, token).ConfigureAwait(false);
            var places = found.Structures.Take(48).Select(p => new WorldLocation("结构 · " + BiomeKey.Short(p.Name), p.X, p.Z, view.Dimension))
                .Concat(found.Biomes.Take(48).Select(p => new WorldLocation("群系 · " + BiomeKey.Short(p.Name), p.X, p.Z, view.Dimension)));
            return new($"已读取 {found.Loaded} 个区块" + (found.Limited ? " · 已达读取上限" : "") +
                (found.Skipped > 0 ? $" · 跳过 {found.Skipped} 个" : ""), places.ToArray());
        }
        if (source is not SeedWorldSource seed) throw new InvalidOperationException("当前视图无可搜索的地形。");
        var pins = await seed.QueryFeaturesAsync(view.Dimension, x - 1024, z - 1024, x + 1024, z + 1024,
            new FeatureFilter([1, 2, 3, 4, 5, 7, 8, 9, 10, 11, 12, 13, 18, 19, 20, 23, 24], 64), token).ConfigureAwait(false);
        var predictions = pins.Select(p => new WorldLocation("结构 · " + p.Label, p.X, p.Z, view.Dimension, p.Type)).ToList();
        // Keep the closest actual biome sample for each name, on a bounded 9 × 9 grid.
        var samples = from dz in Enumerable.Range(-4, 9)
                      from dx in Enumerable.Range(-4, 9)
                      orderby dx * dx + dz * dz
                      select (X: x + dx * 256, Z: z + dz * 256);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in samples)
        {
            token.ThrowIfCancellationRequested();
            if (Math.Abs(sample.X) > WorldView.Limit || Math.Abs(sample.Z) > WorldView.Limit) continue;
            var point = seed.ProbePoint(view.Dimension, sample.X, sample.Z, ceiling);
            if (point is { Biome.Length: > 0 } biome && seen.Add(biome.Biome))
                predictions.Add(new("群系 · " + BiomeKey.Short(biome.Biome), sample.X, sample.Z, view.Dimension));
        }
        return new("结构预测与群系采样 · 中心附近 1024 格", predictions
            .OrderBy(p => (long)(p.X - x) * (p.X - x) + (long)(p.Z - z) * (p.Z - z)).ToArray());
    }

    // SaveWorldSource caches region surfaces. Keep these ephemeral and outside the save itself.
    private void TrimScratch(int keep)
    {
        if (scratch == null) return;
        try
        {
            if (scratch.LinkTarget != null) return;
            var files = scratch.EnumerateDirectories()
                .Where(d => (d.Name is "0" or "-1" or "1") && d.LinkTarget == null)
                .SelectMany(d => d.EnumerateFiles("r.*.tilecache")).OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var file in files.Skip(keep)) if (file.LinkTarget == null) file.Delete();
            if (keep != 0) return;
            foreach (var directory in scratch.EnumerateDirectories())
                if (directory.LinkTarget == null && !directory.EnumerateFileSystemInfos().Any()) directory.Delete();
            scratch.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        rendering.Wait();
        try
        {
            if (disposed) return;
            disposed = true;
            ((IWorldTileSource?)composite ?? source)?.Dispose();
            model = null;
            lastTrace = null;
            materialColors = null;
            Palette = [];
            tiles.Clear();
            columns.Clear();
            TrimScratch(0);
        }
        finally { rendering.Release(); }
    }
}
