// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PCLCS;
using PCLCS.Applications;
using PCLLF.WorldPreview.Core.Worker;
using PCLLF.WorldPreview.Wpf;

namespace PCL;

internal sealed class LauncherWorldApplication(WorldPreviewInstance? owner, string root, string target, long seed,
    bool usePackData = false, WorldSeedRequest? request = null, bool runLoader = false)
{
    readonly Lazy<string?> preferred = new(() => owner == null ? null : LauncherSchematicApplication.FindClientJar(owner));
    internal WorldAssets Assets()
    {
        string? jar = preferred.Value;
        string? mods = null;
        if (owner != null)
        {
            try { mods = Path.Combine(owner.PathIndie, "mods"); }
            catch (Exception ex) { MeloongCore.Logger.Warn(ex, "读取地图预览材质目录失败"); }
        }
        if (jar == null && !string.IsNullOrEmpty(root) && Version.TryParse(target, out _))
        {
            string file = Path.Combine(root, "versions", target, target + ".jar");
            if (File.Exists(file)) jar = file;
            else jar = WorldGenRuntime.FindClient(root, target, null, default);
        }
        return new(jar, mods);
    }
    internal static IDisposable Attach(Process process)
    {
        var job = LauncherApplicationServices.Session.Platform.CreateChildProcessGroup();
        try
        {
            if (job.IsActive && job.TryAttach(process)) return job;
            throw new IOException("无法托管生成进程，保留估算地形。");
        }
        catch { job.Dispose(); throw; }
    }
    internal Task<IExactChunkSource?> WorkerAsync(CancellationToken token) =>
        Task.Run<IExactChunkSource?>(async () =>
        {
            if (!Version.TryParse(target, out _) || string.IsNullOrEmpty(root)) return null;
            WorldLoaderProfile? loader = null;
            if (runLoader && owner != null)
            {
                loader = WorldLoaderProfile.Create(root, Path.Combine(owner.PathVersion, owner.Name + ".json"),
                    Path.Combine(owner.PathIndie, "mods"), target, token);
                if (loader == null) throw new InvalidOperationException("缺少匹配的加载器，显示估算地形。");
            }
            var packs = new List<WorldDataPack>();
            if (usePackData && owner != null)
            {
                foreach (string dir in new[] { "mods", "datapacks", "world" })
                {
                    if (dir == "mods" && loader != null) continue;
                    if (dir == "world" && request?.SaveFolder == null) continue;
                    string folder = dir == "world" ? Path.Combine(request!.SaveFolder!, "datapacks") : Path.Combine(owner.PathIndie, dir);
                    if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) continue;
                    var enabled = dir == "world" ? request?.EnabledDataPacks : null;
                    var items = Directory.EnumerateFileSystemEntries(folder).Take(2048)
                        .Where(file => dir == "mods" ? file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) :
                            Directory.Exists(file) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        .Where(file => enabled == null || enabled.Value.Contains("file/" + Path.GetFileName(file)))
                        .OrderBy(file => enabled == null ? 0 : enabled.Value.IndexOf("file/" + Path.GetFileName(file)))
                        .ThenBy(file => file, StringComparer.Ordinal);
                    foreach (string file in items)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            if (packs.Count >= 32) throw new InvalidOperationException("世界生成数据包过多。");
                            if (WorldDataPack.Inspect(file, token) is { } pack) packs.Add(pack);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { }
                    }
                }
                if (packs.Count == 0 && loader == null) throw new InvalidOperationException("没有可读取的世界生成数据包，显示估算地形。");
            }
            var runtime = await WorldGenRuntime.ResolveAsync(root, target, seed, preferred.Value, JavaOptions(), token, packs, loader: loader)
                .ConfigureAwait(false);
            if (runtime == null) return null;
            return new HeadlessWorldGenClient(runtime, Attach);
        }, token);

    internal static IReadOnlyList<JavaHome> JavaOptions()
    {
        var options = new List<JavaHome>();
        try
        {
            foreach (var java in Configs.JavaList.Get()?.ToArray() ?? [])
                if (!java.Is32Bit && java.Version?.Major >= 17 && File.Exists(java.JavaExePath))
                    options.Add(new(java.JavaExePath, java.Version.Major));
        }
        catch (Exception ex) { MeloongCore.Logger.Warn(ex, "读取已配置的 Java 列表失败"); }
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) Inspect(home);
        foreach (string folder in new[] { "Java", "Microsoft", "Eclipse Adoptium", "Zulu", "BellSoft" })
        {
            try
            {
                string vendor = Path.Combine(programFiles, folder);
                if (Directory.Exists(vendor)) foreach (string dir in Directory.EnumerateDirectories(vendor)) Inspect(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return options.DistinctBy(j => j.Executable, StringComparer.OrdinalIgnoreCase).ToArray();

        void Inspect(string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path)) return;
                var file = new FileInfo(Path.Combine(path, "release"));
                string java = Path.Combine(path, "bin", "java.exe");
                if (!file.Exists || file.Length > 128 * 1024 || !File.Exists(java)) return;
                string? version = File.ReadLines(file.FullName).FirstOrDefault(s => s.StartsWith("JAVA_VERSION=", StringComparison.Ordinal));
                if (version != null && int.TryParse(version[13..].Trim('"').Split('.', '-', '+')[0], out int major) && major >= 17)
                    options.Add(new(java, major));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
