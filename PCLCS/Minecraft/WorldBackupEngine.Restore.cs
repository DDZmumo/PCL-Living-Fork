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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLCS.Platform;

namespace PCLCS;

public sealed partial class WorldBackupEngine<TInstance> where TInstance : class {
    private readonly object summaryGate = new();
    private readonly Dictionary<string, (string Stamp, JObject Point)> summaries;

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
        HashSet<string> present = new(pathComparer);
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
        lock (summaryGate) foreach (string old in summaries.Keys.Where(path => string.Equals(Path.GetDirectoryName(path), folder, pathComparison) && !present.Contains(path)).ToArray()) summaries.Remove(old);
        return result.OrderByDescending(item => item["created"]!.ToObject<DateTime>()).ToList();
    }

    // Public only so LF's existing private reflection/test entry points remain forwarding adapters.
    public JObject Metadata(string gameFolder, string id) => Metadata(gameFolder, id, null);

    private JObject Metadata(string gameFolder, string id, FileStream? leasedManifest) {
        string folder = PointFolder(gameFolder, id);
        JObject point = leasedManifest is null ? ReadJson(Safe(folder, "manifest.json")) : ReadJson(leasedManifest);
        if ((int)point["schema"]! != 1 || point["id"]?.ToString() != id || !string.Equals(Full(point["gameFolder"]!.ToString()), Full(gameFolder), pathComparison))
            throw new IOException("备份记录与当前游戏目录不匹配。");
        WorldName(point["world"]!.ToString());
        _ = point["created"]!.ToObject<DateTime>().ToUniversalTime();
        JObject? files = point["files"] as JObject;
        if (files is null || files.Count > MaxFiles) throw new IOException("备份文件清单无效。");
        HashSet<string> names = new(pathComparer);
        long total = 0;
        foreach (JProperty pair in files.Properties()) {
            Safe(folder, pair.Name);
            if (pair.Name.Contains("\\") || !names.Add(pair.Name) || string.Equals(pair.Name, "session.lock", pathComparison)) throw new IOException("备份含有重复或无效文件。");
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
        using FileStream stream = new(Safe(folder, "world.zip"), FileMode.Open, FileAccess.Read, FileShare.Read);
        ReadArchiveContents(stream, folder, point, token, destination, progress);
    }

    private void ReadArchiveContents(FileStream stream, string folder, JObject point, CancellationToken token,
        string? destination = null, Action<double>? progress = null) {
        JObject files = (JObject)point["files"]!;
        HashSet<string> seen = new(pathComparer);
        Action<long>? copied = FileTaskProgress.Bytes(point["bytes"]!.ToObject<long>(), progress);
        if (destination is not null) {
            foreach (JToken child in (JArray)point["directories"]!) {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Safe(destination, child.ToString()));
            }
        }
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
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
        progress?.Invoke(1);
    }

    private void MatchTree(string world, JObject point, CancellationToken token, Action<double>? progress = null) {
        JObject files = (JObject)point["files"]!;
        List<string> directories = new();
        Dictionary<string, FileInfo> tree = ScanTree(world, token, directories);
        Action<long>? read = FileTaskProgress.Bytes(point["bytes"]!.ToObject<long>(), progress);
        if (tree.Count != files.Count || !new HashSet<string>(directories, pathComparer).SetEquals(((JArray)point["directories"]!).Select(item => item.ToString())))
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

    private enum VerifiedCleanupResult {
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

    // Directory.Exists also returns false on access and I/O failures. Only an
    // explicit not-found result proves the work is already done.
    private static bool RecoveryDirectoryExists(string path) {
        try {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("恢复目录已被文件或链接替换，保留记录：" + path);
            return true;
        } catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    // .NET uses advisory flock on macOS. A shared read lock would also admit
    // writers requesting FileShare.ReadWrite. Request an exclusive lock instead.
    private static FileShare CleanupShare =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? FileShare.Read : FileShare.None;

    // Distinguish confirmed external content changes from transient I/O or lock errors.
    private VerifiedCleanupResult TryDeleteVerifiedTree(string savesRoot, string stage, JObject point, JObject? journal, string? journalFile, out Exception? error, bool previousWorld = false, Action? checkRecovery = null) {
        error = null;
        string expectedStage = Full(stage);
        if (!expectedStage.StartsWith(Full(savesRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, pathComparison))
            throw new IOException("清理目录超出了存档备份范围。");
        try {
            if (!RecoveryDirectoryExists(stage)) return VerifiedCleanupResult.Deleted;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            error = ex;
            return VerifiedCleanupResult.TransientError;
        }

        // A completed restore can only retire the previous world against its own
        // undo manifest. Never inherit a partial extraction or stage checkpoint.
        string lastKey = previousWorld ? "lastDeletedBeforeFile" : "lastDeletedStageFile";
        string pendingKey = previousWorld ? "deletingBeforeFile" : "deletingStageFile";
        bool extractingPartial = !previousWorld && journal?["stageExtracting"]?.ToObject<bool>() == true;
        string directoryKey = previousWorld ? "deletingBeforeDirectories" : "deletingStageDirectories";
        bool removingDirectories = journal?[directoryKey]?.Value<bool>() == true;
        string? lastDeleted = (string?)journal?[lastKey];
        // Older journals only recorded that cleanup had started. Continue to verify
        // every remaining file, but allow already missing entries for that format.
        bool legacyPartial = !previousWorld && journal?["stageCleanupStarted"]?.ToObject<bool>() == true;
        string? deleting = (string?)journal?[pendingKey];
        bool allowSubset = extractingPartial || legacyPartial || removingDirectories || deleting is not null || lastDeleted is not null;
        JObject expectedFiles = (JObject)point["files"]!;
        HashSet<string> expectedDirectories = new(((JArray)point["directories"]!).Select(item => item.ToString()), pathComparer);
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
                    return VerifiedCleanupResult.ContentMismatch;
                }
                entries = new DirectoryInfo(current).GetFileSystemInfos();
            } catch (DirectoryNotFoundException ex) {
                error = ex;
                return allowSubset ? VerifiedCleanupResult.TransientError : VerifiedCleanupResult.ContentMismatch;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedCleanupResult.TransientError;
            }
            foreach (FileSystemInfo child in entries) {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0) {
                    error = new IOException("临时存档目录包含链接文件或目录：" + child.FullName);
                    return VerifiedCleanupResult.ContentMismatch;
                }
                string relative = child.FullName.Substring(expectedStage.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.Contains("\\")) {
                    error = new IOException("临时存档含有无法与备份清单核对的文件名：" + relative);
                    return VerifiedCleanupResult.ContentMismatch;
                }
                try {
                    Safe(stage, relative);
                } catch (IOException ex) {
                    error = ex;
                    return VerifiedCleanupResult.ContentMismatch;
                }
                if ((child.Attributes & FileAttributes.Directory) != 0) {
                    if (!expectedDirectories.Contains(relative) || scannedDirectories.Count >= MaxFiles) {
                        error = new IOException("临时存档目录包含未记录的子目录：" + relative);
                        return VerifiedCleanupResult.ContentMismatch;
                    }
                    scannedDirectories.Add(relative);
                    pending.Push(child.FullName);
                } else {
                    if (expectedFiles[relative] is null || scannedFiles.Count >= MaxFiles) {
                        error = new IOException("临时存档目录包含未记录的文件：" + relative);
                        return VerifiedCleanupResult.ContentMismatch;
                    }
                    scannedFiles.Add(relative);
                }
            }
        }
        // File deletion follows a stable order. Empty directories have a separate checkpoint.
        // Missing files beyond it have no proof of deletion by this transaction.
        scannedFiles.Sort(StringComparer.Ordinal);
        if (lastDeleted is not null && (expectedFiles[lastDeleted] is null ||
            scannedFiles.Any(name => string.CompareOrdinal(name, lastDeleted) <= 0))) {
            error = new IOException("临时存档清理进度与实际文件不一致。");
            return VerifiedCleanupResult.ContentMismatch;
        }
        // The intent was flushed before the unlink. A still-present file is
        // rechecked below; an absent one may already have been removed.
        if (deleting is not null) {
            if (expectedFiles[deleting] is null || string.CompareOrdinal(deleting, lastDeleted) <= 0 ||
                (scannedFiles.Count > 0 && string.CompareOrdinal(scannedFiles[0], deleting) < 0)) {
                error = new IOException("临时存档待清理文件与清单顺序不一致。");
                return VerifiedCleanupResult.ContentMismatch;
            }
            if (scannedFiles.Count == 0 || scannedFiles[0] != deleting) lastDeleted = deleting;
        }
        if (!extractingPartial && !legacyPartial) {
            var present = new HashSet<string>(scannedFiles, StringComparer.Ordinal);
            foreach (JProperty expected in expectedFiles.Properties()) {
                if (string.CompareOrdinal(expected.Name, lastDeleted) > 0 && !present.Contains(expected.Name)) {
                    error = new IOException("临时存档目录缺少未清理的备份文件：" + expected.Name);
                    return VerifiedCleanupResult.ContentMismatch;
                }
            }
            if (!removingDirectories && lastDeleted is null && !expectedDirectories.SetEquals(scannedDirectories)) {
                error = new IOException("临时存档目录结构与备份清单不一致。");
                return VerifiedCleanupResult.ContentMismatch;
            }
        }
        foreach (string relative in scannedFiles) {
            JToken expected = expectedFiles[relative]!;
            long expectedLength = expected["length"]!.ToObject<long>();
            string expectedSha256 = expected["sha256"]!.ToString();
            string fullPath = Safe(stage, relative);
            try {
                using FileStream input = new(fullPath, FileMode.Open, FileAccess.Read, CleanupShare);
                var actual = HashStreamExact(input);
                if (actual.Length != expectedLength || !string.Equals(actual.Sha256, expectedSha256, StringComparison.Ordinal)) {
                    error = new IOException("临时存档文件内容已被外部修改：" + relative);
                    return VerifiedCleanupResult.ContentMismatch;
                }
            } catch (FileNotFoundException ex) {
                error = ex;
                return VerifiedCleanupResult.ContentMismatch;
            } catch (DirectoryNotFoundException ex) {
                error = ex;
                return VerifiedCleanupResult.ContentMismatch;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedCleanupResult.TransientError;
            }
        }

        // Step 2: Re-verify and retire each file using the platform's handle checks,
        // recording each deleted file in the journal so retries never confuse prior cleanup with external deletion.
        foreach (string relative in scannedFiles) {
            JToken expected = expectedFiles[relative]!;
            long expectedLength = expected["length"]!.ToObject<long>();
            string expectedSha256 = expected["sha256"]!.ToString();
            string fullPath = Safe(stage, relative);
            // Persist the previous completion and next intent in one atomic write.
            // Failure here leaves the file intact; after the last unlink the journal
            // itself is retired only once the empty stage has also been removed.
            if (journal is not null && journalFile is not null) {
                if (lastDeleted is not null) journal[lastKey] = lastDeleted;
                journal[pendingKey] = relative;
                try { WriteJson(journalFile, journal); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    error = ex;
                    return VerifiedCleanupResult.TransientError;
                }
            }
            HandleDeleteStatus status = SafeHandleDeletion.TryVerifyAndDelete(
                fullPath,
                input => {
                    var actual = HashStreamExact(input);
                    checkRecovery?.Invoke();
                    return actual.Length == expectedLength && string.Equals(actual.Sha256, expectedSha256, StringComparison.Ordinal);
                },
                out string? deleteError);
            if (status == HandleDeleteStatus.Deleted) {
                lastDeleted = relative;
            } else if (status == HandleDeleteStatus.ContentMismatch || status == HandleDeleteStatus.ReparsePoint || status == HandleDeleteStatus.NotFound) {
                error = new IOException("清理期间检测到临时存档文件内容变化：" + relative + (string.IsNullOrEmpty(deleteError) ? "" : "（" + deleteError + "）"));
                return VerifiedCleanupResult.ContentMismatch;
            } else {
                error = new IOException("清理期间暂时无法校验或删除临时存档文件：" + relative + (string.IsNullOrEmpty(deleteError) ? "" : "（" + deleteError + "）"));
                return VerifiedCleanupResult.TransientError;
            }
        }

        // Step 3: Remove directories bottom-up non-recursively; any newly dropped entry triggers ContentMismatch.
        // An empty world has no file checkpoint. Record the transition only
        // after the entire manifest has been checked, before retiring any folder.
        if (expectedFiles.Count == 0 && scannedDirectories.Count > 0 && !removingDirectories &&
            journal is not null && journalFile is not null) {
            journal[directoryKey] = true;
            try { WriteJson(journalFile, journal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = ex;
                return VerifiedCleanupResult.TransientError;
            }
        }
        List<string> dirsToDelete = scannedDirectories
            .OrderByDescending(rel => rel.Count(c => c == '/'))
            .ThenByDescending(rel => rel.Length)
            .Select(rel => Safe(stage, rel))
            .ToList();
        dirsToDelete.Add(stage);
        foreach (string dir in dirsToDelete) {
            try {
                if (!RecoveryDirectoryExists(dir)) continue;
                if (Directory.EnumerateFileSystemEntries(dir).Any()) {
                    error = new IOException("清理期间临时存档目录出现新的外部文件：" + dir);
                    return VerifiedCleanupResult.ContentMismatch;
                }
                checkRecovery?.Invoke();
                Directory.Delete(dir, recursive: false);
            } catch (DirectoryNotFoundException) {
            } catch (IOException ex) {
                try {
                    if (RecoveryDirectoryExists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) {
                        error = new IOException("清理期间临时存档目录出现新的外部文件：" + dir, ex);
                        return VerifiedCleanupResult.ContentMismatch;
                    }
                } catch (IOException) { } catch (UnauthorizedAccessException) { }
                error = ex;
                return VerifiedCleanupResult.TransientError;
            } catch (UnauthorizedAccessException ex) {
                error = ex;
                return VerifiedCleanupResult.TransientError;
            }
        }
        return VerifiedCleanupResult.Deleted;
    }

    private string RestorePath(string gameFolder, string transaction, string suffix) {
        PointId(transaction);
        return Safe(gameFolder, "saves/.pcl-world-" + transaction + suffix);
    }
    private string JournalPath(string gameFolder, string transaction) {
        PointId(transaction);
        return Safe(Store(gameFolder), "transactions/" + transaction + ".json");
    }

    private void CleanupPreviousWorld(string gameFolder, string previous, JObject journal, string journalFile, CancellationToken token) {
        if (!RecoveryDirectoryExists(previous)) return;
        using (SessionLock(previous)) { RequireStopped(gameFolder); }
        string? undo = journal["undo"]?.Value<string>();
        Exception? error = null;
        if (journal["existed"]?.Value<bool>() == true && !string.IsNullOrEmpty(undo)) {
            // Keep both the undo manifest and the exact validated ZIP protected
            // against replacement or writing through the final deletion.
            string undoFolder = PointFolder(gameFolder, undo!);
            using var manifest = new FileStream(Safe(undoFolder, "manifest.json"), FileMode.Open, FileAccess.Read, CleanupShare);
            using var archive = new FileStream(Safe(undoFolder, "world.zip"), FileMode.Open, FileAccess.Read, CleanupShare);
            Action? checkRecovery = null;
#if NET
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) {
                checkRecovery = UnixHandleDeletion.GuardRecoveryFile(manifest);
                checkRecovery += UnixHandleDeletion.GuardRecoveryFile(archive);
            }
#endif
            JObject baseline = Metadata(gameFolder, undo!, manifest);
            if (!string.Equals((string?)baseline["world"], (string?)journal["world"], StringComparison.Ordinal))
                throw new IOException("恢复前备份与当前存档不匹配，已保留原目录：" + previous);
            // Never retire the last valid copy if the undo archive was damaged
            // between capture and cleanup (especially after an interrupted restore).
            try { ReadArchiveContents(archive, undoFolder, baseline, token); }
            catch (InvalidDataException ex) {
                throw new IOException("恢复前备份已损坏，已保留原目录：" + previous, ex);
            }

            // session.lock is intentionally absent from the backup. Only the exact
            // bytes observed before moving this world may be removed.
            if (journal["beforeSessionLock"] is JObject session)
                ((JObject)baseline["files"]!).Add("session.lock", session.DeepClone());

            var result = TryDeleteVerifiedTree(Safe(gameFolder, "saves"), previous, baseline, journal, journalFile,
                out error, previousWorld: true, checkRecovery: checkRecovery);
            if (result == VerifiedCleanupResult.Deleted) return;
            if (result == VerifiedCleanupResult.TransientError)
                throw new IOException("暂时无法清理恢复前目录，已保留记录供重试：" + previous, error);
        }

        // The restored world is already committed. Preserve unexpected content in
        // place permanently without blocking the next game launch or retrying it.
        journal["beforePreserved"] = true;
        WriteJson(journalFile, journal);
        string message = "存档已恢复。原目录中有无法核对的内容，已保留，请手动检查：" + previous;
        host.Warn(error ?? new IOException("缺少对应的恢复前备份记录。"), message);
        host.Dispatch(() => host.Hint(message, true));
    }

    // Only roll back data still attributable to this transaction; uncertainty preserves every folder.
    private void RecoverCore(string gameFolder, CancellationToken token, bool beforeLaunch = false) {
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
            if (!string.Equals(Full(journal["gameFolder"]!.ToString()), Full(gameFolder), pathComparison)) throw new IOException("未完成的恢复记录与当前目录不匹配。");
            string world = WorldFolder(gameFolder, journal["world"]!.ToString());
            string stage = RestorePath(gameFolder, transaction, ".stage");
            using (FileStream? held = Directory.Exists(world) ? SessionLock(world) : null) { RequireStopped(gameFolder); }
            if (journal["externalWritePreserved"]?.ToObject<bool>() == true) {
                if (RecoveryDirectoryExists(stage))
                    throw new IOException("之前回滚世界恢复时检测到外部写入，已保留变动目录，请手动核对并移走后再继续：" + stage);
                NoLinks(fileName);
                File.Delete(fileName);
                continue;
            }
            bool complete = journal["complete"]!.ToObject<bool>();
            if (complete) {
                if (!RecoveryDirectoryExists(world)) throw new IOException("恢复事务缺少目标世界，已保留恢复前目录：" + transaction);
                if (journal["beforePreserved"]?.Value<bool>() != true) {
                    try {
                        CleanupPreviousWorld(gameFolder, RestorePath(gameFolder, transaction, ".before"), journal, fileName, token);
                    } catch (Exception ex) when (beforeLaunch && ex is IOException or UnauthorizedAccessException
                        or InvalidDataException or Newtonsoft.Json.JsonException or FormatException or OverflowException
                        or System.Security.SecurityException or InvalidCastException) {
                        // Only housekeeping for an already committed world is optional.
                        // Leave the journal in place and still check subsequent transactions.
                        token.ThrowIfCancellationRequested();
                        RequireStopped(gameFolder);
                        host.Warn(ex, "存档已恢复，启动前暂缓清理原目录，稍后重试：" + transaction);
                        continue;
                    }
                }
            } else {
                string previous = RestorePath(gameFolder, transaction, ".before");
                if (RecoveryDirectoryExists(previous)) {
                    using (SessionLock(previous)) { RequireStopped(gameFolder); }
                    JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                    if (Directory.Exists(world)) {
                        MatchTree(world, pointMeta, token);
                        if (RecoveryDirectoryExists(stage)) throw new IOException("恢复临时目录状态不一致，已保留所有存档。");
                        Directory.Move(world, stage);
                    }
                    Directory.Move(previous, world);
                } else if (journal["preparing"]?.ToObject<bool>() != true && !journal["existed"]!.ToObject<bool>() && Directory.Exists(world)) {
                    JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                    MatchTree(world, pointMeta, token);
                    if (RecoveryDirectoryExists(stage)) throw new IOException("恢复临时目录状态不一致，已保留所有存档。");
                    Directory.Move(world, stage);
                }
            }
            if (RecoveryDirectoryExists(stage)) {
                JObject pointMeta = Metadata(gameFolder, journal["point"]!.ToString());
                VerifiedCleanupResult cleanup = TryDeleteVerifiedTree(Safe(gameFolder, "saves"), stage, pointMeta, journal, fileName, out Exception? stageError);
                if (cleanup == VerifiedCleanupResult.ContentMismatch) {
                    journal["externalWritePreserved"] = true;
                    journal["preservedStage"] = stage;
                    WriteJson(fileName, journal);
                    throw new IOException("恢复回滚期间检测到存档目录存在外部写入，变动目录已保留，请核对：" + stage, stageError);
                }
                if (cleanup == VerifiedCleanupResult.TransientError) {
                    throw new IOException("恢复回滚期间暂时无法校验或清理临时存档目录，已保留目录与恢复记录，请稍后重试：" + stage, stageError);
                }
            }
            NoLinks(fileName);
            File.Delete(fileName);
        }
    }

    public void RecoverPending(string gameFolder, CancellationToken token) {
        lock (Gate) {
            using BusyScope scope = new(this, gameFolder);
            RequireStopped(gameFolder);
            RecoverCore(gameFolder, token);
        }
    }

    public void RecoverBeforeLaunch(string gameFolder, CancellationToken token) {
        lock (Gate) {
            string transactions = Safe(Store(gameFolder), "transactions");
            if (!Directory.Exists(transactions) || !Directory.EnumerateFiles(transactions, "*.json").Any()) return;
            using BusyScope scope = new(this, gameFolder);
            RequireStopped(gameFolder);
            RecoverCore(gameFolder, token, beforeLaunch: true);
        }
    }

    public bool HasPendingRecovery(string gameFolder) {
        string folder = Safe(Store(gameFolder), "transactions");
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Any();
    }

    private static void MoveRestoreDirectory(string source, string target, Action revalidate) {
        // A reader can briefly deny directory renames on Windows. Never replace a new
        // destination or relax the original session and content checks while waiting.
        for (int retry = 0; ; retry++) {
            NoLinks(source);
            NoLinks(target);
            if (retry > 0) revalidate();
            try {
                Directory.Move(source, target);
                return;
            } catch (Exception error) when (OperatingSystem.IsWindows() && retry < 4 &&
                error is IOException or UnauthorizedAccessException && (error.HResult & 0xffff) is 5 or 32 or 33 &&
                Directory.Exists(source) && !Path.Exists(target)) {
                Thread.Sleep(25 << retry);
            }
        }
    }

    public string? Restore(string gameFolder, string id, int retention, CancellationToken token, Action<int>? beforeCommit = null) =>
        RestoreWithProgress(gameFolder, id, retention, token, null, beforeCommit);

    public string? RestoreWithProgress(string gameFolder, string id, int retention, CancellationToken token, Action<double>? progress, Action<int>? beforeCommit = null,
        Action? validateRequest = null) {
        lock (Gate) {
            using BusyScope scope = new(this, gameFolder);
            token.ThrowIfCancellationRequested();
            validateRequest?.Invoke();
            var game = DirectoryBinding.Capture(gameFolder);
            var saves = new BackupDirectory(Safe(gameFolder, "saves"));
            var storage = new BackupDirectory(Store(gameFolder));
            void CheckRoots() {
                game.Validate();
                saves.Validate();
                storage.Validate();
            }
            void Validate() {
                token.ThrowIfCancellationRequested();
                CheckRoots();
                storage.Validate(Store(gameFolder));
                validateRequest?.Invoke();
            }
            static void VerifyDirectory(string folder, DirectoryIdentity? expected) {
                NoLinks(folder);
                if (expected is null ? Path.Exists(folder) : expected != DirectoryIdentity.Read(folder))
                    throw new IOException("存档目录已变化，已停止恢复。");
            }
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
            bool moved = false, installed = false, completed = false, journalWritten = false, preserveStage = false;
            bool existed = Directory.Exists(world);
            DirectoryIdentity? original = existed ? DirectoryIdentity.Read(world) : null, extracted = null;
            try {
                Validate();
                // Persist recovery journal before extraction starts so any stage created before failure is discoverable.
                journal = new(new JProperty("gameFolder", Full(gameFolder)), new JProperty("world", identifier), new JProperty("point", id),
                    new JProperty("undo", JValue.CreateNull()), new JProperty("existed", existed), new JProperty("complete", false), new JProperty("stageExtracting", true), new JProperty("preparing", true));
                using (Process owner = Process.GetCurrentProcess()) {
                    journal["ownerPid"] = owner.Id;
                    journal["ownerStarted"] = owner.StartTime.ToUniversalTime().Ticks;
                }
                WriteJson(journalFile, journal);
                journalWritten = true;

                Validate();
                Directory.CreateDirectory(stage);
                extracted = DirectoryIdentity.Read(stage);
                saves.Validate();
                ReadArchive(PointFolder(gameFolder, id), point, token, stage, FileTaskProgress.Slice(progress, 0.02, 0.4));
                Validate();
                VerifyDirectory(stage, extracted);
                VerifyDirectory(world, original);
                journal["stageExtracting"] = false;
                WriteJson(journalFile, journal);

                if (existed) undo = CaptureCore(gameFolder, identifier, "恢复前自动保存", token, FileTaskProgress.Slice(progress, 0.4, 0.8), Validate);
                Validate();
                journal.Remove("preparing");
                journal["undo"] = undo;
                journal["existed"] = existed;
                WriteJson(journalFile, journal);
                beforeCommit?.Invoke(0);
                Validate();
                VerifyDirectory(world, original);
                using (FileStream? held = existed ? SessionLock(world) : null) {
                    RequireStopped(gameFolder);
                    if (existed) MatchTree(world, Metadata(gameFolder, undo!), token, FileTaskProgress.Slice(progress, 0.8, 0.95));
                    if (held is not null) {
                        var session = HashStreamExact(held);
                        journal["beforeSessionLock"] = new JObject {
                            ["length"] = session.Length, ["sha256"] = session.Sha256
                        };
                    }
                }
                // Windows cannot move a directory containing a handle held by this process.
                // Commit immediately after validation releases the lock; IsBusy and the owner lock block launcher starts.
                RequireStopped(gameFolder);
                Validate();
                VerifyDirectory(stage, extracted);
                VerifyDirectory(world, original);
                if (existed) {
                    MoveRestoreDirectory(world, previous, () => {
                        Validate();
                        VerifyDirectory(world, original);
                        using (SessionLock(world)) {
                            RequireStopped(gameFolder);
                            MatchTree(world, Metadata(gameFolder, undo!), token);
                        }
                    });
                    moved = true;
                }
                beforeCommit?.Invoke(1);
                Validate();
                VerifyDirectory(stage, extracted);
                MoveRestoreDirectory(stage, world, () => {
                    Validate();
                    VerifyDirectory(stage, extracted);
                    RequireStopped(gameFolder);
                    MatchTree(stage, point, token);
                });
                installed = true;
                beforeCommit?.Invoke(2);
                Validate();
                VerifyDirectory(world, extracted);
                if (moved) VerifyDirectory(previous, original);
                lock (PackGuard.Session) {
                    PackGuard.ThrowIfLocked(PackFeature.Maps);
                    token.ThrowIfCancellationRequested();
                    journal["complete"] = true;
                    WriteJson(journalFile, journal);
                    completed = true;
                }
            } catch (Exception ex) {
                Exception? preservedWriteError = null;
                bool transientStageCleanupError = false;
                try {
                    // Ignore cancellation and preference changes during rollback. Only
                    // the pinned roots and the exact directories moved above are ours.
                    CheckRoots();
                    void VerifyRollback(string folder, DirectoryIdentity? identity) {
                        CheckRoots();
                        VerifyDirectory(folder, identity);
                    }
                    if (installed) {
                        VerifyRollback(world, extracted);
                        MoveRestoreDirectory(world, stage, () => VerifyRollback(world, extracted));
                    }
                    if (moved) {
                        VerifyRollback(previous, original);
                        MoveRestoreDirectory(previous, world, () => VerifyRollback(previous, original));
                    }
                    // Always verify and delete stage by handle (including partial extraction failures); never blindly DeleteTree.
                    if (RecoveryDirectoryExists(stage)) {
                        VerifyRollback(stage, extracted);
                        VerifiedCleanupResult cleanup = TryDeleteVerifiedTree(Safe(gameFolder, "saves"), stage, point, journal, journalWritten ? journalFile : null, out Exception? stageError);
                        if (cleanup == VerifiedCleanupResult.ContentMismatch) {
                            preserveStage = true;
                            preservedWriteError = stageError;
                            if (journal is not null) {
                                journal["externalWritePreserved"] = true;
                                journal["preservedStage"] = stage;
                                WriteJson(journalFile, journal);
                                journalWritten = true;
                            }
                        } else if (cleanup == VerifiedCleanupResult.TransientError) {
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
            }
            if (completed) {
                // Cleanup failure retains the committed journal for later retry, without reporting a failed restore.
                try {
                    CheckRoots();
                    storage.Validate(Store(gameFolder));
                    RecoverCore(gameFolder, CancellationToken.None);
                    if (undo is not null && !HasPendingRecovery(gameFolder)) Prune(gameFolder, identifier, retention, undo);
                } catch (Exception ex) { host.Warn(ex, "存档已恢复，暂未清理恢复事务目录"); }
                progress?.Invoke(0.98);
                NotifyChanged();
            }
            progress?.Invoke(1);
            return undo;
        }
    }

    public string? DeletePoints(string gameFolder, IEnumerable<string> ids) => DeletePointsWithCancellation(gameFolder, ids, CancellationToken.None);
    public string? DeletePointsWithCancellation(string gameFolder, IEnumerable<string> ids, CancellationToken token) {
        lock (Gate) {
            using BusyScope scope = new(this, gameFolder);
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
            PackGuard.ThrowIfLocked(PackFeature.Maps);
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
