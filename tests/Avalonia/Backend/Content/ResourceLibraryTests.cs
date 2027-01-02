// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ResourceLibraryTests
{
    private static readonly Favorite Alpha = new("Ab3", "mod", "Alpha", "", "private note");
    private static readonly Favorite Beta = new("ab3", "mod", "Beta", "");
    private static readonly CatalogFile FileRow = new("v1", "1.0", "a.jar", "https://cdn.modrinth.com/data/Ab3/a.jar",
        new string('a', 128), 100, []) { ProjectId = "Ab3", GameVersions = ["1.20.1"], Loaders = ["Fabric"] };

    [Fact]
    public void MultipleFoldersRoundTripWithoutDuplicatingEntriesOrLosingNotes()
    {
        var data = new WorkspaceData();
        data.ImportFavorites([Alpha, Beta]);
        data.CreateFavoriteFolder("One");
        data.CreateFavoriteFolder("Two");
        var selected = new HashSet<string> { Alpha.Id };
        data.ChangeMembership("One", selected, true);
        data.ChangeMembership("Two", selected, true);
        data.ChangeMembership("Two", selected, true);
        var restored = new WorkspaceData();
        restored.ImportFavorites(JsonSerializer.Deserialize<Favorite[]>(JsonSerializer.Serialize(data.Favorites))!);
        Assert.Equal(2, restored.Favorites.Count);
        Assert.True(restored.InFavoriteFolder(restored.Favorites[0], "One"));
        Assert.True(restored.InFavoriteFolder(restored.Favorites[0], "Two"));
        Assert.False(restored.InFavoriteFolder(restored.Favorites[0], restored.Collections[0]));
        Assert.Equal("默认收藏夹", restored.Favorites[1].Folder);
        restored.CreateFavoriteFolder("More", "Two");
        restored.DeleteFavoriteFolder("One");
        Assert.Equal("More", restored.Favorites[0].Folder);
        restored.ChangeMembership("More", selected, false);
        Assert.Equal("默认收藏夹", restored.Favorites[0].Folder);
        restored.RemoveFavorites(selected);
        Assert.Equal("private note", restored.NoteFor(Alpha.Id));
        Assert.Equal(Beta.Id, Assert.Single(restored.Favorites).Id);
        restored.ImportFavorites([Alpha with { Note = "external" }]);
        Assert.Equal("private note", restored.NoteFor(Alpha.Id));
        Assert.Empty(restored.ProjectNotes);
    }

    [Fact]
    public void InvalidImportDoesNotPartiallyApplyOrOverwriteExistingGroups()
    {
        var data = new WorkspaceData();
        data.ImportFavorites([Beta]);
        data.CreateFavoriteFolder("Group");
        Assert.Throws<IOException>(() => data.CreateFavoriteFolder("GROUP"));
        Assert.Throws<ArgumentException>(() => data.CreateFavoriteFolder("默认收藏夹"));
        var before = JsonSerializer.Serialize(data);
        Assert.Throws<InvalidDataException>(() => data.ImportFavorites([
            Alpha with { Folder = "New" }, Beta with { Id = "../invalid" }
        ]));
        Assert.Equal(before, JsonSerializer.Serialize(data));
    }

    [Fact]
    public async Task ShareCodesOmitNotesAndNeverConvertNumericIdsToAnotherPlatform()
    {
        var code = FavoriteCodes.Export([Alpha, Beta]);
        Assert.Equal("""["Ab3","ab3"]""", code);
        Assert.Throws<IOException>(() => FavoriteCodes.Export([Alpha with { Id = "123" }]));
        var (items, skipped) = await FavoriteCodes.Read("""["Ab3","ab3","123","Ab3"]""", [Alpha, Beta], default);
        Assert.Equal(2, items.Length);
        Assert.Equal(1, skipped);
    }

    [Theory]
    [InlineData("Fabric", "1.20.1", true)]
    [InlineData("Forge", "1.20.1", false)]
    [InlineData("NeoForge", "1.20.1", false)]
    [InlineData("Fabric", "1.20.2", false)]
    public void AFileMustMatchTheProjectVersionAndLoaderTogether(string loader, string version, bool allowed)
    {
        var file = FileRow with { GameVersions = [version], Loaders = [loader] };
        var game = new Instance(Path.GetTempPath(), "Test", "1.20.1", null) { Fabric = "0.16.10" };
        Assert.Equal(allowed, ProjectCompatibility.Matches(file, "1.20.1", "Fabric"));
        Assert.Equal(allowed, ProjectCompatibility.CanInstall(Alpha, file, game));
        Assert.False(ProjectCompatibility.CanInstall(Beta, file, game));
        Assert.False(ProjectCompatibility.CanInstall(Alpha, file, game with { Fabric = null }));
        Assert.False(ProjectCompatibility.CanInstall(Alpha, file, game with { Problem = "unavailable" }));
    }

    [Fact]
    public void PackCacheUsesTheDigestAndRejectsUnsupportedPacks()
    {
        string cache = Path.GetTempPath();
        var pack = FileRow with { Name = "same.mrpack" };
        var path = ProjectCompatibility.PackCache(cache, pack);
        Assert.Equal(path, ProjectCompatibility.PackCache(cache, pack with { Name = "other.mrpack" }));
        Assert.NotEqual(path, ProjectCompatibility.PackCache(cache, pack with { Hash = new string('b', 128) }));
        Assert.Throws<IOException>(() => ProjectCompatibility.PackCache(cache, pack with { Hash = "../" }));
        Assert.True(ProjectCompatibility.SupportsPack(pack with { Loaders = [] }));
        Assert.False(ProjectCompatibility.SupportsPack(pack with { Loaders = ["Fabric", "Forge"] }));
        Assert.True(ProjectCompatibility.SupportsPack(pack with { Loaders = ["NeoForge"] }));
        Assert.True(ProjectCompatibility.SupportsPack(pack with { Loaders = ["Quilt"] }));
        Assert.True(ProjectCompatibility.SupportsPack(pack with { Loaders = ["Forge"] }));
        Assert.False(ProjectCompatibility.SupportsPack(pack with { Loaders = ["NeoForge"], GameVersions = ["1.18.2"] }));
        Assert.False(ProjectCompatibility.SupportsPack(pack with { Loaders = ["unsupported"] }));
        Assert.True(ProjectCompatibility.SupportsPack(pack with { GameVersions = ["1.18.2"] }));
        Assert.False(ProjectCompatibility.SupportsPack(pack with { Name = "pack.zip" }));
    }
}
