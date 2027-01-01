// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyAutoFillEngine<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TVersion, TNetFile, TItem, TPlan, TActivation, TOptions, TCache> {
    // Resolve one independent group at a time. A subsequent check uses the actual
    // installed state rather than combining speculative changes from separate groups.
    public TPlan? PrepareDisable(string root, TReport report, TReport shown, CancellationToken token) {
        root = Path.GetFullPath(root);
        var origin = report.PackOrigin;
        if (origin?.IsPack == true && (!origin.Complete || !shown.PackLaunchProjected ||
            !ReferenceEquals(origin, shown.PackOrigin) || host.ApplyTransaction == null)) return null;

        TPlan? Offer(string reason, IEnumerable<string[]> choices, string[] involved, TIssue? problem) {
            TPlan? result = null;
            foreach (var files in choices) {
                token.ThrowIfCancellationRequested();
                if (files.Length == 0 || files.Any(path => !CanDisable(root, path, origin))) continue;
                if (!SafeWithout(report, files, problem, token)) continue;
                var option = new DependencyDisableOption {
                    Keep = string.Join("、", involved.Except(files, StringComparer.OrdinalIgnoreCase).Select(Path.GetFileName))
                };
                try {
                    foreach (string file in files) option.Files.Add((file, host.FileHash(file, false)));
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                result ??= new TPlan { Root = root, Report = report, Stamp = Fingerprint(report), DisableReason = reason };
                result.DisableOptions.Add(option);
            }
            return result;
        }

        var wrong = shown.Issues.Where(issue => issue.IsError && issue.KindValue == ModDependencyIssueKind.LoaderMismatch)
            .Select(issue => issue.Owner.RootPath).Where(path => CanDisable(root, path, origin)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (wrong.Length > 0 && Offer("以下模组不适用于当前加载器。", [wrong], wrong, null) is { } mismatch)
            return mismatch;

        foreach (var issue in shown.Issues.Where(issue => issue.IsError)) {
            var owner = issue.Owner;
            if (owner == null || owner.IsNested || !owner.Enabled) continue;
            if (issue.KindValue == ModDependencyIssueKind.VersionMismatch && issue.Requirement?.Id is "minecraft" or "forge" or "neoforge" or "fabricloader" or "quilt_loader") {
                string[] file = [owner.RootPath];
                if (Offer("模组与当前游戏或加载器版本不匹配。", [file], file, issue) is { } version) return version;
            }
            if (issue.KindValue is not (ModDependencyIssueKind.Incompatible or ModDependencyIssueKind.DuplicateId)) continue;
            if (issue.RelatedMods.Any(mod => mod.IsBuiltin || mod.IsNested || mod.IsCandidate || !mod.Enabled)) continue;
            string[] paths = issue.RelatedMods.Select(mod => mod.RootPath).Prepend(owner.RootPath)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length < 2 || paths.Length > 12) continue;
            bool duplicate = issue.KindValue == ModDependencyIssueKind.DuplicateId;
            var alternatives = duplicate ? paths.Select(keep => paths.Where(path => path != keep).ToArray()) :
                paths.Select(path => new[] { path });
            if (Offer(duplicate ? "同一模组存在多个版本。" : "这些模组声明了不兼容关系。", alternatives, paths, issue) is { } conflict)
                return conflict;
        }

        // Exact platform conflicts remain advisory. Only offer an explicit choice when both
        // files still match their fingerprints and neither a filename nor a guess is involved.
        foreach (var file in shown.OnlineFiles.Where(file => file.Enabled && file.IsSupplementTarget)) {
            foreach (var rule in file.Matches.Where(match => match.IsExact).SelectMany(match => match.Dependencies)
                .Where(rule => rule.Kind == "incompatible" && rule.EnabledPaths.Count == 1)) {
                token.ThrowIfCancellationRequested();
                if (shown.LaunchPlatformFilter?.Invoke(file, rule) == false) continue;
                var peer = shown.OnlineFiles.FirstOrDefault(peer => peer.Enabled &&
                    SameFilePath(peer.FullPath, rule.EnabledPaths[0]) && peer.Matches.Any(match => match.IsExact &&
                        match.Platform == rule.Platform && match.ProjectId == rule.ProjectId &&
                        (string.IsNullOrEmpty(rule.VersionId) || match.VersionId == rule.VersionId)));
                if (peer == null || SameFilePath(file.FullPath, peer.FullPath)) continue;
                string[] paths = [file.FullPath, peer.FullPath];
                try {
                    if (paths.Any(path => !SameFilePath(Path.GetDirectoryName(path) ?? "", root))) continue;
                    if (!string.Equals(file.Sha1, host.FileHash(file.FullPath, false), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(peer.Sha1, host.FileHash(peer.FullPath, false), StringComparison.OrdinalIgnoreCase)) continue;
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                if (Offer("下载平台声明两个文件不兼容，尚未判定为加载器错误。", paths.Select(path => new[] { path }),
                    paths, null) is { } conflict) return conflict;
            }
        }

        // Missing descriptors, unreadable files, or optional dependencies alone do not prove a bad jar.
        if (report.MetadataIncomplete && Directory.Exists(root)) {
            var known = report.Mods.Select(mod => mod.RootPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var broken = new List<string>();
            foreach (string path in Directory.EnumerateFiles(root, "*.jar", new EnumerationOptions {
                IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            })) {
                token.ThrowIfCancellationRequested();
                if (known.Contains(path) || !CanDisable(root, path, origin)) continue;
                try { using var archive = ZipFile.OpenRead(path); _ = archive.Entries.Count; }
                catch (InvalidDataException) { broken.Add(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            if (broken.Count > 0) return Offer("以下 JAR 文件的压缩结构已损坏。", [broken.ToArray()], broken.ToArray(), null);
        }
        return null;
    }

    private bool CanDisable(string root, string path, PackDependencyOrigin? origin) {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            !SameFilePath(Path.GetDirectoryName(path) ?? "", root) ||
            (origin?.IsPack == true && !origin.IsPersonal(path))) return false;
        try {
            host.EnsureWithin(root, path);
            host.EnsureWithin(root, path + ".disabled");
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                !File.Exists(path + ".disabled") && !Directory.Exists(path + ".disabled");
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool SafeWithout(TReport report, IEnumerable<string> files, TIssue? target, CancellationToken token) {
        var removed = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = new TReport { Context = report.Context, Builtins = report.Builtins, MetadataIncomplete = report.MetadataIncomplete };
        after.Mods.AddRange(report.Mods.Select(mod => mod.CopyWithEnabled(mod.Enabled && !removed.Contains(mod.RootPath))));
        BuildReport(after, token);
        var previous = report.Issues.Select(IssueKey).ToHashSet(StringComparer.Ordinal);
        var previousErrors = report.Issues.Where(issue => issue.IsError).Select(IssueKey).ToHashSet(StringComparer.Ordinal);
        if (after.Issues.Any(issue => (target != null && IssueKey(issue) == IssueKey(target)) ||
            issue.IsError && !previousErrors.Contains(IssueKey(issue)) ||
            (issue.KindValue is ModDependencyIssueKind.MissingRequired or ModDependencyIssueKind.VersionMismatch) &&
            !previous.Contains(IssueKey(issue)))) return false;
        var satisfied = report.Edges.Where(edge => edge.Evaluated && edge.Requirement.KindValue == ModDependencyKind.Required &&
            edge.StateValue == ModDependencyMatchState.Satisfied)
            .Select(edge => (edge.Owner.Key, edge.Requirement.Display)).ToHashSet();
        if (after.Edges.Any(edge => edge.Evaluated && edge.StateValue != ModDependencyMatchState.Satisfied &&
            satisfied.Contains((edge.Owner.Key, edge.Requirement.Display)))) return false;
        return !report.OnlineFiles.Where(file => file.Enabled && !removed.Contains(file.FullPath))
            .SelectMany(file => file.Matches).Where(project => project.IsExact).SelectMany(project => project.Dependencies)
            .Any(dep => dep.Kind == "required" && dep.EnabledPaths.Count > 0 && dep.EnabledPaths.All(removed.Contains));
    }

    private int ApplyDisableChoice(TPlan plan, TReport before, CancellationToken token) {
        if (!plan.DisableConfirmed || plan.SelectedDisable is not { } choice || choice.Files.Count == 0 ||
            plan.Items.Count + plan.Restores.Count + plan.Enables.Count != 0)
            throw new IOException("尚未确认要禁用的模组。");
        var changes = new List<Tuple<string, string?, string?>>();
        foreach (var (source, hash) in choice.Files) {
            token.ThrowIfCancellationRequested();
            if (!CanDisable(plan.Root, source, before.PackOrigin) || !SameText(hash, host.FileHash(source, false)))
                throw new IOException("模组已变化或目标文件被占用，请重新检查。");
            changes.Add(Tuple.Create(source + ".disabled", (string?)source, (string?)null));
            changes.Add(Tuple.Create(source, (string?)null, (string?)("sha1:" + hash)));
        }
        if (!SafeWithout(before, choice.Files.Select(file => file.Source), null, token))
            throw new IOException("禁用后会影响其他模组，未修改文件。");
        if (before.PackOrigin is { IsPack: true } origin) {
            if (!origin.Complete || host.ApplyTransaction == null || !SameFilePath(plan.Root, Path.Combine(origin.GameRoot, "mods")))
                throw new IOException("无法确认整合包文件归属。");
            host.ApplyTransaction(origin.GameRoot, origin.VersionFolder, changes, token);
        } else {
            var moved = new List<(string Path, string Hash)>();
            try {
                foreach (var (source, hash) in choice.Files) {
                    token.ThrowIfCancellationRequested();
                    File.Move(source, source + ".disabled");
                    moved.Add((source, hash));
                }
                token.ThrowIfCancellationRequested();
            } catch {
                foreach (var file in moved.AsEnumerable().Reverse())
                    if (!File.Exists(file.Path) && File.Exists(file.Path + ".disabled") && host.FileHash(file.Path + ".disabled", false) == file.Hash)
                        File.Move(file.Path + ".disabled", file.Path);
                throw;
            }
        }
        return choice.Files.Count;
    }
}
