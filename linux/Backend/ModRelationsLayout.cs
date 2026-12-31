// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

/// <summary>Presentation-independent layout of the bounded selection, in the same units as WPF ModStarMap.</summary>
public sealed record ModRelationsLayout(
    IReadOnlyDictionary<string, ModRelationsLayout.Tile> Tiles, double ExtentX, double ExtentY)
{
    public const double NodeWidth = 132, NodeHeight = 36;
    public enum Role { Current, Required, Dependent, Shared, Related }
    public sealed record Tile(double X, double Y, Role Color);

    public static ModRelationsLayout Create(ModStarNetwork.Selection selection, string origin, bool online)
    {
        // ModStarNetwork.Select puts the focus first and traverses both ends of each edge.
        var focus = selection.Nodes[0].Key;
        var edges = selection.Nodes.ToDictionary(n => n.Key, _ => new List<ModStarNetwork.Link>(), StringComparer.Ordinal);
        foreach (var edge in selection.Links)
        {
            edges[edge.Owner].Add(edge);
            edges[edge.Provider].Add(edge);
        }

        var direct = edges[focus].Where(e => !e.Related && e.Owner == focus)
            .Select(e => e.Provider).ToHashSet(StringComparer.Ordinal);
        var colors = new Dictionary<string, Role>(StringComparer.Ordinal) { [focus] = Role.Current };
        foreach (var node in selection.Nodes.Skip(1))
        {
            var key = node.Key;
            var links = edges[key];
            if (direct.Contains(key)) colors[key] = Role.Required;
            else if (links.Any(e => !e.Related && e.Provider == focus)) colors[key] = Role.Dependent;
            else if (online && links.Any(e => !e.Related && e.Owner == key && direct.Contains(e.Provider)))
                colors[key] = Role.Shared;
            else if (links.Any(e => !e.Related && e.Provider == key && colors.ContainsKey(e.Owner)))
                colors[key] = Role.Required;
            else if (links.Any(e => !e.Related && e.Owner == key && colors.ContainsKey(e.Provider)))
                colors[key] = Role.Dependent;
            else colors[key] = Role.Related;
        }

        // A shared library can anchor the overview, but keep a clicked neighbor at the center.
        var hub = edges.MaxBy(pair => pair.Value.Count);
        string center = focus == origin && hub.Value.Count >= Math.Max(6, 2 * edges[focus].Count) ? hub.Key : focus;
        var ordered = new List<string> { center };
        var placed = new HashSet<string>(StringComparer.Ordinal) { center };
        for (int i = 0; i < ordered.Count; i++)
        {
            var key = ordered[i];
            foreach (var edge in edges[key])
            {
                var next = edge.Owner == key ? edge.Provider : edge.Owner;
                if (placed.Add(next)) ordered.Add(next);
            }
        }

        var tiles = new Dictionary<string, Tile>(StringComparer.Ordinal) { [center] = new(0, 0, colors[center]) };
        double extentX = NodeWidth / 2 + 10, extentY = NodeHeight / 2 + 10;
        for (int start = 1, ring = 1; start < ordered.Count; ring++)
        {
            int remaining = ordered.Count - start;
            int count = remaining <= 8 * ring + 1 ? remaining : 8 * ring;
            for (int i = 0; i < count; i++)
            {
                double angle = Math.Tau * i / count + (count > 3 && ring % 2 == 1 ? Math.PI / count : 0);
                double dx = 164 * Math.Cos(angle), dy = 78 * Math.Sin(angle);
                double radius = ring, x = radius * dx, y = radius * dy;
                // Adjust only this spoke. Uneven last rings can otherwise obscure an inner tile.
                while (tiles.Values.Any(t => Math.Abs(x - t.X) < NodeWidth + 10 && Math.Abs(y - t.Y) < NodeHeight + 8))
                {
                    radius += .1;
                    x = radius * dx;
                    y = radius * dy;
                }
                var key = ordered[start + i];
                tiles.Add(key, new(x, y, colors[key]));
                extentX = Math.Max(extentX, Math.Abs(x) + NodeWidth / 2 + 8);
                extentY = Math.Max(extentY, Math.Abs(y) + NodeHeight / 2 + 8);
            }
            start += count;
        }
        return new(tiles, extentX, extentY);
    }
}
