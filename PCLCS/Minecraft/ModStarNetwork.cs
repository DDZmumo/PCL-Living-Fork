// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PCLCS;

/// <summary>Read-only projection of one inspection or one platform file. Arrows point to prerequisites.</summary>
public sealed class ModStarNetwork {
    public sealed record Node(string Key, string Name, string Detail, string? Archive = null,
        string? Entry = null, ResourceProjectModelData? Project = null);
    public sealed record Link(string Owner, string Provider, bool Uncertain);
    public sealed record Selection(IReadOnlyList<Node> Nodes, IReadOnlyList<Link> Links, int Total);
    private readonly Dictionary<string, Node> nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Owner, string Provider), Link> links = new();
    private readonly Dictionary<string, List<string>> adjacent = new(StringComparer.Ordinal);
    public string Origin { get; }

    internal ModStarNetwork(string origin) { Origin = origin; }
    internal void Add(string id, string name, string detail, string? archive = null, string? entry = null,
        ResourceProjectModelData? project = null) {
        if (nodes.ContainsKey(id)) return;
        nodes.Add(id, new Node(id, name, detail, archive, entry, project));
        adjacent.Add(id, new List<string>());
    }
    internal void Connect(string owner, string provider, bool uncertain) {
        if (owner == provider || !nodes.ContainsKey(owner) || !nodes.ContainsKey(provider)) return;
        var pair = (owner, provider);
        if (links.TryGetValue(pair, out var previous)) {
            if (previous.Uncertain && !uncertain) links[pair] = previous with { Uncertain = false };
            return;
        }
        links.Add(pair, new Link(owner, provider, uncertain));
        adjacent[owner].Add(provider);
        adjacent[provider].Add(owner);
    }

    // Traverse both ways, reserving the limited drawing budget for immediate neighbors first.
    public Selection Select(string focus, int limit) {
        if (!nodes.ContainsKey(focus)) focus = Origin;
        var seen = new HashSet<string>(StringComparer.Ordinal) { focus };
        var queue = new Queue<string>();
        var visible = new List<Node>();
        queue.Enqueue(focus);
        while (queue.Count > 0) {
            string current = queue.Dequeue();
            if (visible.Count < Math.Max(1, limit)) visible.Add(nodes[current]);
            foreach (string next in adjacent[current]) if (seen.Add(next)) queue.Enqueue(next);
        }
        var keys = visible.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        return new Selection(visible, links.Values.Where(e => keys.Contains(e.Owner) && keys.Contains(e.Provider)).ToArray(), seen.Count);
    }

    public static ModStarNetwork ForVersion(ResourceProjectModelData project, ResourceVersionModelData version,
        Func<string, ResourceProjectModelData?> lookup) {
        string Key(string id) => ResourceProjectKey.Get(project.Platform, id);
        var result = new ModStarNetwork(Key(project.Id!));
        result.Add(result.Origin, project.RawName ?? project.Id!, version.FileName ?? version.Display ?? "", project: project);
        var declared = version.RequiredDependencyReferences;
        var ids = declared is null ? version.Dependencies : declared.Select(r => r.ProjectId);
        var pins = declared?.Where(r => !string.IsNullOrWhiteSpace(r.VersionId)).ToLookup(r => r.ProjectId, r => r.VersionId);
        foreach (string? id in ids.Distinct(StringComparer.Ordinal)) {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var item = lookup(id!);
            string key = Key(id!);
            string detail = $"{project.Platform} · {id}";
            if (pins != null && pins.Contains(id)) detail += " · " + string.Join(", ", pins[id].Distinct());
            result.Add(key, item?.RawName ?? id!, detail, project: item);
            result.Connect(result.Origin, key, false);
        }
        if (pins != null) foreach (var pin in pins[null].Distinct()) {
            string key = "version:" + pin;
            result.Add(key, pin!, project.Platform.ToString());
            result.Connect(result.Origin, key, false);
        }
        return result;
    }
}

public sealed partial class ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile> {
    internal static ModStarNetwork BuildStars(TReport report, string path) {
        // Windows file identity and case-sensitive provider IDs are intentionally separate.
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Key(string p) {
            if (!keys.TryGetValue(p, out var key)) keys[p] = key = FilePathKey(p).ToUpperInvariant();
            return key;
        }
        var map = new ModStarNetwork(Key(path));
        foreach (var mod in report.Mods.OrderBy(m => m.IsNested)) {
            if (mod.IsBuiltin || string.IsNullOrWhiteSpace(mod.RootPath)) continue;
            map.Add(Key(mod.RootPath), string.IsNullOrWhiteSpace(mod.Name) ? mod.Id : mod.Name,
                $"{mod.Id} · {mod.Version}\n{Path.GetFileName(mod.RootPath)}", mod.RootPath, mod.IconPath);
        }
        map.Add(map.Origin, Path.GetFileName(path), "");
        var alternatives = FabricGraphProviderAlternatives(report);
        foreach (var edge in report.Edges) {
            if (!edge.Evaluated || edge.ConditionBypassed || edge.Requirement.KindValue != ModDependencyKind.Required ||
                edge.Owner.IsBuiltin || string.IsNullOrWhiteSpace(edge.Owner.RootPath)) continue;
            string owner = Key(edge.Owner.RootPath);
            bool ambiguous = alternatives.TryGetValue(edge, out var candidates);
            var providers = (candidates ?? edge.Providers).Where(m => !m.IsBuiltin && !string.IsNullOrWhiteSpace(m.RootPath))
                .Select(m => Key(m.RootPath)).Distinct(StringComparer.Ordinal).ToArray();
            if (providers.Contains(owner) || edge.Providers.Any(m => m.IsBuiltin)) continue;
            foreach (var provider in providers)
                map.Connect(owner, provider, ambiguous || providers.Length > 1 || edge.StateValue != ModDependencyMatchState.Satisfied);
            if (providers.Length == 0 && !string.IsNullOrWhiteSpace(edge.Requirement.Id) &&
                !IsInternalLoaderId(edge.Requirement.Id) && edge.StateValue != ModDependencyMatchState.Satisfied) {
                string id = "requirement:" + edge.Requirement.Id;
                map.Add(id, edge.Requirement.Id, edge.Requirement.Display);
                map.Connect(owner, id, true);
            }
        }
        foreach (var file in report.OnlineFiles.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.FullPath))) {
            foreach (var project in file.Matches.Where(p => p.IsExact)) {
                foreach (var dependency in project.Dependencies.Where(d => d.Kind == "required")) {
                    foreach (string match in dependency.EnabledPaths.Where(p => !string.IsNullOrWhiteSpace(p)))
                        map.Connect(Key(file.FullPath), Key(match), dependency.EnabledPaths.Count != 1);
                }
            }
        }
        return map;
    }
}
