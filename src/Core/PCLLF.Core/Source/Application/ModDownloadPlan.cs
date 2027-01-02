// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

/// <summary>A review pins both the version and its possibly shared game directory, even if optional compatibility checks are skipped.</summary>
public sealed class ModDownloadTarget {
    private readonly DirectoryBinding? version;
    private readonly string gameRoot;
    private DirectoryBinding? game;
    private readonly string? json, fingerprint;
    private DirectoryBinding? mods;
    public string Folder { get; }
    public string[] ReservationPaths => version is null ? [Folder] : [version.LogicalPath, gameRoot, Folder];

    public ModDownloadTarget(string folder, string? versionRoot = null, string? gameRoot = null) {
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (versionRoot is null) {
            this.gameRoot = Folder;
            game = DirectoryBinding.Capture(Folder);
        } else {
            version = DirectoryBinding.Capture(versionRoot);
            this.gameRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot ?? throw new ArgumentNullException(nameof(gameRoot))));
            if (Directory.Exists(this.gameRoot)) {
                game = DirectoryBinding.Capture(this.gameRoot);
                game.Validate(Path.GetDirectoryName(Folder)!);
            } else {
                // A newly imported components-only MMC instance may have no
                // game directory yet. Only its verified role can be created.
                var inspected = MmcInstanceInspector.Read(versionRoot);
                if (!inspected.IsConsistent || inspected.Paths is not { } paths ||
                    !LauncherSelection.SamePath(paths.GameRoot, this.gameRoot) ||
                    !LauncherSelection.SamePath(Path.GetDirectoryName(Folder)!, this.gameRoot))
                    throw new IOException("无法确认待创建的模组目录。");
            }
            if (!string.Equals(Path.GetFileName(Folder), "mods", StringComparison.OrdinalIgnoreCase))
                throw new IOException("安装目标不是此实例的模组目录。");
            json = Path.Combine(version.PhysicalPath, Path.GetFileName(version.LogicalPath) + ".json");
            fingerprint = MmcDurableFiles.Observe(json);
        }
        MmcInstancePaths.EnsureNoLinks(Folder);
        if (Directory.Exists(Folder)) mods = DirectoryBinding.Capture(Folder);
    }

    public static bool MatchesEnvironment(ResourceVersionModelData version, string minecraft, ModLoaders loaders, ModLoaders projectLoaders = ModLoaders.None) {
        var games = version.ExactGameVersions is { Count: > 0 } exact ? exact : version.GameVersions;
        var allowed = version.ModLoaders == ModLoaders.None ? projectLoaders : version.ModLoaders;
        return (games is not { Count: > 0 } || games.Contains(minecraft, StringComparer.OrdinalIgnoreCase))
            && (allowed == ModLoaders.None || (allowed & loaders) != 0);
    }

    public static string FileName(string folder, string name) {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\']) >= 0 ||
            !new[] { ".jar", ".litemod", ".zip" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            throw new IOException("Mod 文件名无效，请使用另存为。");
        MmcInstancePaths.ValidateSegments(name);
        return Path.Combine(folder, name);
    }

    public void Validate(string? selectedGame = null) {
        version?.Validate();
        if (game != null) game.Validate(selectedGame ?? gameRoot);
        else if (MmcInstancePaths.Attributes(gameRoot) != null ||
            selectedGame != null && !LauncherSelection.SamePath(selectedGame, gameRoot))
            throw new IOException("确认后游戏目录已变化，请重新检查。");
        if (json != null && MmcDurableFiles.Observe(json) != fingerprint)
            throw new IOException("实例的版本文件已变化，请重新检查模组。");
        MmcInstancePaths.EnsureNoLinks(Folder);
        if (mods is null && Directory.Exists(Folder)) throw new IOException("确认后出现新的模组目录，请重新检查。");
        mods?.Validate();
    }

    public void ValidateFiles(IEnumerable<string> targets) {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in targets) {
            string full = Path.GetFullPath(path);
            if (!string.Equals(full, FileName(Folder, Path.GetFileName(full)),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !seen.Add(full))
                throw new IOException("模组文件未指向同一目录，或目标文件名重复。");
        }
        if (seen.Count == 0) throw new IOException("没有已确认的模组文件。");
    }

    private void WithWriteAccess(IInstanceConfigProvider? owner, Action write) {
        Validate();
        PackGuard.ThrowIfLocked(PackFeature.Mods);
        if (version == null) {
            MmcInstanceCapabilities.RequireLegacyContainingInstance(Folder, "安装模组");
            write();
        } else {
            if (owner is null) throw new IOException("缺少安装实例的配置提供器。");
            version.Validate(owner.VersionRoot);
            MmcInstanceCapabilities.WithModWriteAccess(version.LogicalPath, owner, managed => {
                if (game == null) {
                    if (managed == null || !LauncherSelection.SamePath(managed.GameRoot, gameRoot))
                        throw new IOException("无法确认受管实例的游戏目录。");
                    MmcInstancePaths.EnsureNoLinks(gameRoot);
                    MmcOwnedImportReservation.CreateExclusiveDirectory(OperatingSystem.IsWindows() ? PathUtils.ForApi(gameRoot) : gameRoot);
                    game = DirectoryBinding.Capture(gameRoot);
                } else if (managed != null) game.Validate(managed.GameRoot);
                write();
            });
        }
    }

    public void PrepareDirectory(IInstanceConfigProvider? owner) => WithWriteAccess(owner, () => {
        if (mods is not null) return;
        Directory.CreateDirectory(Folder);
        MmcInstancePaths.EnsureNoLinks(Folder);
        mods = DirectoryBinding.Capture(Folder);
    });

    public ModFileInstallResult Install(IInstanceConfigProvider? owner, ModFileInstall installer, string payload,
        ModDownloadFile file, CancellationToken token, Action<int, int>? progress = null) {
        token.ThrowIfCancellationRequested();
        ValidateFiles([file.Target]);
        ModFileInstallResult? result = null;
        using var input = File.OpenRead(payload);
        if (file.Size > 0 && input.Length != file.Size || file.Hash is { Length: > 0 } hash && !InstalledModHashes.Matches(input, hash, token))
            throw new IOException("暂存的模组文件未通过复核。");
        WithWriteAccess(owner, () => {
            token.ThrowIfCancellationRequested();
            result = installer.Install(payload, file.Target, token, progress, file.Enable);
        });
        return result!;
    }
}

public sealed record ModDownloadFile(string Target, string? Hash, long Size, bool Enable);

/// <summary>Pin mutable platform file metadata across the confirmation dialog.</summary>
public sealed class ModDownloadSelection {
    private readonly string? id, project, fileName, hash;
    private readonly string[] urls, games;
    private readonly long size;
    private readonly ModLoaders loaders;

    public ModDownloadSelection(ResourceVersionModelData file) {
        id = file.Id;
        project = file.ProjectId;
        fileName = file.FileName;
        hash = file.Hash;
        size = file.Size;
        loaders = file.ModLoaders;
        urls = file.DownloadUrls?.ToArray() ?? [];
        games = (file.ExactGameVersions ?? file.GameVersions)?.ToArray() ?? [];
    }

    public void Validate(ResourceVersionModelData file) {
        if (id != file.Id || project != file.ProjectId || fileName != file.FileName || hash != file.Hash ||
            size != file.Size || loaders != file.ModLoaders || !urls.SequenceEqual(file.DownloadUrls ?? []) ||
            !games.SequenceEqual(file.ExactGameVersions ?? file.GameVersions ?? []))
            throw new IOException("已确认的模组版本或下载信息已变化，请重新检查。");
    }
}

/// <summary>A batch owns only its unique staging directory. The launcher removes it after the producer and network have drained.</summary>
public sealed class ModDownloadStage : IDisposable {
    private readonly DirectoryBinding owner;
    private int disposed;
    public ModDownloadStage(string cacheRoot) {
        string parent = Directory.CreateDirectory(cacheRoot).FullName;
        string folder = Path.Combine(DirectoryBinding.Resolve(parent), Guid.NewGuid().ToString("N"));
        MmcInstancePaths.EnsureNoLinks(folder);
        MmcOwnedImportReservation.CreateExclusiveDirectory(folder);
        owner = DirectoryBinding.Capture(folder);
    }

    public string Payload(int index, string target) {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        owner.Validate();
        return Path.Combine(owner.PhysicalPath, index + Path.GetExtension(target));
    }

    /// <summary>Retire a published file only through the verified handle. Unix can recheck the stream after isolation.</summary>
    public static void RollbackPublishedFile(DirectoryBinding directory, string name, Func<Stream, bool> verify) {
        ArgumentNullException.ThrowIfNull(verify);
        if (!LauncherContentDownload.IsFileName(name)) throw new IOException("资源文件名无效。");
        string path = Path.Combine(directory.PhysicalPath, InstanceResourceNameRules.SafeName(name));
        directory.Validate();
        var status = SafeHandleDeletion.TryVerifyAndDelete(path, input => {
            bool matches = verify(input);
            directory.Validate();
            return matches;
        }, out string? reason);
        // Missing or changed entries belong to the concurrent writer. An isolation
        // conflict is an IO failure and includes the path preserved for recovery.
        if (status is not (HandleDeleteStatus.Deleted or HandleDeleteStatus.NotFound or HandleDeleteStatus.ContentMismatch))
            throw new IOException($"无法安全回滚 {name}。{reason}");
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        owner.Validate();
        Directory.Delete(owner.PhysicalPath, true);
    }
}

public sealed record PlannedModDownload<TVersion>(ResourceProjectModelData Project, TVersion Version, string Target, bool Dependency)
    where TVersion : ResourceVersionModelData;

public static class ModDownloadProposal {
    public static IReadOnlyList<PlannedModDownload<TVersion>> Prepare<TVersion>(ResourceProjectModelData project,
        TVersion version, string target, ModDownloadDependencyPlan<TVersion>? plan) where TVersion : ResourceVersionModelData {
        var items = new List<PlannedModDownload<TVersion>>();
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        if (plan != null) {
            plan.ValidateSelection(version);
            if (!plan.CanInstall || plan.PrimaryProject?.Id != project.Id || plan.PrimaryProject?.Platform != project.Platform ||
                plan.PrimaryVersion?.Id != version.Id || plan.PrimaryVersion?.Hash != version.Hash)
                throw new IOException("前置安装计划已变化或仍有冲突，请重新确认。");
            foreach (var item in plan.Dependencies.Where(item => !item.Installed)) {
                if (item.Project is not { } dependency || item.Version is not { } file || dependency.Id != item.ProjectId ||
                    file.ProjectId != dependency.Id || dependency.Platform != project.Platform || !file.DownloadAvailable)
                    throw new IOException("前置与确定的项目或版本不一致。");
                items.Add(new(dependency, file, ModDownloadTarget.FileName(folder, file.FileName!), true));
            }
        }
        items.Add(new(project, version, target, false));
        if (items.Select(item => Path.GetFullPath(item.Target)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
            throw new IOException("不同模组使用了相同的目标文件名，请分别选择保存位置。");
        return items.AsReadOnly();
    }
}
