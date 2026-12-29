// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCLCS;

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    private static bool UsesModernFml(TContext context) => context.LoaderKnown && !IsLegacyForge(context) &&
        (context.LoaderVersions.ContainsKey("forge") || context.LoaderVersions.ContainsKey("neoforge"));

    private static void ApplyJarJarSelection(TReport report, CancellationToken token) {
        foreach (var mod in report.Mods) {
            mod.JarJarSelected = mod.JarJarSuppressed = mod.JarJarAmbiguous = false;
            mod.SelectionCause = ModCandidateReason.Active;
        }
        if (!UsesModernFml(report.Context)) return;

        var nested = report.Mods.Where(mod => mod.IsNested && !mod.IsMetadataOnly && mod.JarJarArchive.Length > 0)
            .ToLookup(mod => (FilePathKey(mod.RootPath).ToUpperInvariant(), mod.JarJarArchive));
        var sourceIds = report.Mods.Where(mod => mod.Enabled && !mod.IsNested && !mod.IsMetadataOnly &&
                !mod.IncompatibleLoader && SideApplies(mod.Side, report.Context))
            .GroupBy(mod => FilePathKey(mod.RootPath), StringComparer.OrdinalIgnoreCase)
            .Select(Identification).ToHashSet(StringComparer.Ordinal);
        // FML resolves coordinates first, then drops selected nested archives whose mod IDs identify a source archive.
        var shadowed = nested.Where(archive => sourceIds.Contains(Identification(archive))).Select(archive => archive.Key).ToHashSet();
        var requests = report.Mods.Where(mod => mod.Enabled && !mod.IncompatibleLoader &&
                SideApplies(mod.Side, report.Context) && mod.JarJarDeclarations is { Count: > 0 })
            .SelectMany(mod => mod.JarJarDeclarations!.Select(declaration => (Owner: mod, Declaration: declaration)))
            .GroupBy(request => (request.Declaration.Group, request.Declaration.Artifact));
        foreach (var group in requests) {
            token.ThrowIfCancellationRequested();
            string coordinate = group.Key.Group + ":" + group.Key.Artifact;
            // JarJar de-duplicates declarations, then intersects all requested ranges for a coordinate.
            // A lone descriptor uses the selector's shortcut. A tie in source copies has no guaranteed order.
            var descriptors = group.GroupBy(request => request.Declaration with { Present = true }).ToArray();
            string[] ranges = descriptors.Select(descriptor => descriptor.Key.Range).Distinct(StringComparer.Ordinal).ToArray();
            bool single = descriptors.Length == 1;
            bool validRanges = single || ranges.All(ModDependencyVersions.IsMavenRangeValid);
            var choices = descriptors.Select(descriptor => {
                var state = single ? ModDependencyMatchState.Satisfied :
                    !validRanges ? ModDependencyMatchState.Unknown :
                    ModDependencyVersions.Combine(ranges.Select(range => ModDependencyVersions.MatchVersion(descriptor.Key.Version, range, "maven")), true);
                var archives = descriptor.Select(request => (
                    FilePathKey(request.Owner.RootPath).ToUpperInvariant(),
                    request.Owner.JarJarArchive + request.Declaration.Path + "!"
                )).Distinct().ToArray();
                return (State: state, Archives: archives, Present: descriptor.All(request => request.Declaration.Present));
            }).ToArray();
            var possible = choices.Where(choice => choice.State != ModDependencyMatchState.Unsatisfied).ToArray();
            bool hasUncertainty = possible.Any(choice => choice.State == ModDependencyMatchState.Unknown || !choice.Present);
            var possibleArchives = possible.SelectMany(choice => choice.Archives).Distinct().ToArray();
            var knownArchives = possibleArchives.Where(key => nested.Contains(key) && !shadowed.Contains(key)).ToArray();
            bool interchangeable = false;
            bool equivalent = knownArchives.Length == 0 || knownArchives.Length == possibleArchives.Length &&
                (knownArchives.Length == 1 || SameJarJarModules(knownArchives.Select(key => nested[key].ToArray()).ToArray(),
                    report, token, out interchangeable));
            bool ambiguous = hasUncertainty || !equivalent;
            if (possible.Length == 0 || ambiguous) {
                var owners = group.Select(request => request.Owner).Distinct().OrderBy(mod => mod.RootPath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(mod => mod.Key, StringComparer.Ordinal).ToList();
                string details = string.Join("、", ranges.Take(8));
                report.Issues.Add(new TIssue {
                    KindValue = ModDependencyIssueKind.DependencySelection,
                    Owner = owners[0], RelatedMods = owners,
                    Requirement = new TDependency { Id = coordinate },
                    IsError = possible.Length == 0,
                    Message = possible.Length == 0
                        ? $"内嵌库 {coordinate} 没有满足全部声明的版本（{details}）。"
                        : $"无法核对加载器会选用的内嵌库 {coordinate}（{details}）。"
                });
            }

            var chosen = !ambiguous && knownArchives.Length > 0 ? knownArchives[0] : default;
            var allowed = possibleArchives.ToHashSet();
            foreach (var key in choices.SelectMany(choice => choice.Archives).Distinct()) {
                foreach (var mod in nested[key]) {
                    mod.JarJarSelected |= key == chosen;
                    mod.JarJarAmbiguous |= ambiguous && allowed.Contains(key);
                    if (!allowed.Contains(key) || (!ambiguous && key != chosen)) {
                        mod.JarJarSuppressed = true;
                        mod.SelectionCause = allowed.Contains(key) ? ModCandidateReason.EquivalentCopy : ModCandidateReason.OutsideRange;
                    }
                    if (interchangeable && !ambiguous && allowed.Contains(key))
                        mod.SelectionCause = ModCandidateReason.CompatibleAlternatives;
                }
            }
        }
        foreach (var mod in report.Mods.Where(mod => mod.JarJarSelected || mod.JarJarAmbiguous)) {
            mod.JarJarSuppressed = false;
            if (mod.SelectionCause != ModCandidateReason.CompatibleAlternatives) mod.SelectionCause = ModCandidateReason.Active;
        }
        foreach (var key in shadowed)
            foreach (var mod in nested[key]) {
                mod.JarJarSuppressed = true;
                mod.SelectionCause = ModCandidateReason.Shadowed;
            }

        static string Identification(IEnumerable<TMod> mods) => string.Concat(mods.Select(mod => mod.Id));
    }

    private static bool SameJarJarModules(TMod[][] archives, TReport report, CancellationToken token, out bool interchangeable) {
        interchangeable = false;
        // Copies of the same module can be built against different minimum loader
        // versions. Only normalize a requirement proven true in this instance.
        string Constraint(TDependency dep) {
            if (dep.KindValue == ModDependencyKind.Required && !dep.IsUnknown && dep.Children.Count == 0 &&
                dep.Unless is null && dep.Syntax == "maven" && report.Builtins.Any(builtin =>
                    builtin.IsBuiltin && builtin.Id == dep.Id && MatchProviderVersion(builtin, dep, report.Context) == ModDependencyMatchState.Satisfied))
                return "builtin=" + dep.Id;
            return dep.Display;
        }
        IEnumerable<string> Signature(IEnumerable<TMod> mods, bool compareVersion) => mods.Select(mod =>
            mod.Id + "\n" + (compareVersion ? mod.Version : "") + "\n" + mod.Format + "\n" + mod.Side + "\n" +
            mod.IncompatibleLoader + "\n" + mod.Group + "\n" + string.Join("\n", mod.ConnectorProvides ?? []) + "\n" +
            string.Join("\n", mod.Provides.OrderBy(pair => pair.Key, StringComparer.Ordinal)) + "\n" + string.Join("\n", mod.Dependencies
                .Select(dep => dep.KindValue + ":" + dep.Side + ":" + dep.Ordering + ":" + dep.EnforceWhenPresent + ":" + Constraint(dep))
                .Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal);
        bool singleMod = archives.All(archive => archive.Length == 1);
        var reference = Signature(archives[0], !singleMod).ToArray();
        if (archives.Skip(1).Any(archive => !reference.SequenceEqual(Signature(archive, !singleMod), StringComparer.Ordinal)))
            return false;
        if (!singleMod || archives.All(archive => archive[0].Version == archives[0][0].Version)) return true;

        // JarJar may pick any surviving version. Use one representative only if
        // every copy has the same outgoing constraints AND passes every consumer.
        // Do not turn an arbitrary first file into a guaranteed runtime version.
        var versions = archives.Select(archive => archive[0]).ToArray();
        if (versions.Any(mod => mod.IncompatibleLoader || mod.Format is not ("Forge" or "NeoForge") ||
            mod.IsRuntimeCandidate || mod.JarJarDeclarations is { Count: > 0 } ||
            string.IsNullOrWhiteSpace(mod.Version) || mod.Version == FmlNoManifestVersion ||
            mod.Version.Contains("${", StringComparison.Ordinal) || Identities(mod).Count != 1)) return false;
        string id = versions[0].Id;
        foreach (var consumer in report.Mods.Where(mod => mod.Enabled && !mod.IncompatibleLoader && SideApplies(mod.Side, report.Context))) {
            token.ThrowIfCancellationRequested();
            foreach (var dep in consumer.Dependencies) {
                if (!SideApplies(dep.Side, report.Context)) continue;
                if (dep.Children.Count > 0 || dep.Unless != null) {
                    if (DependencyMentions(dep, [id])) return false;
                    continue;
                }
                if (dep.Id != id) continue;
                var expected = dep.KindValue is ModDependencyKind.Incompatible or ModDependencyKind.Conflict
                    ? ModDependencyMatchState.Unsatisfied : ModDependencyMatchState.Satisfied;
                if (dep.IsUnknown || versions.Any(mod => MatchProviderVersion(mod, dep, report.Context) != expected)) return false;
            }
        }
        interchangeable = true;
        return true;
    }

    private static void ApplyFmlLoadOrdering(TReport report, List<TMod> active, CancellationToken token) {
        if (!UsesModernFml(report.Context)) return;
        // Forge and older NeoForge sort archives. NeoForge since 1.20.6 sorts individual mod declarations.
        bool byMod = report.Context.LoaderVersions.ContainsKey("neoforge") &&
            Version.TryParse(report.Context.MinecraftVersion, out var minecraft) && minecraft >= new Version(1, 20, 6);
        string Unit(TMod mod) => byMod ? mod.Key : FilePathKey(mod.RootPath).ToUpperInvariant() + "!" + mod.JarJarArchive;
        var owners = new Dictionary<string, TMod>(StringComparer.Ordinal);
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var participants = active.Where(mod => !mod.IsCandidate).ToLookup(mod => mod.Id, StringComparer.Ordinal);
        foreach (var mod in participants.SelectMany(group => group)) {
            foreach (var dependency in mod.Dependencies) {
                token.ThrowIfCancellationRequested();
                if (dependency.IsUnknown || dependency.Ordering is not ("BEFORE" or "AFTER")) continue;
                // FML checks dependency side for version validation. Sorting uses every declared ordering.
                var targets = participants[dependency.Id];
                if (targets.Take(2).Count() != 1) continue;
                var target = targets.First();
                string owner = Unit(mod), peer = Unit(target);
                if (owner == peer) continue;
                owners.TryAdd(owner, mod);
                owners.TryAdd(peer, target);
                string from = dependency.Ordering == "BEFORE" ? owner : peer;
                string to = dependency.Ordering == "BEFORE" ? peer : owner;
                AddEdge(graph, from, to);
                AddEdge(reverse, to, from);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var finished = new Stack<string>();
        var stack = new Stack<(string Id, bool Exit)>();
        foreach (string root in owners.Keys) {
            stack.Push((root, false));
            while (stack.TryPop(out var node)) {
                token.ThrowIfCancellationRequested();
                if (node.Exit) { finished.Push(node.Id); continue; }
                if (!seen.Add(node.Id)) continue;
                stack.Push((node.Id, true));
                if (graph.TryGetValue(node.Id, out var next))
                    foreach (string id in next) stack.Push((id, false));
            }
        }
        seen.Clear();
        var pending = new Stack<string>();
        while (finished.TryPop(out string? root)) {
            if (!seen.Add(root)) continue;
            var members = new List<TMod>();
            pending.Push(root);
            while (pending.TryPop(out string? id)) {
                token.ThrowIfCancellationRequested();
                members.Add(owners[id]);
                if (reverse.TryGetValue(id, out var predecessors))
                    foreach (string parent in predecessors)
                        if (seen.Add(parent)) pending.Push(parent);
            }
            if (members.Count < 2) continue;
            members.Sort((a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
            report.Issues.Add(new TIssue {
                KindValue = ModDependencyIssueKind.LoadOrderCycle,
                Owner = members[0], RelatedMods = members, IsError = true,
                Message = "模组加载顺序存在循环：" + string.Join("、", members.Take(8).Select(mod => mod.Display))
            });
        }

        static void AddEdge(Dictionary<string, HashSet<string>> edges, string from, string to) {
            if (!edges.TryGetValue(from, out var targets)) edges.Add(from, targets = new(StringComparer.Ordinal));
            targets.Add(to);
        }
    }
}
