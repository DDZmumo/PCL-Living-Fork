// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PCLCS.Applications;

public enum InstallStage { Extracting, Validated, BackedUp }
public sealed class InstallDecisionRequiredException(InstallPlan? plan = null) :
    InvalidOperationException("安装目标或安装包需要重新确认。") {
    public InstallPlan? Plan { get; } = plan;
}
public sealed record InstallationResult(string Name, string Target, string? Backup);

public sealed class InstallPlan {
    internal InstallPlan(string workspaceId, string name, string archive, string sha256, string target, DirectoryBinding? parent,
        DirectoryBinding? existing, string? previousTree) {
        Name = name;
        Archive = archive;
        Sha256 = sha256;
        Target = target;
        Existing = existing;
        Parent = parent;
        PreviousTree = previousTree;
        // The CLI must re-open the workspace on each invocation. Bind its
        // approval to the same input bytes and existing directory, not just
        // the instance name. This is a change detector, not an access token.
        if (existing != null) {
            var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
                workspaceId, Name, Archive, Sha256, Target, Scope,
                parent = parent?.Identity, existing = existing.Identity, previousTree
            });
            Confirmation = Convert.ToHexString(SHA256.HashData(data));
        }
    }
    internal DirectoryBinding? Existing { get; }
    internal DirectoryBinding? Parent { get; }
    internal string? PreviousTree { get; }
    public string Name { get; }
    public string Target { get; }
    public string Archive { get; }
    public string Sha256 { get; }
    public bool ReplacesExisting => Existing != null;
    public string Scope => "version-directory";
    public string? Confirmation { get; }
}

/// <summary>Installs an explicit, fully packaged ordinary version. No download or UI side effects during planning.</summary>
public sealed partial class InstanceInstaller(LauncherSession session, LauncherWorkspace workspace) {
    public static void ValidateName(string name) {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\']) >= 0)
            throw new IOException("版本名必须是一个文件夹名。");
        MmcInstancePaths.ValidateSegments(name);
    }

    public InstallPlan Prepare(string name, string source, string? sha256, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string target = workspace.Resolve("versions", name);
        ValidateName(name);
        string archive = Path.GetFullPath(source);
        if (File.Exists(target)) throw new IOException("安装目录已被文件占用。");
        string versions = Path.GetDirectoryName(target)!;
        var parent = Directory.Exists(versions) ? DirectoryBinding.Capture(versions) : null;
        var existing = Directory.Exists(target) ? DirectoryBinding.Capture(target) : null;
        string? previousTree = null;
        if (existing != null) {
            CheckExisting(target);
            previousTree = TreeDigest(target, token);
            existing.Validate();
        }
        using var input = LauncherWorkspace.OpenRegularFile(archive, lockArchive: true);
        var digest = Digest(input, token);
        if (sha256 != null && !digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包校验失败。");
        return new(workspace.MarkerId, name, archive, digest, target, parent, existing, previousTree);
    }

    private static string Digest(FileStream stream, CancellationToken token) =>
        Convert.ToHexString(HashFile(stream, token));

    private static byte[] HashFile(FileStream stream, CancellationToken token) =>
        SHA256.HashDataAsync(stream, token).AsTask().GetAwaiter().GetResult();

    private static void CheckExisting(string target) {
        RequireLegacy(target, "替换版本");
        if (MmcInstancePaths.Attributes(Path.Combine(target, ".pclignore")) != null)
            throw new IOException("目标实例有未完成的安装，请先处理。");
    }

    private static void RequireLegacy(string root, string operation) {
        // MmcManagementProbe opens each existing hint synchronously. Refuse pipes
        // here as well as during the later walk of all user files.
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
            string pcl = Path.Combine(root, "PCL");
            MmcInstancePaths.EnsureNoLinks(pcl);
            CheckHint(Path.Combine(pcl, "InstanceDefinition.json"));
            CheckHint(Path.Combine(pcl, "config.json"));
            CheckHint(Path.Combine(root, Path.GetFileName(root) + ".json"));
        }
        MmcInstanceCapabilities.RequireLegacy(root, operation);

        static void CheckHint(string path) {
            if (MmcInstancePaths.Attributes(path) is null) return;
            using var input = LauncherWorkspace.OpenRegularFile(path);
        }
    }

    // Replacement moves the entire directory, including saves and empty folders. Each
    // record is a kind, an exact NUL-terminated relative path, then 32 bytes for files.
    // Sorting one folder at a time avoids retaining a manifest of the whole instance.
    private static string TreeDigest(string root, CancellationToken token) {
        using var tree = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var folder)) {
            token.ThrowIfCancellationRequested();
            MmcInstancePaths.EnsureNoLinks(folder);
            var entries = new List<string>();
            foreach (string path in Directory.EnumerateFileSystemEntries(folder)) {
                token.ThrowIfCancellationRequested();
                entries.Add(path);
            }
            entries.Sort(StringComparer.Ordinal);
            foreach (string path in entries) {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("原实例包含链接或重解析点。");
                bool directory = (attributes & FileAttributes.Directory) != 0;
                tree.AppendData(directory ? "D"u8 : "F"u8);
                tree.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, path)));
                tree.AppendData("\0"u8);
                if (directory) {
                    pending.Push(path);
                } else {
                    tree.AppendData(HashEntry(path, token));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(tree.GetHashAndReset());
    }

    private static byte[] HashEntry(string path, CancellationToken token) {
        if (OperatingSystem.IsWindows()) MmcInstancePaths.EnsureNoLinks(path);
        using var input = LauncherWorkspace.OpenRegularFile(path);
        if (OperatingSystem.IsWindows()) MmcInstancePaths.EnsureNoLinks(path);
        return HashFile(input, token);
    }

    private static void VerifyTree(InstallPlan plan, string path, CancellationToken token) {
        if (TreeDigest(path, token) != plan.PreviousTree)
            throw new IOException("原实例内容在确认后发生变化，请重新确认。");
    }

    private void CheckTarget(InstallPlan plan) {
        if (workspace.Resolve("versions", plan.Name) != plan.Target || File.Exists(plan.Target))
            throw new IOException("安装目标已变化。");
        plan.Parent?.Validate();
        if (plan.Existing is null) {
            if (Directory.Exists(plan.Target)) throw new IOException("安装期间出现了同名目录。");
        } else {
            plan.Existing.Validate();
            CheckExisting(plan.Target);
        }
    }

    /// <summary>Consume an approval obtained from a previous process only for an identical replacement.</summary>
    public InstallationResult Apply(InstallPlan plan, string? confirmation, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!string.Equals(confirmation, plan.Confirmation, StringComparison.OrdinalIgnoreCase))
            throw new InstallDecisionRequiredException(plan);
        return Apply(plan, plan.ReplacesExisting, token);
    }

    public InstallationResult Apply(InstallPlan plan, bool replace, CancellationToken token,
        Action<InstallStage>? progress = null) {
        token.ThrowIfCancellationRequested();
        if (plan.ReplacesExisting && !replace) throw new InstallDecisionRequiredException(plan);
        using var reservation = session.Instances.TryReserve(InstanceOperation.Install, plan.Target)
            ?? throw new IOException("安装目录正在使用。");
        CheckTarget(plan);
        string transaction = Guid.NewGuid().ToString("N");
        string stage = workspace.Resolve(".pcl-install-" + transaction);
        MmcOwnedImportReservation.CreateExclusiveDirectory(stage);
        var owner = DirectoryBinding.Capture(stage);
        string staged = Path.Combine(stage, "versions", plan.Name);
        string? backup = null;
        try {
            PackArchiveExtraction.Receipt receipt;
            using (var source = LauncherWorkspace.OpenRegularFile(plan.Archive, lockArchive: true)) {
                if (Digest(source, token) != plan.Sha256) throw new InvalidDataException("安装包在确认后发生变化。");
                source.Position = 0;
                using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
                progress?.Invoke(InstallStage.Extracting);
                owner.Validate();
                receipt = PackArchiveExtraction.Unpack(archive, staged, token, instance: true)!;
            }
            string json = Path.Combine(staged, plan.Name + ".json");
            string jar = Path.Combine(staged, plan.Name + ".jar");
            if (!File.Exists(json) || !File.Exists(jar) || new FileInfo(jar).Length == 0)
                throw new InvalidDataException("安装包缺少完整版本文件。");
            RequireLegacy(staged, "导入普通版本");
            var entry = InstanceCatalogService.Scan(stage, token).Instances.SingleOrDefault();
            if (entry is not { State: not 0, Managed: false } || entry.Name != plan.Name)
                throw new InvalidDataException("安装包版本校验失败。");
            var metadata = JObject.Parse(LegacyBaseOperations.ReadLegacyText(json));
            if (!string.Equals((string?)metadata["id"], plan.Name, StringComparison.Ordinal))
                throw new InvalidDataException("版本元数据标识与安装目标不一致。");
            if ((string?)metadata["downloads"]?["client"]?["sha1"] is { } hash) {
                using var client = LauncherWorkspace.OpenRegularFile(jar);
                var actual = SHA1.HashDataAsync(client, token).AsTask().GetAwaiter().GetResult();
                if (!hash.Equals(Convert.ToHexString(actual), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("客户端校验失败。");
            }
            progress?.Invoke(InstallStage.Validated);
            token.ThrowIfCancellationRequested();
            owner.Validate();
            CheckTarget(plan);
            var versions = Directory.CreateDirectory(workspace.Resolve("versions"));
            var parent = DirectoryBinding.Capture(versions.FullName);
            DirectoryBinding? backupParent = null;
            if (plan.Existing != null) {
                // Do the expensive comparison once before the move, after extraction.
                VerifyTree(plan, plan.Target, token);
                string previous = workspace.Resolve("install-backups", transaction);
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                workspace.Check(previous);
                backupParent = DirectoryBinding.Capture(Path.GetDirectoryName(previous)!);
                plan.Existing.Validate();
                token.ThrowIfCancellationRequested();
                Directory.Move(plan.Target, previous);
                backup = previous;
            }
            try {
                if (backup != null) progress?.Invoke(InstallStage.BackedUp);
                token.ThrowIfCancellationRequested();
                receipt.Validate(token);
                if (backup != null) {
                    workspace.Validate();
                    ValidateBackup();
                    VerifyTree(plan, backup, token);
                    ValidateBackup();
                }
                parent.Validate();
                owner.Validate();
                workspace.Validate();
                workspace.Check(staged);
                token.ThrowIfCancellationRequested();
                Directory.Move(staged, plan.Target); // final publication, no cancellable work after this point
            } catch (Exception failure) {
                if (backup != null) {
                    try {
                        parent.Validate();
                        workspace.Validate();
                        // Preserve edits made during the move. Only the original directory
                        // may be restored, but its contents need not match the approval.
                        ValidateBackup();
                        Directory.Move(backup, plan.Target);
                    } catch (Exception rollback) {
                        throw new IOException("安装回滚失败，原实例保存在 " + backup, new AggregateException(failure, rollback));
                    }
                }
                throw;
            }
            return new(plan.Name, plan.Target, backup);

            void ValidateBackup() {
                backupParent!.Validate();
                workspace.Check(backup!);
                if (Platform.DirectoryIdentity.Read(backup!) != plan.Existing!.Identity)
                    throw new IOException("原实例备份目录已变化。");
            }
        } finally {
            // A replaced staging directory is no longer ours. Cleanup failure
            // must never hide the rollback path or undo a successful result.
            try { owner.Validate(); Directory.Delete(stage, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                System.Diagnostics.Trace.TraceWarning("清理暂存目录失败 {0}: {1}", stage, error.Message);
            }
        }
    }
}
