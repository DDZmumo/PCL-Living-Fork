// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using PCL;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.Worker;
using PCLLF.WorldPreview.Core.VoxelEngine;
using PCLLF.WorldPreview.Wpf;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace PCLLF.Native.Facade.Tests;

internal static class WorldGenerationChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        string root = Environment.GetEnvironmentVariable("PCLLF_MAP_WORKER_ROOT") ?? throw new ArgumentException("A local vanilla fixture is required.");
        string version = Environment.GetEnvironmentVariable("PCLLF_MAP_WORKER_VERSION") ?? "1.21.11";
        string cache = Path.Combine(environment.Data, "seed-test");
        var java = LauncherWorldApplication.JavaOptions();
        if (Environment.GetEnvironmentVariable("PCLLF_MAP_PACK_TEST") == "1")
            Task.Run(() => VerifyPack(root, cache, java)).GetAwaiter().GetResult();
        else if (Environment.GetEnvironmentVariable("PCLLF_MAP_LIVE_RENDER") is { Length: > 0 } directory)
            Render(root, version, cache, java, directory);
        else Task.Run(() => Verify(root, version, cache, java)).GetAwaiter().GetResult();
    }
    static async Task VerifyPack(string root, string cache, IReadOnlyList<JavaHome> java)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        string preset = Path.Combine(cache, "test-pack", "data", "minecraft", "worldgen", "world_preset");
        Directory.CreateDirectory(preset);
        string folder = Path.Combine(cache, "test-pack");
        File.WriteAllText(Path.Combine(folder, "pack.mcmeta"), """{"pack":{"description":"Map regression","pack_format":48}}""");
        File.WriteAllText(Path.Combine(preset, "normal.json"), """
            {"dimensions":{"minecraft:overworld":{"type":"minecraft:overworld","generator":{"type":"minecraft:flat",
            "settings":{"biome":"minecraft:plains","layers":[{"height":5,"block":"minecraft:diamond_block"},{"height":60,"block":"minecraft:stone"}]}}}}}
            """);
        var pack = WorldDataPack.Inspect(folder, ct) ?? throw new InvalidOperationException("fixture pack");
        var runtime = await WorldGenRuntime.ResolveAsync(root, "1.21.1", 12345, null, java, ct, [pack]) ?? throw new InvalidOperationException("fixture installation");
        await using var worker = new HeadlessWorldGenClient(runtime, LauncherWorldApplication.Attach, cache, TimeSpan.FromSeconds(1));
        var keys = new ChunkKey[] { new(0, -1, 4) };
        int samples = 0;
        await foreach (var col in worker.GenerateAsync(keys, ct))
        {
            Native.Check(col.BlockAt(0, -64, 0).Name == "minecraft:diamond_block" && col.BlockAt(0, -59, 0).Name == "minecraft:stone", "data pack terrain");
            samples++;
        }
        Native.Check(samples == 1 && worker.ProcessId.HasValue, "no generated data");
        using var process = Process.GetProcessById(worker.ProcessId!.Value);
        await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        Native.Check(!worker.ProcessId.HasValue, "idle worker did not exit");
        Console.WriteLine("PASS local data pack override and idle timeout.");
    }
    static void Render(string root, string version, string cache, IReadOnlyList<JavaHome> java, string output)
    {
        var runtime = Task.Run(() => WorldGenRuntime.ResolveAsync(root, version, 12345, null, java, default)).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("No verified local client");
        var sync = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var host = new HwndSource(new HwndSourceParameters("World generation", 1250, 800)
        {
            WindowStyle = unchecked((int)0x80000000),
            PositionX = -30000,
            PositionY = -30000
        });
        var worker = new HeadlessWorldGenClient(runtime, LauncherWorldApplication.Attach, cache);
        var terrain = new SeedWorldSource(12345, SeedWorldSource.ResolveVersion(version));
        var view = new HybridMapViewport(terrain, () => new(runtime.ClientJar, null), _ => Task.FromResult<IExactChunkSource?>(worker))
        {
            Animations = false
        };
        view.Status += message => { if (!message.Any(char.IsDigit)) Console.WriteLine(message); };
        void Capture(string name)
        {
            var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var pixels = new int[image.PixelWidth * image.PixelHeight];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            Native.Check(pixels.Count(c => c != 0) > pixels.Length * .95 && pixels.Distinct().Count() > 128, "terrain coverage and variation");
            VisualAssetChecks.Save(image, Path.Combine(output, name + ".png"));
        }
        try
        {
            host.RootVisual = view;
            view.SelectMode(WorldCameraMode.Free);
            view.Navigate(0, -1400, -1264, 319, .11);
            view.ResetHeading(25);
            VisualAssetChecks.Pump(() => view.ExactColumns >= 120 && view.Sharp || !view.IsLoading && view.ExactColumns > 0 && view.Sharp,
                "render generated village", 140000);
            Capture("generated-village");
            Console.WriteLine($"Real terrain: {view.ExactColumns} exact, {view.LoadedColumns} visible, chunk cache {view.ChunkBytes / 1048576.0:F1} MiB.");
            view.SetSlice(0);
            VisualAssetChecks.Pump(() => view.Sharp && view.DisplayedSlice == 0, "true voxel cut", 30000);
            Capture("generated-cave");
            int pid = worker.ProcessId ?? -1;
            view.Dispose();
            VisualAssetChecks.Pump(() => worker.ProcessId == null, "dispose worker", 10000);
            Native.Check(pid > 0, "expected worker for uncached generation");
            VisualAssetChecks.Pump(() => !Process.GetProcessesByName("java").Any(p => p.Id == pid), "terminate worker process", 10000);
        }
        finally
        {
            host.RootVisual = null;
            view.Dispose();
            SynchronizationContext.SetSynchronizationContext(sync);
        }
    }
    static async Task Verify(string root, string version, string cache, IReadOnlyList<JavaHome> java)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(195));
        var token = timeout.Token;
        WorldLoaderProfile? profile = null;
        if (Environment.GetEnvironmentVariable("PCLLF_MAP_TEST_LOADER") is { Length: > 0 } testInstance)
        {
            string json = Path.Combine(root, "versions", testInstance, testInstance + ".json");
            // Isolate explicit loader checks from any mods or configs belonging to real profiles.
            var mods = Directory.CreateDirectory(Path.Combine(cache, "fixture-mods"));
            profile = WorldLoaderProfile.Create(root, json, mods.FullName, version, token);
            Native.Check(profile != null, "Expected an installed loader profile");
        }
        var runtime = await WorldGenRuntime.ResolveAsync(root, version, 12345, null, java, token, loader: profile);
        if (runtime == null) throw new InvalidOperationException("No verified client/libraries/Java matched " + version);
        var clients = new List<Process>();
        IDisposable Bind(Process p)
        {
            clients.Add(Process.GetProcessById(p.Id));
            return LauncherWorldApplication.Attach(p);
        }
        var keys = VoxelChunkWindow.Spiral(new(0, -88, -79), 3).ToArray();
        var time = Stopwatch.StartNew();
        int total = 0; bool building = false, ore = false, cave = false, tree = false;
        try
        {
            await using (var generator = new HeadlessWorldGenClient(runtime, Bind, cache))
            {
                using var pause = new CancellationTokenSource();
                try
                {
                    await foreach (var col in generator.GenerateAsync(keys, pause.Token))
                    {
                        Console.WriteLine($"First {version} chunk in {time.Elapsed.TotalSeconds:F2}s, data version {col.DataVersion}");
                        pause.Cancel();
                    }
                }
                catch (OperationCanceledException) when (pause.IsCancellationRequested) { }
                await foreach (var col in generator.GenerateAsync(keys, token))
                {
                    total++;
                    Native.Check(col.Fidelity == ChunkFidelity.FullBlocks && col.MaxY >= col.MinY && col.States.Any(),
                        "Missing complete section");
                    foreach (var block in col.States)
                    {
                        building |= block.Name.Contains("planks") || block.Name.EndsWith("_door") || block.Name.Contains("farmland") || block.Name.EndsWith("_bed");
                        ore |= block.Name.Contains("_ore");
                        cave |= block.Name == "minecraft:cave_air";
                        tree |= block.Name.Contains("leaves");
                    }
                }
                Console.WriteLine($"Worker {version} chunks={total} village={building} ore={ore} cave={cave} leaves={tree} status={generator.Status}");
                Native.Check(total == keys.Length && ore && cave && building, "True terrain/structure generation failed");
                Native.Check(clients.Count == 1, "cancellation restarted the JVM");
            }
            Native.Check(clients.All(p => p.WaitForExit(3500)), "orphan Java process");
            await using (var second = new HeadlessWorldGenClient(runtime, Bind, cache))
            {
                int cached = 0;
                await foreach (var chunk in second.GenerateAsync(keys, token)) cached++;
                Native.Check(cached == total && second.CacheHits == total && clients.Count == 1, "warm cache required a process");
            }
        }
        finally { foreach (var client in clients) client.Dispose(); }
    }
}
