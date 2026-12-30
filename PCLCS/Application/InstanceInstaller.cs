// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.IO.Compression;
using System.Security.Cryptography;

namespace PCLCS.Applications;

public enum InstallStage { Extracting, Validated, BackedUp }
public sealed class InstallDecisionRequiredException(InstallPlan? plan = null) :
    InvalidOperationException("安装目标或安装包需要重新确认。") {
    public InstallPlan? Plan { get; } = plan;
}
public sealed record InstallationResult(string Name, string Target, string? Backup);

public sealed class InstallPlan {
    internal InstallPlan(string workspaceId, string name, string archive, string sha256, string target, DirectoryBinding? parent,
        DirectoryBinding? existing, string?[]? previousFiles) {
        Name = name;
        Archive = archive;
        Sha256 = sha256;
        Target = target;
        Existing = existing;
        Parent = parent;
        PreviousFiles = previousFiles;
        // The CLI must re-open the workspace on each invocation. Bind its
        // approval to the same input bytes and existing directory, not just
        // the instance name. This is a change detector, not an access token.
        if (existing != null) {
            var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
                workspaceId, Name, Archive, Sha256, Target, Scope,
                parent = parent?.Identity, existing = existing.Identity, previousFiles
            });
            Confirmation = Convert.ToHexString(SHA256.HashData(data));
        }
    }
    internal DirectoryBinding? Existing { get; }
    internal DirectoryBinding? Parent { get; }
    internal string?[]? PreviousFiles { get; }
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
    public InstallPlan Prepare(string name, string source, string? sha256, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string target = workspace.Resolve("versions", name);
        MmcInstancePaths.ValidateSegments(name);
        string archive = Path.GetFullPath(source);
        if (File.Exists(target)) throw new IOException("安装目录已被文件占用。");
        string versions = Path.GetDirectoryName(target)!;
        var parent = Directory.Exists(versions) ? DirectoryBinding.Capture(versions) : null;
        var existing = Directory.Exists(target) ? DirectoryBinding.Capture(target) : null;
        var previousFiles = existing == null ? null : CheckExisting(target, name, token);
        using var input = File.OpenRead(archive);
        var digest = Digest(input, token);
        if (sha256 != null && !digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包校验失败。");
        return new(workspace.MarkerId, name, archive, digest, target, parent, existing, previousFiles);
    }

    private static string Digest(FileStream stream, CancellationToken token) =>
        Convert.ToHexString(SHA256.HashDataAsync(stream, token).AsTask().GetAwaiter().GetResult());

    private static string?[] CheckExisting(string target, string name, CancellationToken token) {
        MmcInstanceCapabilities.RequireLegacy(target, "替换版本");
        if (MmcInstancePaths.Attributes(Path.Combine(target, ".pclignore")) != null)
            throw new IOException("目标实例有未完成的安装，请先处理。");
        return new[] { name + ".json", name + ".jar", "PCL/config.json", "PCL/Setup.ini" }.Select(relative => {
            string file = Path.Combine(target, relative);
            MmcInstancePaths.EnsureNoLinks(file);
            if (MmcInstancePaths.Attributes(file) == null) return null;
            using var stream = File.OpenRead(file);
            return Digest(stream, token);
        }).ToArray();
    }

    private void CheckTarget(InstallPlan plan, CancellationToken token) {
        if (workspace.Resolve("versions", plan.Name) != plan.Target || File.Exists(plan.Target))
            throw new IOException("安装目标已变化。");
        plan.Parent?.Validate();
        if (plan.Existing is null) {
            if (Directory.Exists(plan.Target)) throw new IOException("安装期间出现了同名目录。");
        } else {
            plan.Existing.Validate();
            if (!plan.PreviousFiles!.SequenceEqual(CheckExisting(plan.Target, plan.Name, token)))
                throw new IOException("原实例组件或设置在确认后发生变化。");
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
        CheckTarget(plan, token);
        string transaction = Guid.NewGuid().ToString("N");
        string stage = workspace.Resolve(".pcl-install-" + transaction);
        MmcOwnedImportReservation.CreateExclusiveDirectory(stage);
        var owner = DirectoryBinding.Capture(stage);
        string staged = Path.Combine(stage, "versions", plan.Name);
        string? backup = null;
        try {
            PackArchiveExtraction.Receipt receipt;
            using (var source = File.OpenRead(plan.Archive)) {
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
            MmcInstanceCapabilities.RequireLegacy(staged, "导入普通版本");
            var entry = InstanceCatalogService.Scan(stage, token).Instances.SingleOrDefault();
            if (entry is not { State: not 0, Managed: false } || entry.Name != plan.Name)
                throw new InvalidDataException("安装包版本校验失败。");
            var metadata = JObject.Parse(LegacyBaseOperations.ReadLegacyText(json));
            if (!string.Equals((string?)metadata["id"], plan.Name, StringComparison.Ordinal))
                throw new InvalidDataException("版本元数据标识与安装目标不一致。");
            if ((string?)metadata["downloads"]?["client"]?["sha1"] is { } hash) {
                using var client = File.OpenRead(jar);
                var actual = SHA1.HashDataAsync(client, token).AsTask().GetAwaiter().GetResult();
                if (!hash.Equals(Convert.ToHexString(actual), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("客户端校验失败。");
            }
            progress?.Invoke(InstallStage.Validated);
            token.ThrowIfCancellationRequested();
            owner.Validate();
            CheckTarget(plan, token);
            var versions = Directory.CreateDirectory(workspace.Resolve("versions"));
            var parent = DirectoryBinding.Capture(versions.FullName);
            DirectoryBinding? backupParent = null;
            Platform.DirectoryIdentity? original = null;
            if (plan.Existing != null) {
                string previous = workspace.Resolve("install-backups", transaction);
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                workspace.Check(previous);
                backupParent = DirectoryBinding.Capture(Path.GetDirectoryName(previous)!);
                plan.Existing.Validate();
                original = Platform.DirectoryIdentity.Read(plan.Target);
                token.ThrowIfCancellationRequested();
                Directory.Move(plan.Target, previous);
                backup = previous;
            }
            try {
                if (backup != null) progress?.Invoke(InstallStage.BackedUp);
                token.ThrowIfCancellationRequested();
                receipt.Validate(token);
                parent.Validate();
                owner.Validate();
                workspace.Validate();
                workspace.Check(staged);
                if (backup != null) ValidateBackup();
                token.ThrowIfCancellationRequested();
                Directory.Move(staged, plan.Target); // final publication, no cancellable work after this point
            } catch (Exception failure) {
                if (backup != null) {
                    try {
                        parent.Validate();
                        workspace.Validate();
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
                if (Platform.DirectoryIdentity.Read(backup!) != original)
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
