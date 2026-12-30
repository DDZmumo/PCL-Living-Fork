// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;

namespace PCLCS;

public enum LocalModAction { Enable, Disable, Recycle, DeletePermanently }

/// <summary>One background batch. Logical names identify rows. Only verified physical paths are modified.</summary>
public sealed class LocalModFileBatch {
    public sealed record Change(string Source, string Target, bool Merged);
    private sealed record Destination(string Name, string Path, LocalResourceFileIdentity? Existing);
    private sealed record Candidate(string Source, string PhysicalSource, LocalResourceFileIdentity Original, Destination? Move);

    private static LocalResourceFileIdentity? RegularFile(string path) {
        var attributes = MmcInstancePaths.Attributes(path);
        if (attributes is null) return null;
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException(LauncherText.Format("无法修改目录或链接文件：{0}", Path.GetFileName(path)));
        return LocalResourceFileIdentity.Read(new FileInfo(path));
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly string logicalGame, physicalGame, physicalMods;
    private readonly LocalModAction action;
    private readonly List<Candidate> candidates = [];
    private readonly List<Change> applied = [], conflicts = [];
    private readonly List<string> removed = [];
    public IReadOnlyList<string> Removed => removed;
    public bool Changed => applied.Count != 0 || removed.Count != 0;
    public IReadOnlyList<Change> Applied => applied;
    public IReadOnlyList<Change> Conflicts => conflicts;
    public string? Failure { get; private set; }
    public bool NeedsRescan { get; private set; }
    public string[] Sources => candidates.Select(item => item.Source).ToArray();

    public LocalModFileBatch(string gameFolder, IEnumerable<string> sources, LocalModAction action, CancellationToken token) {
        CheckAllowed(token);
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        this.action = action;
        logicalGame = Path.TrimEndingDirectorySeparator(Absolute(gameFolder));
        physicalGame = MmcCanonicalPaths.ForTrustedRoot(logicalGame);
        physicalMods = Path.Combine(physicalGame, "mods");
        CheckRoot();
        string logicalMods = Path.Combine(logicalGame, "mods");
        foreach (string source in sources.Distinct(Names)) {
            token.ThrowIfCancellationRequested();
            try {
                string relative = Path.GetRelativePath(logicalMods, Absolute(source));
                MmcInstancePaths.ValidateSegments(relative);
                string? directory = Path.GetDirectoryName(relative);
                bool currentlyEnabled = Names.Equals(ModFileNames.EnabledPath(relative), relative);
                if ((!string.IsNullOrEmpty(directory) && !ModFileDiscovery.IsLegacyVersion(directory)) ||
                    !ModFileDiscovery.IsModFile(relative) || (action == LocalModAction.Enable && currentlyEnabled) ||
                    (action == LocalModAction.Disable && !currentlyEnabled))
                    throw new IOException(LauncherText.Get("Mod 路径或状态已变化，请刷新列表。"));
                string file = Path.Combine(physicalMods, relative);
                MmcInstancePaths.EnsureNoLinks(file);
                var stamp = RegularFile(file) ?? throw new FileNotFoundException(LauncherText.Get("Mod 文件已移动或删除。"), source);
                if (action is LocalModAction.Recycle or LocalModAction.DeletePermanently) {
                    candidates.Add(new(source, file, stamp, null));
                    continue;
                }
                string target = action == LocalModAction.Enable ? ModFileNames.EnabledPath(file) :
                    file + (MmcInstancePaths.Attributes(file + ".old") is null ? ".disabled" : ".old");
                string destination = Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileName(target));
                candidates.Add(new(source, file, stamp, new(destination, target, RegularFile(target))));
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Fail(source, error);
            }
        }
    }

    // The caller owns the instance lease. No callbacks into WPF while holding either lease.
    public void Commit(Action validateDependencies, CancellationToken token) {
        CheckAllowed(token);
        CheckRoot();
        using var lease = ResourceUpdateLocks.BeginStatusChange(candidates.Select(item => item.PhysicalSource));
        CheckAllowed(token);
        CheckRoot();
        validateDependencies();
        var published = new HashSet<string>(Names);
        foreach (var item in candidates) {
            CheckAllowed(token);
            try {
                MmcInstancePaths.EnsureNoLinks(item.PhysicalSource);
                if (RegularFile(item.PhysicalSource) != item.Original) {
                    NeedsRescan = true;
                    throw new IOException(LauncherText.Get("Mod 文件已变化，请重新执行操作。"));
                }
                if (item.Move is not { } target) {
                    CheckAllowed(token);
                    if (FileUtils.Delete(item.PhysicalSource, action == LocalModAction.Recycle) is null)
                        throw new FileNotFoundException(LauncherText.Get("Mod 文件已移动或删除。"), item.Source);
                    removed.Add(item.Source);
                    continue;
                }
                var existing = RegularFile(target.Path);
                if (existing != target.Existing && !published.Contains(target.Path)) {
                    NeedsRescan = true;
                    throw new IOException(LauncherText.Get("Mod 文件已变化，请重新执行操作。"));
                }
                if (existing is null) {
                    lock (PackGuard.Session) {
                        CheckAllowed(token);
                        MmcInstancePaths.EnsureNoLinks(item.PhysicalSource);
                        // The no-overwrite move rejects a late target, including a link.
                        File.Move(item.PhysicalSource, target.Path);
                    }
                    published.Add(target.Path);
                } else if (!Merge(item, target.Path, token)) {
                    conflicts.Add(new(item.Source, target.Name, false));
                    continue;
                }
                applied.Add(new(item.Source, target.Name, existing is not null));
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Fail(item.Source, error);
            }
        }
    }

    private void CheckRoot() {
        if (!Names.Equals(physicalGame, MmcCanonicalPaths.ForTrustedRoot(logicalGame)) ||
            !MmcInstancePaths.CheckDirectoryRole(physicalMods))
            throw new IOException(LauncherText.Get("游戏目录已变化，请刷新 Mod 列表。"));
    }

    private static string Absolute(string path) {
        if (!Path.IsPathFullyQualified(path)) throw new IOException(LauncherText.Get("Mod 文件路径不完整。"));
        return Path.GetFullPath(PathUtils.RemoveExtendedPrefix(path));
    }

    private void Fail(string path, Exception error) {
        Logger.Warn(error, $"修改 Mod 文件失败（{path}）");
        Failure ??= (error.HResult & 0xffff) is 32 or 33
            ? LauncherText.Get("Mod 文件被占用，请关闭正在运行的游戏后再试。") : error.Message;
        NeedsRescan |= error is FileNotFoundException or DirectoryNotFoundException;
    }

    private static void CheckAllowed(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        PackGuard.ThrowIfLocked(PackFeature.Mods);
    }

    private static bool Merge(Candidate item, string target, CancellationToken token) {
        // Keep the surviving file pinned. The verified source handle is also the deletion handle.
        using var destination = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        MmcInstancePaths.EnsureNoLinks(target);
        if (OperatingSystem.IsWindows() && !Names.Equals(MmcCanonicalPaths.ForHandle(destination.SafeFileHandle), target))
            throw new IOException(LauncherText.Get("目标 Mod 的实际路径已变化，请刷新列表。"));
        bool entered = false;
        try {
            var status = SafeHandleDeletion.TryVerifyAndDelete(item.PhysicalSource, original => {
                if (original.Length != destination.Length) return false;
                Span<byte> left = stackalloc byte[4096], right = stackalloc byte[4096];
                int length;
                while ((length = original.Read(left)) > 0) {
                    token.ThrowIfCancellationRequested();
                    destination.ReadExactly(right[..length]);
                    if (!left[..length].SequenceEqual(right[..length])) return false;
                }
                // Only the final disposition needs to exclude policy changes, never the comparison.
                Monitor.Enter(PackGuard.Session, ref entered);
                CheckAllowed(token);
                return true;
            }, out string? reason);
            return status switch {
                HandleDeleteStatus.Deleted => true,
                HandleDeleteStatus.ContentMismatch => false,
                HandleDeleteStatus.NotFound => throw new FileNotFoundException(LauncherText.Get("Mod 文件已移动或删除。"), item.Source),
                _ => throw new IOException(reason ?? LauncherText.Get("无法合并 Mod 文件。"))
            };
        } finally {
            if (entered) Monitor.Exit(PackGuard.Session);
        }
    }
}
