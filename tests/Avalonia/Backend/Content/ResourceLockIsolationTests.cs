// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ResourceLockIsolationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("resource-locks-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task TrashRefusesToMoveResourcesOutsideTheFixture()
    {
        var trash = new TestResourceTrash(Path.Combine(root, "isolated"));
        var file = Path.Combine(root, "sibling.jar");
        File.WriteAllText(file, "untouched");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PCLLF.Desktop.Platform.DesktopFiles(trash).MoveToTrash(file, default));
        Assert.Empty(trash.Moves);
        Assert.Equal("untouched", File.ReadAllText(file));
    }

    [Fact]
    public void DifferentCaseGameDirectoriesNeverShareResourceLockStores()
    {
        string Create(string game)
        {
            var path = Path.Combine(root, "versions", game, "mods", "example.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, game);
            return path;
        }
        var first = Create("A");
        if (Directory.Exists(Path.Combine(root, "versions", "a"))) return;
        var second = Create("a");
        Assert.False(ResourceUpdateLocks.IsLocked(first));
        ResourceUpdateLocks.SetLocked([second], true);
        Assert.False(ResourceUpdateLocks.IsLocked(first));
        Assert.True(ResourceUpdateLocks.IsLocked(second));
        Assert.True(File.Exists(Path.Combine(root, "versions", "a", "PCL", "ResourceUpdateLocks.json")));
        Assert.False(File.Exists(Path.Combine(root, "versions", "A", "PCL", "ResourceUpdateLocks.json")));
        using (ResourceUpdateLocks.BeginReplace([first])) { }
        Assert.ThrowsAny<IOException>(() => ResourceUpdateLocks.BeginReplace([second]));
        Assert.ThrowsAny<IOException>(() => ResourceUpdateLocks.SetLocked([first, second], false));
        Assert.True(ResourceUpdateLocks.IsLocked(second));
    }

    [Theory]
    [InlineData(".disabled")]
    [InlineData(".old")]
    [InlineData(".DISABLED")]
    public async Task DisabledFilesCannotBecomeEnabledByInstallingTheSameName(string suffix)
    {
        var game = CatalogTests.CreateGame(root);
        var mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
        var path = Path.Combine(mods, "example.jar");
        File.WriteAllText(path + suffix, "disabled");
        Assert.Empty(new CatalogTarget(game, "mod", null).Mods);
        await Assert.ThrowsAnyAsync<IOException>(() => Catalog.Prepare(new Favorite("p", "mod", "test", ""),
            FileToInstall, game, true, default));
        Assert.False(File.Exists(path));
        Assert.Equal("disabled", File.ReadAllText(path + suffix));
    }

    private static CatalogFile FileToInstall => new("v", "1", "example.jar",
        "https://cdn.modrinth.com/data/p/versions/v/example.jar",
        Convert.ToHexString(System.Security.Cryptography.SHA512.HashData("test"u8)), 4, [])
        { ProjectId = "p", Loaders = ["Fabric"], GameVersions = ["1.20.1"] };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockOrDisableDuringTransferBlocksPublication(bool lockOnly)
    {
        var game = CatalogTests.CreateGame(root);
        var mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
        var path = Path.Combine(mods, "example.jar");
        var target = new CatalogTarget(game, "mod", null);
        var plan = target.Plan([FileToInstall], default);
        await Assert.ThrowsAnyAsync<IOException>(() => plan.Publish(new Progress<Transfer>(), default, null, (items, _, _, _) =>
        {
            File.WriteAllBytes(items.Single().Target, "test"u8.ToArray());
            File.WriteAllText(path + ".disabled", "user");
            if (lockOnly)
            {
                ResourceUpdateLocks.SetLocked([path + ".disabled"], true);
                File.Delete(path + ".disabled");
            }
            return Task.CompletedTask;
        }));
        Assert.False(File.Exists(path));
        if (lockOnly) Assert.True(ResourceUpdateLocks.IsLocked(path));
        else Assert.Equal("user", File.ReadAllText(path + ".disabled"));
    }
}
