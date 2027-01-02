using PCLLF.Desktop.Backend;
using Xunit;
using System.IO.Compression;

namespace PCLLF.Modern.Tests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("workbench-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData("a/../b")]
    [InlineData("../outside")]
    [InlineData("a//b")]
    [InlineData("/absolute")]
    [InlineData("C:/escape")]
    public void RejectsTraversal(string relative) => Assert.Throws<IOException>(() => LibraryFiles.Child(root, relative));

    [Fact]
    public async Task ConnectionFailuresRetryButRejectionsAndCancellationStop()
    {
        int calls = 0;
        var result = await Downloads.RetryTransfer(() => ++calls == 3 ? Task.FromResult("ok")
            : Task.FromException<string>(new HttpRequestException("transient reset")), default);
        Assert.Equal("ok", result);
        Assert.Equal(3, calls);
        calls = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => Downloads.RetryTransfer<int>(() =>
        {
            calls++;
            throw new HttpRequestException("not found", null, System.Net.HttpStatusCode.NotFound);
        }, default));
        Assert.Equal(1, calls);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloads.RetryTransfer<int>(() =>
        {
            calls++;
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        }, cancel.Token));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void InstallTargetValidatesNamesAndExistingItemsBeforeNetwork()
    {
        foreach (var invalid in new[] { "a/b", "..", "name.", "CON", "a\u0000b", "a:b", " " })
            Assert.ThrowsAny<IOException>(() => Downloads.NewTarget(root, invalid));
        var target = Downloads.NewTarget(root, "我的实例 1");
        Directory.CreateDirectory(target);
        Assert.Throws<IOException>(() => Downloads.NewTarget(root, "我的实例 1"));
        File.WriteAllText(Downloads.NewTarget(root, "file"), "original");
        Assert.Throws<IOException>(() => Downloads.NewTarget(root, "file"));
    }

    [Fact]
    public async Task BatchRejectsSameTargetWithDifferentDigestsBeforeWriting()
    {
        var path = Path.Combine(root, "mods", "example.jar");
        var item = new Fetch("https://cdn.modrinth.com/data/fixture", path, new string('0', 128));
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloads.Batch(
            [item, item with { Hash = new string('1', 128) }], 2, new Progress<Transfer>(), default));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Theory]
    [InlineData("Forge", "forge")]
    [InlineData("NeoForge", "neoforge")]
    [InlineData("Fabric", "fabric")]
    public void FileListInheritsTheChosenLoader(string loader, string expected)
    {
        var endpoint = Uri.UnescapeDataString(Catalog.FileQuery("example", "1.20.1", loader));
        Assert.EndsWith("game_versions=[\"1.20.1\"]&loaders=[\"" + expected + "\"]", endpoint);
    }

    [Fact]
    public void BackupAndRestoreUseTheSameInclusiveBudget()
    {
        long remaining = LibraryFiles.ReserveEntry(49_999, 4L << 30, (4L << 30) - 1);
        Assert.Equal(0L, LibraryFiles.ReserveEntry(50_000, remaining, 1));
        Assert.Throws<IOException>(() => LibraryFiles.ReserveEntry(50_001, remaining, 0));
        Assert.Throws<IOException>(() => LibraryFiles.ReserveEntry(50_000, remaining, 2));
    }

    [Fact]
    public async Task BackupDoesNotPublishOrLeavePartialsOnPreflightFailure()
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var destination = Path.Combine(root, "snapshots");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryFiles.Backup(source, destination, cancel.Token));
        Assert.False(Directory.Exists(destination));
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(Path.Combine(source, "a:b"), "not portable");
        await Assert.ThrowsAnyAsync<IOException>(() => LibraryFiles.Backup(source, destination, default));
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public async Task NewRestoreDoesNotOverwrite()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "世界")).FullName;
        var destination = Path.Combine(root,"recovered");
        File.WriteAllText(Path.Combine(folder, "level.dat"), "test");
        var zip = await LibraryFiles.Backup(folder, root, default);
        await LibraryFiles.ExtractNew(zip, destination, default);
        Assert.Equal("test", File.ReadAllText(Path.Combine(destination,"level.dat")));
        await Assert.ThrowsAsync<IOException>(() => LibraryFiles.ExtractNew(zip, destination, default));
    }

    [Fact]
    public async Task BadZipCannotEscape()
    {
        var file = Path.Combine(root, "bad.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) zip.CreateEntry("../breach");
        await Assert.ThrowsAsync<IOException>(() => LibraryFiles.ExtractNew(file,Path.Combine(root,"data"),default));
        Assert.False(File.Exists(Path.Combine(root,"breach")));
        Assert.False(Directory.Exists(Path.Combine(root,"data")));
    }

    [Theory]
    [InlineData("http://cdn.modrinth.com/test")]
    [InlineData("https://localhost:440/test")]
    [InlineData("https://maven.fabricmc.net@localhost/")]
    public void DownloadOriginsRestricted(string url) => Assert.Throws<IOException>(() => Downloads.Trusted(url));

    [Fact]
    public void CatalogPrimaryFileAndDependencies()
    {
        var file = Catalog.Parse(Newtonsoft.Json.Linq.JObject.Parse("""
        {"id":"v","version_number":"1","files":[{"filename":"ignored.jar"},{"primary":true,"filename":"main.jar",
        "url":"https://cdn.modrinth.com/sample","hashes":{"sha512":"a"},"size":21}],"dependencies":[
        {"dependency_type":"required","project_id":"x"},{"dependency_type":"optional","project_id":"y"}]}
        """));
        Assert.Equal("main.jar",file.Name);
        Assert.Equal("x",Assert.Single(file.Required));
    }

    [Fact]
    public async Task UnsupportedPackLeavesNoInstanceOrStagingDirectory()
    {
        var source = Path.Combine(root, "example.mrpack");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            using var file = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open());
            file.Write("""{"formatVersion":1,"game":"minecraft","files":[],"dependencies":{"minecraft":"1.20.1","forge":"1"}}""");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Modpacks.Install(source, root, "Example", 2, new Progress<Transfer>(), default));
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public async Task DatapacksRequireAnExistingWorld()
    {
        var game = new Instance(root, "A", "1.20.1", null);
        var project = new Favorite("Example", "datapack", "Example", "");
        var file = new CatalogFile("id", "1", "pack.zip", "", "", 0, []);
        await Assert.ThrowsAsync<IOException>(() => Catalog.Install(project, file, game, false, new Progress<Transfer>(), default, "missing"));
        await Assert.ThrowsAsync<IOException>(() => Catalog.Install(project, file, game, false, new Progress<Transfer>(), default, "../escape"));
    }

    [Fact]
    public async Task ExternalCatalogSmoke()
    {
        if (Environment.GetEnvironmentVariable("PCLLF_CATALOG_TEST") != "1") return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var result = await Catalog.Search("mod","sodium","1.20.1",0,ct);
        Assert.NotEmpty(result.Hits);
        Assert.NotEmpty(await Catalog.Files(result.Hits[0].Id,"1.20.1",true,ct));
        Assert.Contains(await Downloads.Versions(ct), j => j["id"]?.ToString()=="1.20.1");
        Assert.Contains("0.16.10", await Downloads.Loaders("1.20.1",ct));
    }
}
