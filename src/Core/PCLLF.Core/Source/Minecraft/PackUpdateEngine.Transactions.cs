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
using MeloongCore;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class PackUpdateEngine<TFile, TPackage, TChange, TPlan, TNetFile> : Applications.IInstanceFileTransactions
    where TFile : PackUpdateFileData where TPackage : PackUpdatePackageData<TFile>
    where TChange : PackUpdateChangeData<TFile> where TPlan : PackUpdatePlanData<TPackage, TChange> {
    private static void ValidateAssociationBindings(TPlan plan) {
        foreach (TChange change in PlanChanges(plan).Where(change => change.ApplyAuthor)) {
            string destination = RelativePath(change.DestinationRelative);
            string? local = change.LocalRelative is null ? null : RelativePath(change.LocalRelative);
            if (IsPrivate(destination) || IsRuntimeData(destination) || local is not null && (IsPrivate(local) || IsRuntimeData(local)))
                throw new IOException("更新操作涉及受保护的启动器记录或玩家运行数据，未提交：" + change.Relative);
            if (change.Operation == PackUpdateOperation.EnablePersonal) {
                if (local is null || !DisabledFile(local) || !LoadedModPath(plan.Package!, destination) ||
                    !string.Equals(local[..local.LastIndexOf('.')], destination, StringComparison.OrdinalIgnoreCase) ||
                    change.Incoming is null || !Same(change.Before, change.Incoming.Hash) || change.BaselineRelative is not null ||
                    change.Ownership != PackUpdateOwnership.Disabled || !change.PreviewOnly ||
                    !plan.Snapshot.TryGetValue(local, out string? observedSource) || !Same(observedSource, change.Before) ||
                    !plan.Snapshot.TryGetValue(destination, out string? observedTarget) || observedTarget is not null ||
                    plan.Package!.Files.ContainsKey(destination) || plan.Package.Files.ContainsKey(local))
                    throw new IOException("个人前置缺少唯一的原禁用文件和空闲目标，未启用：" + change.Relative);
            }
            if (local is null) continue;
            if (ModFile(local)) {
                if (!ModFile(change.Relative!)) throw new IOException("模组来源不能用于其他类别的文件：" + change.Relative);
                continue;
            }
            string? original = change.BaselineRelative is null ? null : RelativePath(change.BaselineRelative);
            if (original is null || !string.Equals(original, local, StringComparison.OrdinalIgnoreCase) || plan.Baseline?["files"]?[original] is not JObject declared)
                throw new IOException("普通内容缺少原声明路径关联，未处理其他文件：" + local);
            if (change.Incoming is null || string.Equals(original, change.Relative, StringComparison.OrdinalIgnoreCase)) continue;
            if (change.Association != PackUpdateAssociation.PlatformProject || !PlatformArchive(original) || !PlatformArchive(change.Relative!) ||
                ContentRole(original) != ContentRole(change.Relative!) || string.IsNullOrEmpty(change.Incoming.Identity) || declared["identity"]?.ToString() != change.Incoming.Identity)
                throw new IOException("普通内容不支持按相同字节跨路径替换：" + original + " / " + change.Relative);
        }
    }
    private List<Tuple<string, string?, string?>> BuildFileOperations(TPlan plan, CancellationToken token, bool stageMergedConfigurations = false) {
        List<Tuple<string, string?, string?>> operations = new();
        foreach (TChange change in PlanChanges(plan).Where(item => item.ApplyAuthor)) {
            token.ThrowIfCancellationRequested();
            string? local = change.LocalRelative;
            if (local is not null && !Same(Digest(Target(plan.Root!, local), token: token), change.Before)) throw new IOException("文件已被其他程序修改，请重新检查更新：" + local);
            if (change.Operation == PackUpdateOperation.DisablePersonal) {
                string disabled = Target(plan.Root!, change.DestinationRelative);
                if (!plan.Snapshot.TryGetValue(change.DestinationRelative, out string? disabledBefore) || disabledBefore is not null || File.Exists(disabled))
                    throw new IOException("禁用目标已经存在，请重新检查：" + change.DestinationRelative);
                operations.Add(Tuple.Create(disabled, (string?)Target(plan.Root!, local!), (string?)null));
                operations.Add(Tuple.Create(Target(plan.Root!, local!), (string?)null, change.Before));
                continue;
            }
            if (change.Incoming is null) {
                if (local is not null) operations.Add(Tuple.Create(Target(plan.Root!, local), (string?)null, change.Before));
                continue;
            }
            if ((change.DisableAfterUpdate || change.Ownership == PackUpdateOwnership.Disabled && !change.KeepDisabled) &&
                (!plan.Snapshot.TryGetValue(change.DestinationRelative, out string? switchBefore) ||
                    switchBefore is not null && !string.Equals(local, change.DestinationRelative, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("启用／禁用目标已经存在或未经预览，未覆盖：" + change.DestinationRelative);
            string fileName = Target(plan.Root!, change.DestinationRelative);
            string? targetBefore = plan.Snapshot.TryGetValue(change.DestinationRelative, out string? observed) ? observed : change.TargetBefore;
            if (!Same(Digest(fileName, token: token), targetBefore)) throw new IOException("文件已被其他程序修改，请重新检查更新：" + change.DestinationRelative);
            string? payload = change.ConfigurationMerge is not null && stageMergedConfigurations
                ? PrepareConfigurationPayload(plan, change) : change.Incoming.Payload;
            operations.Add(Tuple.Create(fileName, payload, targetBefore));
            if (local is not null && !local.Equals(change.DestinationRelative, StringComparison.OrdinalIgnoreCase))
                operations.Add(Tuple.Create(Target(plan.Root!, local), (string?)null, change.Before));
        }
        return operations;
    }
    public int PlannedOperationCount(TPlan plan, CancellationToken token = default) => BuildFileOperations(plan, token).Count;

    private void ValidatePlannedOperations(TPlan plan, CancellationToken token) {
        ValidateAssociationBindings(plan);
        foreach (TChange change in PlanChanges(plan).Where(change => change.DisableAfterUpdate || change.Ownership == PackUpdateOwnership.Disabled && !change.KeepDisabled))
            if (!change.AllowAuthor || change.DisplayOnly || change.Ownership is PackUpdateOwnership.Ambiguous or PackUpdateOwnership.Unknown)
                throw new IOException("此项归属尚未确认，不能切换启用状态：" + change.Relative);
        foreach (TChange change in PlanChanges(plan)) if (change.Choice == PackUpdateChoice.UseAuthor && (!change.AllowAuthor || change.DisplayOnly))
            throw new IOException("此项归属或重复冲突尚未确认，不能自动替换：" + change.Relative);
        var operations = BuildFileOperations(plan, token);
        if (operations.GroupBy(operation => Path.GetFullPath(operation.Item1), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new IOException("更新存在重复的目标操作，请先确认启用／禁用目标，未修改当前实例。");
    }

    // The complete original transaction boundary: persist backups/log before writing,
    // keep the current before/after guards and reverse rollback under the caller's real workload lock.
    public string Commit(TPlan plan, string versionFolder, CancellationToken token, Dictionary<string, string>? extraFiles = null, Action<int>? beforeApply = null, Action<double>? progress = null, Action? validatePolicy = null) {
        MmcInstanceCapabilities.RequireLegacy(versionFolder, "旧整合包更新");
        token.ThrowIfCancellationRequested();
        using var gameLock = AcquireGameLock(plan.Root!);
        ValidateChoices(plan, token);
        var operations = BuildFileOperations(plan, token, stageMergedConfigurations: true);
        if (extraFiles is not null) foreach (var pair in extraFiles)
            operations.Add(Tuple.Create(Target(versionFolder, pair.Key), (string?)pair.Value, Digest(Target(versionFolder, pair.Key))));
        using var replacing = ResourceUpdateLocks.BeginReplace(operations.Select(operation => operation.Item1));
        string box = Target(versionFolder, "PCL/PackUpdateBackups/" + Guid.NewGuid().ToString("N") + "/transaction.json");
        Directory.CreateDirectory(Path.GetDirectoryName(box)!);
        string statePayload = Path.Combine(Path.GetDirectoryName(box)!, "next-manifest.json");
        JObject nextManifest = BuildNextManifest(plan, token);
        File.WriteAllBytes(statePayload, SerializeManifest(nextManifest));
        string statePath = Target(versionFolder, ManifestName);
        operations.Add(Tuple.Create(statePath, (string?)statePayload, Digest(statePath)));
        return ApplyUnderLock(plan.Root!, versionFolder, operations, token, progress, beforeApply, box, validatePolicy);
    }
    public string ApplyTransaction(string gameRoot, string versionFolder, List<Tuple<string, string?, string?>> operations, CancellationToken token, Action<int>? beforeApply = null, string? box = null) =>
        ApplyTransactionWithProgress(gameRoot, versionFolder, operations, token, null, beforeApply, box);

    public string ApplyTransactionWithProgress(string gameRoot, string versionFolder, List<Tuple<string, string?, string?>> operations, CancellationToken token, Action<double>? progress, Action<int>? beforeApply = null, string? box = null, Action? validatePolicy = null) {
        using var gameLock = AcquireGameLock(gameRoot);
        return ApplyUnderLock(gameRoot, versionFolder, operations, token, progress, beforeApply, box, validatePolicy);
    }

    // Ownership lasts as long as the named kernel object exists. A nested recovery
    // on the same thread must not be allowed to re-enter the updater.
    private static IDisposable AcquireGameLock(string gameRoot) {
        string canonical = MmcCanonicalPaths.ForTrustedRoot(gameRoot);
        if (OperatingSystem.IsWindows()) canonical = canonical.ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        string prefix = OperatingSystem.IsWindows() ? @"Global\" : "";
        var lease = new Mutex(false, prefix + "PCLLF.PackUpdate." + key, out bool created);
        if (created) return lease;
        lease.Dispose();
        throw new IOException("另一个更新或恢复任务正在占用此游戏目录，请稍后重试。");
    }

    private string ApplyUnderLock(string gameRoot, string versionFolder, List<Tuple<string, string?, string?>> operations, CancellationToken token, Action<double>? progress, Action<int>? beforeApply, string? box, Action? validatePolicy = null) {
        MmcInstanceCapabilities.RequireLegacy(versionFolder, "旧环境文件事务");
        MmcInstanceCapabilities.RequireLegacyContainingInstance(gameRoot, "旧环境文件事务");
        foreach (var operation in operations) MmcInstanceCapabilities.RequireLegacyContainingInstance(operation.Item1, "旧环境文件事务");
        if (box is not null) MmcInstanceCapabilities.RequireLegacyContainingInstance(box, "旧环境文件事务");
        token.ThrowIfCancellationRequested();
        if (operations.GroupBy(op => Path.GetFullPath(op.Item1), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new IOException("更新存在重复的目标操作，请先确认文件关联，未修改当前实例。");
        if (box is null) box = Target(versionFolder, "PCL/PackUpdateBackups/" + Guid.NewGuid().ToString("N") + "/transaction.json");
        Directory.CreateDirectory(Path.GetDirectoryName(box)!);
        int checkedCount = 0, count = Math.Max(1, operations.Count);
        foreach (var op in operations) {
            if (PathUtils.IsParentOf(versionFolder, op.Item1)) host.EnsureWithin(versionFolder, op.Item1);
            else host.EnsureWithin(gameRoot, op.Item1);
            if (!Same(FileTaskProgress.Digest(op.Item1, token, FileTaskProgress.Slice(progress, 0.15 * checkedCount / count, 0.15 * checked(checkedCount + 1) / count)), op.Item3)) throw new IOException("文件已变化，请重新检查环境。");
            checkedCount = checked(checkedCount + 1);
        }
        string txDir = Path.GetDirectoryName(box)!;
        using FileStream txLock = AcquireTransactionLock(txDir);
        string stagingId = Guid.NewGuid().ToString("N");
        JObject log = new(new JProperty("complete", false), new JProperty("gameRoot", Path.GetFullPath(gameRoot)),
            new JProperty("stagingId", stagingId), new JProperty("files", new JArray()));
        JArray logFiles = (JArray)log["files"]!;
        for (int index = 0; index < operations.Count; index++) {
            token.ThrowIfCancellationRequested();
            var op = operations[index];
            string backup = Path.Combine(txDir, index + ".bak");
            if (op.Item3 is not null) FileTaskProgress.Copy(op.Item1, backup, token, FileTaskProgress.Slice(progress, 0.15 + 0.3 * index / count, 0.15 + 0.3 * checked(index + 1) / count));
            string conflictBackup = Path.Combine(txDir, index + ".conflict.bak");
            string? swapped = op.Item3 is null ? null : op.Item1 + ".pcl-swap-" + Guid.NewGuid().ToString("N");
            string? restoreDisplaced = (op.Item3 is not null && op.Item2 is not null) ? op.Item1 + ".pcl-restore-" + Guid.NewGuid().ToString("N") : null;
            logFiles.Add(new JObject(
                new JProperty("target", op.Item1),
                new JProperty("backup", op.Item3 is null ? null : backup),
                new JProperty("before", op.Item3),
                new JProperty("after", op.Item2 is null ? null : Digest(op.Item2)),
                new JProperty("swapped", swapped),
                new JProperty("restoreDisplaced", restoreDisplaced),
                new JProperty("conflictBackup", conflictBackup)));
        }
        token.ThrowIfCancellationRequested();
        host.AtomicWrite(box, Encoding.UTF8.GetBytes(log.ToString()));
        List<int> applied = new();
        List<string> unrecoveredConflicts = new();
        try {
            for (int index = 0; index < operations.Count; index++) {
                beforeApply?.Invoke(index); token.ThrowIfCancellationRequested();
                var op = operations[index];
                JObject entry = (JObject)logFiles[index];
                string? expectedAfter = OptionalString(entry["after"]);
                string conflictBackup = entry["conflictBackup"]!.ToString();
                string? swapped = OptionalString(entry["swapped"]);
                string? restoreDisplaced = OptionalString(entry["restoreDisplaced"]);
                Action<double>? fileProgress = FileTaskProgress.Slice(progress, 0.45 + 0.54 * index / count, 0.45 + 0.54 * checked(index + 1) / count);
                if (!Same(FileTaskProgress.Digest(op.Item1, token, FileTaskProgress.Slice(fileProgress, 0, 0.5)), op.Item3)) throw new IOException("提交期间文件发生变化，已停止更新。");
                validatePolicy?.Invoke();
                bool destinationMutated = false;
                bool handledMutation = false;
                try {
                    CheckedMutationResult result = op.Item2 is null
                        ? DeleteCheckedCore(op.Item1, op.Item3, conflictBackup, swapped ?? (op.Item1 + ".pcl-deleted-" + Guid.NewGuid().ToString("N")), out destinationMutated)
                        : ReplaceCheckedWithProgress(op.Item2, op.Item1, op.Item1 + ".pcl-update-" + stagingId, op.Item3, expectedAfter, conflictBackup, swapped, restoreDisplaced, token, FileTaskProgress.Slice(fileProgress, 0.5, 1), out destinationMutated);
                    if (result.IsFailure) {
                        handledMutation = true;
                        if (result.ConflictPath is not null && PathUtils.IsParentOf(txDir, result.ConflictPath)) entry["conflictBackup"] = result.ConflictPath;
                        if (result.SecondaryConflictPath is not null) entry["newerConflictBackup"] = result.SecondaryConflictPath;
                        if (result.DestinationUnrestored) {
                            if (result.ConfirmedConflict) entry["conflictDetected"] = true;
                            unrecoveredConflicts.Add(result.FailureMessage ?? ((op.Item2 is null ? "删除冲突后未能恢复原文件，保留副本：" : "替换冲突后目标文件未回滚到冲突版，已保留冲突副本：") + (result.ConflictPath ?? op.Item1)));
                        }
                        throw new IOException(result.FailureMessage ?? ((op.Item2 is null ? "删除期间目标文件已被外部修改，已中止更新并保留冲突副本：" : "替换期间目标文件已被外部修改，已中止更新并保留冲突副本：") + (result.ConflictPath ?? op.Item1)));
                    }
                    applied.Add(index);
                    handledMutation = true;
                } catch {
                    // Record any post-swap failure so rollback never skips a mutated destination or marks a stranded swap complete.
                    if (destinationMutated && !handledMutation) {
                        if ((swapped is not null && File.Exists(swapped)) || (restoreDisplaced is not null && File.Exists(restoreDisplaced))) {
                            unrecoveredConflicts.Add("变更后发生异常且交换文件尚未校验清理，已保留现场：" + op.Item1);
                        } else if (!applied.Contains(index)) {
                            applied.Add(index);
                        }
                    }
                    throw;
                }
                fileProgress?.Invoke(1);
            }
            token.ThrowIfCancellationRequested();
            // Serialize completion with re-enabling pack mode. A late refusal is still
            // inside the rollback scope, including a change during the final file swap.
            void Complete() {
                validatePolicy?.Invoke();
                log["complete"] = true;
                host.AtomicWrite(box, Encoding.UTF8.GetBytes(log.ToString()));
                // An external replacement of the policy file need not take the session lock.
                validatePolicy?.Invoke();
            }
            if (validatePolicy is null) Complete();
            else lock (PackGuard.Session) Complete();
            progress?.Invoke(1);
        } catch (Exception failure) {
            List<string> rollbackErrors = new(unrecoveredConflicts);
            foreach (int index in applied.AsEnumerable().Reverse()) {
                JObject item = (JObject)logFiles[index];
                string? rollbackError = RollbackEntryChecked(item, index, txDir, versionFolder, gameRoot, log, box);
                if (rollbackError is not null) rollbackErrors.Add(rollbackError);
            }
            bool restored = rollbackErrors.Count == 0;
            log["complete"] = restored; log["rolledBack"] = restored;
            if (!restored) { log["rollbackIncomplete"] = true; log["rollbackErrors"] = new JArray(rollbackErrors); }
            host.AtomicWrite(box, Encoding.UTF8.GetBytes(log.ToString()));
            if (!restored) throw new IOException("自动回滚未完成，已保留外部修改与更新备份，请先检查恢复现场。\r\n" + string.Join("\r\n", rollbackErrors), failure);
            throw;
        }
        return txDir;
    }
    public static void ReplaceFrom(string source, string destination) => ReplaceFromWithProgress(source, destination, CancellationToken.None, null);

    public static void ReplaceFromWithProgress(string source, string destination, CancellationToken token, Action<double>? progress) {
        MmcInstanceCapabilities.RequireLegacyContainingInstance(destination, "旧环境文件替换");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + ".pcl-update-" + Guid.NewGuid().ToString("N");
        try {
            FileTaskProgress.Copy(source, temporary, token, progress);
            if (File.Exists(destination)) File.Replace(temporary, destination, null); else File.Move(temporary, destination);
        } finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private enum LockedDeleteResult {
        Deleted,
        NotFound,
        ContentMismatch,
        IoError
    }

    private enum SwapArtifactState {
        Clean,
        ConflictPreserved,
        TransientError
    }

    private readonly record struct CheckedMutationResult(
        string? ConflictPath,
        bool DestinationUnrestored,
        bool HasFailure = false,
        string? SecondaryConflictPath = null,
        string? FailureMessage = null,
        bool ConfirmedConflict = false) {
        internal bool IsFailure => HasFailure || ConflictPath is not null || DestinationUnrestored;
    }

    private static string? OptionalString(JToken? token) =>
        token is null || token.Type == JTokenType.Null ? null : token.ToString();

    private void EnsureTargetWithin(string versionFolder, string gameRoot, string path) {
        if (PathUtils.IsParentOf(versionFolder, path)) host.EnsureWithin(versionFolder, path);
        else host.EnsureWithin(gameRoot, path);
    }

    private static string DigestOpenStream(Stream input, string algorithm) {
        using HashAlgorithm hasher = CreateHashAlgorithm(algorithm);
        byte[] buffer = new byte[64 * 1024];
        while (true) {
            int read = input.Read(buffer, 0, buffer.Length);
            FileTaskProgress.RecordRead(read);
            if (read == 0) break;
            hasher.TransformBlock(buffer, 0, read, buffer, 0);
        }
        hasher.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return algorithm + ":" + BitConverter.ToString(hasher.Hash!).Replace("-", "").ToLowerInvariant();
    }

    private static string AlgorithmOf(string? digest) {
        if (string.IsNullOrEmpty(digest)) return "sha1";
        int separator = digest!.IndexOf(':');
        return separator > 0 ? HashAlgorithmName(digest.Substring(0, separator)) : "sha1";
    }

    private static bool MatchesLocked(string path, string? expectedDigest, out bool ioError) {
        ioError = false;
        if (expectedDigest is null) return !File.Exists(path) && !Directory.Exists(path);
        string normalized = NormalizeHash(expectedDigest);
        string algorithm = normalized.Split(':')[0];
        try {
            // Omitting FileShare.Write fails if any process holds a writable handle and blocks new writers while hashing.
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Same(DigestOpenStream(stream, algorithm), normalized);
        } catch (FileNotFoundException) {
            return false;
        } catch (DirectoryNotFoundException) {
            return false;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            ioError = true;
            return false;
        }
    }

    private static bool VerifyAndDeleteLocked(string path, string? expectedDigest) =>
        TryVerifyAndDeleteLocked(path, expectedDigest, out _) == LockedDeleteResult.Deleted;

    private FileStream AcquireTransactionLock(string txDir) {
        Directory.CreateDirectory(txDir);
        string lockPath = Path.Combine(txDir, "transaction.lock");
        host.EnsureWithin(txDir, lockPath);
        try {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            throw new IOException("另一个更新或恢复任务正在占用此事务目录，请等待完成后重试：" + txDir, ex);
        }
    }

    private static string AllocateUniqueConflictBackupPath(string preferredPath) {
        if (!File.Exists(preferredPath)) return preferredPath;
        for (int suffix = 1; suffix <= 1000; suffix++) {
            string candidate = preferredPath + "." + suffix;
            if (!File.Exists(candidate)) return candidate;
        }
        return preferredPath + "." + Guid.NewGuid().ToString("N");
    }

    private static LockedDeleteResult TryVerifyAndDeleteLocked(string path, string? expectedDigest, out string? errorMessage) {
        errorMessage = null;
        if (string.IsNullOrEmpty(expectedDigest))
            return File.Exists(path) ? LockedDeleteResult.ContentMismatch : LockedDeleteResult.NotFound;
        string normalized = NormalizeHash(expectedDigest!);
        string algorithm = normalized.Split(':')[0];
        HandleDeleteStatus status = SafeHandleDeletion.TryVerifyAndDelete(
            path,
            stream => Same(DigestOpenStream(stream, algorithm), normalized),
            out errorMessage);
        return status switch {
            HandleDeleteStatus.Deleted => LockedDeleteResult.Deleted,
            HandleDeleteStatus.NotFound => LockedDeleteResult.NotFound,
            HandleDeleteStatus.ContentMismatch or HandleDeleteStatus.ReparsePoint => LockedDeleteResult.ContentMismatch,
            _ => LockedDeleteResult.IoError
        };
    }

    private static bool CopyLockedWithDigest(string source, string destination, string algorithm, out string? digest, out string? errorMessage, out string actualDestination) {
        digest = null;
        errorMessage = null;
        actualDestination = destination;
        string temp = destination + ".pcl-copy-" + Guid.NewGuid().ToString("N");
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using (FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (FileStream output = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (HashAlgorithm hasher = CreateHashAlgorithm(algorithm)) {
                byte[] buffer = new byte[64 * 1024];
                while (true) {
                    int read = input.Read(buffer, 0, buffer.Length);
                    FileTaskProgress.RecordRead(read);
                    if (read == 0) break;
                    hasher.TransformBlock(buffer, 0, read, buffer, 0);
                    output.Write(buffer, 0, read);
                    FileTaskProgress.RecordWrite(read);
                }
                hasher.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                output.Flush(true);
                digest = algorithm + ":" + BitConverter.ToString(hasher.Hash!).Replace("-", "").ToLowerInvariant();
            }
            for (int attempt = 0; attempt < 16; attempt++) {
                string candidate = AllocateUniqueConflictBackupPath(destination);
                try {
                    File.Move(temp, candidate);
                    actualDestination = candidate;
                    return true;
                } catch (IOException) when (File.Exists(candidate)) {
                }
            }
            string fallback = destination + "." + Guid.NewGuid().ToString("N");
            File.Move(temp, fallback);
            actualDestination = fallback;
            return true;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            errorMessage = ex.Message;
            return false;
        } finally {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    private static string TryCopyUnmutatedConflict(string source, string conflictBackupPath) {
        if (CopyLockedWithDigest(source, conflictBackupPath, "sha1", out _, out _, out string actual)) return actual;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(conflictBackupPath)!);
            string unique = AllocateUniqueConflictBackupPath(conflictBackupPath);
            File.Copy(source, unique, overwrite: false);
            return unique;
        } catch (IOException) {
            return source;
        } catch (UnauthorizedAccessException) {
            return source;
        }
    }

    private static CheckedMutationResult ReplaceCheckedWithProgress(
        string source,
        string destination,
        string temporary,
        string? expectedBeforeDigest,
        string? expectedAfterDigest,
        string conflictBackupPath,
        string? swappedPath,
        string? restoreDisplacedPath,
        CancellationToken token,
        Action<double>? progress,
        out bool destinationMutated) {
        destinationMutated = false;
        MmcInstanceCapabilities.RequireLegacyContainingInstance(destination, "旧环境文件替换");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (MmcInstancePaths.Attributes(temporary) is not null) throw new IOException("更新暂存文件已存在，请先检查原实例。");
        string swapped = swappedPath ?? (destination + ".pcl-replaced-" + Guid.NewGuid().ToString("N"));
        string restoreDisplaced = restoreDisplacedPath ?? (destination + ".pcl-restore-" + Guid.NewGuid().ToString("N"));
        string digestAlgorithm = AlgorithmOf(expectedBeforeDigest ?? expectedAfterDigest);
        try {
            FileTaskProgress.Copy(source, temporary, token, progress);
            token.ThrowIfCancellationRequested();
            if (expectedBeforeDigest is null) {
                if (File.Exists(destination)) {
                    string preserved = TryCopyUnmutatedConflict(destination, conflictBackupPath);
                    return new(preserved, DestinationUnrestored: false, HasFailure: true);
                }
                try {
                    File.Move(temporary, destination);
                    destinationMutated = true;
                } catch (IOException) when (File.Exists(destination)) {
                    string preserved = TryCopyUnmutatedConflict(destination, conflictBackupPath);
                    return new(preserved, DestinationUnrestored: false, HasFailure: true);
                }
                if (!MatchesLocked(destination, expectedAfterDigest, out bool afterIoError)) {
                    return new(destination, DestinationUnrestored: true, HasFailure: true,
                        FailureMessage: "写入后目标文件已被外部修改，未标记更新完成：" + destination,
                        ConfirmedConflict: !afterIoError);
                }
                return default;
            }
            if (!File.Exists(destination))
                throw new IOException("提交期间目标文件已消失，已停止更新：" + destination);
            // Re-check right after copying the payload before performing the atomic swap.
            if (!MatchesLocked(destination, expectedBeforeDigest, out bool preCheckIoError)) {
                if (preCheckIoError)
                    throw new IOException("提交期间无法校验目标文件（可能正在被其他程序写入），已停止更新：" + destination);
                string preserved = TryCopyUnmutatedConflict(destination, conflictBackupPath);
                return new(preserved, DestinationUnrestored: false, HasFailure: true, ConfirmedConflict: true);
            }
            // Capture the exact displaced file atomically at the pre-persisted swapped path.
            File.Replace(temporary, destination, swapped);
            destinationMutated = true;
            LockedDeleteResult swapResult = TryVerifyAndDeleteLocked(swapped, expectedBeforeDigest, out string? swapError);
            if (swapResult == LockedDeleteResult.Deleted) {
                if (!MatchesLocked(destination, expectedAfterDigest, out bool afterIoError)) {
                    return new(destination, DestinationUnrestored: true, HasFailure: true,
                        FailureMessage: "替换后目标文件已被外部修改，未标记更新完成：" + destination,
                        ConfirmedConflict: !afterIoError);
                }
                return default;
            }
            if (swapResult is LockedDeleteResult.IoError or LockedDeleteResult.NotFound) {
                return new(swapped, DestinationUnrestored: true, HasFailure: true,
                    FailureMessage: "替换后未能校验被替换的原文件，已保留交换文件：" + swapped + (string.IsNullOrEmpty(swapError) ? "" : "（" + swapError + "）"),
                    ConfirmedConflict: false);
            }
            // Displaced file differs from expectedBeforeDigest (concurrent save B). Copy under exclusive read before touching swapped.
            if (!CopyLockedWithDigest(swapped, conflictBackupPath, digestAlgorithm, out string? swappedDigest, out _, out string preservedConflictPath)) {
                return new(swapped, DestinationUnrestored: true, HasFailure: true, ConfirmedConflict: true);
            }
            conflictBackupPath = preservedConflictPath;
            // Only restore B back to destination if destination still holds incoming C; never overwrite a newer external save D.
            if (!MatchesLocked(destination, expectedAfterDigest, out _)) {
                bool swappedCleaned = VerifyAndDeleteLocked(swapped, swappedDigest);
                return new(
                    ConflictPath: conflictBackupPath,
                    DestinationUnrestored: true,
                    HasFailure: true,
                    SecondaryConflictPath: swappedCleaned ? null : swapped,
                    ConfirmedConflict: true);
            }
            // Capture whatever File.Replace displaces from destination into restoreDisplaced (never pass null).
            try {
                File.Replace(swapped, destination, restoreDisplaced);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                bool swappedCleaned = !File.Exists(swapped) || VerifyAndDeleteLocked(swapped, swappedDigest);
                return new(
                    ConflictPath: conflictBackupPath,
                    DestinationUnrestored: true,
                    HasFailure: true,
                    SecondaryConflictPath: swappedCleaned ? null : swapped,
                    FailureMessage: "替换冲突后未能恢复原文件，已保留冲突副本：" + conflictBackupPath + "（" + ex.Message + "）",
                    ConfirmedConflict: true);
            }
            // Verify the file displaced during restore was indeed incoming C before deleting it under FileShare.Delete.
            if (VerifyAndDeleteLocked(restoreDisplaced, expectedAfterDigest)) {
                bool destinationHasB = MatchesLocked(destination, swappedDigest, out _);
                return new(conflictBackupPath, DestinationUnrestored: !destinationHasB, HasFailure: true, ConfirmedConflict: true);
            }
            // Newer external save D arrived before restore (or restoreDisplaced is locked/unreadable). Preserve BOTH B and D!
            string newerBackupPath = conflictBackupPath + ".newer.bak";
            string preservedNewerPath = restoreDisplaced;
            if (CopyLockedWithDigest(restoreDisplaced, newerBackupPath, digestAlgorithm, out string? newerDigest, out _, out string uniqueNewerBackup)) {
                preservedNewerPath = uniqueNewerBackup;
                if (MatchesLocked(destination, swappedDigest, out _)) {
                    string secondDisplaced = destination + ".pcl-restore-b-" + Guid.NewGuid().ToString("N");
                    try {
                        File.Replace(restoreDisplaced, destination, secondDisplaced);
                        if (!VerifyAndDeleteLocked(secondDisplaced, swappedDigest)) {
                            preservedNewerPath = uniqueNewerBackup + " / " + secondDisplaced;
                        }
                    } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                        _ = VerifyAndDeleteLocked(restoreDisplaced, newerDigest);
                    }
                } else {
                    _ = VerifyAndDeleteLocked(restoreDisplaced, newerDigest);
                }
            }
            return new(
                ConflictPath: conflictBackupPath,
                DestinationUnrestored: true,
                HasFailure: true,
                SecondaryConflictPath: preservedNewerPath,
                FailureMessage: "替换冲突恢复期间检测到更新的外部保存，已同时保留多个冲突副本：" + conflictBackupPath + " / " + preservedNewerPath,
                ConfirmedConflict: true);
        } finally {
            if (File.Exists(temporary)) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    private static CheckedMutationResult DeleteChecked(string destination, string? expectedBeforeDigest, string conflictBackupPath) =>
        DeleteCheckedCore(destination, expectedBeforeDigest, conflictBackupPath, destination + ".pcl-deleted-" + Guid.NewGuid().ToString("N"), out _);

    private static CheckedMutationResult DeleteCheckedCore(string destination, string? expectedBeforeDigest, string conflictBackupPath, string swapped, out bool destinationMutated) {
        destinationMutated = false;
        MmcInstanceCapabilities.RequireLegacyContainingInstance(destination, "旧环境文件删除");
        if (!File.Exists(destination)) {
            if (expectedBeforeDigest is null) return default;
            throw new IOException("提交期间目标文件已消失，已停止更新：" + destination);
        }
        if (expectedBeforeDigest is null) {
            string preserved = TryCopyUnmutatedConflict(destination, conflictBackupPath);
            return new(preserved, DestinationUnrestored: false, HasFailure: true, ConfirmedConflict: true);
        }
        string digestAlgorithm = AlgorithmOf(expectedBeforeDigest);
        File.Move(destination, swapped);
        destinationMutated = true;
        LockedDeleteResult swapResult = TryVerifyAndDeleteLocked(swapped, expectedBeforeDigest, out string? swapError);
        if (swapResult == LockedDeleteResult.Deleted) {
            if (File.Exists(destination) || Directory.Exists(destination)) {
                return new(destination, DestinationUnrestored: true, HasFailure: true,
                    FailureMessage: "删除后目标文件已被外部重新创建，未标记更新完成：" + destination,
                    ConfirmedConflict: true);
            }
            return default;
        }
        if (swapResult is LockedDeleteResult.IoError or LockedDeleteResult.NotFound) {
            return new(swapped, DestinationUnrestored: true, HasFailure: true,
                FailureMessage: "删除后未能校验原文件，已保留交换文件：" + swapped + (string.IsNullOrEmpty(swapError) ? "" : "（" + swapError + "）"),
                ConfirmedConflict: false);
        }
        // ContentMismatch: swapped holds concurrent save B. Preserve under exclusive read before restoring.
        if (!CopyLockedWithDigest(swapped, conflictBackupPath, digestAlgorithm, out string? swappedDigest, out _, out string preservedConflictPath)) {
            return new(swapped, DestinationUnrestored: true, HasFailure: true, ConfirmedConflict: true);
        }
        conflictBackupPath = preservedConflictPath;
        try {
            File.Move(swapped, destination);
            bool destinationHasB = MatchesLocked(destination, swappedDigest, out _);
            return new(conflictBackupPath, DestinationUnrestored: !destinationHasB, HasFailure: true, ConfirmedConflict: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            bool swappedCleaned = !File.Exists(swapped) || VerifyAndDeleteLocked(swapped, swappedDigest);
            return new(
                ConflictPath: conflictBackupPath,
                DestinationUnrestored: true,
                HasFailure: true,
                SecondaryConflictPath: swappedCleaned ? null : swapped,
                FailureMessage: "删除冲突后未能恢复原文件，已保留冲突副本：" + conflictBackupPath + "（" + ex.Message + "）",
                ConfirmedConflict: true);
        }
    }

    private string? RollbackEntryChecked(JObject item, int index, string txDir, string versionFolder, string gameRoot, JObject log, string logFile) {
        string destination = item["target"]!.ToString();
        try {
            EnsureTargetWithin(versionFolder, gameRoot, destination);
            string? before = OptionalString(item["before"]);
            string? after = OptionalString(item["after"]);
            string? backup = OptionalString(item["backup"]);
            if (MatchesLocked(destination, before, out bool beforeIoError)) return null;
            if (beforeIoError) return "回滚期间无法校验目标文件，保留现场：" + destination;
            if (before is null) {
                LockedDeleteResult deleteResult = TryVerifyAndDeleteLocked(destination, after, out string? deleteError);
                return deleteResult switch {
                    LockedDeleteResult.Deleted or LockedDeleteResult.NotFound => null,
                    LockedDeleteResult.ContentMismatch => "文件已被外部修改，保留现场：" + destination,
                    _ => "回滚未完成：" + destination + (string.IsNullOrEmpty(deleteError) ? "" : "（" + deleteError + "）")
                };
            }
            if (backup is null) return "缺少更新备份，保留现场：" + destination;
            host.EnsureWithin(txDir, backup);
            if (!MatchesLocked(backup, before, out _)) return "更新备份校验失败，保留现场：" + destination;
            // Old journals have no staging id. Assign one only if recovery
            // itself must copy a backup. Never guess an older temporary name.
            if (log["stagingId"] == null) {
                log["stagingId"] = Guid.NewGuid().ToString("N");
                host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));
            }
            string temp = destination + ".pcl-rollback-" + StagingId(log);
            if (after is null) {
                if (File.Exists(destination)) return "文件已被外部修改，保留现场：" + destination;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (MmcInstancePaths.Attributes(temp) is not null) return "回滚暂存文件已存在，请先检查原实例。";
                try {
                    FileTaskProgress.Copy(backup, temp, CancellationToken.None, null);
                    try {
                        File.Move(temp, destination);
                    } catch (IOException) when (File.Exists(destination)) {
                        if (MatchesLocked(destination, before, out _)) return null;
                        return "文件已被外部修改，保留现场：" + destination;
                    }
                    if (!MatchesLocked(destination, before, out _)) return "回滚恢复后目标文件已被外部修改，保留现场：" + destination;
                    return null;
                } finally {
                    if (File.Exists(temp)) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                }
            }
            string rollbackConflictBackup = Path.Combine(txDir, index + ".rollback.conflict.bak");
            string rollbackSwapped = destination + ".pcl-rb-swap-" + Guid.NewGuid().ToString("N");
            string rollbackRestoreDisplaced = destination + ".pcl-rb-restore-" + Guid.NewGuid().ToString("N");
            item["rollbackSwapped"] = rollbackSwapped;
            item["rollbackRestoreDisplaced"] = rollbackRestoreDisplaced;
            item["rollbackConflictBackup"] = rollbackConflictBackup;
            host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));

            CheckedMutationResult result = ReplaceCheckedWithProgress(
                backup, destination, temp, expectedBeforeDigest: after, expectedAfterDigest: before,
                rollbackConflictBackup, rollbackSwapped, rollbackRestoreDisplaced,
                CancellationToken.None, null, out _);
            if (!result.IsFailure) {
                item.Remove("rollbackSwapped");
                item.Remove("rollbackRestoreDisplaced");
                item.Remove("rollbackConflictBackup");
                return null;
            }
            if (result.ConfirmedConflict) item["conflictDetected"] = true;
            if (result.ConflictPath is not null) item["rollbackConflictBackup"] = result.ConflictPath;
            if (result.SecondaryConflictPath is not null) item["rollbackNewerConflictBackup"] = result.SecondaryConflictPath;
            return result.FailureMessage ?? ("文件已被外部修改，保留现场与冲突副本：" + destination + (result.ConflictPath is null ? "" : " / " + result.ConflictPath));
        } catch (Exception rollbackFailure) {
            return "回滚未完成：" + destination + "（" + rollbackFailure.Message + "）";
        }
    }

    private SwapArtifactState ReconcileSwapArtifact(
        string? artifactPath,
        string? expectedDigest,
        string conflictBackupPath,
        string versionFolder,
        string gameRoot,
        JObject item,
        string conflictFieldName,
        JObject log,
        string logFile,
        out string? errorMessage) {
        errorMessage = null;
        if (string.IsNullOrEmpty(artifactPath) || !File.Exists(artifactPath)) return SwapArtifactState.Clean;
        EnsureTargetWithin(versionFolder, gameRoot, artifactPath!);
        LockedDeleteResult result = TryVerifyAndDeleteLocked(artifactPath!, expectedDigest, out string? ioError);
        if (result is LockedDeleteResult.Deleted or LockedDeleteResult.NotFound) return SwapArtifactState.Clean;
        if (result == LockedDeleteResult.IoError) {
            errorMessage = "恢复期间暂时无法校验交换文件，已保留现场：" + artifactPath + (string.IsNullOrEmpty(ioError) ? "" : "（" + ioError + "）");
            return SwapArtifactState.TransientError;
        }
        string algorithm = AlgorithmOf(expectedDigest);
        string preservedPath = artifactPath!;
        bool copied = CopyLockedWithDigest(artifactPath!, conflictBackupPath, algorithm, out string? artifactDigest, out _, out string uniqueBackupPath);
        if (copied) preservedPath = uniqueBackupPath;
        item[conflictFieldName] = preservedPath;
        item["conflictDetected"] = true;
        log["complete"] = false;
        log["rolledBack"] = false;
        log["rollbackIncomplete"] = true;
        host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));
        if (copied && artifactDigest is not null) {
            _ = VerifyAndDeleteLocked(artifactPath!, artifactDigest);
        }
        errorMessage = "恢复期间检测到交换文件包含外部并发保存，已保留冲突副本：" + preservedPath;
        return SwapArtifactState.ConflictPreserved;
    }

    public List<string> Pending(string versionFolder) {
        string folder = Path.Combine(versionFolder, "PCL", "PackUpdateBackups");
        host.EnsureWithin(versionFolder, folder);
        List<string> result = new();
        if (!Directory.Exists(folder)) return result;
        foreach (string child in Directory.GetDirectories(folder)) {
            host.EnsureWithin(versionFolder, child);
            string logFile = Path.Combine(child, "transaction.json");
            host.EnsureWithin(versionFolder, logFile);
            if (File.Exists(logFile) && new FileInfo(logFile).Length <= 16 * 1024 * 1024 && !(bool)JObject.Parse(File.ReadAllText(logFile))["complete"]!) result.Add(logFile);
        }
        return result;
    }
    private bool EnsureRecoveryBackup(JObject item, int index, string txDir, string versionFolder,
        string gameRoot, string before, JObject log, string logFile) {
        if (OptionalString(item["backup"]) is string backup) {
            host.EnsureWithin(txDir, backup);
            if (MatchesLocked(backup, before, out _)) return true;
        }
        if (OptionalString(item["swapped"]) is not string swap) return false;
        EnsureTargetWithin(versionFolder, gameRoot, swap);
        if (!MatchesLocked(swap, before, out _)) return false;
        string repaired = Path.Combine(txDir, index + ".recovered.bak");
        if (!CopyLockedWithDigest(swap, repaired, AlgorithmOf(before), out _, out _, out string actual) ||
            !MatchesLocked(actual, before, out _)) return false;
        item["backup"] = actual;
        host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));
        return true;
    }

    private static string StagingId(JObject log) {
        if (log["stagingId"]?.Type != JTokenType.String ||
            !Guid.TryParseExact((string?)log["stagingId"], "N", out var id) || id == Guid.Empty)
            throw new IOException("更新备份中的暂存标识无效，请检查原实例。");
        return id.ToString("N");
    }

    // The copy may have stopped before Flush. It is never the installed
    // copy or the rollback source. Retain unknown bytes inside the transaction
    // and only remove the staging file if its contents still match the backup.
    private void RecoverStaging(string versionFolder, string gameRoot, string path, string expected, string backup) {
        if (MmcInstancePaths.Attributes(path) is not { } attributes) return;
        EnsureTargetWithin(versionFolder, gameRoot, path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("更新暂存文件类型已变化，保留现场：" + path);
        var result = TryVerifyAndDeleteLocked(path, expected, out _);
        if (result is LockedDeleteResult.Deleted or LockedDeleteResult.NotFound) return;
        if (result == LockedDeleteResult.ContentMismatch &&
            CopyLockedWithDigest(path, backup, "sha256", out var hash, out _, out _) &&
            VerifyAndDeleteLocked(path, hash)) return;
        throw new IOException("暂时无法保存或清理更新暂存文件，保留现场：" + path);
    }

    public void Recover(string versionFolder, string gameRoot) {
        using var gameLock = AcquireGameLock(gameRoot);
        MmcInstanceCapabilities.RequireLegacy(versionFolder, "恢复旧环境文件事务");
        MmcInstanceCapabilities.RequireLegacyContainingInstance(gameRoot, "恢复旧环境文件事务");
        foreach (string logFile in Pending(versionFolder)) {
            string txDir = Path.GetDirectoryName(logFile)!;
            using FileStream txLock = AcquireTransactionLock(txDir);
            JObject log = JObject.Parse(File.ReadAllText(logFile));
            if ((bool)log["complete"]!) continue;
            JArray items = (JArray)log["files"]!;
            if (!PathUtils.IsSame(log["gameRoot"]!.ToString(), gameRoot)) throw new IOException("更新备份对应的游戏目录已经变化，请手动检查备份。");

            string? stagingId = log["stagingId"] == null ? null : StagingId(log);
            List<string> errors = new();
            HashSet<int> blockedIndices = new();
            bool anyConfirmedConflict = false;

            for (int index = 0; index < items.Count; index++) {
                JObject item = (JObject)items[index];
                string destination = item["target"]!.ToString();
                EnsureTargetWithin(versionFolder, gameRoot, destination);
                string? before = OptionalString(item["before"]);
                string? after = OptionalString(item["after"]);
                string conflictBackup = OptionalString(item["conflictBackup"]) ?? Path.Combine(txDir, index + ".conflict.bak");
                if (PathUtils.IsParentOf(txDir, conflictBackup)) host.EnsureWithin(txDir, conflictBackup);
                else conflictBackup = Path.Combine(txDir, index + ".conflict.bak");

                if (stagingId != null) {
                    if (after != null) RecoverStaging(versionFolder, gameRoot, destination + ".pcl-update-" + stagingId,
                        after, Path.Combine(txDir, index + ".update.partial.bak"));
                    if (before != null) RecoverStaging(versionFolder, gameRoot, destination + ".pcl-rollback-" + stagingId,
                        before, Path.Combine(txDir, index + ".rollback.partial.bak"));
                }

                // Keep the swap intact until an independently verified baseline exists.
                if (before is not null && !EnsureRecoveryBackup(item, index, txDir, versionFolder, gameRoot, before, log, logFile)) {
                    blockedIndices.Add(index);
                    errors.Add("更新备份校验失败，已保留交换文件：" + destination);
                    continue;
                }

                var artifacts = new (string? Path, string? Expected, string Backup, string Field)[] {
                    (OptionalString(item["swapped"]), before, conflictBackup, "conflictBackup"),
                    (OptionalString(item["restoreDisplaced"]), after, conflictBackup + ".newer.bak", "newerConflictBackup"),
                    (OptionalString(item["rollbackSwapped"]), after, Path.Combine(txDir, index + ".rollback.conflict.bak"), "rollbackConflictBackup"),
                    (OptionalString(item["rollbackRestoreDisplaced"]), before, Path.Combine(txDir, index + ".rollback.conflict.bak.newer.bak"), "rollbackNewerConflictBackup")
                };
                foreach (var artifact in artifacts) {
                    SwapArtifactState state = ReconcileSwapArtifact(artifact.Path, artifact.Expected, artifact.Backup, versionFolder, gameRoot, item, artifact.Field, log, logFile, out string? artifactError);
                    if (state != SwapArtifactState.Clean) {
                        blockedIndices.Add(index);
                        if (state == SwapArtifactState.ConflictPreserved) anyConfirmedConflict = true;
                        if (artifactError is not null) errors.Add(artifactError);
                    }
                }

                if (item["conflictDetected"]?.Type == JTokenType.Boolean && item["conflictDetected"]!.Value<bool>()) {
                    if (blockedIndices.Add(index)) errors.Add("中断期间检测到未解决的并发冲突，已保留现场：" + destination);
                    anyConfirmedConflict = true;
                    continue;
                }

                if (blockedIndices.Contains(index)) continue;

                bool afterIoError = false;
                bool matchesBefore = MatchesLocked(destination, before, out bool beforeIoError);
                bool matchesAfter = !matchesBefore && !beforeIoError && MatchesLocked(destination, after, out afterIoError);
                if (beforeIoError || afterIoError) {
                    blockedIndices.Add(index);
                    errors.Add("恢复期间暂时无法校验目标文件，已保留现场：" + destination);
                    continue;
                }
                if (!matchesBefore && !matchesAfter) {
                    blockedIndices.Add(index);
                    anyConfirmedConflict = true;
                    errors.Add("中断后文件又发生变化，已保留现场：" + destination);
                    continue;
                }
            }

            for (int index = items.Count - 1; index >= 0; index--) {
                if (blockedIndices.Contains(index)) continue;
                JObject item = (JObject)items[index];
                string? rollbackError = RollbackEntryChecked(item, index, txDir, versionFolder, gameRoot, log, logFile);
                if (rollbackError is not null) {
                    anyConfirmedConflict = true;
                    errors.Add(rollbackError);
                }
            }

            if (errors.Count > 0) {
                log["complete"] = false;
                log["rolledBack"] = false;
                if (anyConfirmedConflict) log["rollbackIncomplete"] = true;
                log["rollbackErrors"] = new JArray(errors);
                host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));
                throw new IOException("恢复未完成，已保留并发修改与更新备份，请先检查恢复现场。\r\n" + string.Join("\r\n", errors));
            }

            log["complete"] = true;
            log["rolledBack"] = true;
            log.Remove("rollbackIncomplete");
            log.Remove("rollbackErrors");
            host.AtomicWrite(logFile, Encoding.UTF8.GetBytes(log.ToString()));
        }
    }
}
