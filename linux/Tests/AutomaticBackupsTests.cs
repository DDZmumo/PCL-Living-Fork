// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text.Json;
using fNbt;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AutomaticBackupsTests : IDisposable
{
    private readonly DirectoryInfo sandbox = Directory.CreateTempSubdirectory("lf-auto-backups-");
    private string Storage => Path.Combine(sandbox.FullName, "automatic-worlds");
    private sealed class Log : List<string>, IProgress<string>
    {
        public void Report(string value) => Add(value);
    }
    public void Dispose() => sandbox.Delete(true);

    private Instance CreateGame()
    {
        var game = new Instance(sandbox.FullName, "Source", "1.20.1", null) { Isolated = true };
        Directory.CreateDirectory(game.Folder);
        File.WriteAllText(Path.Combine(game.Folder, "Source.json"), """
            {"id":"1.20.1","type":"release","mainClass":"net.minecraft.client.main.Main",
            "libraries":[],"assetIndex":{"id":"5"},"arguments":{"jvm":[],"game":[]},"pcllfIsolated":true}
            """);
        File.WriteAllText(Path.Combine(game.Folder, "Source.jar"), "test-client");
        return game;
    }

    private static string CreateWorld(Instance game, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(game.Data, "saves", name)).FullName;
        new NbtFile(new NbtCompound("") { new NbtCompound("Data")
        {
            new NbtString("LevelName", name), new NbtLong("RandomSeed", 42), new NbtInt("DataVersion", 3105)
        }}).SaveToFile(Path.Combine(folder, "level.dat"), NbtCompression.GZip);
        return folder;
    }

    [Fact]
    public void GlobalAndPerGameBackupPolicyAreIndependentAndOffByDefault()
    {
        var data = new WorkspaceData();
        var local = new GameSettings();
        Assert.False(data.BackupPolicy(local).Enabled);
        Assert.False(new LaunchOptions().Backups.Enabled);
        data.CaptureHistory = true;
        data.PruneHistory = true;
        Assert.Equal(new AutomaticBackupPolicy(false, 5, true, 10), data.BackupPolicy(local));
        local.CaptureHistory = false;
        local.BackupWorlds = true;
        data.WorldBackupRetention = 0;
        data.HistoryRetention = 101;
        Assert.Equal(new AutomaticBackupPolicy(true, 0, false, 0), data.BackupPolicy(local));
    }

    [Fact]
    public void ExistingProfilesKeepGlobalRetentionEvenWhenWorldBackupsAreAlreadyOverridden()
    {
        var game = CreateGame();
        var path = Path.Combine(sandbox.FullName, "workspace.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            KeepAllWorlds = true,
            WorldBackupRetention = 13,
            Games = new Dictionary<string, object> { [game.Folder] = new { BackupWorlds = true } }
        }));
        var data = WorkspaceData.Load(path);
        var local = data.For(game);
        Assert.Null(local.KeepAllWorlds);
        Assert.Equal(5, local.WorldBackupRetention);
        Assert.True(data.BackupPolicy(local).Worlds);
        Assert.Equal(0, data.BackupPolicy(local).WorldLimit);

        // Remembering the last custom count must not activate the override.
        local.WorldBackupRetention = 1;
        data.KeepAllWorlds = false;
        Assert.Equal(13, data.BackupPolicy(local).WorldLimit);
        local.KeepAllWorlds = false;
        data.Save();
        var loaded = WorkspaceData.Load(path);
        Assert.Equal(1, loaded.BackupPolicy(loaded.For(game)).WorldLimit);
        Assert.Equal(13, loaded.BackupPolicy(new GameSettings()).WorldLimit);
        loaded.For(game).KeepAllWorlds = null;
        loaded.Save();
        var inherited = WorkspaceData.Load(path);
        Assert.Equal(13, inherited.BackupPolicy(inherited.For(game)).WorldLimit);
        Assert.True(inherited.BackupPolicy(inherited.For(game)).Worlds);
    }

    [Theory]
    [InlineData(true, 1, 0)]
    [InlineData(false, 1, 1)]
    [InlineData(false, 50, 50)]
    [InlineData(false, 51, 0)]
    [InlineData(false, 0, 0)]
    [InlineData(false, -1, 0)]
    public void ExplicitWorldRetentionNeverFallsBackToMoreAggressiveGlobalPruning(bool keepAll, int count, int expected)
    {
        var data = new WorkspaceData { BackupWorlds = true, WorldBackupRetention = 2, CaptureHistory = true, PruneHistory = true };
        var local = new GameSettings { KeepAllWorlds = keepAll, WorldBackupRetention = count };
        Assert.Equal(new AutomaticBackupPolicy(true, expected, true, 10), data.BackupPolicy(local));
        data.KeepAllWorlds = true;
        local.BackupWorlds = false;
        Assert.Equal(new AutomaticBackupPolicy(false, expected, true, 10), data.BackupPolicy(local));
        Assert.Equal(0, data.BackupPolicy(new GameSettings()).WorldLimit);
    }

    [Fact]
    public async Task InstanceLimitOnlyRetiresTrackedWorldArchivesAfterASuccessfulNewBackup()
    {
        var game = CreateGame();
        var source = CreateWorld(game, "World");
        var data = new WorkspaceData { BackupWorlds = true, WorldBackupRetention = 1 };
        var local = data.For(game);
        var log = new Log();
        Task Capture() => AutomaticBackups.RunAsync(game, data.BackupPolicy(local), log, default, () => { }, Storage);
        var manual = await LibraryFiles.Backup(source, Storage, default);
        byte[] original = await File.ReadAllBytesAsync(manual);
        local.KeepAllWorlds = true;
        await Capture();
        await Capture();
        Assert.Equal(3, WorldLibrary.ArchivesIn(Storage, default).Length);
        local.KeepAllWorlds = false;
        local.WorldBackupRetention = 1;
        local.BackupWorlds = false;
        await Capture();
        Assert.Equal(3, WorldLibrary.ArchivesIn(Storage, default).Length);

        local.BackupWorlds = null;
        File.WriteAllBytes(Path.Combine(source, "level.dat"), Array.Empty<byte>());
        await Capture();
        Assert.Equal(3, WorldLibrary.ArchivesIn(Storage, default).Length);
        CreateWorld(game, "World");
        await Capture();
        Assert.Equal(2, WorldLibrary.ArchivesIn(Storage, default).Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(manual));
    }

    [Fact]
    public async Task EachWorldKeepsItsOwnLimitAndManualOrUnrecognizedZipsStayUntouched()
    {
        var game = CreateGame();
        var source = CreateWorld(game, "World");
        CreateWorld(game, "World-2");
        var log = new Log();
        var policy = new AutomaticBackupPolicy(true, 1);
        var manual = await LibraryFiles.Backup(source, Storage, default);
        var unknown = Path.Combine(Storage, "World-20260101-010203-ff123.zip");
        File.WriteAllText(unknown, "not ours");
        for (int n = 0; n < 3; n++)
        {
            File.WriteAllText(Path.Combine(source, "progress.txt"), n.ToString());
            await AutomaticBackups.RunAsync(game, policy, log, default, () => { }, Storage);
        }
        Assert.DoesNotContain(log, item => item.Contains("失败"));
        Assert.Equal(6, log.Count);
        Assert.True(File.Exists(manual));
        Assert.Equal("not ours", File.ReadAllText(unknown));
        var files = WorldLibrary.ArchivesIn(Storage, default);
        Assert.Equal(4, files.Length);
        var newest = Assert.Single(files, path => path != manual && path != unknown &&
            !Path.GetFileName(path).StartsWith("World-2-"));
        using var zip = ZipFile.OpenRead(newest);
        using var input = new StreamReader(zip.GetEntry("progress.txt")!.Open());
        Assert.Equal("2", input.ReadToEnd());
    }

    [Fact]
    public async Task ReplacedFilesAndCorruptedIndexesArePreserved()
    {
        var source = CreateWorld(CreateGame(), "World");
        await AutomaticBackups.SaveWorld(source, Storage, 1, default);
        string first = Assert.Single(WorldLibrary.ArchivesIn(Storage, default));
        File.WriteAllText(first, "manual replacement");
        await AutomaticBackups.SaveWorld(source, Storage, 1, default);
        Assert.Equal("manual replacement", File.ReadAllText(first));
        string index = Assert.Single(Directory.GetFiles(Storage, ".world-*.json"));
        File.WriteAllText(index, "unrecognized index");
        await Assert.ThrowsAsync<IOException>(() => AutomaticBackups.SaveWorld(source, Storage, 1, default));
        Assert.Equal("unrecognized index", File.ReadAllText(index));
        Assert.Equal(2, WorldLibrary.ArchivesIn(Storage, default).Length);
    }

    [Fact]
    public async Task BadWorldDoesNotBlockOtherBackupsOrTheLaunchAndCancelStillStops()
    {
        var game = CreateGame();
        var good = CreateWorld(game, "Good");
        var bad = CreateWorld(game, "Broken");
        File.WriteAllText(Path.Combine(bad, "level.dat"), "");
        var log = new Log();
        var policy = new AutomaticBackupPolicy(true, 1);
        await AutomaticBackups.RunAsync(game, policy, log, default, () => { }, Storage);
        Assert.Contains(log, item => item.Contains("继续启动"));
        Assert.Single(WorldLibrary.ArchivesIn(Storage, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AutomaticBackups.RunAsync(game, policy, log, new CancellationToken(true), () => { }, Storage));
        await Assert.ThrowsAsync<IOException>(() =>
            AutomaticBackups.SaveWorld(good, Path.Combine(good, "nested"), 5, default));
        Assert.False(Directory.Exists(Path.Combine(good, "nested")));
    }

    [Fact]
    public void SharedHistoryProtectsManualRestorePointsWhenPruningAutomaticOnes()
    {
        var game = CreateGame();
        var service = new CloneService(Path.Combine(sandbox.FullName, "profile"));
        string manual = service.Capture(game, default);
        for (int n = 0; n < 4; n++)
        {
            File.WriteAllText(Path.Combine(game.Data, "options.txt"), "gamma:" + n);
            service.CaptureBeforeLaunch(game, 2, default);
        }
        var points = service.Points(game);
        Assert.Contains(points, point => point.Id == manual);
        Assert.Equal(2, points.Count(point => point.Label == "游戏启动前"));
        Assert.Equal(3, points.Length);
    }
}
