// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using Newtonsoft.Json.Linq;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;
using SchematicKit;

namespace PCLLF.Mac;

internal static partial class Program {
    // BGRA32 is little-endian on Apple Silicon. Copy to the JSON serializer's base64 byte representation.
    static byte[] Bgra(int[] buffer) {
        byte[] bytes = new byte[checked(buffer.Length * sizeof(int))];
        Buffer.BlockCopy(buffer, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    static async Task<object> Map(JObject request) {
        using var map = new MapWorkspace();
        return await map.Draw(request);
    }

    // One private, sequential, newline-delimited pipe per visible map. Panning
    // keeps the native generators, world tiles and chunk window warm.
    static async Task<int> MapSession() {
        using var map = new MapWorkspace();
        while (Console.ReadLine() is { } line) {
            try {
                if (line.Length > 262144) throw new InvalidDataException("地图参数过长。");
                Print(new { ok = true, value = await map.Draw(JObject.Parse(line)) });
            } catch (Exception e) {
                string message = e is OperationCanceledException ? "地图计算超时，请缩小范围后重试。" : e.Message;
                Print(new { ok = false, error = message.Length > 500 ? "无法生成地图。" : message });
            }
        }
        return 0;
    }

    readonly record struct MapSource(string? Folder, string? Cache, long Seed, string Version);
    readonly record struct MapBitmap(int[] Pixels, int Size, double CenterX, double CenterZ, double PixelScale,
        int Loaded, int Skipped, int Exact = 0);

    sealed class MapWorkspace : IDisposable {
        MapSource? active;
        IWorldTileSource? source;
        WorldFeaturePin? spawn;
        readonly ByteLru<(TileKey, TileRenderOptions), WorldTilePixels> tiles = new(32L << 20);
        // Match the upstream WorldChunkStream inner ring, including the
        // smaller radius for machines with less than 16 GiB of memory.
        static readonly int InnerRadius = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= (16L << 30) ? 10 : 7;
        readonly VoxelChunkWindow chunks = new(InnerRadius == 10 ? VoxelChunkWindow.DefaultBudget : (96L << 20));
        FlatVoxelMaterials materials = new();

        public void Dispose() {
            source?.Dispose();
            source = null;
            active = null;
            spawn = null;
            tiles.Clear();
            chunks.Clear();
        }

        IWorldTileSource Open(MapSource key, bool refresh) {
            if (active == key && source != null && !refresh) return source;
            Dispose();
            materials = new();
            if (key.Folder is string folder) {
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("找不到该存档。");
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder)));
                source = new SaveWorldSource(folder, cacheFolder: Path.Combine(key.Cache!, hash));
            } else source = new SeedWorldSource(key.Seed, key.Version);
            active = key;
            return source;
        }

        static double Number(JObject request, string name, double fallback = 0) {
            double v = request.Value<double?>(name) ?? fallback;
            return double.IsFinite(v) ? v : throw new InvalidDataException("地图坐标或缩放比例无效。");
        }

        public async Task<object> Draw(JObject request) {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(28));
            var ct = timeout.Token;
            var version = request.Value<string>("version") ?? "1.21.4";
            if (!SeedWorldSource.Versions.Contains(version)) version = SeedWorldSource.ResolveVersion(version);
            bool local = !string.IsNullOrWhiteSpace(request.Value<string>("folder"));
            var key = local ? new MapSource(Absolute(request, "folder"), Absolute(request, "cache"), 0, version) :
                new MapSource(null, null, SeedWorldSource.ParseSeed(request.Value<string>("seed") ?? "0"), version);
            var world = Open(key, request.Value<bool>("refresh"));
            var seed = world as SeedWorldSource;
            var dim = (WorldDimension)Math.Clamp(request.Value<int>("dimension"), -1, 1);
            var bounds = (world as SaveWorldSource)?.Height(dim) ?? WorldHeight.For(dim, seed?.LegacyHeight ?? false);
            int slice = Math.Clamp(request.Value<int?>("slice") ?? bounds.Surface, bounds.Min, bounds.Max);
            int size = Math.Clamp(request.Value<int?>("size") ?? 384, 128, 640);
            bool legacyRequest = request["scale"] == null;
            int zoom = Math.Clamp(request.Value<int>("zoom"), 0, 6);
            double scale = Number(request, "scale", 1 << zoom);
            var camera = new HybridMapCamera();
            // Preserve the upstream hysteresis when consecutive frames span
            // the 0.45 ... 0.65 transition band.
            if (request.Value<bool>("threeD")) camera.Move(0, 0, HybridMapCamera.Enter3D);
            camera.Move(Number(request, "x"), Number(request, "z"), scale);
            camera.Turn(Number(request, "yaw") % 360);
            int x = (int)Math.Floor(camera.X), z = (int)Math.Floor(camera.Z);
            WorldFeaturePin? pin = null;
            if (seed != null) {
                if (request.Value<bool>("toSpawn") || legacyRequest) spawn ??= seed.Spawn();
                if (request.Value<int>("structure") is int type && type > 0 && type < SeedWorldSource.Structures.Length)
                    pin = await seed.FindStructureAsync(dim, x, z, type, ct);
                else if (request.Value<string>("biome") is string biome && biome.Length > 0)
                    pin = await seed.FindBiomeAsync(dim, x, z, slice, biome, ct);
                else if (request.Value<bool>("toSpawn")) pin = spawn;
                if (pin is { } p) camera.Move(p.X, p.Z, camera.BlocksPerPixel);
            }
            var options = new TileRenderOptions(request.Value<bool?>("shade") ?? true, request.Value<bool>("slime"));
            zoom = (int)Math.Clamp(Math.Floor(Math.Log2(camera.BlocksPerPixel)), 0, 6);
            var frame = camera.Is3D
                ? await Volume((IVoxelChunkSource)world, camera, dim, bounds, slice, size, request.Value<bool>("motion"), options.Shade, ct)
                : await Plan(world, camera, dim, slice, zoom, size, options, legacyRequest, ct);
            return new {
                width = frame.Size, height = frame.Size, pixels = Bgra(frame.Pixels),
                x = camera.X, z = camera.Z, scale = camera.BlocksPerPixel, threeD = camera.Is3D, yaw = camera.Yaw,
                pitch = camera.Pitch, steps = camera.StepsTo3D, frame.CenterX, frame.CenterZ, frame.PixelScale,
                zoom, version, frame.Loaded, frame.Skipped, frame.Exact, spawn, pin,
                experimental = seed?.Experimental ?? false, versions = SeedWorldSource.Versions,
                structures = SeedWorldSource.Structures, biomes = seed?.BiomeNames(ct)
            };
        }

        // Sample original-resolution LF tiles at the appropriate level. The
        // view applies the fractional scale with the exact world-space origin.
        async Task<MapBitmap> Plan(IWorldTileSource world, HybridMapCamera camera, WorldDimension dim, int slice,
                int zoom, int size, TileRenderOptions options, bool legacy, CancellationToken ct) {
            int step = 1 << zoom;
            int side = legacy ? size : 2 * (int)Math.Ceiling(size * .5 * camera.BlocksPerPixel / step) + 48;
            int ox = (int)Math.Floor(camera.X / step) - side / 2, oz = (int)Math.Floor(camera.Z / step) - side / 2;
            var pixels = new int[side * side];
            var keys = new List<TileKey>();
            for (int tz = oz >> 7; tz <= (oz + side - 1) >> 7; ++tz)
            for (int tx = ox >> 7; tx <= (ox + side - 1) >> 7; ++tx)
                keys.Add(new(dim, zoom, tx, tz, slice));
            int loaded = 0, skipped = 0;
            var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = world is SaveWorldSource ? 2 : 4 };
            await Parallel.ForEachAsync(keys, parallel, async (key, token) => {
                if (!tiles.TryGet((key, options), out var tile)) {
                    var fresh = await world.RenderTileAsync(key, options, token);
                    if (fresh == null) return;
                    tile = fresh;
                    if (tile.SkippedChunks == 0) tiles.Put((key, options), tile, tile.Bytes);
                }
                Interlocked.Add(ref loaded, tile.LoadedChunks);
                Interlocked.Add(ref skipped, tile.SkippedChunks);
                int dx = key.TileX * 128 - ox, dz = key.TileZ * 128 - oz;
                int first = Math.Max(0, -dx), last = Math.Min(128, side - dx);
                for (int row = Math.Max(0, -dz); row < Math.Min(128, side - dz); ++row)
                    Array.Copy(tile.Bgra, row * 128 + first, pixels, (row + dz) * side + dx + first, last - first);
            });
            return new(pixels, side, (ox + side * .5) * step, (oz + side * .5) * step, step, loaded, skipped);
        }

        async Task<MapBitmap> Volume(IVoxelChunkSource world, HybridMapCamera camera, WorldDimension dim,
                WorldHeight bounds, int slice, int size, bool motion, bool shade, CancellationToken ct) {
            int x = (int)Math.Floor(camera.X), z = (int)Math.Floor(camera.Z);
            var center = new ChunkKey(dim, x >> 4, z >> 4);
            double diagonal = Math.Sqrt(2) * size * camera.BlocksPerPixel * .5;
            int radius = Math.Clamp((int)Math.Ceiling((diagonal / Math.Max(.4, Math.Sin(camera.Pitch * Math.PI / 180)) + 40) / 16), 1, 30);
            var keys = VoxelChunkWindow.Spiral(center, radius).Where(k =>
                k.ChunkX is >= -1875000 and < 1875000 && k.ChunkZ is >= -1875000 and < 1875000);
            var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 };
            await Parallel.ForEachAsync(keys, parallel, async (key, token) => {
                int range = Math.Max(Math.Abs(key.ChunkX - center.ChunkX), Math.Abs(key.ChunkZ - center.ChunkZ));
                int? band = range > InnerRadius ? slice : null;
                // A cached distant surface is insufficient after panning it
                // into the inner ring, even if the slice height is unchanged.
                if (chunks.Get(key) is { } slot && (slot.SurfaceSlice == null || slot.SurfaceSlice == band)) return;
                var data = await world.LoadChunkAsync(key, token);
                if (data != null) chunks.Publish(new ChunkSlot(data, materials, token, band));
            });
            var volume = chunks.Snapshot(center, radius, bounds, slice);
            var origin = volume.Column(x - volume.OriginX, z - volume.OriginZ);
            int top = origin?.ColumnMaxY[(z & 15) * 16 + (x & 15)] ?? short.MinValue;
            double floor = Math.Min(slice + 1, top == short.MinValue ? 64 : top + 1);
            int pixels = motion ? Math.Min(224, size) : Math.Min(752, size * 2);
            var view = camera.Frame(volume.OriginX, volume.OriginZ, floor, slice, size, size, (double)pixels / size);
            var quality = motion || !shade ? VoxelQuality.Motion : VoxelQuality.Full;
            var frame = VoxelRayRenderer.Shared.Render(volume, view, 1, quality, null, ct);
            return new(frame.Pixels, frame.Width, camera.X, camera.Z, size * camera.BlocksPerPixel / frame.Width,
                       volume.Loaded, 0, volume.Exact);
        }
    }

    static object Schematic(JObject request) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var ct = timeout.Token;
        var path = Absolute(request, "path");
        var format = SchematicFormats.GetFormat(path);
        if (format == SchematicFormat.Unknown) throw new InvalidDataException("未知的投影格式。");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 128L*1024*1024) throw new InvalidDataException("文件不存在或超过预览大小限制。");
        var root = SchematicNbt.Read(path, format, ct);
        var metadata = SchematicMetadata.Read(root, format);
        var data = SchematicParser.Read(root, format, ct, metadata.TotalBlocks);
        if (!data.TryGetBounds(out int x0, out int y0, out int z0, out int x1, out int y1, out int z1))
            throw new InvalidDataException("这个投影中没有可预览的方块。");
        int w = checked(x1-x0+1), h = checked(y1-y0+1), l = checked(z1-z0+1);
        if (Math.Max(w,Math.Max(h,l)) > 65535) throw new InvalidDataException("这个投影超出了预览范围。");
        List<BoundedVoxelVolume.BlockEntry> entries = new(data.Blocks.Count);
        Dictionary<WorldBlock,int> palette = [];
        List<VoxelMaterial?> materials = [null];
        foreach (var block in data.Blocks) {
            ct.ThrowIfCancellationRequested();
            var state = new WorldBlock(block.Name,block.Properties);
            if (!palette.TryGetValue(state, out int id)) {
                id = materials.Count;
                materials.Add(new VoxelMaterial(state, VoxelTexture.Solid(SaveWorldSource.Color(state,0))));
                palette[state] = id;
            }
            entries.Add(BoundedVoxelVolume.BlockEntry.From(block.X-x0,block.Y-y0,block.Z-z0,entries.Count,id));
        }
        var volume = new BoundedVoxelVolume(w,h,l,entries,materials.ToArray(),ct);
        var yaw = (request.Value<float?>("yaw") ?? 45f) * MathF.PI/180;
        var pitch = Math.Clamp(request.Value<float?>("pitch") ?? 32f,-89,89) * MathF.PI/180;
        float scale = Math.Clamp(request.Value<float?>("scale") ?? 1f,.25f,8f);
        var direction = Vector3.Normalize(new Vector3(MathF.Cos(yaw)*MathF.Cos(pitch),-MathF.Sin(pitch),MathF.Sin(yaw)*MathF.Cos(pitch)));
        var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
        var up = Vector3.Cross(right, direction);
        var center = new Vector3(w,h,l)*.5f;
        float d = center.Length()*2;
        var view = new FrameView(center-direction*(d+2),direction,right*d*.65f/scale,up*d*.52f/scale,640,512,h-1,.01f,true);
        var frame = VoxelRayRenderer.Shared.Render(volume,view,1,VoxelQuality.Full,null,ct);
        return new { width = frame.Width, height = frame.Height, pixels = Bgra(frame.Pixels),
            description = metadata.BuildDetailText(path,file.Length), blocks = entries.Count, w,h,l };
    }
}
