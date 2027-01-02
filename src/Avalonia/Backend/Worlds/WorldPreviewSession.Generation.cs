// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.VoxelEngine;
using PCLLF.WorldPreview.Core.Worker;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorldPreviewSession
{
    public static readonly IReadOnlyList<string> SeedVersions = SeedWorldSource.Versions.Concat(WorldGenRuntime.Versions)
        .Distinct().OrderByDescending(s => System.Version.Parse(s)).ToArray();

    public bool CanGenerate => source is SeedWorldSource && Version != null && WorldGenRuntime.Versions.Contains(Version);

    // Only an explicit request may probe this Java or start a generator. The
    // regular camera path never launches code from a user's instance.
    public async Task<int> GenerateTerrainAsync(WorldView view, string root, string javaPath,
        DesktopHostServices host, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!view.ThreeD || !CanGenerate) throw new InvalidOperationException("此版本只支持估算地形。");
        var binding = DirectoryBinding.Capture(root);
        var java = await new JavaDiscovery(host.Java).ProbeAsync(javaPath, token).ConfigureAwait(false);
        if (java.Major < 17 || !java.Supports(java.Major))
            throw new InvalidDataException("请选择与当前架构匹配的 Java 17 或更新版本。");
        string cache = Path.Combine(DesktopPaths.Cache, "world-generation");
        CloneService.NoLinks(cache);
        var runtime = await WorldGenRuntime.ResolveAsync(root, Version!, Seed!.Value, null,
            [new JavaHome(java.Path, java.Major)], token, resourceRoot: cache).ConfigureAwait(false);
        if (runtime == null) throw new InvalidDataException("未找到与所选版本完全匹配的原版客户端、依赖库或 Java。已保留估算地形。");
        binding.Validate();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Vanilla 1.20.1 prepares the whole spawn region before accepting
        // the first coordinate. The user can cancel this cold start at any time.
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        await using var client = new HeadlessWorldGenClient(runtime, process => Attach(process, host), Path.Combine(cache, "seeds"),
            startupTimeout: TimeSpan.FromMinutes(4));
        try
        {
            int received = await RefineAsync(view, client, deadline.Token).ConfigureAwait(false);
            return received > 0 ? received : throw new IOException("生成进程未返回区块，已保留估算地形。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("本机区块生成超时，已保留估算地形。"); }
    }

    private static IDisposable Attach(Process process, DesktopHostServices host)
    {
        if (host.CreateWorkerGroup == null)
        {
            if (OperatingSystem.IsWindows()) throw new IOException("生成进程缺少宿主管理。");
            return new OwnedWorker(process);
        }
        var group = host.CreateWorkerGroup();
        try
        {
            if (group.IsActive && group.TryAttach(process)) return group;
            throw new IOException("无法托管生成进程。");
        }
        catch { group.Dispose(); throw; }
    }

    // On Unix, WorldGenSession closes stdin on disposal and the worker exits
    // on EOF. Only the process started by this request can be terminated here.
    private sealed class OwnedWorker(Process worker) : IDisposable
    {
        public void Dispose()
        {
            try { if (!worker.HasExited) worker.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    internal async Task<int> RefineAsync(WorldView view, IExactChunkSource client, CancellationToken token)
    {
        await rendering.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Validate(view);
            if (!view.ThreeD || !CanGenerate) throw new InvalidOperationException("请先切换到支持本机生成的 3D 种子地图。");
            var center = new ChunkKey(view.Dimension, (int)Math.Floor(view.X) >> 4, (int)Math.Floor(view.Z) >> 4);
            var keys = VoxelChunkWindow.Spiral(center, 1).ToArray();
            var expected = keys.ToHashSet();
            var updates = new List<ChunkSlot>(keys.Length);
            var materials = new MapMaterials(mapPalette);
            long bytes = 0;
            await foreach (var data in client.GenerateAsync(keys, token).WithCancellation(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (!expected.Remove(data.Key) || data.Fidelity != ChunkFidelity.FullBlocks ||
                    data.Bytes > 8L << 20 || (bytes += data.Bytes) > 24L << 20)
                    throw new InvalidDataException("生成的区块超出预览范围或体积上限。");
                updates.Add(new(data, materials, token));
            }
            token.ThrowIfCancellationRequested();
            // Publish the centre last to keep it resident under memory pressure.
            foreach (var slot in updates.OrderBy(slot => slot.Key == center)) columns.Publish(slot);
            return updates.Count;
        }
        finally { rendering.Release(); }
    }
}
