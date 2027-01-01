// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record CloneBranch(Instance Game, string? Origin, int Depth, bool Matches,
    bool Selected, IReadOnlyList<CloneBranch> Children)
{
    public int Copies { get; } = Children.Sum(c => c.Count);
    public int Count => Copies + (Matches ? 1 : 0);
    public bool ContainsSelection { get; } = Selected || Children.Any(c => c.ContainsSelection);

    public IEnumerable<CloneBranch> Flatten(Func<CloneBranch, bool> expanded)
    {
        yield return this;
        if (Copies == 0 || !expanded(this)) yield break;
        foreach (var child in Children)
            foreach (var item in child.Flatten(expanded)) yield return item;
    }
}

public sealed record CloneCategory(string Title, IReadOnlyList<CloneBranch> Roots)
{
    public int Count => Roots.Sum(b => b.Count);
}

/// <summary>Read provenance once per catalog. Filtering and expanding never open a file or construct a UI row.</summary>
public sealed class CloneCatalog
{
    private sealed class Node : InstanceCloneGroupNodeData<Node> { }
    private sealed class Groups : InstanceCloneGroupSetData<Node> { }
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, (string? Source, string? Parent)> links = new(Paths);
    public bool HasCopies => links.Count != 0;

    public static CloneCatalog Read(IReadOnlyList<Instance> games, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new CloneCatalog();
        var core = new InstanceCloneGroupsEngine<Node, Groups>(path => path, CloneService.NoLinks, () => new(), () => new());
        // The legacy group reader uses Windows keys. Never conflate two case-distinct Unix directories.
        var candidates = games.Where(g => g.ManagedId == null).Select(g => core.Key(g.Folder))
            .GroupBy(path => path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).Select(g => g.Key).ToArray();
        var tree = core.Build(candidates, token);
        var exact = candidates.ToHashSet(Paths);
        foreach (var (folder, node) in tree.ByPath)
        {
            token.ThrowIfCancellationRequested();
            if (node.DeclaredSourceFolder is not { } source) continue;
            result.links[folder] = (Path.GetFileName(source), node.ParentFolder != null && exact.Contains(source) ? source : null);
        }
        return result;
    }

    public IReadOnlyList<CloneCategory> Filter(IReadOnlyList<Instance> games, WorkspaceData data, Instance? selected,
        bool showHidden, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var visible = games.Where(g => showHidden || !data.For(g).Hidden).ToArray();
        var categories = new List<CloneCategory>();
        // Favorites form their own tree. A favorite copy remains selectable even if its source isn't pinned.
        Add(visible.Where(g => data.For(g).Pinned && !data.For(g).Hidden).ToArray(), _ => "收藏夹");
        Add(visible, g => data.For(g).Hidden ? "隐藏的版本" : g.Problem != null ? "错误的版本" :
            data.For(g).DisplayGroup switch
            {
                2 => "可安装 Mod 的版本",
                3 => "常规版本",
                4 => "不常用版本",
                5 => "愚人节版本",
                _ => g.HasLoader ? g.LoaderName + " 版本" : "常规版本"
            });
        return categories;

        void Add(Instance[] items, Func<Instance, string> category)
        {
            var paths = items.Select(g => g.Folder).ToHashSet(Paths);
            var children = new Dictionary<string, List<Instance>>(Paths);
            var roots = new List<Instance>();
            foreach (var game in items)
            {
                var parent = links.GetValueOrDefault(game.Folder).Parent;
                if (parent == null || !paths.Contains(parent) || data.For(game).Hidden !=
                    (data.Games.GetValueOrDefault(parent)?.Hidden == true))
                {
                    roots.Add(game);
                    continue;
                }
                if (!children.TryGetValue(parent, out var copies)) children[parent] = copies = [];
                copies.Add(game);
            }
            foreach (var group in roots.GroupBy(category))
            {
                var branches = group.Select(g => Branch(g, 0)).Where(b => b.Count > 0).ToArray();
                if (branches.Length > 0) categories.Add(new(group.Key, branches));
            }

            CloneBranch Branch(Instance game, int depth)
            {
                var origin = links.GetValueOrDefault(game.Folder).Source;
                var matches = true;
                if (words.Length > 0)
                {
                    var searchable = $"{game.Label} {game.Version} {data.For(game).Notes} {origin} {(origin != null ? "测试副本" : "")}";
                    matches = words.All(word => searchable.Contains(word, StringComparison.OrdinalIgnoreCase));
                }
                var nested = children.TryGetValue(game.Folder, out var copies)
                    ? copies.Select(g => Branch(g, depth + 1)).Where(b => b.Count > 0).ToArray() : [];
                return new(game, origin, depth, matches, ReferenceEquals(selected, game), nested);
            }
        }
    }
}
