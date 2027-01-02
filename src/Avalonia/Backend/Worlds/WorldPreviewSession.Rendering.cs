// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorldPreviewSession
{
    private readonly ByteLru<(TileKey Key, double Opacity, bool Slime), WorldTilePixels> tiles = new(16L << 20);
    private readonly VoxelChunkWindow columns = new(24L << 20);
    // The scene compiler keys materials and textures by identity. Keep a stable
    // palette across chunk eviction and overlay changes, bounded to at most the
    // shader's 16,384 textures (341 BGRA texels plus object and name storage).
    private readonly ByteLru<string, VoxelMaterial> mapPalette = new(32L << 20);
    private sealed record TraceSnapshot(WorldView View, IVoxelVolume Volume, FrameView Camera,
        int OriginX, int OriginZ, double Ground);
    private TraceSnapshot? lastTrace;
    private bool predictedColumns;

    public async Task<WorldFrame> RenderAsync(WorldView view, CancellationToken token)
    {
        await rendering.WaitAsync(token).ConfigureAwait(false);
        try { return await RenderFrameAsync(view, token).ConfigureAwait(false); }
        finally { rendering.Release(); }
    }

    private int Validate(WorldView view)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (view.Width < 1 || view.Height < 1 || view.Width > (IsSchematic ? 1400 : 960) ||
            view.Height > (IsSchematic ? 1000 : 600) || !Enum.IsDefined(view.Dimension) ||
            !double.IsFinite(view.Scale) || !double.IsFinite(view.Yaw) ||
            !(view.IsPerspective ? IsSchematic && view.PitchDegrees is >= -80 and <= 80 : view.PitchDegrees is >= 5 and <= 89) ||
            !(view.OverlayOpacity is >= 0 and <= 1) ||
            !(Math.Abs(view.ElevationOffset) <= (view.IsPerspective ? WorldView.Limit : 348)) || view.FreeFlight && (!view.ThreeD || IsSchematic) ||
            view.SeedOverlay && !CanOverlaySeed ||
            !(Math.Abs(view.X) <= WorldView.Limit && Math.Abs(view.Z) <= WorldView.Limit) ||
            view.Scale != ClampScale(view.Scale, view.ThreeD) || (IsSlime && view.ThreeD) ||
            ((IsSchematic || IsSlime) && view.Dimension != WorldDimension.Overworld))
            throw new ArgumentOutOfRangeException(nameof(view));
        var range = Height(view.Dimension);
        int top = view.Slice ?? range.Surface;
        if (top < range.Min || top > range.Max) throw new ArgumentOutOfRangeException(nameof(view.Slice));
        return top;
    }

    private async Task<WorldFrame> RenderFrameAsync(WorldView view, CancellationToken token)
    {
        int top = Validate(view);
        if (slimeSeed.HasValue) return SlimeMap(slimeSeed.Value, view, token);
        if (model != null) return Trace(model, view, 0, 0,
            ((view.IsPerspective ? model.Bounds.MaxY : top) + 1) * .5 + (view.ThreeD ? view.ElevationOffset : 0), top, "", token);
        if (predictedColumns != view.SeedOverlay)
        {
            columns.Clear();
            lastTrace = null;
            predictedColumns = view.SeedOverlay;
        }
        if (view.ThreeD) return await TerrainAsync(view, top, token).ConfigureAwait(false);
        lastTrace = null;
        ReleaseRenderer();
        try { return await MapAsync(view, top, token).ConfigureAwait(false); }
        finally { TrimScratch(16); }
    }

    // A pointer event never waits for a render or races source disposal. Call off the UI thread:
    // a 2D save probe may need to read a chunk. 3D hits use exactly the displayed camera and volume.
    public WorldSample? Probe(WorldView view, double u, double v, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!(u is >= 0 and <= 1 && v is >= 0 and <= 1) || !rendering.Wait(0, token)) return null;
        try
        {
            int top = Validate(view);
            if (view.ThreeD || IsSchematic)
            {
                if (lastTrace is not { } trace || trace.View != view ||
                    VoxelRayRenderer.Pick(trace.Volume, trace.Camera, (float)u, (float)v) is not { } hit) return null;
                int bx = trace.OriginX + hit.X, bz = trace.OriginZ + hit.Z;
                bool predicted = trace.Volume is ChunkedVoxelVolume world &&
                    world.Column(hit.X, hit.Z)?.Fidelity == ChunkFidelity.ApproximateHeightmap;
                return new(bx, bz, hit.Y, hit.Material.State.Name, trace.Volume.BiomeAt(hit.X, hit.Y, hit.Z),
                    SlimeAt(view.Dimension, bx, bz), predicted);
            }
            int x = (int)Math.Floor(view.X + (u - .5) * view.Width * view.Scale);
            int z = (int)Math.Floor(view.Z + (v - .5) * view.Height * view.Scale);
            return Math.Abs(x) > WorldView.Limit || Math.Abs(z) > WorldView.Limit ? null :
                SampleMap(view, x, z, top, token);
        }
        finally { rendering.Release(); }
    }

    private bool? SlimeAt(WorldDimension dimension, int x, int z) =>
        dimension == WorldDimension.Overworld && Seed is long seed ? IsSlimeChunk(seed, x >> 4, z >> 4) : null;

    private WorldSample SampleMap(WorldView view, int x, int z, int top, CancellationToken token)
    {
        bool predicted = source is SeedWorldSource;
        WorldPointProbe? point;
        if (source is SaveWorldSource save)
        {
            var local = save.Query(new(view.Dimension, x, top, z), token);
            predicted = view.SeedOverlay && local.Status == ChunkStatus.Missing;
            point = predicted ? composite!.Seed.ProbePoint(view.Dimension, x, z, top) : local.Probe;
        }
        else point = source?.ProbePoint(view.Dimension, x, z, top);
        token.ThrowIfCancellationRequested();
        return new(x, z, point?.Height, point?.Block ?? "", point?.Biome ?? "", SlimeAt(view.Dimension, x, z), predicted);
    }

    private async Task<WorldFrame> MapAsync(WorldView view, int top, CancellationToken token)
    {
        int zoom = Math.Clamp((int)Math.Floor(Math.Log2(view.Scale)), 0, 6);
        IWorldTileSource map = view.SeedOverlay ? composite! : source!;
        if (view.SeedOverlay) composite!.Opacity = view.OverlayOpacity;
        bool slime = view.SlimeOverlay && view.Dimension == WorldDimension.Overworld && zoom <= 4 && Seed.HasValue;
        int highlight = BiomeKey.Of(view.HighlightBiome);
        int size = map.TilePixelSize, side = size << zoom;
        int[] pixels = new int[view.Width * view.Height];
        int[] xs = Coordinates(view.X, view.Width, view.Scale), zs = Coordinates(view.Z, view.Height, view.Scale);
        int left = Tile(xs[0]), right = Tile(xs[^1]), north = Tile(zs[0]), south = Tile(zs[^1]);
        int Tile(int coord) => (int)Math.Floor((double)coord / side);
        if ((right - left + 1) * (south - north + 1) > 220) throw new IOException("预览范围过大，请放大地图。");
        int loaded = 0, skipped = 0;
        var grid = new WorldTilePixels?[south - north + 1, right - left + 1];
        var requests = from z in Enumerable.Range(north, south - north + 1)
                       from x in Enumerable.Range(left, right - left + 1)
                       select new TileKey(view.Dimension, zoom, x, z, top);
        await Parallel.ForEachAsync(requests, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 3 },
            async (key, ct) =>
            {
                var cacheKey = (key, view.SeedOverlay ? view.OverlayOpacity : -1, slime);
                if (!tiles.TryGet(cacheKey, out var data))
                {
                    var rendered = await map.RenderTileAsync(key, new(Shade: true, Slime: slime), ct).ConfigureAwait(false);
                    if (rendered == null) return;
                    data = rendered;
                    // Raw saves have no native seed generator on non-Windows platforms.
                    if (slime && map is SaveWorldSource) TintSavedSlime(key, Seed!.Value, data);
                    if (data.SkippedChunks == 0) tiles.Put(cacheKey, data, data.Bytes);
                }
                grid[key.TileZ - north, key.TileX - left] = data;
                Interlocked.Add(ref loaded, data.LoadedChunks);
                Interlocked.Add(ref skipped, data.SkippedChunks);
            }).ConfigureAwait(false);
        bool visible = false;
        for (int y = 0; y < view.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            int tz = Tile(zs[y]) - north, row = ((zs[y] >> zoom) & (size - 1)) * size;
            for (int x = 0; x < view.Width; x++)
            {
                var tile = grid[tz, Tile(xs[x]) - left];
                if (tile == null) continue;
                int i = row + ((xs[x] >> zoom) & (size - 1));
                int color = tile.Bgra[i];
                if (color != 0 && tile.Biomes is { } biomes)
                {
                    int id = biomes[i], alpha = color & unchecked((int)0xff000000);
                    if (highlight != 0 && id != highlight) color = alpha | ((color & 0xfcfcfc) >> 2);
                    else if (view.BiomeBorders && (i % size != 0 && biomes[i - 1] != id || i >= size && biomes[i - size] != id))
                        color = alpha | ((color & 0xfefefe) >> 1);
                }
                pixels[y * view.Width + x] = color;
                visible |= color != 0;
            }
        }
        var bx = (int)Math.Floor(view.X);
        var bz = (int)Math.Floor(view.Z);
        var p = SampleMap(view, bx, bz, top, token);
        string detail = string.Join(" · ", new[]
        {
            IsSave && p.Predicted ? "种子预测" : "", BiomeKey.Short(p.Block), BiomeKey.Short(p.Biome),
            p.Y.HasValue ? $"Y {p.Y}" : ""
        }.Where(s => s.Length > 0));
        if (IsSave) detail = $"{loaded:N0} 个区块" + (skipped > 0 ? $" · 跳过 {skipped:N0} 个损坏区块" : "") +
            (detail.Length == 0 ? "" : " · " + detail);
        return new(pixels, view.Width, view.Height, detail, !visible);
    }

    private static void TintSavedSlime(TileKey key, long seed, WorldTilePixels data)
    {
        int n = data.Size, step = 16 >> key.ZoomLevel;
        for (int z = 0; z < n; z += step)
        for (int x = 0; x < n; x += step)
        {
            if (!IsSlimeChunk(seed, (key.TileX * n + x) / step, (key.TileZ * n + z) / step)) continue;
            for (int dz = 0; dz < step; dz++)
            for (int dx = 0; dx < step; dx++)
            {
                ref int color = ref data.Bgra[(z + dz) * n + x + dx];
                if (color != 0) color = unchecked((int)0xff1d7d27) + ((color & 0xfefefe) >> 1);
            }
        }
    }

    private static int[] Coordinates(double center, int count, double scale)
    {
        int[] result = new int[count];
        for (int i = 0; i < count; i++) result[i] = (int)Math.Floor(center + (i + .5 - count * .5) * scale);
        return result;
    }

    // Java Edition's slime-chunk predicate. The X and Z products wrap as signed 32-bit
    // integers before mixing with the 64-bit world seed. Preserve nextInt(10)'s rejection step.
    internal static bool IsSlimeChunk(long seed, int x, int z)
    {
        unchecked
        {
            long value = seed + x * x * 4987142 + x * 5947611 + (long)(z * z) * 4392871 + z * 389711;
            const long multiplier = 0x5deece66d, mask = (1L << 48) - 1;
            long state = (value ^ 987234911 ^ multiplier) & mask;
            while (true)
            {
                state = (state * multiplier + 11) & mask;
                int bits = (int)(state >> 17);
                if (bits - bits % 10 + 9 >= 0) return bits % 10 == 0;
            }
        }
    }

    private static WorldFrame SlimeMap(long seed, WorldView view, CancellationToken token)
    {
        int[] pixels = new int[view.Width * view.Height];
        var xs = Coordinates(view.X, view.Width, view.Scale);
        var zs = Coordinates(view.Z, view.Height, view.Scale);
        for (int y = 0; y < zs.Length; y++)
        {
            token.ThrowIfCancellationRequested();
            int cz = zs[y] >> 4;
            bool line = y > 0 && (zs[y - 1] >> 4) != cz;
            for (int x = 0; x < xs.Length; x++)
            {
                int cx = xs[x] >> 4;
                int rgb = line || x > 0 && (xs[x - 1] >> 4) != cx ? 0x435769 :
                    IsSlimeChunk(seed, cx, cz) ? 0x81cd75 : (cx + cz) % 2 == 0 ? 0x26394a : 0x293f50;
                pixels[y * xs.Length + x] = unchecked((int)0xff000000) | rgb;
            }
        }
        int chunkX = (int)Math.Floor(view.X / 16), chunkZ = (int)Math.Floor(view.Z / 16);
        return new(pixels, view.Width, view.Height,
            $"区块 {chunkX}, {chunkZ} · " + (IsSlimeChunk(seed, chunkX, chunkZ) ? "史莱姆区块" : "普通区块"));
    }

    private sealed class MapMaterials(ByteLru<string, VoxelMaterial> palette) : IVoxelMaterials
    {
        private FlatVoxelMaterials? missing;
        private readonly HashSet<string> names = [];
        public VoxelMaterial? Resolve(WorldBlock block)
        {
            if (block.Air) return null;
            if (block.Name.Length > 256 || names.Add(block.Name) && names.Count > 4096)
                throw new InvalidDataException("区块材质数量或方块名称长度超过预览上限。");
            if (palette.TryGet(block.Name, out var material)) return material;
            material = (missing ??= new()).Resolve(new(block.Name))!;
            palette.Put(block.Name, material, 2048);
            return material;
        }
    }

    private async Task<WorldFrame> TerrainAsync(WorldView view, int top, CancellationToken token)
    {
        int x = (int)Math.Floor(view.X), z = (int)Math.Floor(view.Z);
        var center = new ChunkKey(view.Dimension, x >> 4, z >> 4);
        double depth = view.Height / Math.Sin(view.Pitch);
        int radius = Math.Clamp((int)Math.Ceiling(Math.Sqrt(view.Width * view.Width + depth * depth) * view.Scale / 32) + 1, 2, 6);
        // Bound a single orbit to 13 × 13 nearby chunks, even at the widest zoom.
        var materials = new MapMaterials(mapPalette);
        int? ground = null;
        int skipped = 0;
        foreach (var key in VoxelChunkWindow.Spiral(center, radius))
        {
            token.ThrowIfCancellationRequested();
            if (columns.Get(key) is not { } slot)
            {
                ChunkColumnData? data;
                if (source is SaveWorldSource save)
                {
                    var result = save.ReadChunk(key, token);
                    if (result.Status == ChunkStatus.TransientCorrupt) skipped++;
                    data = view.SeedOverlay && result.Status == ChunkStatus.Missing
                        ? await composite!.Seed.LoadChunkAsync(key, token).ConfigureAwait(false)
                        : result.Data;
                }
                else data = await ((IVoxelChunkSource)source!).LoadChunkAsync(key, token).ConfigureAwait(false);
                if (data == null) continue;
                if (data.Bytes > 8L << 20) throw new InvalidDataException("区块超过三维预览上限。");
                slot = new(data, materials, token);
                columns.Publish(slot);
            }
            if (!ground.HasValue)
            {
                int surface = slot.ColumnMaxY[(z & 15) * 16 + (x & 15)];
                if (surface != short.MinValue) ground = Math.Min(surface, top);
            }
        }
        var volume = columns.Snapshot(center, radius, Height(view.Dimension));
        string detail = $"{volume.Loaded} 个区块" + (skipped > 0 ? $" · 已跳过 {skipped} 个损坏区块" : "") +
            (source is SeedWorldSource && volume.Exact > 0 ? $" · 其中 {volume.Exact} 个为本机生成" : "") +
            (view.SeedOverlay && volume.Exact < volume.Loaded ? $" · 其中 {volume.Loaded - volume.Exact} 个为预测" : "");
        double target = ground ?? Math.Min(top, 64);
        // Look rotates around the eye. Don't change the eye height as the ray moves across hills.
        if (view.FreeFlight && lastTrace is { View.FreeFlight: true } previous &&
            previous.View.Dimension == view.Dimension && previous.View.Slice == view.Slice &&
            Math.Abs(previous.View.X - view.X) < 128 && Math.Abs(previous.View.Z - view.Z) < 128)
            target = previous.Ground;
        return Trace(volume, view, volume.OriginX, volume.OriginZ, target, top, detail, token);
    }

    private static readonly double ProjectionSlope = Math.Tan(35 * Math.PI / 360);

    private static FrameView Orbit(IVoxelVolume volume, WorldView view, int originX, int originZ, double ground, int top)
    {
        var (sin, cos) = MathF.SinCos((float)(view.ThreeD ? Math.IEEERemainder(view.Yaw, 360) * Math.PI / 180 : 0));
        var (sp, cp) = MathF.SinCos((float)(view.IsPerspective ? view.PitchDegrees * Math.PI / 180 : view.Pitch));
        var forward = view.ThreeD ? new Vector3(sin * cp, -sp, -cos * cp) : -Vector3.UnitY;
        var right = new Vector3(cos, 0, sin);
        var up = Vector3.Cross(right, forward);
        var center = new Vector3((float)(view.X - originX), (float)ground, (float)(view.Z - originZ));
        if (view.IsPerspective)
        {
            double distance = Math.Max(1, view.Width * view.Scale / (2 * ProjectionSlope));
            var position = center - forward * (float)distance + up * (float)view.ProjectionLift;
            return new(position, forward, right * (float)ProjectionSlope, up * (float)(ProjectionSlope * view.Height / view.Width),
                view.Width, view.Height, top, (float)Math.Clamp(view.ProjectionRadius * .005, .05, 1));
        }
        var eye = center - forward * (float)Math.Max(512, (volume.Bounds.MaxY - ground + 8) / sp);
        return new FrameView(eye, forward, right * (float)(view.Width * view.Scale / 2),
            up * (float)(view.Height * view.Scale / 2), view.Width, view.Height, top, .01f, true);
    }

    private WorldFrame Trace(IVoxelVolume volume, WorldView view, int originX, int originZ, double ground,
        int top, string detail, CancellationToken token)
    {
        var frame = view.FreeFlight
            ? view.FlightCamera().Frame(originX, originZ, ground, top, view.Width, view.Height, 1)
            : Orbit(volume, view, originX, originZ, ground, top);
        var quality = new VoxelQuality(view.SmoothLighting, view.DirectionalShadows);
        var pixels = RenderVoxels(volume, frame, quality, token);
        token.ThrowIfCancellationRequested();
        lastTrace = new(view, volume, frame, originX, originZ, ground);
        var hit = VoxelRayRenderer.Pick(volume, frame, .5f, .5f);
        if (hit.HasValue) detail = (detail.Length > 0 ? detail + " · " : "") +
            $"{BiomeKey.Short(hit.Value.Material.State.Name)} · Y {hit.Value.Y}";
        return new(pixels.Pixels, pixels.Width, pixels.Height, detail, !pixels.Pixels.Any(color => color != 0))
        {
            Renderer = accelerator?.Name ?? "CPU", FallbackReason = fallbackReason
        };
    }
}
