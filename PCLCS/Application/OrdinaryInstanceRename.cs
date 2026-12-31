// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using PCLCS.Platform;

namespace PCLCS.Applications;

/// <summary>Host adapters for ordinary profiles whose folder name is independent of the vanilla Minecraft id.
/// The caller owns all affected game and version reservations. Validation runs synchronously under admission.</summary>
public static class OrdinaryInstanceMaintenance {
    public static string RenamePreservingMinecraftId(string folder, string name, Action validate, CancellationToken token) {
        ArgumentNullException.ThrowIfNull(validate);
        token.ThrowIfCancellationRequested();
        string source = MmcInstancePaths.ValidateVersionRoot(folder);
        return OrdinaryInstanceRename.Move(source, Path.Combine(source, Path.GetFileName(source) + ".json"), name,
            token.ThrowIfCancellationRequested, preserveMinecraftId: true, validate, token);
    }

    public static void SetIsolation(string folder, bool isolated, Action validate, CancellationToken token) {
        ArgumentNullException.ThrowIfNull(validate);
        token.ThrowIfCancellationRequested();
        string source = MmcInstancePaths.ValidateVersionRoot(folder);
        var binding = DirectoryBinding.Capture(source);
        using var quiet = MmcConfigurationCoordinator.Quiesce(source, token);
        using var lease = MmcConfigurationCoordinator.PreferenceLease(quiet.State.Root, token);
        AssertNoPendingPreferences(quiet);
        MmcInstanceCapabilities.RequireLegacy(source, "修改版本隔离");
        string previous = MmcIniConfiguration.ReadIni(source);
        string updated = LegacyBaseOperations.ReplaceIniValue(previous, "VersionArgumentIndieV2", isolated.ToString());
        updated = LegacyBaseOperations.ReplaceIniValue(updated, "VersionArgumentIndie", isolated ? "1" : "2");
        validate();
        binding.Validate();
        InstalledGameService.VerifyOrdinaryInstance(source, token);
        AssertNoPendingPreferences(quiet);
        if (!string.Equals(MmcIniConfiguration.ReadIni(source), previous, StringComparison.Ordinal))
            throw new IOException("实例设置已改变，请刷新后重试。");
        token.ThrowIfCancellationRequested();
        if (updated != previous) MmcIniConfiguration.WriteIni(source, updated);
        quiet.State.PublishIni(updated);
    }

    internal static void AssertNoPendingPreferences(MmcConfigurationQuiescence quiet) {
        lock (quiet.State.Sync)
            if (quiet.State.Patches.Count != 0 || quiet.State.IniPatches.Count != 0)
                throw new IOException("实例设置尚未保存，请稍后重试。");
    }
}

/// <summary>Rename an ordinary version without replacing another directory or publishing a partial profile.</summary>
internal static class OrdinaryInstanceRename {
    internal static string Destination(string source, string name) {
        InstanceInstaller.ValidateName(name);
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)))
            ?? throw new IOException("缺少实例目录。");
        return Path.Combine(parent, name);
    }

    internal static string Move(string folder, string jsonPath, string name, Action? beforePublish = null,
        bool preserveMinecraftId = false, Action? validate = null, CancellationToken token = default) {
        string logical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string target = Destination(logical, name);
        string oldName = Path.GetFileName(logical);
        if (!PathUtils.IsSame(Path.GetDirectoryName(jsonPath), logical) || !Path.GetExtension(jsonPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new IOException("版本 JSON 不在原实例目录内。");
        MmcInstanceCapabilities.RequireLegacy(logical, "重命名");
        if (logical == target) return target;
        if (MmcInstancePaths.Attributes(logical)?.HasFlag(FileAttributes.ReparsePoint) != false)
            throw new IOException("不能重命名链接或不存在的版本。");
        string source = MmcCanonicalPaths.ForTrustedRoot(logical);
        string destination = Destination(source, name);
        var identity = DirectoryIdentity.Read(source);
        var parent = DirectoryBinding.Capture(Path.GetDirectoryName(logical)!);
        var transaction = Guid.NewGuid().ToString("N");
        string temporary = Destination(source, ".pcl-rename-" + transaction);
        string root = source;
        if (MmcInstancePaths.Attributes(destination) is not null &&
            (!PathUtils.IsSame(source, destination) || DirectoryIdentity.Read(destination) != identity))
            throw new IOException("已有同名文件或版本目录，请重新选择名称。");
        using var quiet = MmcConfigurationCoordinator.Quiesce(logical, token);
        using var lease = MmcConfigurationCoordinator.PreferenceLease(source, token);
        if (preserveMinecraftId) OrdinaryInstanceMaintenance.AssertNoPendingPreferences(quiet);
        MmcInstanceCapabilities.RequireLegacy(logical, "重命名");
        string json = Path.GetFileName(jsonPath);
        string setup = Path.Combine("PCL", "Setup.ini");
        var original = Read(json) ?? throw new IOException("无法读取原版本 JSON。");
        JObject profile = JObject.Parse(original);
        if (!preserveMinecraftId) profile["id"] = name;
        string? settings = Read(setup);
        string? replacement = settings?.Replace(PathUtils.AddSlashSuffix(logical), PathUtils.AddSlashSuffix(target), StringComparison.Ordinal);
        var undo = new Stack<Action>();
        var backups = new List<(string Path, string Hash)>();
        byte[] marker = Encoding.UTF8.GetBytes("PCLLF.Rename/v1\n" + transaction);
        const string ignore = ".pclignore";
        validate?.Invoke();
        if (preserveMinecraftId) {
            InstalledGameService.VerifyOrdinaryInstance(logical, token);
            OrdinaryInstanceMaintenance.AssertNoPendingPreferences(quiet);
        }
        token.ThrowIfCancellationRequested();
        Guard();
        MmcDurableFiles.WriteNew(At(ignore), marker);
        try {
            // Two moves also handle a case-only rename on case-insensitive volumes.
            MoveRoot(temporary);
            if (preserveMinecraftId) {
                if (Read(json) != original) throw new IOException("原配置已被修改。");
                ChangeName(json, name + ".json", false);
            } else Replace(json, name + ".json", original, profile.ToString());
            if (settings != replacement) Replace(setup, setup, settings!, replacement!);
            ChangeName(oldName + ".jar", name + ".jar", false);
            ChangeName(oldName + "-natives", name + "-natives", true);
            beforePublish?.Invoke();
            MoveRoot(destination);
            Publish();
        } catch (Exception failure) {
            try {
                Guard();
                while (undo.TryPop(out var restore)) restore();
                if (root != source) {
                    if (root == destination) MoveRoot(temporary);
                    MoveRoot(source);
                }
                Publish();
            } catch (Exception rollback) {
                throw new IOException("重命名回滚未完成，请保留并检查实例目录：" + root, new AggregateException(failure, rollback));
            }
            throw;
        }
        foreach (var (path, hash) in backups) {
            try { Guard(); DeleteGenerated(path, hash); }
            catch (Exception error) { Logger.Warn(error, "重命名已完成，保留未能清理的原文件副本"); }
        }
        quiet.State.InvalidateReads();
        return target;

        string At(string relative) {
            string path = Path.Combine(root, relative);
            MmcInstancePaths.EnsureNoLinks(path);
            return path;
        }
        string? Read(string relative) {
            string file = At(relative);
            if (MmcInstancePaths.Attributes(file) == null) return null;
            if (new FileInfo(file).Length > MmcManagementReader.MaximumDocumentBytes)
                throw new IOException("版本配置文件过大，无法安全重命名。");
            return LegacyBaseOperations.ReadLegacyText(file);
        }
        void Guard() {
            parent.Validate();
            MmcInstancePaths.EnsureNoLinks(root);
            if (DirectoryIdentity.Read(root) != identity) throw new IOException("重命名期间实例目录已变化。");
        }
        void MoveRoot(string next) {
            Guard();
            if (MmcInstancePaths.Attributes(next) != null) throw new IOException("版本目录已被占用。");
            Directory.Move(root, next);
            root = next;
            Guard();
        }
        void Publish() {
            Guard();
            DeleteGenerated(ignore, MmcDurableFiles.Hash(marker));
        }
        void DeleteGenerated(string relative, string expected) {
            string path = At(relative);
            if (MmcDurableFiles.Observe(path) != expected) throw new IOException("重命名期间文件被外部修改。");
            File.Delete(path);
        }
        void Replace(string from, string to, string previous, string text) {
            string backup = ".pcl-rename-" + transaction + "-" + backups.Count;
            if (Read(from) != previous) throw new IOException("原配置已被修改。");
            string hash = MmcDurableFiles.Observe(At(from)) ?? throw new IOException("原配置已不存在。");
            File.Move(At(from), At(backup));
            undo.Push(() => File.Move(At(backup), At(from)));
            backups.Add((backup, hash));
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            string staged = backup + ".new";
            MmcDurableFiles.WriteNew(At(staged), bytes);
            try { File.Move(At(staged), At(to)); }
            catch { DeleteGenerated(staged, MmcDurableFiles.Hash(bytes)); throw; }
            undo.Push(() => DeleteGenerated(to, MmcDurableFiles.Hash(bytes)));
        }
        void ChangeName(string from, string to, bool directory) {
            if (MmcInstancePaths.Attributes(At(from)) is not { } attributes) {
                if (preserveMinecraftId && (from == json || MmcInstancePaths.Attributes(At(to)) != null))
                    throw new IOException("版本文件缺失或目标名称已被其他文件占用。");
                return;
            }
            if (attributes.HasFlag(FileAttributes.Directory) != directory) throw new IOException("版本文件类型已变化。");
            string stage = ".pcl-rename-" + transaction + (directory ? "-natives" : "-jar");
            Move(from, stage);
            Move(stage, to);
            void Move(string first, string second) {
                if (directory) Directory.Move(At(first), At(second)); else File.Move(At(first), At(second));
                undo.Push(() => {
                    if (directory) Directory.Move(At(second), At(first)); else File.Move(At(second), At(first));
                });
            }
        }
    }
}
