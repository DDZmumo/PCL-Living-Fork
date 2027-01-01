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
    public void OrderingByOldestUsesTheCapturedTimesWithoutRereadingTheDirectory()
    {
        var a = Jar("a.jar");
        var b = Jar("b.jar.disabled");
        var paths = LocalMods.List(game, out var times);
        var first = times[a];
        File.Move(a, a + ".moved");
        Assert.Equal(first, times[a]);
        Assert.Equal(2, times.Count);
        Assert.Contains(b, paths);
        var oldest = LocalResourceSort.ByTime(paths, false, f => times[f], f => Path.GetFileName(f), f => f);
        Assert.Equal(paths.OrderBy(f => !times[f].HasValue).ThenBy(f => times[f]).ThenBy(f => f, StringComparer.Ordinal), oldest);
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
    public async Task LockFollowsStatusChangesAndBlocksRemovalUntilUnlocked()
    {
        var desktop = new TestResourceTrash(game.Root);
        string[] paths = [Jar("first.jar"), Jar("second.jar")];
        LocalMods.Lock(game, paths, true, default);
        Assert.All(paths, path => Assert.True(ResourceUpdateLocks.IsLocked(path)));
        LocalMods.SetEnabled(game, paths, false, default);
        string[] disabled = paths.Select(path => path + ".disabled").ToArray();
        Assert.All(disabled, path => Assert.True(LocalMods.IsLocked(game, path)));
        await Assert.ThrowsAnyAsync<IOException>(() => LocalMods.DeleteAsync(game, disabled, default, desktop.Move));
        Assert.Empty(desktop.Moves);
        LocalMods.SetEnabled(game, disabled, true, default);
        LocalMods.Lock(game, paths, false, default);
        await LocalMods.DeleteAsync(game, paths, default, desktop.Move);
        Assert.Empty(LocalMods.List(game));
        Assert.Equal(2, desktop.Moves.Count);
        Assert.False(Directory.Exists(Path.Combine(Mods, ".pcllf-trash")));
        desktop.Restore();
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
    public async Task RejectsForeignFilesAndHonorsCancellation()
    {
        var desktop = new TestResourceTrash(game.Root);
        string path = Jar("test.jar");
        string other = Path.Combine(game.Root, "other.jar");
        File.Copy(path, other);
        Assert.ThrowsAny<IOException>(() => LocalMods.Validate(game, other));
        Assert.ThrowsAny<IOException>(() => LocalMods.SetEnabled(game, [path, other], false, default));
        Assert.ThrowsAny<IOException>(() => LocalMods.Lock(game, [other], true, default));
        await Assert.ThrowsAnyAsync<IOException>(() => LocalMods.DeleteAsync(game, [path, other], default, desktop.Move));
        var stop = new CancellationToken(true);
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.ReadInfo(game, path, stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.Install(game, [other], stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.SetEnabled(game, [path], false, stop));
        Assert.ThrowsAny<OperationCanceledException>(() => LocalMods.Lock(game, [path], true, stop));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalMods.DeleteAsync(game, [path], stop, desktop.Move));
        Assert.Empty(desktop.Moves);
        Assert.False(LocalMods.IsLocked(game, path));
        Assert.True(File.Exists(other));
        Assert.Equal(path, Assert.Single(LocalMods.List(game)));
    }

    [Fact]
    public async Task RemainingModsAreRecheckedAfterTheDesktopPrompt()
    {
        string first = Jar("first.jar"), second = Jar("second.jar");
        var desktop = new TestResourceTrash(game.Root);
        int calls = 0;
        await Assert.ThrowsAnyAsync<IOException>(() => LocalMods.DeleteAsync(game, [first, second], default, async (path, ct) =>
        {
            calls++;
            await desktop.Move(path, ct);
            File.WriteAllText(second, "replacement");
        }));
        Assert.Equal(1, calls);
        Assert.Equal(first, Assert.Single(desktop.Moves).Original);
        Assert.Equal("replacement", File.ReadAllText(second));
    }

    [Fact]
    public async Task FailedDesktopRemovalKeepsUnprocessedMods()
    {
        string first = Jar("first.jar"), second = Jar("second.jar"), third = Jar("third.jar");
        var desktop = new TestResourceTrash(game.Root);
        var problem = await Assert.ThrowsAsync<IOException>(() => LocalMods.DeleteAsync(game, [first, second, third], default,
            (path, ct) => path == second ? throw new IOException("unavailable") : desktop.Move(path, ct)));
        Assert.Contains("前 1 项", problem.Message);
        Assert.Contains("second.jar", problem.Message);
        Assert.True(File.Exists(second));
        Assert.True(File.Exists(third));
        Assert.Equal(first, Assert.Single(desktop.Moves).Original);
        Assert.False(Directory.Exists(Path.Combine(Mods, ".pcllf-trash")));
    }

    [Fact]
    public async Task LinksAreSkippedAndCannotRedirectRemovalOrPreferences()
    {
        if (OperatingSystem.IsWindows()) return; // Windows runner accounts may lack link creation privileges.
        string path = Jar("test.jar");
        string alias = Path.Combine(Mods, "alias.jar");
        File.CreateSymbolicLink(alias, path);
        Assert.Equal(path, Assert.Single(LocalMods.List(game)));
        Assert.ThrowsAny<IOException>(() => LocalMods.Validate(game, alias));
        var desktop = new TestResourceTrash(game.Root);
        var legacy = Directory.CreateSymbolicLink(Path.Combine(Mods, ".pcllf-trash"), game.Root);
        await Assert.ThrowsAnyAsync<IOException>(() => LocalMods.DeleteAsync(game, [alias], default, desktop.Move));
        Assert.Empty(desktop.Moves);
        Assert.Equal(game.Root, legacy.LinkTarget);
        Directory.CreateSymbolicLink(Path.Combine(game.Data, "PCL"), game.Root);
        Assert.ThrowsAny<IOException>(() => LocalMods.Lock(game, [path], true, default));
        Assert.False(File.Exists(Path.Combine(game.Root, "ResourceUpdateLocks.json")));
        Assert.True(File.Exists(path));
    }
}
