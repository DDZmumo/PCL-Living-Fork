// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class LocalModChecks : IDisposable
{
    private readonly Instance game = new(Directory.CreateTempSubdirectory("pcl-local-mods-").FullName,
        "example", "1.20.1", null) { Fabric = "0.16.9", Isolated = true };
    private string Mods => Path.Combine(game.Data, "mods");
    public LocalModChecks() => Directory.CreateDirectory(Mods);
    public void Dispose() => Directory.Delete(game.Root, true);

    private string Jar(string name, int iconSize = 4)
    {
        string path = Path.Combine(Mods, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var output = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open()))
            output.Write("""
                {"schemaVersion":1,"id":"test_mod","name":"Sample title","version":"1.2.3",
                 "description":"  Enables\n \t shaders for 光影  ",
                 "icon":{"32":"assets/test/icon.png","128":"assets/test/large.png"}}
                """);
        using var image = archive.CreateEntry("assets/test/icon.png").Open();
        image.Write(new byte[iconSize]);
        return path;
    }

    [Fact]
    public void ListingIncludesDisabledFilesAndReadsOnlyTheDeclaredIcon()
    {
        string path = Jar("first.jar.disabled");
        Jar("second.jar.old");
        Jar(".ignored.jar");
        Jar("third.JAR");
        File.WriteAllText(Path.Combine(Mods, "ignore.jar.txt"), "");
        string backup = Directory.CreateDirectory(Path.Combine(Mods, "copies")).FullName;
        File.Copy(path, Path.Combine(backup, "copy.jar"));
        var files = LocalMods.List(game);
        Assert.Equal(3, files.Length);
        Assert.Single(files, LocalMods.Enabled);
        var info = LocalMods.ReadInfo(game, path, default);
        Assert.Equal("Sample title", info.Title);
        Assert.Equal("test_mod", Assert.Single(info.Ids));
        Assert.Equal("Fabric", info.Loader);
        Assert.Equal("1.2.3", info.Version);
        Assert.Equal("Enables shaders for 光影", info.Description);
        Assert.True(info.Matches("ENABLES SHADERS"));
        Assert.True(info.Matches("光影"));
        Assert.True(info.Matches("TEST_MOD"));
        Assert.True(info.Matches("title"));
        Assert.False(info.Matches("unrelated"));
        Assert.Equal(new byte[4], LocalMods.ReadIcon(game, info, default));
        var large = LocalMods.ReadInfo(game, Jar("large.jar", (2 << 20) + 1), default);
        Assert.Null(LocalMods.ReadIcon(game, large, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedOrNonTextSummariesDoNotHideSharedMetadata(bool oversized)
    {
        string path = Path.Combine(Mods, "summary.jar");
        object description = oversized ? new string('a', 64 << 10) : new { unsafeText = "ignored" };
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("fabric.mod.json").Open())
            System.Text.Json.JsonSerializer.Serialize(entry,
                new { schemaVersion = 1, id = "demo_mod", name = "Example", version = "1.0.0", description });
        var info = LocalMods.ReadInfo(game, path, default);
        Assert.Null(info.Description);
        Assert.Equal("Example", info.Title);
        Assert.Equal("1.0.0", info.Version);
        Assert.Equal("demo_mod", Assert.Single(info.Ids));
    }

    [Fact]
    public void LockFollowsStatusChangesAndBlocksRemovalUntilUnlocked()
    {
        string[] paths = [Jar("first.jar"), Jar("second.jar")];
        LocalMods.Lock(game, paths, true, default);
        Assert.All(paths, path => Assert.True(ResourceUpdateLocks.IsLocked(path)));
        LocalMods.SetEnabled(game, paths, false, default);
        string[] disabled = paths.Select(path => path + ".disabled").ToArray();
        Assert.All(disabled, path => Assert.True(LocalMods.IsLocked(game, path)));
        Assert.ThrowsAny<IOException>(() => LocalMods.MoveToTrash(game, disabled, false, default));
        LocalMods.SetEnabled(game, disabled, true, default);
        LocalMods.Lock(game, paths, false, default);
        LocalMods.MoveToTrash(game, paths, false, default);
        Assert.Empty(LocalMods.List(game));
        LocalMods.MoveToTrash(game, paths, true, default);
        Assert.All(paths, path => Assert.False(LocalMods.IsLocked(game, path)));
    }

    [Fact]
    public void ExistingVariantCannotBeOverwrittenOrMerged()
    {
        string[] paths = [Jar("first.jar"), Jar("second.jar")];
        string disabled = Jar("second.jar.disabled");
        Assert.ThrowsAny<IOException>(() => LocalMods.SetEnabled(game, paths, false, default));
        Assert.All(paths.Append(disabled), path => Assert.True(File.Exists(path)));
        Assert.ThrowsAny<IOException>(() => LocalMods.SetEnabled(game, [disabled], true, default));
        Assert.True(File.Exists(disabled));
    }

    [Fact]
    public void InstallationRejectsConflictsAndNeverWritesToTheSharedDirectory()
    {
        string first = Jar("example.jar");
        string source = Path.Combine(game.Root, "example.jar");
        File.Move(first, source);
        LocalMods.Install(game, [source], default);
        Assert.Equal(first, Assert.Single(LocalMods.List(game)));
        Assert.True(File.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(game.Root, "mods")));
        Assert.ThrowsAny<IOException>(() => LocalMods.Install(game, [source], default));
        LocalMods.SetEnabled(game, [first], false, default);
        Assert.ThrowsAny<IOException>(() => LocalMods.Install(game, [source], default));
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(first + ".disabled"));
    }

    [Fact]
    public void RejectsForeignFilesAndHonorsCancellation()
    {
        string path = Jar("test.jar");
        string other = Path.Combine(game.Root, "other.jar");
        File.Copy(path, other);
        Assert.ThrowsAny<IOException>(() => LocalMods.Validate(game, other));
        Assert.ThrowsAny<IOException>(() => LocalMods.SetEnabled(game, [path, other], false, default));
        Assert.ThrowsAny<IOException>(() => LocalMods.Lock(game, [other], true, default));
        Assert.ThrowsAny<IOException>(() => LocalMods.MoveToTrash(game, [other], false, default));
        var stop = new CancellationToken(true);
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.ReadInfo(game, path, stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.Install(game, [other], stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.SetEnabled(game, [path], false, stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.Lock(game, [path], true, stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.MoveToTrash(game, [path], false, stop));
        Assert.False(LocalMods.IsLocked(game, path));
        Assert.True(File.Exists(other));
        Assert.Equal(path, Assert.Single(LocalMods.List(game)));
    }

    [Fact]
    public void LinksAreSkippedAndCannotRedirectRemovalOrPreferences()
    {
        if (OperatingSystem.IsWindows()) return; // Windows runner accounts may lack link creation privileges.
        string path = Jar("test.jar");
        string alias = Path.Combine(Mods, "alias.jar");
        File.CreateSymbolicLink(alias, path);
        Assert.Equal(path, Assert.Single(LocalMods.List(game)));
        Assert.ThrowsAny<IOException>(() => LocalMods.Validate(game, alias));
        Directory.CreateSymbolicLink(Path.Combine(Mods, ".pcllf-trash"), game.Root);
        Assert.ThrowsAny<IOException>(() => LocalMods.MoveToTrash(game, [path], false, default));
        Directory.CreateSymbolicLink(Path.Combine(game.Data, "PCL"), game.Root);
        Assert.ThrowsAny<IOException>(() => LocalMods.Lock(game, [path], true, default));
        Assert.False(File.Exists(Path.Combine(game.Root, "ResourceUpdateLocks.json")));
        Assert.True(File.Exists(path));
    }
}
