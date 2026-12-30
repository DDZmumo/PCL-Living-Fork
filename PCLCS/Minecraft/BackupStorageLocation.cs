// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLCS.Platform;

namespace PCLCS;

public interface IBackupStoragePreference {
    string? Read();
    // A failed write must keep the previous value, or report an uncertain commit.
    void Write(string root, string? expected);
}
public sealed class BackupStoragePreferenceUncertainException : IOException {
    public BackupStoragePreferenceUncertainException(Exception error) : base("存储位置保存结果无法确认，原目录和新目录的数据均已保留，请重启后检查。", error) { }
}

public sealed class BackupStorageLinkException : IOException {
    public string BlockedPath { get; }
    internal BackupStorageLinkException(string path) : base(LauncherText.Format(
        IsProfileRedirect(path) ? "本机用户资料路径经过重定向，无法安全访问备份：{0}" : "备份路径中存在链接或重解析点：{0}", path)) {
        BlockedPath = path;
    }
    private static bool IsProfileRedirect(string path) {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            local.StartsWith(path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class BackupStorageMoveResult {
    public string PreviousRoot = "", Root = "";
    public int Files;
    public long Bytes;
    public bool CleanupComplete;
}

/// <summary>The directories selected before confirmation, independent of the currently displayed page.</summary>
public sealed class BackupStorageChange {
    internal BackupStorageLocation Location { get; }
    internal BackupStorageLinkException? Obstruction { get; }
    private readonly DirectoryBinding target;
    private readonly BackupDirectory[] sources;
    public string Source { get; }
    public string Target => target.LogicalPath;
    public bool Recovery => Obstruction is not null;

    internal BackupStorageChange(BackupStorageLocation location, string source, string destination,
        BackupStorageLinkException? obstruction, IEnumerable<string> roots) {
        Location = location;
        Source = source;
        Obstruction = obstruction;
        target = DirectoryBinding.Capture(destination);
        sources = roots.Select(path => new BackupDirectory(path)).ToArray();
    }

    internal void VerifyTarget() {
        target.Validate();
        MmcInstancePaths.EnsureNoLinks(Target);
    }
    internal void VerifyCleanup(string relative) {
        sources[0].Validate();
        var category = Path.Combine(Source, relative.Split(Path.DirectorySeparatorChar)[0]);
        foreach (var binding in sources.Skip(1))
            if (binding.Matches(category)) binding.Validate();
    }
    internal void Verify() {
        VerifyTarget();
        foreach (var source in sources) source.Validate();
        Location.VerifySource(this);
    }
    internal BackupStorageMoveResult Commit(CancellationToken token, Action<double>? progress, Action? beforeCommit, Action? validateAdmission = null) =>
        Location.Commit(this, token, progress, beforeCommit, validateAdmission);
}

/// <summary>Relocates only published world-backup and environment-history stores.
/// The host holds both engine gates throughout a move. The original profile
/// directory and other personal data are not part of the transaction.</summary>
public sealed class BackupStorageLocation {
    private static readonly string[] Categories = { "world-backups", "environment-history" };
    private readonly object gate = new();
    private readonly string profileRoot, configPath;
    private string currentRoot;
    private BackupDirectory? currentBinding;
    private byte[]? configuration;
    private readonly IBackupStoragePreference? preference;
    private string? expectedPreference;
    private volatile BackupStorageLinkException? blocked;
    private int moving;
    internal bool IsBlocked => blocked is not null;
    public string Root => blocked is { } error ? throw error : Volatile.Read(ref currentRoot);

    // Only settings may inspect a blocked location. Engines still fail closed.
    public static BackupStorageLocation OpenForSettings(string profileRoot, IBackupStoragePreference? preference) =>
        new(profileRoot, preference, true);

    public BackupStorageLocation(string profileRoot) : this(profileRoot, null) { }
    public BackupStorageLocation(string profileRoot, IBackupStoragePreference? preference) : this(profileRoot, preference, false) { }
    private BackupStorageLocation(string profileRoot, IBackupStoragePreference? preference, bool forSettings) {
        this.profileRoot = Full(profileRoot);
        this.preference = preference;
        configPath = Path.Combine(this.profileRoot, "backup-storage.json");
        currentRoot = this.profileRoot;
        expectedPreference = preference?.Read();
        try {
            Load();
            currentBinding = new BackupDirectory(currentRoot);
        }
        catch (BackupStorageLinkException error) when (forSettings && preference is not null) { blocked = error; }
    }

    private void Load() {
        if (expectedPreference is not null) {
            currentRoot = Full(expectedPreference);
            NoLinks(currentRoot);
            return;
        }
        NoLinks(configPath);
        if (Directory.Exists(configPath)) throw new IOException("备份位置配置被同名文件夹占用，请检查 backup-storage.json。");
        if (File.Exists(configPath)) {
            if (new FileInfo(configPath).Length > 65536) throw new IOException("备份位置配置过大。");
            configuration = File.ReadAllBytes(configPath);
            JObject data;
            try { data = JObject.Parse(new UTF8Encoding(false, true).GetString(configuration), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (Exception error) when (error is Newtonsoft.Json.JsonException or DecoderFallbackException) { throw new IOException("备份位置配置损坏，请检查 backup-storage.json。", error); }
            if ((int?)data["schema"] != 1 || data["root"]?.Type != JTokenType.String) throw new IOException("备份位置配置无效。");
            currentRoot = Full(data["root"]!.ToString());
            NoLinks(currentRoot);
            // Read the former JSON once for compatibility. The dedicated store
            // is authoritative after import; future moves never rewrite JSON.
            if (preference is not null) { preference.Write(currentRoot, null); expectedPreference = currentRoot; }
        } else currentRoot = this.profileRoot;
    }

    private static string Full(string path) {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new IOException("请选择绝对路径形式的存储目录。");
        string full = Path.GetFullPath(path);
        return full.Length == Path.GetPathRoot(full)!.Length ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
    private static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static StringComparer Comparer => LegacyMinecraftInstanceLocks.PathComparer;
    private static bool Same(string left, string right) => string.Equals(left, right, Comparison);
    private static bool Inside(string path, string parent) => path.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, Comparison);
    private static void NoLinks(string path) {
        // Inspect parents first, without probing any child through a link.
        var chain = new Stack<string>();
        for (string? item = Path.GetFullPath(path); !string.IsNullOrEmpty(item); item = Path.GetDirectoryName(item))
            chain.Push(item!);
        foreach (string current in chain) {
            try {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new BackupStorageLinkException(current);
            } catch (FileNotFoundException) { return; }
              catch (DirectoryNotFoundException) { return; }
        }
    }
    private sealed class Item {
        public string Relative = "", Hash = "";
        public long Bytes, WriteTicks;
    }
    private static List<string> Directories(string root, CancellationToken token, List<Item> files) {
        List<string> folders = new();
        foreach (string category in Categories) {
            string start = Path.Combine(root, category);
            NoLinks(start);
            if (!Directory.Exists(start)) { if (File.Exists(start)) throw new IOException("备份存储目录被同名文件占用。"); continue; }
            Stack<string> pending = new(); pending.Push(start);
            while (pending.Count != 0) {
                token.ThrowIfCancellationRequested();
                string folder = pending.Pop(); NoLinks(folder);
                folders.Add(folder.Substring(root.TrimEnd(Path.DirectorySeparatorChar).Length + 1));
                foreach (string path in Directory.EnumerateFileSystemEntries(folder)) {
                    token.ThrowIfCancellationRequested(); NoLinks(path);
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(path);
                    else {
                        if (category == "world-backups" && Path.GetFileName(folder).Equals("transactions", Comparison) &&
                            Path.GetExtension(path).Equals(".json", Comparison))
                            throw new IOException("请先完成未结束的存档恢复操作，再迁移备份。");
                        FileInfo info = new(path);
                        files.Add(new Item { Relative = path.Substring(root.TrimEnd(Path.DirectorySeparatorChar).Length + 1), Bytes = info.Length, WriteTicks = info.LastWriteTimeUtc.Ticks });
                    }
                }
            }
        }
        return folders;
    }
    private static string Digest(Stream input, CancellationToken token) {
        using SHA256 algorithm = SHA256.Create();
        byte[] buffer = new byte[131072];
        while (true) {
            token.ThrowIfCancellationRequested(); int count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            FileTaskProgress.RecordRead(count); algorithm.TransformBlock(buffer, 0, count, buffer, 0);
        }
        algorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return BitConverter.ToString(algorithm.Hash!).Replace("-", "");
    }
    private static bool Matches(string root, Item item, CancellationToken token, bool requireWriteTime = true) {
        string path = Path.Combine(root, item.Relative); NoLinks(path);
        if (!File.Exists(path)) return false;
        var info = new FileInfo(path);
        if (info.Length != item.Bytes || (requireWriteTime && info.LastWriteTimeUtc.Ticks != item.WriteTicks)) return false;
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Digest(input, token) == item.Hash;
    }
    private static bool RemoveCopied(string root, List<Item> files, List<string> folders, CancellationToken token, Action<string> validate) {
        bool complete = true;
        foreach (Item item in files) {
            if (token.IsCancellationRequested) return false;
            string path = Path.Combine(root, item.Relative);
            try {
                validate(item.Relative);
                NoLinks(path); if (!File.Exists(path)) continue;
                var status = SafeHandleDeletion.TryVerifyAndDelete(path, held => {
                    bool matches = held.Length == item.Bytes && Digest(held, token) == item.Hash;
                    validate(item.Relative);
                    return matches;
                }, out _);
                if (status != HandleDeleteStatus.Deleted) complete = false;
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { complete = false; }
        }
        foreach (string name in folders.OrderByDescending(name => name.Length)) {
            string folder = Path.Combine(root, name);
            if (token.IsCancellationRequested) return false;
            try { validate(name); NoLinks(folder); if (Directory.Exists(folder)) Directory.Delete(folder, false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return complete;
    }
    private void Persist(string target) {
        if (preference is not null) {
            preference.Write(target, expectedPreference);
            expectedPreference = target;
            Volatile.Write(ref currentRoot, target);
            return;
        }
        byte[] content = Encoding.UTF8.GetBytes(new JObject(new JProperty("schema", 1), new JProperty("root", target)).ToString());
        NoLinks(configPath);
        if (configuration is not null) LocalGameDataStore.AtomicWrite(configPath, content, LocalGameDataStore.Hash(configuration), false);
        else {
            Directory.CreateDirectory(profileRoot);
            string temporary = configPath + ".pcl-write-" + Guid.NewGuid().ToString("N");
            try {
                using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(content, 0, content.Length); output.Flush(true); }
                File.Move(temporary, configPath);
            } finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        configuration = content;
        Volatile.Write(ref currentRoot, target);
    }

    private void VerifyPreference() {
        if (preference is not null) {
            if (!string.Equals(preference.Read(), expectedPreference, StringComparison.Ordinal))
                throw new IOException("备份位置已改变，请刷新后重试。");
            if (expectedPreference is not null) return;
        }
        NoLinks(configPath);
        if (Directory.Exists(configPath) || (configuration == null ? File.Exists(configPath) :
            !File.Exists(configPath) || new FileInfo(configPath).Length != configuration.Length ||
            !File.ReadAllBytes(configPath).AsSpan().SequenceEqual(configuration)))
            throw new IOException("备份位置配置已变化，请重新检查。");
    }

    public string CheckedRoot() {
        lock (gate) {
            string root = Root;
            VerifyPreference();
            NoLinks(root);
            foreach (string category in Categories) NoLinks(Path.Combine(root, category));
            if (!Same(root, profileRoot) && !Directory.Exists(root))
                throw new IOException("当前备份目录不可用，请先连接原存储设备。");
            currentBinding?.Validate(root);
            return root;
        }
    }

    private static string EmptyDestination(string source, string destination) {
        string target = Full(destination);
        if (Same(target, Path.GetPathRoot(target)!))
            throw new IOException("不能直接使用磁盘根目录作为备份位置。请先新建一个专用空文件夹，例如 " + Path.Combine(target, "PCLLF-Backups") + "，再选择该文件夹。");
        if (Same(source, target) || Inside(source, target) || Inside(target, source)) throw new IOException("新旧备份位置不能互相包含。");
        NoLinks(target);
        if (!Directory.Exists(target) || Directory.EnumerateFileSystemEntries(target).Any())
            throw new IOException("请选择一个已存在的空文件夹，已有数据不会被覆盖。");
        return target;
    }

    public string ValidateDestination(string destination) {
        lock (gate) {
            string source = CheckedRoot();
            if (Same(source, Full(destination))) return source;
            return EmptyDestination(source, destination);
        }
    }

    // Recheck the exact obstruction shown at confirmation. Never follow it to
    // read old metadata, copy files or perform cleanup during recovery.
    public string ValidateRecovery(string destination, BackupStorageLinkException obstruction) {
        lock (gate) {
            if (preference is null) throw obstruction;
            string path = obstruction.BlockedPath;
            if (Same(path, configPath) || Inside(configPath, path) || Same(path, currentRoot) ||
                Inside(currentRoot, path) || Inside(path, currentRoot)) {
                try { NoLinks(path); }
                catch (BackupStorageLinkException error) when (Same(error.BlockedPath, path)) {
                    return EmptyDestination(currentRoot, destination);
                }
            }
            throw new IOException(LauncherText.Get("备份路径已变化，请重新选择。"));
        }
    }

    public BackupStorageChange PrepareChange(string destination, BackupStorageLinkException? obstruction = null) {
        lock (gate) {
            string target = obstruction == null ? ValidateDestination(destination) : ValidateRecovery(destination, obstruction);
            // Never traverse the blocked source, even while preparing the confirmation.
            var roots = obstruction == null ? Categories.Select(c => Path.Combine(currentRoot, c)).Prepend(currentRoot) : [];
            return new(this, currentRoot, target, obstruction, roots);
        }
    }

    internal void VerifySource(BackupStorageChange plan) {
        if (!Same(currentRoot, plan.Source)) throw new IOException("原备份位置已改变，请重新选择。");
        if (plan.Obstruction is null) _ = CheckedRoot();
        else _ = ValidateRecovery(plan.Target, plan.Obstruction);
    }

    public BackupStorageMoveResult UseEmptyFolder(string destination, BackupStorageLinkException obstruction, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        return PrepareChange(destination, obstruction).Commit(token, null, null);
    }

    public BackupStorageMoveResult MoveTo(string destination, CancellationToken token, Action<double>? progress = null, Action? beforeCommit = null) {
        token.ThrowIfCancellationRequested();
        return PrepareChange(destination).Commit(token, progress, beforeCommit);
    }

    internal BackupStorageMoveResult Commit(BackupStorageChange plan, CancellationToken token, Action<double>? progress,
        Action? beforeCommit, Action? validateAdmission) {
        if (Interlocked.CompareExchange(ref moving, 1, 0) != 0) throw new IOException("备份位置正在迁移。");
        try { return CommitCore(plan, token, progress, beforeCommit, validateAdmission); }
        finally { Volatile.Write(ref moving, 0); }
    }
    private BackupStorageMoveResult CommitCore(BackupStorageChange plan, CancellationToken token, Action<double>? progress,
        Action? beforeCommit, Action? validateAdmission) {
        lock (gate) {
            token.ThrowIfCancellationRequested();
            plan.Verify();
            string source = plan.Source, target = plan.Target;
            if (plan.Obstruction is not null) {
                beforeCommit?.Invoke();
                token.ThrowIfCancellationRequested();
                plan.Verify();
                validateAdmission?.Invoke();
                Persist(target);
                try {
                    plan.VerifyTarget();
                    VerifyPreference();
                    currentBinding = new BackupDirectory(target);
                    blocked = null;
                } catch (Exception error) { throw new BackupStoragePreferenceUncertainException(error); }
                return new BackupStorageMoveResult { PreviousRoot = source, Root = target };
            }
            _ = ValidateDestination(target);
            var result = new BackupStorageMoveResult { PreviousRoot = source, Root = target, CleanupComplete = true };
            if (Same(source, target)) return result;
            List<Item> files = new(); List<string> folders = Directories(source, token, files);
            long total = 0; foreach (Item item in files) total = checked(total + item.Bytes);
            result.Files = files.Count; result.Bytes = total;
            string stage = Path.Combine(target, ".pcl-backup-move-" + Guid.NewGuid().ToString("N"));
            List<Item> copied = new(); List<string> created = new();
            Dictionary<string, DirectoryIdentity> published = new(Comparer);
            bool committed = false;
            plan.Verify();
            Directory.CreateDirectory(stage);
            var staging = DirectoryBinding.Capture(stage);
            void CheckStage() { plan.VerifyTarget(); staging.Validate(); NoLinks(stage); }
            void VerifyPublished(string category) {
                plan.VerifyTarget();
                string folder = Path.Combine(target, category);
                NoLinks(folder);
                if (published[category] != DirectoryIdentity.Read(folder))
                    throw new IOException("已复制的备份目录被替换，已保留原数据。");
            }
            try {
                long done = 0;
                foreach (string folder in folders) {
                    token.ThrowIfCancellationRequested();
                    NoLinks(Path.Combine(source, folder));
                    string output = Path.Combine(stage, folder);
                    NoLinks(output);
                    Directory.CreateDirectory(output);
                    created.Add(folder);
                }
                foreach (Item item in files) {
                    token.ThrowIfCancellationRequested(); string from = Path.Combine(source, item.Relative), to = Path.Combine(stage, item.Relative);
                    CheckStage();
                    NoLinks(from); NoLinks(to);
                    bool createdOutput = false;
                    long countBytes = 0;
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    try {
                        using (FileStream input = new(from, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (FileStream output = new(to, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                            createdOutput = true;
                            byte[] buffer = new byte[131072];
                            while (true) {
                                token.ThrowIfCancellationRequested(); int count = input.Read(buffer, 0, buffer.Length); if (count == 0) break;
                                output.Write(buffer, 0, count); hash.AppendData(buffer, 0, count); countBytes += count; done += count;
                                FileTaskProgress.RecordRead(count); FileTaskProgress.RecordWrite(count); progress?.Invoke(0.7 * done / Math.Max(1.0, total));
                            }
                            output.Flush(true);
                            item.Hash = Convert.ToHexString(hash.GetCurrentHash());
                            if (countBytes != item.Bytes) throw new IOException("迁移期间源备份文件发生变化，已停止切换位置。");
                        }
                    } catch {
                        if (createdOutput) {
                            CheckStage();
                            NoLinks(to);
                            string partial = Convert.ToHexString(hash.GetCurrentHash());
                            SafeHandleDeletion.TryVerifyAndDelete(to, held => {
                                CheckStage();
                                return held.Length == countBytes && Digest(held, CancellationToken.None) == partial;
                            }, out _);
                        }
                        throw;
                    }
                    CheckStage(); NoLinks(to);
                    copied.Add(item); File.SetLastWriteTimeUtc(to, new DateTime(item.WriteTicks, DateTimeKind.Utc));
                    if (!Matches(stage, item, token, false)) throw new IOException("新目录中的备份校验失败，原目录保持有效。");
                }
                progress?.Invoke(0.9);
                beforeCommit?.Invoke();
                token.ThrowIfCancellationRequested();
                plan.Verify();
                CheckStage();
                void VerifyTree(string root, bool original) {
                    List<Item> latest = new();
                    var latestFolders = Directories(root, token, latest);
                    if (!new HashSet<string>(folders, Comparer).SetEquals(latestFolders) || latest.Count != files.Count ||
                        !new HashSet<string>(files.Select(item => item.Relative), Comparer).SetEquals(latest.Select(item => item.Relative)) ||
                        files.Any(item => !Matches(root, item, token, original)))
                        throw new IOException("迁移期间备份内容发生变化，原目录保持有效。");
                }
                VerifyTree(source, true);
                VerifyTree(stage, false);
                plan.Verify();
                CheckStage();
                if (Directory.EnumerateFileSystemEntries(target).Any(path => !Same(path, stage)))
                    throw new IOException("目标目录出现其他文件，已停止迁移。");
                token.ThrowIfCancellationRequested();
                foreach (string category in Categories) if (Directory.Exists(Path.Combine(stage, category))) {
                    string folder = Path.Combine(stage, category);
                    var identity = DirectoryIdentity.Read(folder);
                    Directory.Move(folder, Path.Combine(target, category));
                    published.Add(category, identity);
                    VerifyPublished(category);
                }
                plan.Verify();
                token.ThrowIfCancellationRequested();
                validateAdmission?.Invoke();
                try {
                    Persist(target);
                    committed = true;
                    plan.VerifyTarget();
                    currentBinding = new BackupDirectory(target);
                    VerifyPreference();
                    foreach (string category in published.Keys) VerifyPublished(category);
                    if (!token.IsCancellationRequested) VerifyTree(target, false);
                }
                catch (BackupStoragePreferenceUncertainException) {
                    // A pointer may already refer to target. Preserve both copies.
                    committed = true;
                    throw;
                }
                catch (OperationCanceledException) when (committed && token.IsCancellationRequested) {
                    result.CleanupComplete = false;
                    return result;
                }
                catch (Exception error) when (committed) { throw new BackupStoragePreferenceUncertainException(error); }
                // After the durable pointer commits, cancellation only stops cleanup.
                // New data is already complete and the active root must stay at target.
                result.CleanupComplete = RemoveCopied(source, files, folders, token, relative => {
                    plan.VerifyCleanup(relative);
                    foreach (string category in published.Keys) VerifyPublished(category);
                });
                return result;
            } finally {
                if (!committed) {
                    foreach (string category in published.Keys) {
                        var subset = copied.Where(item => item.Relative.StartsWith(category + Path.DirectorySeparatorChar, Comparison)).ToList();
                        RemoveCopied(target, subset, created.Where(name => Same(name, category) || name.StartsWith(category + Path.DirectorySeparatorChar, Comparison)).ToList(),
                            CancellationToken.None, _ => VerifyPublished(category));
                    }
                }
                // Delete only files produced by this operation, never a foreign tree.
                RemoveCopied(stage, copied, created, CancellationToken.None, _ => CheckStage());
                try { CheckStage(); if (Directory.Exists(stage)) Directory.Delete(stage, false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
