// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class InstanceMaintenanceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("lf-maintain-");
    private readonly Instance game;
    private string Setup => Path.Combine(game.Folder, "PCL", "Setup.ini");
    private string Profile => Path.Combine(game.Folder, game.Id + ".json");

    public InstanceMaintenanceTests()
    {
        game = new(root.FullName, "old", "1.20.1", null);
        Directory.CreateDirectory(game.Folder);
        File.WriteAllText(Profile, """
            { "id":"1.20.1","type":"release","pcllfIsolated":false,"libraries":[],
              "mainClass":"net.minecraft.client.main.Main","arguments":{"jvm":[],"game":[]} }
            """);
        File.WriteAllText(Path.Combine(game.Folder, "old.jar"), "client");
    }

    public void Dispose() => root.Delete(true);

    private static void Write(string path, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
    }

    [Fact]
    public void RenameRetainsTheMinecraftIdAndCanBeRescanned()
    {
        var profile = File.ReadAllBytes(Profile);
        Write(Setup, "CustomInfo:测试\nLogo:" + Path.Combine(game.Folder, "PCL", "Logo.png"));
        Directory.CreateDirectory(Path.Combine(game.Folder, "old-natives"));
        var next = InstanceMaintenance.Rename(game, "新的名字", default);
        Assert.Equal(Path.Combine(game.Root, "versions", "新的名字"), next);
        Assert.False(Directory.Exists(game.Folder));
        Assert.Equal(profile, File.ReadAllBytes(Path.Combine(next, "新的名字.json")));
        Assert.Equal("client", File.ReadAllText(Path.Combine(next, "新的名字.jar")));
        Assert.True(Directory.Exists(Path.Combine(next, "新的名字-natives")));
        Assert.Contains(Path.Combine(next, "PCL", "Logo.png"), File.ReadAllText(Path.Combine(next, "PCL", "Setup.ini")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(next, ".pcl*"));
        var item = Assert.Single(new InstanceService().Scan(game.Root, default));
        Assert.Equal("新的名字", item.Id);
        Assert.Equal("1.20.1", item.Version);
        Assert.Null(item.Problem);
    }

    [Theory]
    [InlineData("new.json")]
    [InlineData("new.jar")]
    [InlineData("new-natives")]
    public void FileCollisionRollsBackWithoutOverwriting(string collision)
    {
        var original = File.ReadAllBytes(Profile);
        var sentinel = Path.Combine(game.Folder, collision);
        Write(sentinel, "keep");
        Assert.Throws<IOException>(() => InstanceMaintenance.Rename(game, "new", default));
        Assert.Equal("keep", File.ReadAllText(sentinel));
        Assert.Equal(original, File.ReadAllBytes(Profile));
        Assert.Equal("client", File.ReadAllText(Path.Combine(game.Folder, "old.jar")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(game.Folder, ".pcl*"));
        Assert.Single(Directory.EnumerateDirectories(Path.GetDirectoryName(game.Folder)!));
    }

    [Fact]
    public void RenameNeverReplacesAnotherInstanceAndSupportsCaseChanges()
    {
        string other = Path.Combine(game.Root, "versions", "taken", "keep.txt");
        Write(other, "unrelated");
        Assert.Throws<IOException>(() => InstanceMaintenance.Rename(game, "taken", default));
        Assert.Throws<IOException>(() => InstanceMaintenance.Rename(game, "../escape", default));
        Assert.Equal("unrelated", File.ReadAllText(other));
        string changed = InstanceMaintenance.Rename(game, "OLD", default);
        Assert.Equal("OLD", Path.GetFileName(changed));
        Assert.Contains("OLD.json", Directory.EnumerateFiles(changed).Select(Path.GetFileName));
        Assert.Contains("OLD.jar", Directory.EnumerateFiles(changed).Select(Path.GetFileName));
    }

    [Fact]
    public void AnUnconfirmedJournalBlocksOnlyTheAffectedFolders()
    {
        var path = Path.Combine(game.Root, "LastGameRun.json");
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var journal = new JObject
        {
            ["InstanceFolder"] = game.Folder, ["GameFolder"] = game.Root,
            ["ProcessId"] = process.Id, ["ProcessStartUtc"] = process.StartTime.ToUniversalTime(),
            ["Outcome"] = "Running"
        };
        Write(path, journal.ToString());
        Assert.Throws<IOException>(() => InstanceMaintenance.CheckJournal(path, [game.Folder]));
        Assert.Throws<IOException>(() => InstanceMaintenance.CheckJournal(path, [game.Root]));
        InstanceMaintenance.CheckJournal(path, [Path.Combine(game.Root, "versions", "unrelated")]);
        journal.Remove("ProcessStartUtc");
        Write(path, journal.ToString());
        Assert.Throws<IOException>(() => InstanceMaintenance.CheckJournal(path, [game.Root]));
        journal["EndedAt"] = DateTime.UtcNow;
        Write(path, journal.ToString());
        InstanceMaintenance.CheckJournal(path, [game.Root]);
    }

    [Fact]
    public void RecheckUnderAdmissionRejectsChangesAndCancellation()
    {
        Write(Setup, "CustomInfo:original");
        Assert.Throws<IOException>(() => OrdinaryInstanceMaintenance.SetIsolation(game.Folder, true,
            () => Write(Setup, "CustomInfo:external"), default));
        Assert.Equal("CustomInfo:external", File.ReadAllText(Setup));
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            OrdinaryInstanceMaintenance.RenamePreservingMinecraftId(game.Folder, "new", stop.Cancel, stop.Token));
        Assert.True(File.Exists(Profile));
        Assert.False(File.Exists(Path.Combine(game.Folder, ".pclignore")));
    }

    [Fact]
    public void IsolationChangesBothKeysButNeverMovesWorldsOrRewritesTheManifest()
    {
        var shared = Path.Combine(game.Root, "saves", "Shared", "level.dat");
        var local = Path.Combine(game.Folder, "saves", "Local", "level.dat");
        Write(shared, "shared");
        Write(local, "isolated");
        var original = File.ReadAllBytes(Profile);
        Write(Setup, "CustomInfo:保留:值\r\nVersionArgumentIndieV2:False\r\nVersionArgumentIndie:2\r\nVersionArgumentIndieV2:False");
        InstanceMaintenance.SetIsolation(game, true, default);
        var lines = File.ReadAllLines(Setup);
        Assert.Contains("CustomInfo:保留:值", lines);
        Assert.Contains("VersionArgumentIndie:1", lines);
        Assert.Equal("VersionArgumentIndieV2:True", Assert.Single(lines, line => line.StartsWith("VersionArgumentIndieV2:")));
        var refreshed = Assert.Single(new InstanceService().Scan(game.Root, default));
        Assert.Equal(game.Folder, refreshed.Data);
        Assert.Throws<IOException>(() => InstanceMaintenance.SetIsolation(game, false, default));
        InstanceMaintenance.SetIsolation(refreshed, false, default);
        Assert.Contains("VersionArgumentIndieV2:False", File.ReadAllLines(Setup));
        Assert.Contains("VersionArgumentIndie:2", File.ReadAllLines(Setup));
        Assert.Equal(game.Root, Assert.Single(new InstanceService().Scan(game.Root, default)).Data);
        Assert.Equal(original, File.ReadAllBytes(Profile));
        Assert.Equal("shared", File.ReadAllText(shared));
        Assert.Equal("isolated", File.ReadAllText(local));
        Assert.Single(Directory.EnumerateDirectories(Path.Combine(game.Root, "saves")));
        Assert.Single(Directory.EnumerateDirectories(Path.Combine(game.Folder, "saves")));
    }

    [Fact]
    public void NewSettingsFileIsExplicitAndPrecancelledOperationsWriteNothing()
    {
        Assert.ThrowsAny<OperationCanceledException>(() => InstanceMaintenance.SetIsolation(game, true, new(true)));
        Assert.ThrowsAny<OperationCanceledException>(() => InstanceMaintenance.Rename(game, "new", new(true)));
        Assert.False(File.Exists(Setup));
        Assert.True(File.Exists(Profile));
        InstanceMaintenance.SetIsolation(game, true, default);
        Assert.True(InstanceCatalogService.ResolveInstanceIsolation(game.Folder, false));
    }

    [Theory]
    [InlineData("managed")]
    [InlineData("install")]
    [InlineData("pack")]
    [InlineData("clone")]
    [InlineData("source")]
    [InlineData("invalid")]
    [InlineData("world")]
    [InlineData("log")]
    [InlineData("recovery")]
    public void OccupationPendingWorkAndCloneRelationshipsRefuseBothOperations(string situation)
    {
        var instance = game;
        FileStream? held = null;
        switch (situation)
        {
            case "managed": instance = game with { ManagedId = Guid.NewGuid() }; break;
            case "install": Write(Path.Combine(game.Folder, ".pclignore"), "pending"); break;
            case "pack": Write(Path.Combine(game.Folder, "PCL", "PackUpdateBackups", "test", "transaction.json"),
                """{"complete":false}"""); break;
            case "clone": Write(Path.Combine(game.Folder, "PCL", "CloneOrigin.json"), "{}"); break;
            case "source":
            case "invalid":
                var origin = Path.Combine(game.Root, "versions", "copy", "PCL", "CloneOrigin.json");
                Write(origin, situation == "invalid" ? "{" : new JObject {
                    ["schema"] = 1, ["sourceVersionFolder"] = game.Folder,
                    ["sourceGameRoot"] = game.Root, ["cloneName"] = "copy"
                }.ToString());
                break;
            case "recovery":
                var backups = new WorldBackupEngine<Instance>(new() {
                    CaseSensitivePaths = !OperatingSystem.IsWindows(), RemoveExtendedPrefix = p => p,
                    ProfileAddress = name => Path.Combine(game.Root, "backup-store", name)
                });
                Write(Path.Combine(backups.Store(game.Root), "transactions", "pending.json"), "{}");
                break;
            default:
                var path = situation == "world" ? Path.Combine(game.Root, "saves", "One", "session.lock") :
                    Path.Combine(game.Root, "logs", "latest.log");
                Write(path, "used");
                held = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                break;
        }
        using (held)
        {
            Assert.ThrowsAny<IOException>(() => InstanceMaintenance.SetIsolation(instance, true, default));
            Assert.ThrowsAny<IOException>(() => InstanceMaintenance.Rename(instance, "new", default));
            Assert.False(File.Exists(Setup));
            Assert.True(File.Exists(Profile));
        }
    }
}
