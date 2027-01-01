// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class CloneTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lf-clone-").FullName;
    private CloneService Service => new(Path.Combine(root, "profile"));
    private static readonly CloneOptions Everything = new(true, true, true);
    public void Dispose() => Directory.Delete(root, true);

    private static void Write(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private Instance Source(bool isolated)
    {
        var game = new Instance(root, "Source", "1.20.1", null) { Isolated = isolated };
        Write(game.Folder, "Source.json", new JObject
        {
            ["id"] = game.Version, ["type"] = "release", ["mainClass"] = "net.minecraft.client.main.Main",
            ["libraries"] = new JArray(), ["assetIndex"] = new JObject { ["id"] = "5" },
            ["arguments"] = new JObject { ["game"] = new JArray(), ["jvm"] = new JArray() },
            ["pcllfIsolated"] = isolated
        }.ToString());
        Write(game.Folder, "Source.jar", "client");
        Write(game.Data, "mods/test.jar", "original");
        Write(game.Data, "options.txt", "gamma:1");
        Write(game.Data, "config/test.toml", "test = true");
        Write(game.Data, "saves/world/level.dat", "world");
        Write(game.Data, "screenshots/frame.png", "image");
        Write(game.Data, "servers.dat", "server");
        Write(game.Data, "servers.dat_old", "old");
        Write(game.Data, "logs/latest.log", "secret");
        Write(game.Data, "config/accounts.json", "secret");
        Write(game.Data, "launcher_accounts.json", "secret");
        Write(isolated ? game.Root : game.Folder, "mods/other.jar", "unrelated");
        return game;
    }

    private Instance Copy(Instance game, CloneOptions options)
    {
        var service = Service;
        var result = service.Create(game, "Copy", options, default);
        var games = new InstanceService().Scan(root, default);
        var copy = games.Single(g => g.Id == result.Name);
        Assert.Null(copy.Problem);
        Assert.True(copy.Isolated);
        Assert.Equal(game.Version, copy.Version);
        Assert.Equal(game.Folder, service.Original(copy, games)?.Folder);
        return copy;
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, true, true)]
    public void CopyUsesEffectiveRootAndKeepsDesktopId(bool isolated, bool saves, bool screens, bool servers)
    {
        var game = Source(isolated);
        var copy = Copy(game, new(saves, screens, servers));
        bool Has(string relative) => File.Exists(Path.Combine(copy.Folder, relative));
        Assert.True(Has("Copy.jar") && Has("Copy.json") && Has("PCL/CloneOrigin.json"));
        Assert.Equal("1.20.1", (string?)InstanceService.Read(copy.Folder, "Copy")["id"]);
        Assert.True(Has("mods/test.jar") && Has("options.txt") && Has("config/test.toml"));
        Assert.False(Has("mods/other.jar") || Has("Source.jar") || Has("Source.json"));
        Assert.False(Has("logs/latest.log") || Has("config/accounts.json") || Has("launcher_accounts.json"));
        Assert.Equal(saves, Has("saves/world/level.dat"));
        Assert.Equal(screens, Has("screenshots/frame.png"));
        Assert.Equal(servers, Has("servers.dat"));
        Assert.Equal(servers, Has("servers.dat_old"));
        Write(copy.Data, "options.txt", "gamma:2");
        Assert.Equal("gamma:1", File.ReadAllText(Path.Combine(game.Data, "options.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MigrationPreservesWorldStateAndCanRestorePreviousEnvironment(bool isolated)
    {
        var original = Source(isolated);
        var copy = Copy(original, Everything);
        var service = Service;
        Assert.Empty(service.Preview(copy, original, default).Changes);
        Write(copy.Data, "mods/test.jar", "modified");
        Write(copy.Data, "config/added.toml", "added");
        File.Delete(Path.Combine(copy.Data, "config/test.toml"));
        Write(copy.Data, "saves/world/level.dat", "new progress");
        Write(copy.Data, "screenshots/frame.png", "new screenshot");
        Write(copy.Data, "servers.dat", "new server");
        var plan = service.Preview(copy, original, default);
        Assert.Equal(3, plan.Changes.Count);
        Assert.Contains(original.Data, plan.Access.Paths);
        Assert.Contains(copy.Data, plan.Access.Paths);
        var undo = service.Apply(plan, default);
        Assert.Equal(undo, Assert.Single(service.Points(original)).Id);
        string Read(string path) => File.ReadAllText(Path.Combine(original.Data, path));
        Assert.Equal("modified", Read("mods/test.jar"));
        Assert.Equal("added", Read("config/added.toml"));
        Assert.False(File.Exists(Path.Combine(original.Data, "config/test.toml")));
        Assert.Equal("world", Read("saves/world/level.dat"));
        Assert.Equal("image", Read("screenshots/frame.png"));
        Assert.Equal("server", Read("servers.dat"));
        Assert.Equal(original.Version, (string?)InstanceService.Read(original.Folder, original.Id)["id"]);
        service.Restore(original, undo!, default);
        Assert.Equal("original", Read("mods/test.jar"));
        Assert.Equal("test = true", Read("config/test.toml"));
        Assert.False(File.Exists(Path.Combine(original.Data, "config/added.toml")));
        Assert.Equal(2, service.Points(original).Length);
    }

    [Fact]
    public void CanceledUnsupportedAndStaleRequestsDoNotPublishOrOverwrite()
    {
        var game = Source(true);
        var service = Service;
        Assert.ThrowsAny<OperationCanceledException>(() => service.Create(game, "Copy", Everything, new(true)));
        Assert.Throws<IOException>(() => service.Create(game with { ManagedId = Guid.NewGuid() }, "Copy", Everything, default));
        Assert.Throws<IOException>(() => service.Create(game with { Problem = "错误" }, "Copy", Everything, default));
        Assert.Throws<IOException>(() => service.Create(game with { Isolated = false }, "Copy", Everything, default));
        Assert.False(Directory.Exists(Path.Combine(root, "versions", "Copy")));
        var copy = Copy(game, Everything);
        Assert.Throws<IOException>(() => service.Create(game, "Copy", Everything, default));
        Write(copy.Data, "mods/test.jar", "first edit");
        var plan = service.Preview(copy, game, default);
        Write(copy.Data, "mods/test.jar", "second edit");
        Assert.Throws<IOException>(() => service.Apply(plan, default));
        Assert.Equal("original", File.ReadAllText(Path.Combine(game.Folder, "mods/test.jar")));
        Assert.Empty(service.Points(game));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "versions"), ".pcl-clone-*"));
    }

    [Fact]
    public void ChangedOriginOrIsolationCannotRedirectAPreview()
    {
        var original = Source(false);
        var copy = Copy(original, new());
        var service = Service;
        Write(copy.Data, "mods/test.jar", "changed");
        var preview = service.Preview(copy, original, default);
        var origin = Path.Combine(copy.Folder, "PCL", "CloneOrigin.json");
        var metadata = JObject.Parse(File.ReadAllText(origin));
        metadata["sourceGameRoot"] = original.Folder;
        File.WriteAllText(origin, metadata.ToString());
        Assert.Throws<IOException>(() => service.Apply(preview, default));
        Assert.Throws<IOException>(() => service.Preview(copy, original, default));
        Assert.Equal("original", File.ReadAllText(Path.Combine(original.Data, "mods/test.jar")));
        Assert.Empty(service.Points(original));
    }

    [Fact]
    public void LinkedEnvironmentNeverCopiesOutsideData()
    {
        if (OperatingSystem.IsWindows()) return;
        var original = Source(true);
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        Write(outside, "secret.toml", "private");
        Directory.CreateSymbolicLink(Path.Combine(original.Data, "config", "linked"), outside);
        Assert.ThrowsAny<IOException>(() => Service.Create(original, "Copy", Everything, default));
        Assert.False(Directory.Exists(Path.Combine(root, "versions", "Copy")));
        Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "secret.toml")));
    }

    [Fact]
    public void FilteringKeepsAncestorsCountsMatchesAndRespectsFavoritesAndHiddenState()
    {
        var game = Source(true);
        var copy = Copy(game, new());
        Service.Create(copy, "Child", new(), default);
        var games = new InstanceService().Scan(root, default);
        var child = games.Single(g => g.Id == "Child");
        var data = new WorkspaceData();
        data.For(child).Notes = "Sodium";
        var tree = CloneCatalog.Read(games, default);
        var all = Assert.Single(tree.Filter(games, data, child, false, ""));
        Assert.Equal(3, all.Count);
        var branch = Assert.Single(all.Roots);
        Assert.Equal(2, branch.Copies);
        Assert.Single(branch.Flatten(_ => false));
        Assert.Equal(3, branch.Flatten(b => b.ContainsSelection).Count());
        var found = Assert.Single(tree.Filter(games, data, null, false, "sodium 1.20.1 副本"));
        Assert.Equal(1, found.Count);
        Assert.Equal("Source", Assert.Single(found.Roots).Game.Id);
        data.For(child).Pinned = true;
        Assert.Equal("Child", Assert.Single(tree.Filter(games, data, null, false, "")[0].Roots).Game.Id);
        data.For(child).Hidden = true;
        Assert.Empty(tree.Filter(games, data, null, false, "Sodium"));
        Assert.Equal("隐藏的版本", Assert.Single(tree.Filter(games, data, null, true, "Sodium")).Title);
    }

    [Fact]
    public void ThousandIndependentRowsRemainDistinctAndSearchable()
    {
        var data = new WorkspaceData();
        var rows = Enumerable.Range(0, 1000).Select(i => new Instance(root, $"Example-{i:D4}", "1.20.1", null)).ToArray();
        var tree = CloneCatalog.Read(rows, default);
        Assert.Equal(1000, Assert.Single(tree.Filter(rows, data, null, false, "")).Roots.Count);
        Assert.Equal(10, Assert.Single(tree.Filter(rows, data, null, false, "example-098 1.20.1")).Count);
    }
}
