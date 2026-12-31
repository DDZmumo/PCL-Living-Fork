// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorldPreviewSession
{
    private readonly ByteLru<TileKey, WorldTilePixels> tiles = new(16L << 20);
    private readonly VoxelChunkWindow columns = new(24L << 20);

    public async Task<WorldFrame> RenderAsync(WorldView view, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (view.Width is < 1 or > 960 || view.Height is < 1 or > 600 || !Enum.IsDefined(view.Dimension) ||
            !double.IsFinite(view.Scale) || !double.IsFinite(view.Yaw) ||
            !(Math.Abs(view.X) <= WorldView.Limit && Math.Abs(view.Z) <= WorldView.Limit) ||
            view.Scale != ClampScale(view.Scale, view.ThreeD) || (IsSlime && view.ThreeD) ||
            ((IsSchematic || IsSlime) && view.Dimension != WorldDimension.Overworld))
            throw new ArgumentOutOfRangeException(nameof(view));
        var range = Height(view.Dimension);
        int top = view.Slice ?? range.Surface;
        if (top < range.Min || top > range.Max) throw new ArgumentOutOfRangeException(nameof(view.Slice));
        if (slimeSeed.HasValue) return SlimeMap(slimeSeed.Value, view, token);
        if (model != null) return Trace(model, view, 0, 0, (top + 1) * .5, top, "", token);
        if (view.ThreeD) return await TerrainAsync(view, top, token).ConfigureAwait(false);
        try { return await MapAsync(view, top, token).ConfigureAwait(false); }
        finally { TrimScratch(16); }
    }

    private async Task<WorldFrame> MapAsync(WorldView view, int top, CancellationToken token)
    {
        int zoom = Math.Clamp((int)Math.Floor(Math.Log2(view.Scale)), 0, 6);
        int size = source!.TilePixelSize, side = size << zoom;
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
                if (!tiles.TryGet(key, out var data))
                {
                    var rendered = await source.RenderTileAsync(key, new(Shade: true), ct).ConfigureAwait(false);
                    if (rendered == null) return;
                    data = rendered;
                    if (data.SkippedChunks == 0) tiles.Put(key, data, data.Bytes);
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
                var color = tile.Bgra[row + ((xs[x] >> zoom) & (size - 1))];
                pixels[y * view.Width + x] = color;
                visible |= color != 0;
            }
        }
        var bx = (int)Math.Floor(view.X);
        var bz = (int)Math.Floor(view.Z);
        var point = source is SaveWorldSource saved ? saved.Query(new(view.Dimension, bx, top, bz), token).Probe :
            source.ProbePoint(view.Dimension, bx, bz, top);
        string detail = point is { } p ? string.Join(" · ", new[]
        {
            BiomeKey.Short(p.Block), BiomeKey.Short(p.Biome), p.Height.HasValue ? $"Y {p.Height}" : ""
        }.Where(s => s.Length > 0)) : "";
        if (IsSave) detail = $"{loaded:N0} 个区块" + (skipped > 0 ? $" · 跳过 {skipped:N0} 个损坏区块" : "") +
            (detail.Length == 0 ? "" : " · " + detail);
        return new(pixels, view.Width, view.Height, detail, !visible);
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

    private sealed class MapMaterials : IVoxelMaterials
    {
        private readonly FlatVoxelMaterials flat = new();
        private readonly HashSet<string> names = [];
        public VoxelMaterial? Resolve(WorldBlock block)
        {
            if (block.Air) return null;
            if (block.Name.Length > 256 || names.Add(block.Name) && names.Count > 4096)
                throw new InvalidDataException("区块材质数量或方块名称长度超过预览上限。");
            return flat.Resolve(new(block.Name));
        }
    }

    private async Task<WorldFrame> TerrainAsync(WorldView view, int top, CancellationToken token)
    {
        int x = (int)Math.Floor(view.X), z = (int)Math.Floor(view.Z);
        var center = new ChunkKey(view.Dimension, x >> 4, z >> 4);
        int radius = Math.Clamp((int)Math.Ceiling(Math.Max(view.Width, view.Height * 1.5) * view.Scale / 32) + 1, 2, 6);
        // Bound a single orbit to 13 × 13 nearby chunks, even at the widest zoom.
        var materials = new MapMaterials();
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
                    data = result.Data;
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
        string detail = $"{volume.Loaded} 个区块" + (skipped > 0 ? $" · 已跳过 {skipped} 个损坏区块" : "");
        return Trace(volume, view, volume.OriginX, volume.OriginZ, ground ?? Math.Min(top, 64), top, detail, token);
    }

    private static WorldFrame Trace(IVoxelVolume volume, WorldView view, int originX, int originZ, double ground,
        int top, string detail, CancellationToken token)
    {
        var (sin, cos) = MathF.SinCos((float)(view.ThreeD ? view.Yaw * Math.PI / 180 : 0));
        var (sp, cp) = MathF.SinCos((float)view.Pitch);
        var forward = view.ThreeD ? new Vector3(sin * cp, -sp, -cos * cp) : -Vector3.UnitY;
        var right = new Vector3(cos, 0, sin);
        var up = Vector3.Cross(right, forward);
        var center = new Vector3((float)(view.X - originX), (float)ground, (float)(view.Z - originZ));
        var eye = center - forward * (float)Math.Max(512, (volume.Bounds.MaxY - ground + 8) / sp);
        var frame = new FrameView(eye, forward, right * (float)(view.Width * view.Scale / 2),
            up * (float)(view.Height * view.Scale / 2), view.Width, view.Height, top, .01f, true);
        var pixels = VoxelRayRenderer.Shared.Render(volume, frame, 1, new(true, false), null, token);
        var hit = VoxelRayRenderer.Pick(volume, frame, .5f, .5f);
        if (hit.HasValue) detail = (detail.Length > 0 ? detail + " · " : "") +
            $"{BiomeKey.Short(hit.Value.Material.State.Name)} · Y {hit.Value.Y}";
        return new(pixels.Pixels, pixels.Width, pixels.Height, detail, !pixels.Pixels.Any(color => color != 0));
    }
}
