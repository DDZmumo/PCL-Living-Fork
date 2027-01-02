// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCLCS;

public enum ModReplacementStatus { Unknown, Available, Unavailable }
public sealed record ModReplacementEvidence(ModReplacementStatus Status, string? RemovedFile,
    string? ReplacementFile, string? Version, string Message, string? ModId = null, string? MetadataPath = null);

public enum ModCandidateStatus { Unknown, Selected, Excluded }
public enum ModCandidateReason {
    Active, SelectedNested, SelectedJarJar, Disabled, LoaderMismatch, WrongSide, ParentUnavailable, ParentUncertain,
    Shadowed, OutsideRange, EquivalentCopy, OtherSelection, VersionMismatch, Conflict, UnsatisfiedDependency,
    SelectionConflict, SelectionBudget, Ambiguous, RuntimeOnly, NotDetermined, CompatibleAlternatives
}

/// <summary>Portable display evidence. Paths are relative to a mod archive, never to the user's profile.</summary>
public sealed record ModProviderCandidate(string ModId, string Name, string? Version, string? ProvidedVersion, string Loader,
    string FileName, string MetadataPath, bool IsNested, string? ParentId, bool Enabled,
    ModCandidateStatus Status, ModCandidateReason Cause, string Reason);

public sealed record ModArchiveRequirement(string OwnerId, string OwnerName, string Coordinate, string Range,
    string? BundledVersion, bool HasCandidate) {
    public string Declaration => $"{OwnerId} · JarJar {Coordinate} {Range}";
}

public sealed record ModVersionRequirement(string OwnerId, string OwnerName, ModDependencyKind Kind,
    string Syntax, string Range, bool Composite, bool Bypassed, bool EnforceWhenPresent,
    ModDependencyMatchState Match, string Declaration);

public sealed record ModCandidateGroup(string Id, IReadOnlyList<string> Requirements, IReadOnlyList<ModProviderCandidate> Candidates) {
    // Display metadata only. Keep the existing diagnostics payload and raw declarations.
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ModArchiveRequirement> ArchiveRules { get; init; } = [];
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ModVersionRequirement> VersionRules { get; init; } = [];
}

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    // Persist only decisions that cannot be reconstructed from the declarations and active edges.
    private static void RecordFabricDecisions(FabricSelection selection) {
        foreach (var mod in selection.Resolved)
            if (!mod.IsBuiltin && !selection.Selected.Contains(mod)) mod.SelectionCause = ModCandidateReason.OtherSelection;
        foreach (var problem in selection.Problems)
            foreach (var mod in problem.Related)
                if (selection.UnresolvedAlternatives.Contains(mod))
                    mod.SelectionCause = problem.State == FabricSelectionState.Uncertain
                        ? ModCandidateReason.SelectionBudget : ModCandidateReason.SelectionConflict;
    }

    /// <summary>Query an existing solution. Does not read files, contact a platform, or run the solver.</summary>
    public static IReadOnlyList<ModCandidateGroup> GetCandidateGroups(TReport report, string? focusPath = null,
        string? dependencyId = null, CancellationToken token = default) {
        ArgumentNullException.ThrowIfNull(report);
        token.ThrowIfCancellationRequested();
        string? focus = string.IsNullOrWhiteSpace(focusPath) ? null : FilePathKey(focusPath);
        string? filter = string.IsNullOrWhiteSpace(dependencyId) ? null : CanonicalId(dependencyId);
        var included = new HashSet<string>(StringComparer.Ordinal);
        var linkedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (focus != null) {
            foreach (var file in report.OnlineFiles.Where(file => SameFilePath(file.FullPath, focus)))
                foreach (var match in file.Matches.Where(match => match.IsExact))
                    foreach (var dependency in match.Dependencies.Where(dependency => dependency.Kind == "required")) {
                        token.ThrowIfCancellationRequested();
                        included.UnionWith(dependency.VerifiedLoaderIds);
                        linkedFiles.UnionWith(dependency.EnabledPaths.Concat(dependency.MatchedPaths)
                            .Concat(dependency.ProjectPaths).Select(FilePathKey));
                    }
        }
        var mods = report.Mods.Where(mod => !mod.IsMetadataOnly && !mod.IsBuiltin).ToArray();
        var byKey = mods.ToLookup(mod => mod.Key, StringComparer.Ordinal);
        var byOwner = report.Edges.ToLookup(edge => edge.Owner);
        var incoming = new Dictionary<string, List<TEdge>>(StringComparer.Ordinal);
        var providers = new Dictionary<string, List<TMod>>(StringComparer.Ordinal);
        bool IsFocus(TMod mod) => focus is not null && StringComparer.OrdinalIgnoreCase.Equals(FilePathKey(mod.RootPath), focus);
        foreach (var mod in mods) {
            token.ThrowIfCancellationRequested();
            bool focused = IsFocus(mod);
            bool linked = !mod.IsNested && linkedFiles.Count > 0 && linkedFiles.Contains(FilePathKey(mod.RootPath));
            foreach (string id in CandidateIds(mod)) {
                if (focused || linked) included.Add(id);
                if (filter != null && id != filter) continue;
                if (!providers.TryGetValue(id, out var list)) providers.Add(id, list = []);
                list.Add(mod);
            }
            if (focused) {
                // Disabled or filtered candidates still have declared dependencies.
                var effective = byOwner[mod];
                foreach (var dep in effective.Any() ? effective.Select(edge => edge.Requirement) : mod.Dependencies)
                    foreach (var id in CandidateIds(dep)) included.Add(id);
            }
        }
        foreach (var edge in report.Edges.Where(edge => edge.Evaluated)) {
            token.ThrowIfCancellationRequested();
            foreach (string id in CandidateIds(edge.Requirement)) {
                if (filter != null && id != filter || focus != null && !included.Contains(id)) continue;
                if (!incoming.TryGetValue(id, out var list)) incoming.Add(id, list = []);
                list.Add(edge);
            }
        }
        // A missing ID is a useful empty group, including in a focused Agent lookup.
        foreach (var id in incoming.Keys)
            if (RuntimeOwnerId(id, report.Context) == "" && !report.Builtins.Any(mod => mod.Id == id))
                providers.TryAdd(id, []);

        var archives = report.Mods.Where(owner => owner.JarJarDeclarations is { Count: > 0 })
            .SelectMany(owner => owner.JarJarDeclarations!.Select(declaration => (Owner: owner, Declaration: declaration)))
            .ToLookup(item => (item.Owner.RootPath, item.Owner.JarJarArchive + item.Declaration.Path + "!"));
        // Match the selector's scope. A library without its own mods.toml can still
        // constrain every provider of the same Maven coordinate.
        var requests = archives.SelectMany(group => group)
            .Where(item => item.Owner.Enabled && !item.Owner.IncompatibleLoader && SideApplies(item.Owner.Side, report.Context))
            .ToLookup(item => (item.Declaration.Group, item.Declaration.Artifact));
        var duplicate = report.Issues.Where(issue => issue.KindValue == ModDependencyIssueKind.DuplicateId && issue.IsError)
            .SelectMany(issue => issue.RelatedMods).ToHashSet();
        var groups = new List<ModCandidateGroup>();
        foreach (var (id, entries) in providers) {
            token.ThrowIfCancellationRequested();
            if (focus is not null && !included.Contains(id)) continue;
            var edges = incoming.GetValueOrDefault(id) ?? [];
            var paths = entries.Where(item => item.JarJarArchive.Length > 0)
                .Select(item => (item.RootPath, item.JarJarArchive)).ToHashSet();
            var archiveRules = paths.SelectMany(key => archives[key])
                .Select(item => (item.Declaration.Group, item.Declaration.Artifact)).Distinct()
                .SelectMany(key => requests[key])
                .Select(item => new ModArchiveRequirement(item.Owner.Id, item.Owner.Name ?? item.Owner.Id,
                    $"{item.Declaration.Group}:{item.Declaration.Artifact}", item.Declaration.Range,
                    item.Declaration.Present ? item.Declaration.Version : null,
                    paths.Contains((item.Owner.RootPath, item.Owner.JarJarArchive + item.Declaration.Path + "!"))))
                .Distinct().OrderBy(rule => rule.OwnerId, StringComparer.Ordinal).ThenBy(rule => rule.Range, StringComparer.Ordinal).ToArray();
            var versionRules = edges.Select(edge => VersionRule(edge, id)).Distinct()
                .OrderBy(rule => rule.Declaration, StringComparer.Ordinal).ToArray();
            var requirements = versionRules.Select(rule => rule.Declaration).Concat(archiveRules.Select(rule => rule.Declaration))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var candidates = entries.Select(mod => {
                token.ThrowIfCancellationRequested();
                var parent = mod.FabricParentKey is { } key ? byKey[key].FirstOrDefault() : null;
                var evidence = Explain(mod, byKey, edges, duplicate.Contains(mod), byOwner[mod], report.Context);
                string? version = mod.Id != id && mod.Provides.TryGetValue(id, out var alias) ? alias : mod.Version;
                var parentId = parent?.Id ?? mod.DisplayParentId;
                if (parentId == null && mod.JarJarArchive.Length > 0)
                    parentId = archives[(mod.RootPath, mod.JarJarArchive)].Select(item => item.Owner.Id).FirstOrDefault();
                return new ModProviderCandidate(mod.Id, mod.Name ?? mod.Id, mod.Version, version, mod.Format ?? "",
                    Path.GetFileName(mod.RootPath), mod.MetadataPath ?? "", mod.IsNested, parentId,
                    mod.Enabled, evidence.Status, evidence.Cause, evidence.Message);
            }).OrderBy(item => item.Status == ModCandidateStatus.Selected ? 0 : item.Status == ModCandidateStatus.Unknown ? 1 : 2)
                .ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.MetadataPath, StringComparer.Ordinal).ToArray();
            groups.Add(new(id, requirements, candidates) { ArchiveRules = archiveRules, VersionRules = versionRules });
        }
        return groups.OrderByDescending(group => group.Candidates.Count > 1)
            .ThenByDescending(group => group.Candidates.Any(candidate => candidate.IsNested))
            .ThenBy(group => group.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Explicit counterfactual. No file is read or changed, and the result never authorizes a write.</summary>
    public static ModReplacementEvidence PreviewReplacement(TReport report, string dependencyId, CancellationToken token = default) {
        ArgumentNullException.ThrowIfNull(report);
        token.ThrowIfCancellationRequested();
        string id = CanonicalId(dependencyId);
        string? file = null;
        ModReplacementEvidence Result(ModReplacementStatus status, string message) => new(status, file, null, null, message);
        TMod[] Providers(TReport snapshot) => ActiveMods(snapshot).Where(mod =>
            !mod.IsCandidate && !mod.JarJarAmbiguous && !mod.IsRuntimeCandidate &&
            mod.SelectionCause != ModCandidateReason.CompatibleAlternatives && Identities(mod).ContainsKey(id)).Take(2).ToArray();

        var old = Providers(report);
        if (!report.Context.LoaderKnown || old.Length != 1)
            return Result(ModReplacementStatus.Unknown, "无法确定当前唯一的提供者。");
        file = Path.GetFileName(old[0].RootPath);
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FilePathKey(old[0].RootPath) };
        var preview = AnalyzeRemoval(report, removed, token);
        var after = preview.Remaining;
        if (preview.Impacts.Any(impact => impact.IsDefinite))
            return Result(ModReplacementStatus.Unavailable, $"试算移除 {file} 后出现新的依赖问题，其他副本无法完整接替。");
        if (preview.Impacts.Count > 0 || after.MetadataIncomplete || after.HasErrors || report.OnlineIncomplete ||
            report.OnlineCancelled || report.OnlineTimedOut || PlatformLosses(report, after, removed, token).Any())
            return Result(ModReplacementStatus.Unknown, $"试算移除 {file} 后仍有未解决的问题或平台要求，无法确认替代。");

        var candidates = Providers(after);
        if (candidates.Length != 1)
            return Result(ModReplacementStatus.Unknown, $"移除 {file} 后没有唯一生效的替代提供者。");
        var candidate = candidates[0];
        // The same loader ID can occur in an optional branch, or the removed
        // file may have contained the only consumer. Require a surviving binding.
        bool bound = after.Edges.Any(edge => edge.Evaluated && !edge.ConditionBypassed &&
            edge.Requirement.KindValue == ModDependencyKind.Required && edge.Requirement.Id == id &&
            edge.StateValue == ModDependencyMatchState.Satisfied && edge.Providers.Contains(candidate) &&
            MatchProviderVersion(candidate, edge.Requirement, after.Context) == ModDependencyMatchState.Satisfied);
        if (!bound) return Result(ModReplacementStatus.Unknown, "没有保留的必需依赖可以验证替代关系。");
        string path = Path.GetFileName(candidate.RootPath);
        string? version = Identities(candidate)[id];
        return new(ModReplacementStatus.Available, file, path, version,
            $"按本地声明试算，移除 {file} 后可由 {path} 中的 {candidate.Id} {version} 接替。", candidate.Id, candidate.MetadataPath);
    }

    private static IEnumerable<string> CandidateIds(TMod mod) {
        if (mod.ConnectorActive && !mod.SinytraConnector && !mod.IncompatibleLoader && !mod.IsMetadataOnly) {
            foreach (var id in Identities(mod).Keys) yield return id;
            yield break;
        }
        yield return mod.Id;
        foreach (string id in mod.Provides.Keys)
            if (id != mod.Id) yield return id;
        if (!string.IsNullOrEmpty(mod.Group) && !mod.Provides.ContainsKey(mod.Group + ":" + mod.Id))
            yield return mod.Group + ":" + mod.Id;
    }

    private static IEnumerable<string> CandidateIds(TDependency dependency, int depth = 0) {
        if (depth > 32) yield break;
        if (dependency.Children.Count == 0 && !string.IsNullOrEmpty(dependency.Id)) yield return dependency.Id;
        foreach (var child in dependency.Children)
            foreach (string id in CandidateIds(child, depth + 1)) yield return id;
        if (dependency.Unless is { } unless)
            foreach (string id in CandidateIds(unless, depth + 1)) yield return id;
    }

    private static ModVersionRequirement VersionRule(TEdge edge, string id) {
        var dep = edge.Requirement;
        // A Quilt group or exemption describes the whole edge, not a hard requirement
        // on every ID that occurs in it. Carry the complete expression in that case.
        bool composite = dep.Children.Count > 0 || dep.Unless != null || dep.Id != id || dep.IsUnknown;
        string range = dep.Versions switch {
            null => "*",
            Newtonsoft.Json.Linq.JValue { Value: string value } => value,
            Newtonsoft.Json.Linq.JArray versions when versions.Count > 0 && versions.All(v => v.Type == Newtonsoft.Json.Linq.JTokenType.String)
                => string.Join(" || ", versions.Select(v => v.ToString())),
            _ => dep.Versions.ToString(Newtonsoft.Json.Formatting.None)
        };
        if (dep.Versions is Newtonsoft.Json.Linq.JObject) composite = true;
        string declaration = DescribeRule(edge);
        return new(edge.Owner.Id, string.IsNullOrWhiteSpace(edge.Owner.Name) ? edge.Owner.Id : edge.Owner.Name,
            dep.KindValue, dep.Syntax, composite ? declaration : range, composite, edge.ConditionBypassed,
            dep.EnforceWhenPresent, edge.StateValue, declaration);
    }

    private static string DescribeRule(TEdge edge) {
        var dep = edge.Requirement;
        string action = dep.KindValue switch {
            ModDependencyKind.Incompatible => "不兼容", ModDependencyKind.Conflict => "不建议搭配",
            ModDependencyKind.Optional => "可选", ModDependencyKind.Recommended => "推荐",
            ModDependencyKind.Suggested => "建议", _ => "需要"
        };
        string condition = dep.Unless == null ? "" : $"（{dep.Unless.Display} 满足时豁免）";
        return $"{edge.Owner.Id} {action} {dep.Display}{condition}" + (edge.ConditionBypassed ? " · 已豁免" : "");
    }

    private static (ModCandidateStatus Status, ModCandidateReason Cause, string Message) Explain(
        TMod mod, ILookup<string, TMod> byKey, List<TEdge> incoming, bool duplicate, IEnumerable<TEdge> own, TContext context) {
        static (ModCandidateStatus, ModCandidateReason, string) Skip(ModCandidateReason reason, string message) =>
            (ModCandidateStatus.Excluded, reason, message);
        static (ModCandidateStatus, ModCandidateReason, string) Unknown(ModCandidateReason reason, string message) =>
            (ModCandidateStatus.Unknown, reason, message);

        if (!mod.Enabled) return Skip(ModCandidateReason.Disabled, mod.IsNested ? "所在的父级文件已禁用" : "文件已禁用");
        if (mod.IncompatibleLoader) return Skip(ModCandidateReason.LoaderMismatch, "不适用于当前加载器");
        if (!SideApplies(mod.Side, context)) return Skip(ModCandidateReason.WrongSide, "不适用于当前运行端");
        int depth = 0;
        bool unknownAncestor = false;
        for (string? key = mod.FabricParentKey; key != null;) {
            if (++depth > MaxNestedDepth || byKey[key].FirstOrDefault() is not { } ancestor)
                return Unknown(ModCandidateReason.ParentUncertain, "父级声明不完整，无法确认加载状态");
            if (!ancestor.Enabled || ancestor.IncompatibleLoader || !SideApplies(ancestor.Side, context) ||
                ancestor.SelectionCause == ModCandidateReason.OtherSelection)
                return Skip(ModCandidateReason.ParentUnavailable, $"父级 {ancestor.Id} 未被选中或不适用于当前环境");
            unknownAncestor |= ancestor.IsCandidate;
            key = ancestor.FabricParentKey;
        }
        if (unknownAncestor) return Unknown(ModCandidateReason.ParentUncertain, "父级的加载状态待确认");
        if (mod.IsRuntimeCandidate) return Unknown(ModCandidateReason.RuntimeOnly, "需要加载器在运行时确认");
        if (duplicate) return Unknown(ModCandidateReason.Ambiguous, "独立文件的模组 ID 重复");
        if (mod.JarJarAmbiguous) return Unknown(ModCandidateReason.Ambiguous, "JarJar 范围或候选内容不确定");
        switch (mod.SelectionCause) {
            case ModCandidateReason.CompatibleAlternatives:
                return Unknown(mod.SelectionCause, LauncherText.Get("多个内嵌版本都满足要求，具体版本由加载器选择"));
            case ModCandidateReason.Shadowed: return Skip(mod.SelectionCause, "独立文件优先，覆盖了这份内嵌库");
            case ModCandidateReason.OutsideRange: return Skip(mod.SelectionCause, "不满足 JarJar 声明的共同版本范围");
            case ModCandidateReason.EquivalentCopy: return Skip(mod.SelectionCause, "已选用另一份等价的 JarJar 副本");
            case ModCandidateReason.SelectionBudget: return Unknown(mod.SelectionCause, "达到求解预算，无法确定选用的副本");
            case ModCandidateReason.SelectionConflict: return Unknown(mod.SelectionCause, "当前约束没有共同可用的候选组合");
            case ModCandidateReason.OtherSelection:
                var rejection = BlockingRule(mod, incoming, context);
                if (rejection is { } reason) return Skip(reason.Cause, reason.Message);
                var missing = own.FirstOrDefault(edge => edge.Requirement.KindValue == ModDependencyKind.Required &&
                    !edge.ConditionBypassed && edge.StateValue == ModDependencyMatchState.Unsatisfied);
                if (missing != null) return Skip(ModCandidateReason.UnsatisfiedDependency, $"当前组合未满足它的前置 {missing.Requirement.Display}");
                return Skip(mod.SelectionCause, "当前约束组合未选用这份副本");
        }
        if (mod.JarJarSuppressed) return Skip(ModCandidateReason.OtherSelection, "JarJar 未选用这份副本");
        if (mod.IsCandidate || !context.LoaderKnown)
            return Unknown(ModCandidateReason.NotDetermined, "无法确定加载器是否使用此候选");
        // A selected file can still break one of its callers. The choice and
        // compatibility verdicts answer different questions.
        if (BlockingRule(mod, incoming, context) is { } problem)
            return (ModCandidateStatus.Selected, problem.Cause, "当前选用，但" + problem.Message);
        if (mod.JarJarSelected) return (ModCandidateStatus.Selected, ModCandidateReason.SelectedJarJar, "JarJar 选中的内嵌库");
        if (mod.IsNested) return (ModCandidateStatus.Selected, ModCandidateReason.SelectedNested, "当前组合选用的内嵌库");
        return (ModCandidateStatus.Selected, ModCandidateReason.Active, mod.ViaConnector
            ? "通过信雅互联匹配，实际兼容性需在游戏中确认" : "当前组合使用的独立文件");
    }

    private static (ModCandidateReason Cause, string Message)? BlockingRule(TMod mod, List<TEdge> incoming, TContext context) {
        foreach (var edge in incoming) {
            var dep = edge.Requirement;
            if (dep.IsUnknown || edge.ConditionBypassed || dep.Children.Count != 0 || dep.Unless != null ||
                dep.KindValue is not (ModDependencyKind.Required or ModDependencyKind.Incompatible)) continue;
            var state = MatchProviderVersion(mod, dep, context);
            if (dep.KindValue == ModDependencyKind.Required && state == ModDependencyMatchState.Unsatisfied)
                return (ModCandidateReason.VersionMismatch, $"版本不满足 {edge.Owner.Id} 的要求 {dep.Display}");
            if (dep.KindValue == ModDependencyKind.Incompatible && state == ModDependencyMatchState.Satisfied)
                return (ModCandidateReason.Conflict, $"{edge.Owner.Id} 声明与 {dep.Display} 不兼容");
        }
        return null;
    }
}
