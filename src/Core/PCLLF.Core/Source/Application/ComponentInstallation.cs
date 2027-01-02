// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

/// <summary>The same durable journal and checked rollback used for pack updates and history restores.</summary>
public interface IInstanceFileTransactions {
    List<string> Pending(string versionFolder);
    string ApplyTransactionWithProgress(string gameRoot, string versionFolder, List<Tuple<string, string?, string?>> operations,
        CancellationToken token, Action<double>? progress, Action<int>? beforeApply = null, string? box = null, Action? validatePolicy = null);
}

/// <summary>A component update replaces one version and its tracked components. Unrelated mods are never implicitly adopted.</summary>
internal sealed class ComponentInstallation {
    private const string ManifestKey = "MinecraftInstallManifest";
    private readonly DirectoryBinding version, game;
    private readonly string name, json, jar, config;
    private readonly Dictionary<string, string?> baseline = new(StringComparer.OrdinalIgnoreCase);
    private readonly JToken? originalManifest;
    private readonly IReadOnlyList<McInstallManifest.ManagedFile> oldFiles;

    internal ComponentInstallation(string versionFolder, string gameFolder, string jsonPath, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        version = DirectoryBinding.Capture(versionFolder);
        game = DirectoryBinding.Capture(gameFolder);
        name = Path.GetFileName(version.LogicalPath);
        MmcInstanceCapabilities.RequireLegacy(version.LogicalPath, "组件修改");
        MmcInstanceCapabilities.RequireLegacyContainingInstance(game.LogicalPath, "组件修改");
        if (!PathUtils.IsSame(Path.GetDirectoryName(jsonPath), version.LogicalPath) ||
            !Path.GetExtension(jsonPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new IOException("原版本 JSON 不在目标实例内。");
        json = Target(version.PhysicalPath, Path.GetFileName(jsonPath));
        jar = Target(version.PhysicalPath, name + ".jar");
        config = Target(version.PhysicalPath, "PCL/config.json");
        originalManifest = MmcConfigurationCoordinator.ReadConfig(version.PhysicalPath)[ManifestKey]?.DeepClone();
        oldFiles = originalManifest?.ToObject<McInstallManifest>()?.ManagedFiles ?? [];
        foreach (string path in new[] { json, jar, Path.ChangeExtension(json, ".jar") }.Distinct(StringComparer.OrdinalIgnoreCase))
            baseline[path] = Digest(path, token);
        if (baseline[json] is null) throw new IOException("原版本 JSON 已不存在。");
        foreach (var file in oldFiles.Where(file => file.Component != null)) {
            string path = Target(game.PhysicalPath, ComponentPath(file));
            string? observed = Digest(path, token);
            if (observed != null && !string.Equals(observed, "sha1:" + file.Sha1, StringComparison.OrdinalIgnoreCase))
                throw new IOException("已有组件文件发生变化，未覆盖：" + file.RelativePath);
            if (!baseline.TryAdd(path, observed)) throw new IOException("原安装清单包含重复组件。");
        }
    }

    internal void Validate(string versionFolder, string gameFolder) {
        version.Validate(versionFolder);
        game.Validate(gameFolder);
    }

    private static string ComponentPath(McInstallManifest.ManagedFile file) {
        string path = file.RelativePath.Replace('\\', '/');
        if (file.Component is null || !path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) || !ModFileInstall.IsModFile(path))
            throw new IOException("安装清单包含无效的组件文件路径。");
        return path;
    }

    private static string Target(string root, string relative) {
        MmcInstancePaths.ValidateSegments(relative);
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        MmcInstancePaths.EnsureNoLinks(path);
        if (Directory.Exists(path)) throw new IOException("组件目标文件被目录占用。");
        return path;
    }
    private static string? Digest(string path, CancellationToken token) => FileTaskProgress.Digest(path, token, null);

    internal string Commit(IInstanceFileTransactions transactions, McInstallManifest next, string buildFolder,
        CancellationToken token, Action? validate = null, Action<int>? beforeApply = null) {
        void Check() {
            token.ThrowIfCancellationRequested();
            Validate(version.LogicalPath, game.LogicalPath);
            validate?.Invoke();
        }
        Check();
        if (transactions.Pending(version.PhysicalPath).Count > 0) throw new IOException("存在未完成的文件事务，请先恢复原实例。");
        var build = DirectoryBinding.Capture(buildFolder);
        string sourceJson = Target(build.PhysicalPath, name + ".json");
        string sourceJar = Target(build.PhysicalPath, name + ".jar");
        if (new FileInfo(sourceJar).Length == 0 || (string?)JObject.Parse(LegacyBaseOperations.ReadLegacyText(sourceJson))["id"] != name)
            throw new IOException("新版本组件文件不完整或版本标识不符。");
        var operations = new List<Tuple<string, string?, string?>>();
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var managed = oldFiles.Where(file => file.Component == null).ToList();
        void Add(string path, string? source, string? before) {
            if (source is not null) sources.Add(source, Digest(source, token) ?? throw new IOException("组件文件缺失。"));
            operations.Add(new(path, source, before));
        }
        Add(jar, sourceJar, baseline[jar]);
        Add(json, sourceJson, baseline[json]);
        var changed = new HashSet<string>([jar, json], StringComparer.OrdinalIgnoreCase);
        foreach (var file in next.ManagedFiles) {
            string relative = ComponentPath(file);
            string target = Target(game.PhysicalPath, relative);
            string source = Target(build.PhysicalPath, relative);
            if (!changed.Add(target)) throw new IOException("新安装清单包含重复组件。");
            string? before = baseline.GetValueOrDefault(target);
            Add(target, source, before);
            if (!string.Equals(sources[source], "sha1:" + file.Sha1, StringComparison.OrdinalIgnoreCase))
                throw new IOException("新组件文件校验失败：" + relative);
            var stamp = File.GetLastWriteTimeUtc(source);
            stamps.Add(target, stamp);
            managed.Add(file with { LastWriteTimeUtc = stamp });
        }
        foreach (var (path, hash) in baseline)
            if (hash is not null && !changed.Contains(path)) Add(path, null, hash);
        string assets = Path.Combine(build.PhysicalPath, "resources");
        if (MmcInstancePaths.CheckDirectoryRole(assets)) AddResources(assets);
        void AddResources(string folder) {
            foreach (string file in Directory.EnumerateFileSystemEntries(folder)) {
                token.ThrowIfCancellationRequested();
                MmcInstancePaths.EnsureNoLinks(file);
                if (Directory.Exists(file)) { AddResources(file); continue; }
                string target = Target(game.PhysicalPath, Path.GetRelativePath(build.PhysicalPath, file));
                Add(target, file, Digest(target, token));
            }
        }

        // Flush before entering this method. While preferences are quiescent,
        // record the manifest in the very same journal as the JAR and JSON.
        using var quiet = MmcConfigurationCoordinator.Quiesce(version.LogicalPath, token);
        using var admission = MmcConfigurationCoordinator.PreferenceLease(version.PhysicalPath, token);
        Check();
        MmcInstanceCapabilities.RequireLegacy(version.LogicalPath, "组件修改");
        string? configBefore = Digest(config, token);
        var current = MmcConfigurationCoordinator.ReadConfig(version.PhysicalPath);
        if (!JToken.DeepEquals(originalManifest, current[ManifestKey]) || quiet.State.CapturePatches().ContainsKey(ManifestKey))
            throw new IOException("原安装清单在准备期间发生变化，请重新检查。");
        current[ManifestKey] = JObject.FromObject(next with { ManagedFiles = managed });
        string stagedConfig = Path.Combine(build.PhysicalPath, ".pcl-components-" + Guid.NewGuid().ToString("N"));
        MmcDurableFiles.WriteNew(stagedConfig, MmcConfigurationCoordinator.ConfigBytes(current));
        try {
            Add(config, stagedConfig, configBefore);
            using var replacing = ResourceUpdateLocks.BeginReplace(operations.Select(operation => operation.Item1));
            string backup = transactions.ApplyTransactionWithProgress(game.PhysicalPath, version.PhysicalPath, operations, token, null,
                index => {
                    beforeApply?.Invoke(index);
                    Check();
                    build.Validate();
                    var op = operations[index];
                    MmcInstancePaths.EnsureNoLinks(op.Item1);
                    if (op.Item2 is { } source) {
                        MmcInstancePaths.EnsureNoLinks(source);
                        if (Digest(source, token) != sources[source]) throw new IOException("组件暂存文件已变化。");
                    }
                    if (index != operations.Count - 1) return;
                    // The manifest's component timestamps must match the live
                    // copies or the next scan will discard valid components.
                    foreach (var (path, stamp) in stamps) {
                        MmcInstancePaths.EnsureNoLinks(path);
                        File.SetLastWriteTimeUtc(path, stamp);
                        if (File.GetLastWriteTimeUtc(path) != stamp) throw new IOException("无法确认组件文件的写入时间。");
                    }
                }, validatePolicy: Check);
            quiet.State.Publish(current);
            return backup;
        } catch {
            quiet.State.InvalidateReads();
            throw;
        } finally {
            try { build.Validate(); File.Delete(stagedConfig); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Logger.Warn(error, "清理组件配置暂存文件失败");
            }
        }
    }
}
