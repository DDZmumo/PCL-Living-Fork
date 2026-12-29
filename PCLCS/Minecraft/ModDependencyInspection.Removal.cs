// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PCLCS;

/// <summary>One local or platform reason. A root JAR can have more than one.</summary>
public sealed record ModRemovalEvidence(string RootPath, string Name, string? IconPath,
    bool IsDirect, bool IsDefinite, string? Platform, string Reason) {
    public string Display => Platform is null
        ? "本地声明 · " + (IsDefinite ? "" : "待核对 · ") + Reason
        : (IsDirect ? "" : "间接受影响 · ") + Platform + " · 待核对 · " + Reason;
}

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    public static List<TImpact> GetImpacts(TReport report, IEnumerable<string> removedPaths) =>
        AnalyzeRemoval(report, removedPaths, CancellationToken.None).Impacts;

    // Remaining describes the requested operation only. Cascading loss is diagnostic
    // and never an instruction to disable more files.
    public sealed record RemovalPreview(TReport Remaining, List<TImpact> Impacts);

    public static RemovalPreview AnalyzeRemoval(TReport report, IEnumerable<string> removedPaths, CancellationToken token) {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(removedPaths);
        token.ThrowIfCancellationRequested();
        var removed = removedPaths.Select(FilePathKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (removed.Count == 0 || !report.Mods.Any(mod => mod.Enabled && removed.Contains(FilePathKey(mod.RootPath))))
            return new(report, []);

        var impacts = new List<TImpact>();
        var original = report.Mods.ToLookup(mod => mod.Key, StringComparer.Ordinal);
        var required = report.Edges.Where(edge => edge.Evaluated && edge.Requirement.KindValue == ModDependencyKind.Required)
            .ToLookup(edge => (edge.Owner.Key, edge.Requirement.Display));
        var seen = report.Issues.Where(IsAdditionalImpact).GroupBy(ImpactKey)
            .ToDictionary(group => group.Key, group => group.Any(issue => issue.IsError));
        var uncertain = new HashSet<(string Owner, string Requirement)>();
        var remaining = WithoutFiles(report, removed, token);
        var current = remaining;
        bool direct = true;
        while (true) {
            token.ThrowIfCancellationRequested();
            var wave = new List<string>();
            // A replacement can introduce its own conflict, an ordering cycle or an
            // unresolved choice. These do not prove which participant would be lost.
            foreach (var issue in current.Issues.Where(IsAdditionalImpact)) {
                token.ThrowIfCancellationRequested();
                var key = ImpactKey(issue);
                if (seen.TryGetValue(key, out bool wasError) && (wasError || !issue.IsError)) continue;
                seen[key] = issue.IsError;
                impacts.Add(new TImpact {
                    Mod = original[issue.Owner.Key].First(), IsDirect = direct, IsDefinite = issue.IsError && !report.MetadataIncomplete,
                    Requirements = issue.Requirement == null ? [] : [issue.Requirement],
                    Reason = (direct ? "" : "间接受影响，") + issue.Message
                });
            }
            foreach (var affected in current.Edges.Where(edge => edge.Evaluated && !edge.ConditionBypassed &&
                         edge.Requirement.KindValue == ModDependencyKind.Required &&
                         (edge.StateValue != ModDependencyMatchState.Satisfied ||
                          edge.Providers.Any(provider => provider.SelectionCause == ModCandidateReason.CompatibleAlternatives)))
                         .GroupBy(edge => edge.Owner)) {
                var owner = affected.Key;
                var pending = new List<TDependency>();
                var lost = new List<TDependency>();
                bool definite = !report.MetadataIncomplete;
                foreach (var edge in affected) {
                    var identity = (owner.Key, edge.Requirement.Display);
                    var previous = required[identity];
                    // All versions may work at launch without identifying a unique
                    // replacement file. Flag only a newly lost binding for review.
                    if (edge.StateValue == ModDependencyMatchState.Satisfied &&
                        !previous.Any(old => old.Providers.Any(provider => !provider.IsBuiltin &&
                            provider.SelectionCause != ModCandidateReason.CompatibleAlternatives &&
                            removed.Contains(FilePathKey(provider.RootPath))))) continue;
                    if (edge.StateValue != ModDependencyMatchState.Unsatisfied) {
                        if (previous.All(old => old.StateValue == ModDependencyMatchState.Satisfied) &&
                            uncertain.Add(identity)) pending.Add(edge.Requirement);
                        continue;
                    }
                    if (previous.Any(old => old.StateValue == ModDependencyMatchState.Unsatisfied)) continue;
                    if (previous.Any(old => old.StateValue == ModDependencyMatchState.Unknown)) definite = false;
                    lost.Add(edge.Requirement);
                }
                if (pending.Count != 0)
                    impacts.Add(new TImpact {
                        Mod = original[owner.Key].First(), Requirements = pending, IsDirect = direct, IsDefinite = false,
                        Reason = (direct ? "" : "间接受影响，") + "替代提供者待核对：" + string.Join("；", pending.Select(dep => dep.Display))
                    });
                if (lost.Count == 0) continue;
                impacts.Add(LostImpact(original[owner.Key].First(), lost, direct, definite));
                // An uncertain edge is not evidence for cascading another removal.
                string path = FilePathKey(owner.RootPath);
                if (definite && removed.Add(path)) wave.Add(path);
            }
            if (!NeedsReselection(current, removed, wave, original, impacts, token)) break;
            current = WithoutFiles(report, removed, token);
            direct = false;
        }
        return new(remaining, impacts);
    }

    public static IReadOnlyList<ModRemovalEvidence> RemovalEvidence(TReport report, IEnumerable<string> paths,
        CancellationToken token = default) {
        var removed = paths.Select(FilePathKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preview = AnalyzeRemoval(report, removed, token);
        if (preview.Impacts.Count == 0 && report.OnlineFiles.Count == 0) return [];
        var roots = report.Mods.Where(mod => !mod.IsNested && !mod.IsMetadataOnly)
            .ToLookup(mod => FilePathKey(mod.RootPath), StringComparer.OrdinalIgnoreCase);
        var result = new List<ModRemovalEvidence>();
        void Add(string path, bool direct, bool definite, string? platform, string reason) {
            var mod = roots[FilePathKey(path)].FirstOrDefault();
            result.Add(new(path, mod?.Name ?? System.IO.Path.GetFileName(path), mod?.IconPath,
                direct, definite, platform, reason));
        }
        foreach (var impact in preview.Impacts)
            Add(impact.Mod.RootPath, impact.IsDirect, impact.IsDefinite, null, impact.Reason);
        foreach (var loss in PlatformLosses(report, preview.Remaining, removed, token))
            Add(loss.File.FullPath, loss.Direct, false, loss.Platform, "可能失去平台前置 " + loss.Need.DisplayName);
        return result;
    }

    private static IEnumerable<(TOnlineFile File, TOnlineDependency Need, string Platform, bool Direct)> PlatformLosses(
        ReportData report, TReport remaining, HashSet<string> removed, CancellationToken token) {
        if (report.OnlineFiles.Count == 0) yield break;
        // Project identities remain advisory. Never equate a project ID with a loader ID.
        var unavailable = new HashSet<string>(removed, StringComparer.OrdinalIgnoreCase);
        bool changed;
        do {
            changed = false;
            foreach (var file in report.OnlineFiles) {
                token.ThrowIfCancellationRequested();
                if (!file.Enabled || !file.IsSupplementTarget || unavailable.Contains(FilePathKey(file.FullPath))) continue;
                foreach (var project in file.Matches.Where(item => item.IsExact))
                    foreach (var need in project.Dependencies.Where(item => item.Kind == "required" && item.EnabledPaths.Count > 0)) {
                        if (!need.EnabledPaths.All(path => unavailable.Contains(FilePathKey(path)))) continue;
                        bool direct = need.EnabledPaths.All(path => removed.Contains(FilePathKey(path)));
                        // Map the project via the old file and check the new solution.
                        // A compatible ID cannot substitute for a pinned platform file.
                        if (string.IsNullOrEmpty(need.VersionId) &&
                            (remaining.IsRuntimeOptional(file.FullPath, need, report.Mods) ||
                             ResolveRuntimeProviders(remaining, file.FullPath, need, report.Mods)
                                .Any(provider => !unavailable.Contains(FilePathKey(provider.RootPath))))) continue;
                        yield return (file, need, need.Platform ?? project.Platform ?? "平台", direct);
                        changed |= unavailable.Add(FilePathKey(file.FullPath));
                    }
            }
        } while (changed);
    }

    private static string DescribePlatformLoss(ReportData report, TReport remaining, HashSet<string> removed) {
        if (!report.OnlineAttempted) return "";
        var lines = PlatformLosses(report, remaining, removed, CancellationToken.None)
            .Select(loss => "• " + System.IO.Path.GetFileName(loss.File.FullPath) + "：" +
                (loss.Direct ? "" : "间接受影响，") + "按 " + loss.Platform + " 版本声明，可能失去项目依赖 " +
                loss.Need.DisplayName + "（平台补充，需核对）。")
            .Distinct(StringComparer.Ordinal).Take(20).ToArray();
        return lines.Length == 0 ? "" : "下载源声明的补充影响：\r\n" + string.Join("\r\n", lines);
    }

    // Follow unambiguous reverse edges together. As soon as a removed file can
    // change a choice or a predicate, resume the full solver on the next wave.
    private static bool NeedsReselection(TReport current, HashSet<string> removed, List<string> wave,
        ILookup<string, TMod> original, List<TImpact> impacts, CancellationToken token) {
        if (wave.Count == 0) return false;
        var sensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = current.Mods.Where(mod => mod.Enabled && !mod.IncompatibleLoader).ToArray();
        var paths = active.ToDictionary(mod => mod, mod => FilePathKey(mod.RootPath));
        var domains = active.SelectMany(mod => Identities(mod).Keys.Select(id => (id, mod)))
            .ToLookup(x => x.id, x => x.mod, StringComparer.Ordinal);
        foreach (var group in domains) {
            token.ThrowIfCancellationRequested();
            if (group.Skip(1).Any()) foreach (var mod in group) sensitive.Add(paths[mod]);
        }
        foreach (var mod in active) {
            if (mod.IsNested || mod.IsCandidate || mod.IsRuntimeCandidate || mod.IsMetadataOnly || mod.HpsRuntime || mod.HpsAddon != null ||
                mod.JarJarDeclarations is { Count: > 0 } || mod.Provides.Count != 0) sensitive.Add(paths[mod]);
        }
        var variable = new HashSet<string>(sensitive, sensitive.Comparer);
        foreach (var edge in current.Edges) {
            token.ThrowIfCancellationRequested();
            var dep = edge.Requirement;
            var owner = paths[edge.Owner];
            // Conditional edges can gain obligations. Re-solve when their inputs
            // change, without penalising an independent chain in the same pack.
            if (dep.Unless != null || dep.Children.Count != 0 || dep.IsUnknown ||
                edge.StateValue == ModDependencyMatchState.Unknown || edge.Providers.Count > 1) {
                sensitive.Add(owner);
                foreach (string id in CandidateIds(dep))
                    foreach (var candidate in domains[id]) sensitive.Add(paths[candidate]);
                continue;
            }
            foreach (var provider in domains[dep.Id ?? ""]) {
                if (variable.Contains(owner)) sensitive.Add(paths[provider]);
                if (variable.Contains(paths[provider])) sensitive.Add(owner);
            }
        }

        var reverse = current.Edges.Where(edge => edge.Evaluated && !edge.ConditionBypassed &&
                edge.Requirement.KindValue == ModDependencyKind.Required && edge.StateValue == ModDependencyMatchState.Satisfied &&
                edge.Providers.Count == 1 && !edge.Providers[0].IsBuiltin)
            .ToLookup(edge => paths[edge.Providers[0]], StringComparer.OrdinalIgnoreCase);
        while (wave.Count != 0) {
            token.ThrowIfCancellationRequested();
            if (wave.Any(sensitive.Contains)) return true;
            var next = new List<string>();
            var affected = wave.SelectMany(path => reverse[path]).Where(edge => !removed.Contains(paths[edge.Owner]))
                .ToLookup(edge => edge.Owner);
            foreach (var group in affected) {
                var owner = group.Key;
                var needs = group.Select(edge => edge.Requirement).ToList();
                impacts.Add(LostImpact(original[owner.Key].First(), needs, direct: false, definite: true));
                if (removed.Add(paths[owner])) next.Add(paths[owner]);
            }
            wave = next;
        }
        return false;
    }

    private static TImpact LostImpact(TMod owner, List<TDependency> requirements, bool direct, bool definite) =>
        new() {
            Mod = owner, Requirements = requirements, IsDirect = direct, IsDefinite = definite,
            Reason = (direct ? "" : "间接受影响，") + (owner.IsNested ? $"内嵌模组 {owner.Id} 缺少兼容的前置：" : "将失去必需依赖：") +
                string.Join("；", requirements.Select(dep => dep.Display))
        };

    private static bool IsAdditionalImpact(TIssue issue) => issue.KindValue switch {
        ModDependencyIssueKind.Incompatible => issue.Requirement?.KindValue == ModDependencyKind.Incompatible,
        ModDependencyIssueKind.VersionMismatch => issue.Requirement?.KindValue == ModDependencyKind.Optional,
        ModDependencyIssueKind.DependencySelection or ModDependencyIssueKind.LoadOrderCycle or ModDependencyIssueKind.DuplicateId => true,
        _ => false
    };

    private static (ModDependencyIssueKind Kind, string Owner, string? Requirement, string Related) ImpactKey(TIssue issue) {
        if (issue.KindValue == ModDependencyIssueKind.DuplicateId) return (issue.KindValue, issue.Owner.Id, null, "");
        bool choice = issue.KindValue == ModDependencyIssueKind.DependencySelection;
        return (issue.KindValue, choice ? "" : issue.Owner.Key, issue.Requirement?.Display,
            choice ? "" : string.Join("\n", issue.RelatedMods.Select(mod => mod.Key).Order(StringComparer.Ordinal)));
    }

    private static TReport WithoutFiles(ReportData source, HashSet<string> removed, CancellationToken token) {
        // Reuse the loaded declaration trees, including inactive nested alternatives.
        // BuildReport writes selection flags on the copied nodes only.
        var result = new TReport {
            Context = source.Context, Builtins = source.Builtins, MetadataIncomplete = source.MetadataIncomplete
        };
        foreach (var mod in source.Mods) {
            token.ThrowIfCancellationRequested();
            if (!removed.Contains(FilePathKey(mod.RootPath))) result.Mods.Add(mod.CopyWithEnabled(mod.Enabled));
        }
        BuildReport(result, token);
        return result;
    }
}
