// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ComponentFileTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("组件另存 ");
    private static readonly ComponentFile Forge = new("1.20.1", "Forge", "47.2.0");
    public void Dispose() => root.Delete(true);

    [Fact]
    public void FileNamesAndChangeLogsCannotEscapeTheSelectedOrigin()
    {
        Assert.Equal("forge-1.20.1-47.2.0-installer.jar", Forge.FileName);
        Assert.Equal("https://maven.minecraftforge.net/net/minecraftforge/forge/1.20.1-47.2.0/forge-1.20.1-47.2.0-changelog.txt",
            Forge.ChangeLog);
        Assert.StartsWith("https://maven.neoforged.net/releases/net/neoforged/neoforge/21.1.66/",
            new ComponentFile("1.21.1", "NeoForge", "21.1.66").ChangeLog);
        Assert.Throws<InvalidDataException>(() => (Forge with { Version = "47.2.0/../../x" }).ChangeLog);
        Assert.Throws<IOException>(() => new ComponentFile("1.20.1", "OptiFine", "../x.jar").FileName);
    }

    private Task Save(string game = "1.20.1", CancellationTokenSource? cancel = null, bool occupied = false)
    {
        var target = Path.Combine(root.FullName, "保留.jar");
        return Downloads.SaveComponentCore(Forge, target, new Progress<Transfer>(), cancel?.Token ?? default,
            (_, file, _, token) =>
            {
                using var jar = ZipFile.Open(file, ZipArchiveMode.Create);
                void Write(string name, string text)
                {
                    using var writer = new StreamWriter(jar.CreateEntry(name).Open());
                    writer.Write(text);
                }
                Write("install_profile.json", "{\"minecraft\":\"" + game + "\",\"version\":\"forge\"}");
                Write("version.json", "{\"inheritsFrom\":\"1.20.1\",\"id\":\"forge\"}");
                if (occupied) File.WriteAllText(target, "private");
                cancel?.Cancel();
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task ValidatedFileIsPublishedOnceWithoutCreatingAnInstance()
    {
        await Save();
        var file = Assert.Single(root.GetFileSystemInfos());
        Assert.Equal("保留.jar", file.Name);
        await Assert.ThrowsAsync<IOException>(() => Save());
        using var jar = ZipFile.OpenRead(file.FullName);
        Assert.Equal(2, jar.Entries.Count);
    }

    [Fact]
    public async Task WrongGameCancellationAndLateCollisionPreserveUserData()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Save("1.21"));
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(cancel: cancel));
        Assert.Empty(root.GetFileSystemInfos());
        await Assert.ThrowsAnyAsync<IOException>(() => Save(occupied: true));
        Assert.Equal("private", File.ReadAllText(Assert.Single(root.GetFileSystemInfos()).FullName));
    }
}
