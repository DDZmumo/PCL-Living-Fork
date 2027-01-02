// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AssetTransactionChecks : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("asset-batch-").FullName;
    private AssetLibrary Library => new(new Instance(root, "Local", "1.20.1", null), AssetKind.Schematic);
    public void Dispose() => Directory.Delete(root, true);

    private sealed class InlineProgress(Action<Transfer> callback) : IProgress<Transfer>
    {
        public void Report(Transfer value) => callback(value);
    }

    private static string Write(string folder, string name, string contents)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, contents);
        return path;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CancellationEvenAfterFinalMoveReversesOnlyThisImport(int published)
    {
        var library = Library;
        var folder = library.DirectoryPath;
        string keep = Write(folder, "previous.nbt", "keep");
        string first = Write(root, "one.nbt", "first");
        string second = Write(root, "two.nbt", "second");
        using var cancel = new CancellationTokenSource();
        int visible = 0;
        var progress = new InlineProgress(p =>
        {
            if (p.Done != 2 + published) return;
            visible = Directory.GetFiles(folder, "*.nbt").Length - 1;
            cancel.Cancel();
        });
        Assert.ThrowsAny<OperationCanceledException>(() => library.Import([first, second], progress, cancel.Token));
        Assert.Equal(published, visible);
        Assert.Equal(keep, Assert.Single(Directory.GetFileSystemEntries(folder)));
        Assert.Equal("keep", File.ReadAllText(keep));
        Assert.Equal("first", File.ReadAllText(first));
        Assert.Equal("second", File.ReadAllText(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConcurrentWriterWinsWithoutLosingItsFiles(bool replaceFirst)
    {
        var library = Library;
        var folder = library.DirectoryPath;
        string first = Write(root, "one.nbt", "first");
        string second = Write(root, "two.nbt", "second");
        string published = Path.Combine(folder, "one.nbt");
        var progress = new InlineProgress(p =>
        {
            if (p.Done != 3 || !File.Exists(published)) return;
            if (replaceFirst)
            {
                var originalTime = File.GetLastWriteTimeUtc(published);
                File.Delete(published);
                Write(folder, "one.nbt", "other");
                File.SetLastWriteTimeUtc(published, originalTime);
            }
            Write(folder, "two.nbt", "concurrent");
        });
        var failure = Record.Exception(() => library.Import([first, second], progress, default));
        Assert.True(failure is IOException or AggregateException);
        Assert.Equal("concurrent", File.ReadAllText(Path.Combine(folder, "two.nbt")));
        if (replaceFirst) Assert.Equal("other", File.ReadAllText(published));
        else Assert.False(File.Exists(published));
        Assert.Empty(Directory.GetDirectories(folder));
        Assert.Equal("first", File.ReadAllText(first));
        Assert.Equal("second", File.ReadAllText(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportedFolderRollsBackUnlessItHasExternalChanges(bool addUserFile)
    {
        var library = Library;
        var source = Path.Combine(root, "builds");
        string original = Write(source, "part.schem", "source");
        string second = Write(root, "next.nbt", "next");
        string published = Path.Combine(library.DirectoryPath, "builds");
        var progress = new InlineProgress(p =>
        {
            if (p.Done != 3 || !Directory.Exists(published)) return;
            if (addUserFile) Write(published, "user.txt", "keep");
            Write(library.DirectoryPath, "next.nbt", "collision");
        });
        var failure = Record.Exception(() => library.Import([source, second], progress, default));
        Assert.True(failure is IOException or AggregateException);
        Assert.Equal("collision", File.ReadAllText(Path.Combine(library.DirectoryPath, "next.nbt")));
        if (addUserFile) Assert.Equal("keep", File.ReadAllText(Path.Combine(published, "user.txt")));
        else Assert.False(Directory.Exists(published));
        Assert.Equal("source", File.ReadAllText(original));
    }

    [Fact]
    public void LateExportConflictRemovesPublishedArchiveAndPreservesOriginalDirectory()
    {
        var library = Library;
        var source = Path.Combine(library.DirectoryPath, "builds");
        string original = Write(source, "part.schem", "source");
        Write(library.DirectoryPath, "next.nbt", "next");
        var items = library.List(default).OrderByDescending(item => item.Directory).ToArray();
        string destination = Directory.CreateDirectory(Path.Combine(root, "export")).FullName;
        string archive = Path.Combine(destination, "builds.zip");
        string? entry = null;
        var progress = new InlineProgress(p =>
        {
            if (p.Done != 3) return;
            using var zip = ZipFile.OpenRead(archive);
            entry = zip.Entries.Single().FullName;
            Write(destination, "next.nbt", "other");
        });
        Assert.ThrowsAny<IOException>(() => library.Export(items, destination, progress, default));
        Assert.Equal("part.schem", entry);
        Assert.Equal("source", File.ReadAllText(original));
        Assert.Equal("other", File.ReadAllText(Assert.Single(Directory.GetFileSystemEntries(destination))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacedDestinationOrStageIsNeverUsedOrDeleted(bool swapStage)
    {
        var library = Library;
        string destination = library.DirectoryPath;
        string original = Write(root, "one.nbt", "source");
        string? marker = null;
        var progress = new InlineProgress(p =>
        {
            if (p.Done != 0 || marker != null) return;
            var path = swapStage ? Directory.GetDirectories(destination).Single() : destination;
            Directory.Move(path, Path.Combine(root, "moved"));
            marker = Write(path, "user.txt", "keep");
        });
        var failure = Record.Exception(() => library.Import([original], progress, default));
        Assert.True(failure is IOException or AggregateException);
        Assert.NotNull(marker);
        Assert.Equal("keep", File.ReadAllText(marker));
        Assert.False(File.Exists(Path.Combine(destination, "one.nbt")));
        Assert.Equal("source", File.ReadAllText(original));
    }
}
