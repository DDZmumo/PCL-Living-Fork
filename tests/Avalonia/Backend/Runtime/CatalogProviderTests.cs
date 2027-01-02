// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class CatalogProviderTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("平台选择 ");
    public void Dispose() => root.Delete(true);

    [Fact]
    public void CatalogKeyMustBeOnePrintableHeader()
    {
        Assert.True(CurseForgeApplication.Valid("fixture-1$+"));
        Assert.True(CurseForgeApplication.Valid(new string('X', 1024)));
        foreach (string invalid in new[] { "", " ", "a b", "a\tb", "a\r\nb", "a\u007f", "a\u00e0", new string('X', 1025) })
            Assert.False(CurseForgeApplication.Valid(invalid));
    }

    private static JObject Card(int id) => JObject.FromObject(new
    {
        id, gameId = 432, classId = 6, name = "Test " + id, summary = "test", downloadCount = 7, isAvailable = true,
        latestFilesIndexes = new[] { new { gameVersion = "1.20.1", modLoader = 4 } }
    });

    private static JObject FileRow(int id) => JObject.FromObject(new
    {
        id = 4000000 + id, modId = id, gameId = 432, fileName = id + ".jar", displayName = "demo",
        fileDate = "2025-06-11T10:11:12Z", releaseType = 1, downloadCount = 5, isAvailable = true, fileLength = 1,
        downloadUrl = $"https://edge.forgecdn.net/files/4000/{id}/{id}.jar",
        hashes = new[] { new { algo = 1, value = Convert.ToHexStringLower(SHA1.HashData([(byte)id])) } },
        dependencies = new[] { new { modId = id == 10 ? 11 : 10, relationType = 3 }, new { modId = 12, relationType = 2 } },
        gameVersions = new[] { "1.20.1", "Fabric" }
    });

    private static JObject Page(JObject row) => new()
    {
        ["data"] = new JArray(row), ["pagination"] = JObject.FromObject(new { totalCount = 1, resultCount = 1, index = 0 })
    };

    private static CurseForgeCatalog CatalogSource() => new((url, token) =>
    {
        token.ThrowIfCancellationRequested();
        Assert.StartsWith(CurseForgeCatalog.Api, url);
        return url[CurseForgeCatalog.Api.Length..] switch
        {
            "10" => new JObject { ["data"] = Card(10) },
            "11" => new JObject { ["data"] = Card(11) },
            "10/files/4000010" => new JObject { ["data"] = FileRow(10) },
            "11/files?pageSize=50&index=0&gameVersion=1.20.1" => Page(FileRow(11)),
            _ => throw new InvalidOperationException(url)
        };
    });

    [Theory]
    [InlineData(2, 28, 5)]
    [InlineData(40, 3, 7)]
    [InlineData(15, 14, 4)]
    [InlineData(0, 42, 15)]
    [InlineData(9, 0, 1)]
    public async Task CombinedSearchNeverDropsOrRepeatsAResult(int left, int right, int pageSize)
    {
        static Task<Results> Rows(int from, int count, int total, string prefix) =>
            Task.FromResult(new Results(Enumerable.Range(0, total).Skip(from).Take(count)
                .Select(i => new Favorite(prefix + i, "mod", "same title", "")).ToArray(), total));
        var found = new List<Favorite>();
        while (found.Count < left + right)
        {
            var result = await Catalog.Merge(found.Count, pageSize,
                (offset, count) => Rows(offset, count, left, "m"),
                (offset, count) => Rows(offset, count, right, "cf:"), default);
            Assert.Equal(left + right, result.Total);
            Assert.Equal(Math.Min(pageSize, result.Total - found.Count), result.Hits.Length);
            found.AddRange(result.Hits);
        }
        Assert.Equal(left + right, found.DistinctBy(f => f.Id).Count());
        Assert.Equal(left, found.Count(f => f.Id.StartsWith('m')));
    }

    [Fact]
    public async Task KeysSurviveFiltersFavoritesSharingAndTheDependencyGraph()
    {
        var catalog = new CurseForgeCatalog((url, token) =>
        {
            Assert.StartsWith(CurseForgeCatalog.Api + "search?gameId=432", url);
            Assert.Contains("&classId=6", url);
            Assert.Contains("&modLoaderType=4", url);
            Assert.DoesNotContain("&extra=", url);
            return Page(Card(10));
        });
        var hit = Assert.Single(catalog.Search("mod", "a&extra=b", "1.20.1", "Fabric", 0, 15, 0, default).Hits);
        Assert.Equal("cf:10", hit.Id);
        var data = new WorkspaceData();
        data.ImportFavorites([hit, new("10", "mod", "different project", "")]);
        data.SetProjectNote(hit.Id, "private");
        Assert.Empty(data.NoteFor("10"));
        var code = FavoriteCodes.Export([data.Favorites.Single(f => f.Id == "cf:10")]);
        Assert.DoesNotContain("private", code);
        Assert.Equal(hit.Id, Assert.Single((await FavoriteCodes.Read(code, data.Favorites, default)).Items).Id);
        var file = CurseForgeCatalog.ParseFile(FileRow(10), "10", "mod");
        Assert.Equal("11", Assert.Single(file.Required));
        var graph = ModRelations.ForProject(hit, file, [new("11", "mod", "wrong", ""), new("cf:11", "mod", "right", "")]);
        var nodes = graph.Stars!.Select(graph.Stars.Origin, 10).Nodes;
        Assert.Contains(nodes, node => node.Name == "right");
        Assert.DoesNotContain(nodes, node => node.Name == "wrong");
        Assert.False(ProjectCompatibility.CanInstall(new("10", "mod", "other", ""), file, CatalogTests.CreateGame(root.FullName)));
    }

    [Fact]
    public async Task RequiredCycleIsResolvedOnceAndOnlyTheReviewedFilesAreCommitted()
    {
        var game = CatalogTests.CreateGame(root.FullName);
        var catalog = CatalogSource();
        var file = CurseForgeCatalog.ParseFile(FileRow(10), "10", "mod");
        var project = CurseForgeCatalog.Card(Card(10));
        var verified = catalog.Exact(project, file, default);
        Assert.Throws<IOException>(() => catalog.Exact(project, file with { Size = 99 }, default));
        Assert.Throws<InvalidDataException>(() => CurseForgeCatalog.ParseFile(FileRow(11), "10", "mod"));
        Assert.Throws<InvalidDataException>(() => CurseForgeCatalog.Card(Card(10), "resourcepack"));
        var target = new CatalogTarget(game, "mod", null);
        var pending = Catalog.ResolveCurseMods(game, [verified], target.Mods, true, catalog, default);
        Assert.Equal(["cf:10", "cf:11"], pending.Select(f => f.ProjectKey));
        var plan = target.Plan(pending, default);
        await plan.Publish(new Progress<Transfer>(), default, null, (downloads, _, _, token) =>
        {
            foreach (var file in downloads)
            {
                Assert.StartsWith("https://mediafilez.forgecdn.net/files/4000/", file.Url);
                File.WriteAllBytes(file.Target, [(byte)(int.Parse(file.CurseForgeFileId!) - 4000000)]);
            }
            return Task.CompletedTask;
        });
        var again = new CatalogTarget(game, "mod", null);
        Assert.Empty(Catalog.ResolveCurseMods(game, [verified], again.Mods, true, catalog, default));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root.FullName, "mods")).Length);
    }
}
