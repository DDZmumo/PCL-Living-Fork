// SPDX-License-Identifier: MPL-2.0
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MeloongCore;

namespace PCLCS;

/// <summary>Local imports only replace explicitly confirmed filenames, never other versions sharing a mod ID.</summary>
public static class LocalModInstall {
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private readonly record struct SourceStamp(long Length, DateTime Written, DateTime Created, long? Changed) {
        public static SourceStamp Read(string path) {
            var info = new FileInfo(path);
            if (info.Length == 0) throw new IOException(LauncherText.Format("要安装的 Mod 文件为空：{0}", info.Name));
            return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, ModArchiveChangeStamp.Read(path));
        }
    }

    private sealed record Candidate(string Source, SourceStamp Stamp, string Target, string Temporary, string Backup, string? OriginalHash) {
        public string IncomingHash = null!;
        public FileStream? Staged;
        public bool Published;
    }

    // A declined overwrite returns null. Already installed paths are omitted from the result.
    public static string[]? Install(string gameFolder, IEnumerable<string> files, Func<IReadOnlyList<string>, bool> confirmOverwrite,
        Action<Action> withWriteLock, Action<string> retireBackup, CancellationToken token = default) {
        CheckAllowed(token);
        string logical = Absolute(gameFolder), game = MmcCanonicalPaths.ForTrustedRoot(logical);
        string mods = Path.Combine(game, "mods");
        var root = Applications.DirectoryBinding.Capture(logical);
        var destination = Directory.Exists(mods) ? Applications.DirectoryBinding.Capture(mods) : null;
        // Pack updates exclude root-level .pcl-* paths. Keep both candidates and
        // recovery copies outside the live content trees, on the same volume as mods.
        string stage = Path.Combine(game, ".pcl-local-install-" + Guid.NewGuid().ToString("N"));
        CheckFolders();
        var targets = new HashSet<string>(Names);
        var folders = new Dictionary<string, string>(Names);
        var candidates = new List<Candidate>();
        foreach (string file in files) {
            token.ThrowIfCancellationRequested();
            string path = Absolute(file);
            string name = TargetName(Path.GetFileName(path));
            string folder = Path.GetDirectoryName(path)!;
            if (!folders.TryGetValue(folder, out string? physical)) folders[folder] = physical = MmcCanonicalPaths.ForTrustedRoot(folder);
            string source = Path.Combine(physical, Path.GetFileName(path));
            if (source.Contains(@":\$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase))
                throw new IOException(LauncherText.Get("请先将文件从回收站还原，再尝试安装！"));
            if (!RegularFile(source)) throw new FileNotFoundException(LauncherText.Get("要安装的 Mod 文件不存在。"), source);
            string target = Path.Combine(mods, name);
            if (!targets.Add(target)) throw new IOException(LauncherText.Format("本批安装包含重复目标文件：{0}", name));
            if (Names.Equals(source, target)) continue;
            SourceStamp stamp = SourceStamp.Read(source);
            ResourceUpdateLocks.Check(target);
            string? previous = RegularFile(target) ? Digest(target, token) : null;
            candidates.Add(new(source, stamp, target, Path.Combine(stage, candidates.Count + ".new"), Path.Combine(stage, name), previous));
        }
        if (candidates.Count == 0) return [];
        string[] conflicts = candidates.Where(item => item.OriginalHash is not null).Select(item => Path.GetFileName(item.Target)).ToArray();
        if (conflicts.Length != 0 && !confirmOverwrite(conflicts)) return null;
        CheckAllowed(token);
        CheckFolders();
        MmcOwnedImportReservation.CreateExclusiveDirectory(stage);
        var stageOwner = Applications.DirectoryBinding.Capture(stage);
        bool committed = false;
        try {
            foreach (Candidate item in candidates) {
                CheckAllowed(token);
                MmcInstancePaths.EnsureNoLinks(stage);
                MmcInstancePaths.EnsureNoLinks(item.Source);
                using var input = File.OpenRead(item.Source);
                if (item.Stamp != SourceStamp.Read(item.Source)) throw new IOException(LauncherText.Format("要安装的 Mod 文件已变化：{0}", item.Source));
                // Verify before taking either lease. Pin the checked bytes until publication
                // without keeping a per-file buffer for a large multi-select.
                var output = item.Staged = new FileStream(item.Temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1);
                item.IncomingHash = Digest(input, token, output);
                output.Flush(true);
                output.Position = 0;
                if (output.Length != item.Stamp.Length || Digest(output, token) != item.IncomingHash)
                    throw new IOException(LauncherText.Format("Mod 暂存文件校验失败：{0}", Path.GetFileName(item.Target)));
            }
            withWriteLock(Commit);
            if (!committed) throw new OperationCanceledException();
            return candidates.Select(item => Path.GetFileName(item.Target)).ToArray();
        } finally {
            // A failed rollback retains every unrestored backup. Never recursively delete staging.
            foreach (Candidate item in candidates)
                if (item.Staged is not null) Cleanup(item.Staged.Dispose);
            Cleanup(() => {
                stageOwner.Validate();
                MmcInstancePaths.EnsureNoLinks(stage);
                foreach (Candidate item in candidates) {
                    if (committed && item.OriginalHash is not null) Cleanup(() => retireBackup(item.Backup));
                    if (item.Staged is not null && !item.Published) Cleanup(() => File.Delete(item.Temporary));
                }
                if (!Directory.EnumerateFileSystemEntries(stage).Any()) Directory.Delete(stage);
            });
        }

        void CheckFolders() {
            root.Validate();
            destination?.Validate();
            if (!Directory.Exists(game) || !Names.Equals(game, MmcCanonicalPaths.ForTrustedRoot(logical)))
                throw new IOException(LauncherText.Get("游戏目录已变化，请重新安装 Mod。"));
            MmcInstancePaths.EnsureNoLinks(stage);
            MmcInstancePaths.EnsureNoLinks(mods);
        }

        void Commit() {
            CheckAllowed(token);
            CheckFolders();
            using var lease = ResourceUpdateLocks.BeginReplace(candidates.Select(item => item.Target));
            CheckAllowed(token);
            CheckFolders();
            Directory.CreateDirectory(mods);
            destination ??= Applications.DirectoryBinding.Capture(mods);
            int attempted = 0;
            try {
                foreach (Candidate item in candidates) {
                    CheckAllowed(token);
                    destination.Validate();
                    stageOwner.Validate();
                    MmcInstancePaths.EnsureNoLinks(stage);
                    MmcInstancePaths.EnsureNoLinks(mods);
                    if (RegularFile(item.Target) != (item.OriginalHash is not null) ||
                        item.OriginalHash is not null && Digest(item.Target, token) != item.OriginalHash || RegularFile(item.Backup))
                        throw new IOException(LauncherText.Format("同名文件已变化，请重新安装 Mod：{0}", Path.GetFileName(item.Target)));
                    CheckAllowed(token);
                    item.Staged!.Dispose();
                    attempted++;
                    if (item.OriginalHash is null) File.Move(item.Temporary, item.Target);
                    else File.Replace(item.Temporary, item.Target, item.Backup);
                    item.Published = true;
                }
                lock (PackGuard.Session) {
                    CheckAllowed(token);
                    committed = true;
                }
            } catch (Exception failure) {
                var errors = new List<Exception> { failure };
                for (int i = attempted - 1; i >= 0; --i) {
                    try { destination.Validate(); stageOwner.Validate(); Restore(candidates[i]); }
                    catch (Exception error) { errors.Add(error); }
                }
                if (errors.Count > 1) throw new AggregateException(LauncherText.Format("部分 Mod 未能自动恢复，请检查原件和备份：{0}", stage), errors);
                throw;
            }
        }
    }

    private static void Restore(Candidate item) {
        MmcInstancePaths.EnsureNoLinks(item.Backup);
        MmcInstancePaths.EnsureNoLinks(item.Target);
        // ReplaceFile may already have moved the old file to the backup on an error.
        bool backup = item.OriginalHash is not null && RegularFile(item.Backup);
        if (!item.Published && !backup) return;
        bool exists = RegularFile(item.Target);
        if (exists && Digest(item.Target, CancellationToken.None) != item.IncomingHash)
            throw new IOException(LauncherText.Format("已保留外部修改的 Mod：{0}", item.Target));
        if (item.OriginalHash is null) {
            if (exists) File.Delete(item.Target);
            return;
        }
        if (!backup || Digest(item.Backup, CancellationToken.None) != item.OriginalHash)
            throw new IOException(LauncherText.Format("原文件备份已变化：{0}", item.Backup));
        if (exists) File.Replace(item.Backup, item.Target, null);
        else File.Move(item.Backup, item.Target);
    }

    private static string Absolute(string path) {
        if (!Path.IsPathFullyQualified(path)) throw new IOException(LauncherText.Get("请选择完整的 Mod 文件路径。"));
        return Path.GetFullPath(PathUtils.RemoveExtendedPrefix(path));
    }

    private static string TargetName(string name) {
        string enabled = ModFileNames.EnabledPath(name);
        bool disabled = enabled != name;
        if (disabled && enabled.Length != 0 && !enabled.Contains('.')) enabled += ".jar";
        string extension = Path.GetExtension(enabled);
        if (extension.Length == enabled.Length || !(Names.Equals(extension, ".jar") || Names.Equals(extension, ".litemod") ||
            disabled && Names.Equals(extension, ".zip"))) throw new IOException(LauncherText.Format("不支持的 Mod 文件名：{0}", name));
        MmcInstancePaths.ValidateSegments(enabled);
        return enabled;
    }

    private static bool RegularFile(string path) {
        if (MmcInstancePaths.Attributes(path) is not { } attributes) return false;
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException(LauncherText.Format("无法安装到目录或链接文件：{0}", path));
        return true;
    }

    private static void CheckAllowed(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        PackGuard.ThrowIfLocked(PackFeature.Mods);
    }

    // Hash the source while streaming it to the same-volume candidate. Verification
    // reads back the staged bytes without opening the user's source a second time.
    private static string Digest(string path, CancellationToken token) {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        return Digest(input, token);
    }

    private static string Digest(FileStream input, CancellationToken token, FileStream? output = null) {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try {
            while (true) {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer);
                if (count == 0) break;
                FileTaskProgress.RecordRead(count);
                digest.AppendData(buffer, 0, count);
                if (output is null) continue;
                output.Write(buffer, 0, count);
                FileTaskProgress.RecordWrite(count);
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        } finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static void Cleanup(Action action) {
        try { action(); }
        catch (Exception error) { Logger.Warn(error, "清理 Mod 安装暂存文件失败"); }
    }
}
