// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class WorldBackupEngine<TInstance> where TInstance : class {
    private readonly object summaryGate = new();
    private readonly Dictionary<string, (string Stamp, JObject Point)> summaries = new(StringComparer.OrdinalIgnoreCase);

    public void ClearSummaryCache() { lock (summaryGate) summaries.Clear(); }

    private static string SummaryStamp(string manifest, string archive) {
        string Stamp(string path) {
            FileInfo file = new(path);
            if (!file.Exists) throw new IOException("备份记录或数据已丢失。");
            return file.Length + ":" + file.LastWriteTimeUtc.Ticks + ":" + file.CreationTimeUtc.Ticks;
        }
        return Stamp(manifest) + ":" + Stamp(archive);
    }

    // Display-only summaries. Restore/delete still read and validate the current
    // manifest through Metadata; cached data never authorizes a file operation.
    public List<JObject> Summaries(string gameFolder) {
        string folder = Safe(Store(gameFolder), "points");
        List<JObject> result = new();
        HashSet<string> present = new(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folder)) foreach (string child in Directory.EnumerateDirectories(folder)) {
            string id = Path.GetFileName(child);
            if (!Regex.IsMatch(id, @"\A[a-f0-9]{32}\z")) continue;
            present.Add(child);
            try {
                // Check point/manifest/archive boundaries even when the content is cached.
                string pointFolder = PointFolder(gameFolder, id);
                string manifest = Safe(pointFolder, "manifest.json"), archive = Safe(pointFolder, "world.zip");
                string stamp = SummaryStamp(manifest, archive);
                JObject? point = null;
                lock (summaryGate) if (summaries.TryGetValue(child, out var saved) && saved.Stamp == stamp) point = saved.Point;
                if (point is null) {
                    JObject full = Metadata(gameFolder, id);
                    point = new JObject();
                    foreach (string key in new[] { "schema", "id", "gameFolder", "world", "label", "created", "reason", "bytes", "archiveBytes", "healthy", "description" })
                        if (full[key] is JToken value) point[key] = value.DeepClone();
                    point["fileCount"] = ((JObject)full["files"]!).Count;
                    if (stamp != SummaryStamp(manifest, archive)) continue;
                    lock (summaryGate) {
                        // Keep a bounded stable working set; rotating all entries
                        // would revalidate every point when a library exceeds it.
                        if (summaries.Count < 1024 || summaries.ContainsKey(child)) summaries[child] = (stamp, point);
                    }
                }
                result.Add((JObject)point.DeepClone());
            } catch (Exception ex) {
                lock (summaryGate) summaries.Remove(child);
                host.Warn(ex, "忽略不可读取的存档备份记录：" + id);
            }
        }
        lock (summaryGate) foreach (string old in summaries.Keys.Where(path => string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) && !present.Contains(path)).ToArray()) summaries.Remove(old);
        return result.OrderByDescending(item => item["created"]!.ToObject<DateTime>()).ToList();
    }

    // Public only so LF's existing private reflection/test entry points remain forwarding adapters.
    public JObject Metadata(string gameFolder, string id) {
        string folder = PointFolder(gameFolder, id);
        JObject point = ReadJson(Safe(folder, "manifest.json"));
        if ((int)point["schema"]! != 1 || point["id"]?.ToString() != id || !string.Equals(Full(point["gameFolder"]!.ToString()), Full(gameFolder), StringComparison.OrdinalIgnoreCase))
            throw new IOException("备份记录与当前游戏目录不匹配。");
        WorldName(point["world"]!.ToString());
        _ = point["created"]!.ToObject<DateTime>().ToUniversalTime();
        JObject? files = point["files"] as JObject;
        if (files is null || files.Count > MaxFiles) throw new IOException("备份文件清单无效。");
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (JProperty pair in files.Properties()) {
            Safe(folder, pair.Name);
            if (pair.Name.Contains("\\") || !names.Add(pair.Name) || string.Equals(pair.Name, "session.lock", StringComparison.OrdinalIgnoreCase)) throw new IOException("备份含有重复或无效文件。");
            long length = pair.Value["length"]!.ToObject<long>();
            if (length < 0 || total > long.MaxValue - length || Convert.FromBase64String(pair.Value["sha256"]!.ToString()).Length != 32) throw new IOException("备份文件校验记录无效。");
            total += length;
        }
        JArray? directories = point["directories"] as JArray;
        if (directories is null || directories.Count > MaxFiles) throw new IOException("备份目录清单无效。");
        foreach (JToken directory in directories) {
            string name = directory.ToString();
            Safe(folder, name);
            if (name.Contains("\\") || !names.Add(name)) throw new IOException("备份含有重复的目录或文件。");
        }
        if (point["bytes"]!.ToObject<long>() != total) throw new IOException("备份总大小与文件清单不一致。");
        NoLinks(Safe(folder, "world.zip"));
        if (!File.Exists(Safe(folder, "world.zip"))) throw new IOException("备份数据已丢失。");
        point["healthy"] = false;
        point["description"] = point["world"]!.ToString() + " · " + point["reason"]!.ToString() + " · " + host.FormatSize(total);
        return point;
    }

    public List<JObject> Points(string gameFolder) {
        string folder = Safe(Store(gameFolder), "points");
        List<JObject> result = new();
        if (!Directory.Exists(folder)) return result;
        foreach (string child in Directory.EnumerateDirectories(folder)) {
            string id = Path.GetFileName(child);
            if (!Regex.IsMatch(id, @"\A[a-f0-9]{32}\z")) continue;
            try { result.Add(Metadata(gameFolder, id)); }
            catch (Exception ex) { host.Warn(ex, "忽略不可读取的存档备份记录：" + id); }
        }
        return result.OrderByDescending(item => item["created"]!.ToObject<DateTime>()).ToList();
    }

    public void ReadArchive(string folder, JObject point, CancellationToken token, string? destination = null, Action<double>? progress = null) {
        JObject files = (JObject)point["files"]!;
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Action<long>? copied = FileTaskProgress.Bytes(point["bytes"]!.ToObject<long>(), progress);
        if (destination is not null) {
            foreach (JToken child in (JArray)point["directories"]!) {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Safe(destination, child.ToString()));
            }
        }
        using (FileStream stream = new(Safe(folder, "world.zip"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (ZipArchive archive = new(stream, ZipArchiveMode.Read)) {
        if (archive.Entries.Count != files.Count) throw new IOException("备份压缩包与文件清单不一致。");
        foreach (ZipArchiveEntry entry in archive.Entries) {
            token.ThrowIfCancellationRequested();
            Safe(folder, entry.FullName);
            int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (entry.FullName.Contains("\\") || !seen.Add(entry.FullName) || unixType == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new IOException("备份包含链接或重复文件。");
            JToken? expected = files[entry.FullName];
            if (expected is null || entry.Length != expected["length"]!.ToObject<long>()) throw new IOException("备份包含未记录的文件或大小异常。");
            using Stream input = entry.Open();
            Tuple<long, string> actual;
            if (destination is null) actual = CopyHash(input, null, token, entry.Length, copied);
            else {
                string fileName = Safe(destination, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
                using (FileStream output = new(fileName, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    actual = CopyHash(input, output, token, entry.Length, copied);
                    output.Flush(true);
                }
                File.SetLastWriteTimeUtc(fileName, expected["writeUtc"]!.ToObject<DateTime>().ToUniversalTime());
            }
            if (actual.Item2 != expected["sha256"]!.ToString()) throw new IOException("备份内容校验失败，尚未替换当前世界。");
        }
        }
        progress?.Invoke(1);
    }

    private void MatchTree(string world, JObject point, CancellationToken token, Action<double>? progress = null) {
        JObject files = (JObject)point["files"]!;
        List<string> directories = new();
        Dictionary<string, FileInfo> tree = ScanTree(world, token, directories);
        Action<long>? read = FileTaskProgress.Bytes(point["bytes"]!.ToObject<long>(), progress);
        if (tree.Count != files.Count || !new HashSet<string>(directories, StringComparer.OrdinalIgnoreCase).SetEquals(((JArray)point["directories"]!).Select(item => item.ToString())))
            throw new IOException("当前世界已被其他程序修改，停止恢复以保留当前进度。");
        foreach (KeyValuePair<string, FileInfo> pair in tree) {
            JToken? expected = files[pair.Key];
            if (expected is null) throw new IOException("当前世界已变化，停止恢复。");
            using FileStream input = new(Safe(world, pair.Key), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (CopyHash(input, null, token, expected["length"]!.ToObject<long>(), read).Item2 != expected["sha256"]!.ToString())
                throw new IOException("当前世界已被其他程序修改，停止恢复以保留当前进度。");
        }
        progress?.Invoke(1);
    }

    private enum VerifiedStageCleanupResult {
        Deleted,
        ContentMismatch,
        TransientError
    }

    private static (long Length, string Sha256) HashStreamExact(Stream input) {
        byte[] buffer = new byte[131072];
        long total = 0;
        using SHA256 algorithm = SHA256.Create();
        while (true) {
            int count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            total = checked(total + count);
            algorithm.TransformBlock(buffer, 0, count, buffer, 0);
        }
        algorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return (total, Convert.ToBase64String(algorithm.Hash!));
    }

    // Atomically guards each file against concurrent writers during verification and deletion,
    // distinguishing confirmed external content changes from transient I/O or lock errors.
    private VerifiedStageCleanupResult TryDeleteVerifiedStage(string savesRoot, string stage, JObject point, JObject? journal, string? journalFile, out Exception? error) {
        error = null;
        string expectedStage = Full(stage);
        if (!expectedStage.StartsWith(Full(savesRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("清理目录超出了存档备份范围。");
        if (!Directory.Exists(stage)) return VerifiedStageCleanupResult.Deleted;
        try {
            if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0) {
                error = new IOException("存档备份不支持链接文件或链接目录。");
                return VerifiedStageCleanupResult.ContentMismatch;
            }
        } catch (DirectoryNotFoundException) {
            return VerifiedStageCleanupResult.Deleted;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            error = ex;
            return VerifiedStageCleanupResult.TransientError;
        }

        bool allowPartialDeletion = journal?["stageCleanupStarted"]?.ToObject<bool>() == true;
        JObject expectedFiles = (JObject)point["files"]!;
        HashSet<string> expectedDirectories = new(((JArray)point["directories"]!).Select(item => item.ToString()), StringComparer.OrdinalIgnoreCase);
        List<string> scannedFiles = new();
        List<string> scannedDirectories = new();

        // Step 1: Verify the entire stage tree matches the manifest before deleting anything.
        Stack<string> pending = new();
        pending.Push(expectedStage);
        while (pending.Count > 0) {
            string current = pending.Pop();
            FileSystemInfo[] entries;
            try {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) {
                    error = new IOException("临时存档目录包含链接目录：" + current);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                entries = new DirectoryInfo(current).GetFileSystemInfos();
            } catch (DirectoryNotFoundException ex) {
                error = ex;
                return allowPartialDeletion ? VerifiedStageCleanupResult.TransientError : VerifiedStageCleanupResult.ContentMismatch;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            }
            foreach (FileSystemInfo child in entries) {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) {
                    error = new IOException("临时存档目录包含链接文件或目录：" + child.FullName);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                string relative = child.FullName.Substring(expectedStage.Length + 1).Replace('\\', '/');
                try {
                    Safe(stage, relative);
                } catch (IOException ex) {
                    error = ex;
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                if ((child.Attributes & FileAttributes.Directory) != 0) {
                    if (!expectedDirectories.Contains(relative) || scannedDirectories.Count >= MaxFiles) {
                        error = new IOException("临时存档目录包含未记录的子目录：" + relative);
                        return VerifiedStageCleanupResult.ContentMismatch;
                    }
                    scannedDirectories.Add(relative);
                    pending.Push(child.FullName);
                } else {
                    if (expectedFiles[relative] is null || scannedFiles.Count >= MaxFiles) {
                        error = new IOException("临时存档目录包含未记录的文件：" + relative);
                        return VerifiedStageCleanupResult.ContentMismatch;
                    }
                    scannedFiles.Add(relative);
                }
            }
        }
        if (!allowPartialDeletion && (scannedFiles.Count != expectedFiles.Count || !expectedDirectories.SetEquals(scannedDirectories))) {
            error = new IOException("临时存档目录结构与备份清单不一致。");
            return VerifiedStageCleanupResult.ContentMismatch;
        }
        foreach (string relative in scannedFiles) {
            JToken expected = expectedFiles[relative]!;
            long expectedLength = expected["length"]!.ToObject<long>();
            string expectedSha256 = expected["sha256"]!.ToString();
            string fullPath = Safe(stage, relative);
            try {
                // Omitting FileShare.Write fails immediately if any writer holds a writable handle.
                using FileStream input = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Delete);
                var actual = HashStreamExact(input);
                if (actual.Length != expectedLength || !string.Equals(actual.Sha256, expectedSha256, StringComparison.Ordinal)) {
                    error = new IOException("临时存档文件内容已被外部修改：" + relative);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
            } catch (FileNotFoundException ex) {
                error = ex;
                return VerifiedStageCleanupResult.ContentMismatch;
            } catch (DirectoryNotFoundException ex) {
                error = ex;
                return VerifiedStageCleanupResult.ContentMismatch;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            }
        }

        if (!allowPartialDeletion && journal is not null && journalFile is not null) {
            try {
                journal["stageCleanupStarted"] = true;
                WriteJson(journalFile, journal);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            }
        }

        // Step 2: Re-verify and delete each file while holding an exclusive-to-writers FileShare.Delete handle.
        foreach (string relative in scannedFiles) {
            JToken expected = expectedFiles[relative]!;
            long expectedLength = expected["length"]!.ToObject<long>();
            string expectedSha256 = expected["sha256"]!.ToString();
            string fullPath = Safe(stage, relative);
            try {
                if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0) {
                    error = new IOException("临时存档文件已变为链接：" + relative);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                using FileStream input = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.Delete);
                var actual = HashStreamExact(input);
                if (actual.Length != expectedLength || !string.Equals(actual.Sha256, expectedSha256, StringComparison.Ordinal)) {
                    error = new IOException("清理期间检测到临时存档文件内容变化：" + relative);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                File.Delete(fullPath);
            } catch (FileNotFoundException ex) {
                error = ex;
                return VerifiedStageCleanupResult.ContentMismatch;
            } catch (DirectoryNotFoundException ex) {
                error = ex;
                return VerifiedStageCleanupResult.ContentMismatch;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            }
        }

        // Step 3: Remove directories bottom-up non-recursively; any newly dropped entry triggers ContentMismatch.
        List<string> dirsToDelete = scannedDirectories
            .OrderByDescending(rel => rel.Count(c => c == '/'))
            .ThenByDescending(rel => rel.Length)
            .Select(rel => Safe(stage, rel))
            .ToList();
        dirsToDelete.Add(stage);
        foreach (string dir in dirsToDelete) {
            try {
                if (!Directory.Exists(dir)) continue;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) {
                    error = new IOException("临时存档目录已变为链接：" + dir);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                if (Directory.EnumerateFileSystemEntries(dir).Any()) {
                    error = new IOException("清理期间临时存档目录出现新的外部文件：" + dir);
                    return VerifiedStageCleanupResult.ContentMismatch;
                }
                Directory.Delete(dir, recursive: false);
            } catch (DirectoryNotFoundException) {
            } catch (IOException ex) {
                try {
                    if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) {
                        error = new IOException("清理期间临时存档目录出现新的外部文件：" + dir, ex);
                        return VerifiedStageCleanupResult.ContentMismatch;
                    }
                } catch (IOException) { } catch (UnauthorizedAccessException) { }
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            } catch (UnauthorizedAccessException ex) {
                error = ex;
                return VerifiedStageCleanupResult.TransientError;
            }
        }
        return VerifiedStageCleanupResult.Deleted;
    }

    private string RestorePath(string gameFolder, string transaction, string suffix) {
        PointId(transaction);
        return Safe(gameFolder, "saves/.pcl-world-" + transaction + suffix);
    }
    private string JournalPath(string gameFolder, string transaction) {
        PointId(transaction);
        return Safe(Store(gameFolder), "transactions/" + transaction + ".json");
    }

    // Only roll back data still attributable to this transaction; uncertainty preserves every folder.
    private void RecoverCore(string gameFolder, CancellationToken token) {
        string root = Safe(Store(gameFolder), "transactions");
        if (!Directory.Exists(root)) return;
        foreach (string fileName in Directory.GetFiles(root, "*.json")) {
            token.ThrowIfCancellationRequested();
            string transaction = Path.GetFileNameWithoutExtension(fileName);
            PointId(transaction);
            JObject journal = ReadJson(fileName);
            if (journal["ownerPid"] is not null && journal["ownerStarted"] is not null && journal["ownerPid"]!.ToObject<int>() != Process.GetCurrentProcess().Id &&
                LocalGameDataStore.ProcessMatches(journal["ownerPid"]!.ToObject<int>(), journal["ownerStarted"]!.ToObject<long>()))
                throw new IOException("另一个启动器仍在恢复该存档，请等待操作完成后再启动。");
            if (!string.Equals(Full(journal["gameFolder"]!.ToString()), Full(gameFolder), StringComparison.OrdinalIgnoreCase)) throw new IOException("未完成的恢复记录与当前目录不匹配。");
            string world = WorldFolder(gameFolder, journal["world"]!.ToString()), stage = RestorePath(gameFolder, transaction, ".stage"), previous = RestorePath(gameFolder, transaction, ".before");
            using (FileStream? held = Directory.Exists(world) ? SessionLock(world) : null) { RequireStopped(gameFolder); }
            using (FileStream? held = Directory.Exists(previous) ? SessionLock(previous) : null) { RequireStopped(gameFolder); }
            if (journal["externalWritePreserved"]?.ToObject<bool>() == true) {
                if (Directory.Exists(stage))
                    throw new IOException("之前回滚世界恢复时检测到外部写入，已保留变动目录，请手动核对并移走后再继续：" + stage);
                NoLinks(fileName);
                File.Delete(fileName);
                continue;
            }
            bool complete = journal["complete"]!.ToObject<bool>();
            if (complete) {
                if (!Directory.Exists(world)) throw new IOException("恢复事务缺少目标世界，已保留恢复前目录：" + previous);
                if (Directory.Exists(previous)) DeleteTree(Safe(gameFolder, "saves"), previous);
            } else if (Directory.Exists(previous)) {
                JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                if (Directory.Exists(world)) {
                    MatchTree(world, pointMeta, token);
                    if (Directory.Exists(stage)) throw new IOException("恢复临时目录状态不一致，已保留所有存档。");
                    Directory.Move(world, stage);
                }
                Directory.Move(previous, world);
            } else if (!journal["existed"]!.ToObject<bool>() && Directory.Exists(world)) {
                JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                MatchTree(world, pointMeta, token);
                if (Directory.Exists(stage)) throw new IOException("恢复临时目录状态不一致，已保留所有存档。");
                Directory.Move(world, stage);
            }
            if (Directory.Exists(stage)) {
                JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                VerifiedStageCleanupResult cleanup = TryDeleteVerifiedStage(Safe(gameFolder, "saves"), stage, pointMeta, journal, fileName, out Exception? stageError);
                if (cleanup == VerifiedStageCleanupResult.ContentMismatch) {
                    journal["externalWritePreserved"] = true;
                    journal["preservedStage"] = stage;
                    WriteJson(fileName, journal);
                    throw new IOException("恢复回滚期间检测到存档目录存在外部写入，变动目录已保留，请核对：" + stage, stageError);
                }
                if (cleanup == VerifiedStageCleanupResult.TransientError) {
                    throw new IOException("恢复回滚期间暂时无法校验或清理临时存档目录，已保留目录与恢复记录，请稍后重试：" + stage, stageError);
                }
            }
            NoLinks(fileName);
            File.Delete(fileName);
        }
    }

    public void RecoverPending(string gameFolder, CancellationToken token) {
        lock (Gate) {
            using BusyScope scope = new(this);
            RequireStopped(gameFolder);
            RecoverCore(gameFolder, token);
        }
    }

    public void RecoverBeforeLaunch(string gameFolder, CancellationToken token) {
        lock (Gate) {
            string transactions = Safe(Store(gameFolder), "transactions");
            if (!Directory.Exists(transactions) || !Directory.EnumerateFiles(transactions, "*.json").Any()) return;
            RecoverPending(gameFolder, token);
        }
    }

    public bool HasPendingRecovery(string gameFolder) {
        string folder = Safe(Store(gameFolder), "transactions");
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Any();
    }

    public string? Restore(string gameFolder, string id, int retention, CancellationToken token, Action<int>? beforeCommit = null) =>
        RestoreWithProgress(gameFolder, id, retention, token, null, beforeCommit);

    public string? RestoreWithProgress(string gameFolder, string id, int retention, CancellationToken token, Action<double>? progress, Action<int>? beforeCommit = null) {
        lock (Gate) {
            using BusyScope scope = new(this);
            Retain(retention);
            RequireStopped(gameFolder);
            RecoverCore(gameFolder, token);
            JObject point = Metadata(gameFolder, id);
            string identifier = point["world"]!.ToString(), world = WorldFolder(gameFolder, identifier);
            if (!Directory.Exists(gameFolder)) throw new IOException("游戏目录已不存在，请先恢复或重新选择目录。");
            string transaction = Guid.NewGuid().ToString("N"), stage = RestorePath(gameFolder, transaction, ".stage"), previous = RestorePath(gameFolder, transaction, ".before");
            string journalFile = JournalPath(gameFolder, transaction);
            string? undo = null;
            JObject? journal = null;
            bool moved = false, installed = false, completed = false, journalWritten = false, preserveStage = false, stageExtracted = false;
            try {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(stage);
                ReadArchive(PointFolder(gameFolder, id), point, token, stage, FileTaskProgress.Slice(progress, 0.02, 0.4));
                stageExtracted = true;
                bool existed = Directory.Exists(world);
                if (existed) undo = CaptureCore(gameFolder, identifier, "恢复前自动保存", token, FileTaskProgress.Slice(progress, 0.4, 0.8));
                journal = new(new JProperty("gameFolder", Full(gameFolder)), new JProperty("world", identifier), new JProperty("point", id), new JProperty("undo", undo), new JProperty("existed", existed), new JProperty("complete", false));
                using (Process owner = Process.GetCurrentProcess()) {
                    journal["ownerPid"] = owner.Id;
                    journal["ownerStarted"] = owner.StartTime.ToUniversalTime().Ticks;
                }
                WriteJson(journalFile, journal);
                journalWritten = true;
                beforeCommit?.Invoke(0);
                using (FileStream? held = existed ? SessionLock(world) : null) {
                    RequireStopped(gameFolder);
                    if (existed) MatchTree(world, Metadata(gameFolder, undo!), token, FileTaskProgress.Slice(progress, 0.8, 0.95));
                }
                // Windows cannot move a directory containing a handle held by this process.
                // Commit immediately after validation releases the lock; IsBusy and the owner lock block launcher starts.
                RequireStopped(gameFolder);
                token.ThrowIfCancellationRequested();
                if (existed) { Directory.Move(world, previous); moved = existed; }
                beforeCommit?.Invoke(1);
                token.ThrowIfCancellationRequested();
                Directory.Move(stage, world);
                installed = true;
                beforeCommit?.Invoke(2);
                token.ThrowIfCancellationRequested();
                journal["complete"] = true;
                WriteJson(journalFile, journal);
                completed = true;
                progress?.Invoke(0.98);
            } catch (Exception ex) {
                Exception? preservedWriteError = null;
                bool transientStageCleanupError = false;
                try {
                    if (installed) { NoLinks(world); Directory.Move(world, stage); }
                    if (moved) { NoLinks(previous); Directory.Move(previous, world); }
                    // Verify and delete the isolated stage under per-file FileShare.Delete locks before allowing cleanup.
                    if (stageExtracted && Directory.Exists(stage)) {
                        VerifiedStageCleanupResult cleanup = TryDeleteVerifiedStage(Safe(gameFolder, "saves"), stage, point, journal, journalWritten ? journalFile : null, out Exception? stageError);
                        if (cleanup == VerifiedStageCleanupResult.ContentMismatch) {
                            preserveStage = true;
                            preservedWriteError = stageError;
                            if (journal is not null) {
                                journal["externalWritePreserved"] = true;
                                journal["preservedStage"] = stage;
                                WriteJson(journalFile, journal);
                                journalWritten = true;
                            }
                        } else if (cleanup == VerifiedStageCleanupResult.TransientError) {
                            preserveStage = true;
                            transientStageCleanupError = true;
                            preservedWriteError = stageError;
                        }
                    }
                    if (!preserveStage) {
                        if (journalWritten && File.Exists(journalFile)) File.Delete(journalFile);
                        journalWritten = false;
                    }
                } catch (Exception rollbackError) {
                    throw new IOException("恢复失败且无法自动回滚。原世界和临时数据均已保留，请勿删除 saves 下的 .pcl-world 目录：" + previous, new AggregateException(ex, rollbackError));
                }
                if (preserveStage) {
                    if (transientStageCleanupError) {
                        throw new IOException("回滚世界恢复时暂时无法校验或清理临时存档目录。原世界已还原，临时目录与恢复记录已保留，请稍后重试：" + stage,
                            preservedWriteError is null ? ex : new AggregateException(ex, preservedWriteError));
                    }
                    throw new IOException("回滚世界恢复时检测到恢复期间的新写入或修改。原世界已还原，变动目录与恢复记录已保留，请检查：" + stage,
                        preservedWriteError is null ? ex : new AggregateException(ex, preservedWriteError));
                }
                throw;
            } finally {
                if (!preserveStage && !journalWritten && !stageExtracted && Directory.Exists(stage)) DeleteTree(Safe(gameFolder, "saves"), stage);
            }
            if (completed) {
                // Cleanup failure retains the committed journal for later retry, without reporting a failed restore.
                try { RecoverCore(gameFolder, CancellationToken.None); }
                catch (Exception ex) { host.Warn(ex, "存档已恢复，暂未清理恢复事务目录"); }
                if (undo is not null) Prune(gameFolder, identifier, retention);
                NotifyChanged();
            }
            progress?.Invoke(1);
            return undo;
        }
    }

    public string? DeletePoints(string gameFolder, IEnumerable<string> ids) => DeletePointsWithCancellation(gameFolder, ids, CancellationToken.None);
    public string? DeletePointsWithCancellation(string gameFolder, IEnumerable<string> ids, CancellationToken token) {
        lock (Gate) {
            using BusyScope scope = new(this);
            List<string> selected = ids.Distinct(StringComparer.Ordinal).ToList();
            string root = Store(gameFolder);
            if (selected.Count == 0) return null;
            foreach (string id in selected) Metadata(gameFolder, id);
            string transactions = Safe(root, "transactions");
            if (Directory.Exists(transactions)) foreach (string journalPath in Directory.GetFiles(transactions, "*.json")) {
                JObject journal = ReadJson(journalPath);
                if (selected.Contains(journal["point"]?.ToString()!) || selected.Contains(journal["undo"]?.ToString()!))
                    throw new IOException("选中的备份仍被存档恢复事务使用，请先完成恢复后再删除。");
            }
            PermanentResourceDeletion.Delete(root, selected.Select(id => PointFolder(gameFolder, id)), token);
            NotifyChanged();
            return root;
        }
    }

    public void CleanupDeletedStores(CancellationToken token) {
        lock (Gate) {
            using BusyScope scope = new(this);
            string category = TestRoot ?? host.ProfileAddress("world-backups");
            NoLinks(category);
            if (!Directory.Exists(category)) return;
            foreach (string store in Directory.GetDirectories(category)) {
                token.ThrowIfCancellationRequested();
                if (!Regex.IsMatch(Path.GetFileName(store), @"\A[a-f0-9]{64}\z")) continue;
                try {
                    string deleted = Path.Combine(store, "deleted");
                    if (Directory.Exists(deleted)) PermanentResourceDeletion.Delete(category, new[] { deleted }, token);
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { host.Warn(error, "旧存档备份删除目录暂未清理，下次启动重试"); }
            }
        }
    }
}
