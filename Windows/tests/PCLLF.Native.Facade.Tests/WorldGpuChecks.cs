// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.Buffers.Binary;
using fNbt;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;
using PCLLF.WorldPreview.Wpf.Gpu;
using SchematicKit;

namespace PCLLF.Native.Facade.Tests;

internal static class WorldGpuChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var white = VoxelTexture.Solid(0xc0b0a0);
            var material = new VoxelMaterial(new("minecraft:stone"), white);
            var water = new VoxelMaterial(new("minecraft:water"), VoxelTexture.Solid(0x498ab2));
            CheckAdjacentFaces(material);
            CheckLighting(environment);
            var entries = new List<BoundedVoxelVolume.BlockEntry>(1_000_000);
            for (int x = 0; x < 100; x++) for (int z = 0; z < 100; z++) for (int y = 0; y < 100; y++)
                entries.Add(BoundedVoxelVolume.BlockEntry.From(x, y, z, entries.Count, y >= 94 && z < 45 && x < 40 ? 2 : 1));
            var scene = new BoundedVoxelVolume(100, 100, 100, entries, [null, material, water], default);
            Benchmark("million", scene, new(50, 50, 50), 84);
            if (Environment.GetEnvironmentVariable("PCLLF_MAP_BENCHMARK") is { } folder)
            {
                using var source = new SaveWorldSource(folder);
                var chunks = new VoxelChunkWindow();
                var center = new ChunkKey(0, -88, -79);
                using var materials = new VoxelMaterialLibrary(Environment.GetEnvironmentVariable("PCLLF_MAP_CLIENT"), null, default);
                foreach (var key in VoxelChunkWindow.Spiral(center, 7))
                {
                    var data = source.ReadChunk(key, default).Data;
                    if (data != null) chunks.Publish(new(data, materials, default));
                }
                var volume = chunks.Snapshot(center, 7, WorldHeight.For(0));
                Benchmark("terrain", volume, new(8, 67, 8), 68);
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }
    static void CheckLighting(FixtureEnvironment environment)
    {
        var root = System.IO.Path.Combine(environment.Data, "lighting");
        var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "region")).FullName;
        var sky = new byte[2048];
        var block = new byte[2048];
        for (int i = 0; i < 4096; i++) {
            int x = i & 15, shift = (i & 1) * 4;
            sky[i >> 1] |= (byte)(Math.Max(0, 15 - x * 2) << shift);
            block[i >> 1] |= (byte)(Math.Max(0, x * 2 - 15) << shift);
        }
        NbtCompound Section(sbyte y, string name) => new() {
            new NbtByte("Y", (byte)y), new NbtCompound("block_states") {
                new NbtList("palette", NbtTagType.Compound) { new NbtCompound { new NbtString("Name", name) } }
            }
        };
        var air = Section(0, "minecraft:air");
        air.Add(new NbtByteArray("SkyLight", sky));
        air.Add(new NbtByteArray("BlockLight", block));
        var nbt = new NbtFile(new NbtCompound("") { new NbtInt("DataVersion", 3105),
            new NbtList("sections", NbtTagType.Compound) { Section(-1, "minecraft:stone"), air } });
        byte[] chunk = nbt.SaveToBuffer(NbtCompression.GZip);
        var region = new byte[12288];
        region[2] = 2; region[3] = 1;
        BinaryPrimitives.WriteInt32BigEndian(region.AsSpan(8192), chunk.Length + 1);
        region[8196] = 1;
        chunk.CopyTo(region, 8197);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, "r.0.0.mca"), region);
        var key = new ChunkKey(0, 0, 0);
        using var source = new SaveWorldSource(root);
        var window = new VoxelChunkWindow();
        window.Publish(new ChunkSlot(source.ReadChunk(key, default).Data!, new FlatVoxelMaterials(), default));
        var volume = window.Snapshot(key, 1, WorldHeight.For(0));
        using var gpu = new D3D11VoxelRenderer();
        VoxelFrame Compare(IVoxelVolume scene, FrameView view)
        {
            var expected = VoxelRayRenderer.Shared.Render(scene, view, 1, VoxelQuality.Full, null, default);
            var actual = gpu.Render(scene, view, 1, VoxelQuality.Full, null, default);
            Native.Check(gpu.Enabled, "GPU light fixture fell back to CPU: " + gpu.LastFailure);
            for (int i = 0; i < expected.Pixels.Length; i++)
                foreach (var shift in new[] { 0, 8, 16, 24 })
                    Native.Check(Math.Abs(((expected.Pixels[i] >> shift) & 255) - ((actual.Pixels[i] >> shift) & 255)) <= 2,
                        $"Lighting mismatch at {i}: {expected.Pixels[i]:X8} vs {actual.Pixels[i]:X8}");
            return actual;
        }
        var lit = Compare(volume, new FrameView(new(8, 4, 8), -Vector3.UnitY, Vector3.UnitX * 7, Vector3.UnitZ, 224, 32, 319, .01f, true));
        Native.Check((lit.Pixels[0] & 255) > (lit.Pixels[112] & 255) + 35 && (lit.Pixels[223] & 255) > (lit.Pixels[112] & 255) + 35,
            "Sky light or block light missing.");
        Console.WriteLine("PASS smooth lighting: sky and block light from Anvil, CPU/GPU parity.");
        if (Environment.GetEnvironmentVariable("PCLLF_MAP_CLIENT") is not { Length: > 0 } path) return;
        using var library = new VoxelMaterialLibrary(path, null, default);
        var grass = library.Resolve(new("minecraft:grass_block", "snowy=false"))!;
        var snow = library.Resolve(new("minecraft:grass_block", "snowy=true"))!;
        Native.Check(grass.SideOverlay != null && grass.Opaque && snow.SideOverlay == null, "grass/snow layer selection");
        var patch = new BoundedVoxelVolume(8, 8, 8, [BoundedVoxelVolume.BlockEntry.From(3, 0, 3, 0, 1)], [null, grass], default);
        var face = Compare(patch, new FrameView(new(3.5f, .5f, 1), Vector3.UnitZ, Vector3.UnitX * .5f, Vector3.UnitY * .5f,
            64, 64, 15, .01f, true));
        bool Green(int rgb) => ((rgb >> 8) & 255) > ((rgb >> 16) & 255);
        Native.Check(face.Pixels.Take(512).Any(Green) && !face.Pixels.TakeLast(1024).Any(Green), "grass side lost its dirt texture");
        Console.WriteLine("PASS client assets: grass fringe, dirt and snowy grass.");
    }

    static void CheckAdjacentFaces(VoxelMaterial material)
    {
        using var gpu = new D3D11VoxelRenderer();
        var row = Enumerable.Range(5, 6).Select(x => BoundedVoxelVolume.BlockEntry.From(x, 4, 7, x, 1)).ToList();
        var wall = new BoundedVoxelVolume(16, 16, 16, row, [null, material], default);
        // The view covers only the coplanar sides and straddles an 8-block brick boundary.
        foreach (var forward in new[] { Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitY })
        {
            var view = new FrameView(new Vector3(8, 4.5f, 7.5f) - forward * 5, forward, Vector3.UnitX * 3,
                Vector3.Cross(Vector3.UnitX, forward) * .5f, 384, 64, 15, .01f, true);
            var frame = gpu.Render(wall, view, 1, VoxelQuality.Full, null, default);
            var reference = VoxelRayRenderer.Shared.Render(wall, view, 1, VoxelQuality.Full, null, default);
            if (!gpu.Enabled || frame.Pixels[0] == 0 || frame.Pixels.Any(pixel => pixel != frame.Pixels[0]) ||
                Math.Abs((frame.Pixels[0] & 255) - (reference.Pixels[0] & 255)) > 1)
                throw new InvalidOperationException($"GPU adjacent face seam {forward}: {gpu.LastFailure}");
        }
        Console.WriteLine("PASS GPU adjacent block faces: uniform lighting across brick boundaries.");
    }

    static void Benchmark(string name, IVoxelVolume volume, Vector3 center, float radius)
    {
        using var gpu = new D3D11VoxelRenderer();
        static void Check(bool ok, string text) { if (!ok) throw new InvalidOperationException(text); }
        FrameView Camera(float yaw)
        {
            var d = Vector3.Normalize(new Vector3(MathF.Sin(yaw), -1.4f, -MathF.Cos(yaw)));
            var u = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
            return new(center - d * 430, d, u * radius, Vector3.Cross(u, d) * radius * .625f, 960, 600, 319, .01f, true);
        }
        var camera = Camera(.35f);
        var cpu = VoxelRayRenderer.Shared.Render(volume, camera, 1, VoxelQuality.Full, null, default);
        var device = gpu.Render(volume, camera, 1, VoxelQuality.Full, null, default);
        Check(gpu.Enabled, "Hardware unavailable: " + gpu.LastFailure);
        int covered = 0, different = 0;
        for (int i = 0; i < device.Pixels.Length; i++)
        {
            uint a = (uint)device.Pixels[i], b = (uint)cpu.Pixels[i];
            if (a != 0) covered++;
            if (Math.Abs((a >> 24) - (long)(b >> 24)) > 32 || Math.Abs((a & 255) - (long)(b & 255)) > 24 ||
               Math.Abs(((a >> 8) & 255) - (long)((b >> 8) & 255)) > 24 || Math.Abs(((a >> 16) & 255) - (long)((b >> 16) & 255)) > 24) different++;
        }
        if (Environment.GetEnvironmentVariable("PCLLF_GPU_CAPTURE") is string root)
        {
            void Save(VoxelFrame frame, string file)
            {
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32, null, frame.Pixels, frame.Width * 4);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = System.IO.File.Create(System.IO.Path.Combine(root, file + ".png")); png.Save(output);
            }
            Save(cpu, name + "-cpu"); Save(device, name + "-gpu");
        }
        Console.WriteLine($"GPU {name}: {covered} pixels, {different} deviate by >24/255 from CPU, WPF tier {RenderCapability.Tier >> 16}");
        Check(covered > 20000 && different < device.Pixels.Length / 35, "GPU parity");
        using var host = new HwndSource(new HwndSourceParameters("D3D interoperability", 960, 600)
        {
            WindowStyle = unchecked((int)0x80000000),
            PositionX = -30000,
            PositionY = -30000
        });
        var image = new Image { Stretch = Stretch.Fill };
        host.RootVisual = image;
        var sw = Stopwatch.StartNew();
        const int frames = 90;
        async Task Draw()
        {
            for (int i = 0; i < frames; i++)
            {
                var frame = await gpu.PresentAsync(volume, Camera(i * .01f), VoxelQuality.Full, null, default);
                Check(frame is D3DImage, "D3DImage presentation failed " + gpu.LastFailure);
                image.Source = frame;
                if (i == 0) sw.Restart();
            }
            // Include completion of all queued draw calls, not just CPU submissions.
            gpu.Render(volume, camera, 1, VoxelQuality.Full, null, default);
            sw.Stop();
        }
        var render = Draw();
        var pump = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        timeout.Tick += (_, _) => pump.Continue = false;
        timeout.Start();
        render.GetAwaiter().OnCompleted(() => pump.Continue = false);
        Dispatcher.PushFrame(pump);
        timeout.Stop();
        Check(render.IsCompleted, "GPU test timed out");
        render.GetAwaiter().GetResult();
        Check(gpu.Presenting, "lost graphics device");
        host.RootVisual = null;
        Console.WriteLine($"D3D11 {name}: {frames / sw.Elapsed.TotalSeconds:F1} off-screen frames/s at 960x600 with lighting + surface copy");
    }
}
