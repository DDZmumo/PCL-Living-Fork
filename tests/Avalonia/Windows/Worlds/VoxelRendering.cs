// SPDX-License-Identifier: MPL-2.0
using fNbt;
using PCLLF.Desktop.Backend;
using PCLLF.Host.Windows;
using PCLLF.Modern;
using PCLLF.WorldPreview.Core;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static int SampleWarp(string profile, string expected)
    {
        using var stream = typeof(WindowsVoxelRenderer).Assembly.GetManifestResourceStream("world_d3d11.dll");
        Check(stream != null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)) == expected,
            "fixture must load the private WARP build");
        var game = new Instance(Path.Combine(profile, "game"), "1.21.1", "1.21.1", null) { Isolated = true };
        PreparePreviewFiles(game);
        MainWindow.CreateVoxelRenderer = WindowsVoxelRenderer.Create;
        Console.WriteLine("Driver D3D11 WARP (software rasterizer, no physical GPU)");
        Check(CheckVoxelRendering(game).GetAwaiter().GetResult(), "D3D11 WARP unavailable");
        return 0;
    }

    // The same fixtures and cameras go through independent CPU and desktop
    // sessions. A matching fallback frame must never count as hardware proof.
    private static Task<bool> CheckVoxelRendering(Instance game) => Task.Run(async () =>
    {
        var create = MainWindow.CreateVoxelRenderer ?? throw new InvalidOperationException("Missing Windows voxel factory");
        bool forced = Environment.GetEnvironmentVariable("PCLLF_MAP_FORCE_CPU") == "1" ||
            Environment.GetCommandLineArgs().Contains("--software", StringComparer.OrdinalIgnoreCase);
        bool required = Environment.GetEnvironmentVariable("PCLLF_REQUIRE_VOXEL_GPU") == "1" ||
            Environment.GetCommandLineArgs().Contains("--sample-warp");
        bool? hardware = null;

        async Task Compare(string kind, Func<WorldPreviewSession> open)
        {
            using var cpu = open();
            using var desktop = open();
            WindowsVoxelRenderer? device = null;
            int created = 0;
            desktop.ConfigureVoxelRenderer(() =>
            {
                Check(device == null || device.IsDisposed, "previous D3D11 device must be released before replacement");
                created++;
                return device = (WindowsVoxelRenderer)create();
            });
            var plan = desktop.Initial(192, 128);
            var orbit = desktop.IsSchematic ? plan : plan with { ThreeD = true, Scale = .12, Yaw = 24 };
            int frames = 0, mismatches = 0, total = 0;
            async Task Render(WorldView camera)
            {
                var reference = await cpu.RenderAsync(camera, default);
                var actual = await desktop.RenderAsync(camera, default);
                Check(actual.Width == camera.Width && actual.Height == camera.Height && !actual.Empty &&
                    actual.Detail == reference.Detail && actual.Empty == reference.Empty, $"{kind} frame, size or statistics");
                Check(desktop.Probe(camera, .5, .5, default) == cpu.Probe(camera, .5, .5, default), $"{kind} picking");
                if (!camera.ThreeD && !desktop.IsSchematic)
                {
                    Check(actual.Renderer == "CPU" && actual.FallbackReason == null && (device == null || device.IsDisposed)
                        && actual.Pixels.SequenceEqual(reference.Pixels), $"{kind} 2D map does not own a GPU device");
                    return;
                }
                bool gpu = actual.Renderer == "D3D11";
                if (hardware == null)
                {
                    hardware = gpu;
                    Console.WriteLine($"Voxel backend {actual.Renderer} {actual.FallbackReason}");
                }
                Check(gpu == hardware && (!required || gpu) && (!forced || !gpu),
                    $"{kind} unexpected backend {actual.Renderer}: {actual.FallbackReason}");
                if (gpu) Check(device is { IsDisposed: false } && actual.FallbackReason == null, "live offscreen device");
                else Check(!string.IsNullOrWhiteSpace(actual.FallbackReason) && actual.Pixels.SequenceEqual(reference.Pixels),
                    $"{kind} missing CPU fallback reason or wrong pixels");
                int different = 0;
                for (int i = 0; i < actual.Pixels.Length; i++)
                {
                    int a = actual.Pixels[i], b = reference.Pixels[i];
                    if (a == b) continue;
                    for (int shift = 0; shift < 32; shift += 8)
                        if (Math.Abs(((a >> shift) & 255) - ((b >> shift) & 255)) > 24) { different++; break; }
                }
                Check(different < actual.Pixels.Length / 35, $"{kind} CPU/GPU parity: {different}/{actual.Pixels.Length}");
                mismatches += different;
                total += actual.Pixels.Length;
                frames++;
            }
            if (!desktop.IsSchematic) await Render(plan);
            Check(created == 0, $"{kind} opened a device eagerly");
            await Render(orbit);
            await Render(orbit.Look(53, -7) with { Width = 241, Height = 137 });
            await Render(desktop.IsSchematic ? orbit with { Slice = 0 } : orbit with { FreeFlight = true });
            Check(created == 1, $"{kind} resize or motion replaced the device");
            for (int turn = 0; turn < 3; turn++)
            {
                if (!desktop.IsSchematic) await Render(plan);
                else desktop.ReleaseVoxelResources();
                Check(device == null || device.IsDisposed, $"{kind} device survived suspend");
                await Render(orbit);
            }
            desktop.Dispose();
            Check((device == null || device.IsDisposed) && created == (hardware == true ? 4 : 1),
                $"{kind} leaked a device or retried failed initialization");
            Console.WriteLine($"PASS {kind}: {frames} voxel frames, {mismatches}/{total} pixels outside 24/255, {created} device attempts");
        }

        await Compare("Anvil", () => WorldPreviewSession.OpenSave(LibraryFiles.Child(game.Data, "saves/Atlas"), default));
        await Compare("Sponge", () => WorldPreviewSession.OpenSchematic(LibraryFiles.Child(game.Data, "schematics/Atlas.schem"), default));
        if (WorldPreviewSession.CanPredictTerrain)
            await Compare("seed", () => WorldPreviewSession.OpenSeed("42", SeedWorldSource.ResolveVersion("1.21.1"), false, default));
        if (hardware == true) await CheckWideSchematic(create);
        return hardware == true;
    });

    private static async Task CheckWideSchematic(Func<IAcceleratedVoxelRenderer> create)
    {
        var scratch = Directory.CreateTempSubdirectory("lf-ava-voxel-");
        try
        {
            // A valid, very sparse projection can exceed the shader's ray-step
            // budget. The user must still see and be able to pick either end.
            var data = new byte[3073];
            data[0] = data[^1] = 1;
            string path = Path.Combine(scratch.FullName, "wide.schem");
            new NbtFile(new NbtCompound("") { new NbtCompound("Schematic")
            {
                new NbtInt("Version", 3), new NbtShort("Width", (short)data.Length),
                new NbtShort("Height", 1), new NbtShort("Length", 1),
                new NbtCompound("Blocks")
                {
                    new NbtCompound("Palette") { new NbtInt("minecraft:air", 0), new NbtInt("minecraft:stone", 1) },
                    new NbtByteArray("Data", data)
                }
            }}).SaveToFile(path, NbtCompression.GZip);
            using var source = WorldPreviewSession.OpenSchematic(path, default);
            WindowsVoxelRenderer? device = null;
            source.ConfigureVoxelRenderer(() => device = (WindowsVoxelRenderer)create());
            foreach (int x in new[] { 0, data.Length - 1 })
            {
                var camera = new WorldView(x + .5, .5, .02, 96, 64);
                var frame = await source.RenderAsync(camera, default);
                Check(frame.Renderer == "CPU" && frame.FallbackReason?.Contains("3072", StringComparison.Ordinal) == true &&
                    !frame.Empty && source.Probe(camera, .5, .5, default)?.X == x && device is { IsDisposed: true },
                    $"oversized model fallback at {x}");
            }
            Console.WriteLine("PASS wide projection: GPU budget fallback, device release and CPU picking at both ends");
        }
        finally { scratch.Delete(true); }
    }
}
