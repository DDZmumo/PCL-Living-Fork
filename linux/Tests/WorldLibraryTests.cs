// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using Xunit;

public sealed class WorldLibraryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lf-saves-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void BindsBackupsToExactSaveAndKeepsOrphansVisible()
    {
        string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
        string backups = Directory.CreateDirectory(Path.Combine(root, "backups")).FullName;
        foreach (string name in new[] { "World", "World-2", "Incomplete" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(saves, name)).FullName;
            if (name != "Incomplete") File.WriteAllText(Path.Combine(folder, "level.dat"), "not an NBT file");
        }
        foreach (string name in new[] { "World", "World-2", "Other" })
            File.WriteAllText(Path.Combine(backups, name + "-20261018-093112-abcd1.zip"), "");
        var model = WorldLibrary.Scan(saves, backups, default);
        Assert.Equal(2, model.Worlds.Length);
        Assert.Equal(3, model.Archives.Length);
        foreach (var world in model.Worlds)
            Assert.Equal(Path.GetFileName(world.Folder) + "-20261018-093112-abcd1.zip",
                Path.GetFileName(Assert.Single(world.Archives)));
    }

    [Fact]
    public void ScanningNeverCreatesAMissingRootAndHonorsCancellation()
    {
        string path = Path.Combine(root, "absent");
        Assert.Empty(WorldLibrary.Scan(path, path, default).Worlds);
        Assert.False(Directory.Exists(path));
        Assert.Throws<OperationCanceledException>(() => WorldLibrary.Scan(path, path, new CancellationToken(true)));
    }
}
