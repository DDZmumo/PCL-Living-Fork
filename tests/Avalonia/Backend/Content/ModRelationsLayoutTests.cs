// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;
using Role = PCLLF.Desktop.Backend.ModRelationsLayout.Role;

namespace PCLLF.Modern.Tests;

public sealed class ModRelationsLayoutTests
{
    private static ModStarNetwork.Node Node(string id) => new(id, id, "");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(100)]
    public void RingsFitEntireTilesWithoutOverlap(int count)
    {
        var nodes = Enumerable.Range(0, count).Select(i => Node($"mod{i}")).ToArray();
        var links = nodes.Skip(1).Select(n => new ModStarNetwork.Link(n.Key, "mod0", false)).ToArray();
        var layout = ModRelationsLayout.Create(new(nodes, links, 1200), "mod0", false);
        Assert.Equal(count, layout.Tiles.Count);
        Assert.Equal(new ModRelationsLayout.Tile(0, 0, Role.Current), layout.Tiles["mod0"]);
        var tiles = layout.Tiles.Values.ToArray();
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = tiles[i];
            Assert.True(Math.Abs(tile.X) + ModRelationsLayout.NodeWidth / 2 <= layout.ExtentX);
            Assert.True(Math.Abs(tile.Y) + ModRelationsLayout.NodeHeight / 2 <= layout.ExtentY);
            for (int j = 0; j < i; j++)
                Assert.True(Math.Abs(tile.X - tiles[j].X) >= ModRelationsLayout.NodeWidth + 10 ||
                    Math.Abs(tile.Y - tiles[j].Y) >= ModRelationsLayout.NodeHeight + 8);
        }
    }

    [Fact]
    public void SharedLibraryAnchorsOverviewWhileASelectedExtensionKeepsFocus()
    {
        var nodes = Enumerable.Range(0, 6).Select(i => Node($"addon{i}")).Append(Node("library")).ToArray();
        var links = nodes.Take(6).Select(n => new ModStarNetwork.Link(n.Key, "library", false)).ToArray();
        var selection = new ModStarNetwork.Selection(nodes, links, nodes.Length);
        var overview = ModRelationsLayout.Create(selection, "addon0", true);
        Assert.Equal(new ModRelationsLayout.Tile(0, 0, Role.Required), overview.Tiles["library"]);
        Assert.Equal(Role.Current, overview.Tiles["addon0"].Color);
        Assert.Equal(Role.Shared, overview.Tiles["addon1"].Color);
        var refocused = ModRelationsLayout.Create(selection, "addon1", true);
        Assert.Equal(new ModRelationsLayout.Tile(0, 0, Role.Current), refocused.Tiles["addon0"]);
    }

    [Fact]
    public void RolesRespectArrowDirectionOptionalLinksAndCaseSensitiveIdentifiers()
    {
        var selection = new ModStarNetwork.Selection(
            [Node("focus"), Node("API"), Node("api"), Node("extra"), Node("second")],
            [new("focus", "API", true), new("api", "focus", false), new("focus", "extra", false, true),
                new("second", "API", false), new("API", "focus", false)], 5);
        var local = ModRelationsLayout.Create(selection, "focus", false);
        Assert.Equal(Role.Required, local.Tiles["API"].Color);
        Assert.Equal(Role.Dependent, local.Tiles["api"].Color);
        Assert.Equal(Role.Related, local.Tiles["extra"].Color);
        Assert.Equal(Role.Dependent, local.Tiles["second"].Color);
        var online = ModRelationsLayout.Create(selection, "focus", true);
        Assert.Equal(Role.Shared, online.Tiles["second"].Color);
    }
}
