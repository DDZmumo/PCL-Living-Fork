// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Collections.Immutable;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.MMCC.Core;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ManagedInstanceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-managed-view-").FullName;
    private readonly Guid id = Guid.NewGuid();
    private Instance Game => new(root, "sample", "1.21.1", "受管实例") { ManagedId = id };
    private string Pcl => Path.Combine(Game.Folder, "PCL");
    private string Projection => Path.Combine(Game.Folder, "sample.json");
    public void Dispose() => Directory.Delete(root, true);

    // A structurally published legacy definition has a projection and manifest, but no
    // retained baseline. It can be inspected without inventing an effective source graph.
    private void Publish(long generation = 1)
    {
        Directory.CreateDirectory(Pcl);
        Directory.CreateDirectory(Path.Combine(Game.Folder, ".minecraft"));
        Directory.CreateDirectory(Path.Combine(Game.Folder, "minecraft"));
        var hint = new { schemaVersion = 1, managementKind = "Mmc", instanceId = id, generation };
        var projection = JsonSerializer.SerializeToUtf8Bytes(new { mainClass = "sample.Main", pcllfManagement = hint });
        File.WriteAllBytes(Projection, projection);
        File.WriteAllText(Path.Combine(Pcl, "config.json"), JsonSerializer.Serialize(new
        {
            MinecraftInstallManifest = new
            {
                SchemaVersion = 1, pcllfManagement = hint,
                Components = new { MinecraftVersion = "1.21.1", ModLoaderVersions = new { Fabric = "0.16.9" } },
                ManagedFiles = Array.Empty<string>()
            }
        }));
        static string Digest(char digit) => new(digit, 64);
        string bundle = Digest('b');
        var definition = new MmcInstanceDefinition(1, "Mmc", "prism-v1", id, generation,
            new(Digest('a'), "Example.zip"), new("fixture/", bundle, Digest('c'),
                [new("mmc-pack.json", Digest('d'), $"PCL/MmcSource/{bundle}/mmc-pack.json", MmcSourceRecordKind.Manifest)]),
            new(".minecraft"), [], [], [],
            new(Digest('1'), Convert.ToHexStringLower(SHA256.HashData(projection)), generation, Digest('3'), Digest('0')));
        definition = definition with { InstalledProjection = definition.InstalledProjection! with
            { BoundFingerprint = MmcDefinitionCodec.ComputeBoundFingerprint(definition) } };
        File.WriteAllText(Path.Combine(Pcl, "InstanceDefinition.json"), MmcDefinitionCodec.Serialize(definition));
    }

    private string[] Inventory() => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => Directory.Exists(path) ? path :
            path + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();

    [Fact]
    public async Task DesktopAdmissionRechecksThePublicationAndNeverAdoptsAHeadlessWorkspace()
    {
        Publish();
        var details = ManagedInstances.Read(Game, default).Details!;
        var selection = new DesktopManagedSelection(root, Game.Id, id, details.Generation, details.PrimarySha256, details.GameLeaf);
        var session = new LauncherSession();
        var before = Inventory();
        foreach (var stale in new[]
        {
            selection with { Id = Guid.NewGuid() }, selection with { Generation = details.Generation + 1 },
            selection with { PrimarySha256 = new string('0', 64) }, selection with { GameRootLeaf = "minecraft" }
        })
            await Assert.ThrowsAsync<IOException>(() => InstalledGameService.InspectDesktopManagedAsync(session, stale, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => InstalledGameService.InspectDesktopManagedAsync(
            session, selection with { Instance = "../sample" }, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InstalledGameService.InspectDesktopManagedAsync(
            session, selection, new(true)));
        Assert.False((Game with { Problem = null, ManagedSelection = selection }).HasDataDirectory);
        Assert.Equal(before, Inventory());
        Assert.False(File.Exists(Path.Combine(root, ".pcllf-headless")));
    }

    [Fact]
    public async Task OverviewUsesPublishedLayoutAndOpeningHistoryNeverCreatesFiles()
    {
        Publish();
        var before = Inventory();
        var view = ManagedInstances.Read(Game, default);
        Assert.Equal(ManagedStatus.Consistent, view.Status);
        var details = Assert.IsType<ManagedDetails>(view.Details);
        Assert.Equal("1.21.1", details.Minecraft);
        Assert.Contains("Fabric 0.16.9", details.Loaders);
        Assert.True(details.HasInactiveTree);
        Assert.Equal(Path.Combine(Game.Folder, ".minecraft"),
            ManagedInstances.ExistingDirectory(view, MmcPathRole.Game, default));
        Assert.Empty(await ManagedInstances.HistoryAsync(view, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ManagedInstances.ComponentsAsync(view, default));
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public async Task AReplacedInstanceCannotInheritTheOriginalPage()
    {
        Publish();
        var original = ManagedInstances.Read(Game, default);
        foreach (var other in new[] { Game with { ManagedId = Guid.NewGuid() }, Game with { ManagedId = null } })
        {
            var changed = ManagedInstances.Read(other, default);
            Assert.Equal(ManagedStatus.Replaced, changed.Status);
            Assert.Null(changed.Details);
        }
        Publish(2);
        Assert.Throws<IOException>(() => ManagedInstances.ExistingDirectory(original, MmcPathRole.Instance, default));
        await Assert.ThrowsAsync<IOException>(() => ManagedInstances.HistoryAsync(original, default));
        await Assert.ThrowsAsync<IOException>(() => ManagedInstances.ComponentsAsync(original, default));
    }

    [Fact]
    public void DamagedProjectionAndPendingTransactionStayReadOnly()
    {
        Publish();
        File.AppendAllText(Projection, " ");
        Assert.Equal(ManagedStatus.ChangedProjection, ManagedInstances.Read(Game, default).Status);
        File.Delete(Projection);
        Assert.Equal(ManagedStatus.MissingProjection, ManagedInstances.Read(Game, default).Status);
        File.WriteAllText(Path.Combine(Pcl, "MmcImportPending.json"), "{}");
        var before = Inventory();
        var pending = ManagedInstances.Read(Game, default);
        Assert.Equal(ManagedStatus.Pending, pending.Status);
        Assert.Null(pending.Details);
        Assert.Throws<IOException>(() => ManagedInstances.ExistingDirectory(pending, MmcPathRole.Instance, default));
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public void ComponentRowsSeparateTheOriginalDeclarationFromTheEffectivePatch()
    {
        var fields = ImmutableDictionary<string, JsonElement>.Empty;
        var original = new MmcComponent("sample", "1.0", "cached", false, false, false, true, "1.0", null, fields);
        var patch = new MmcPatch("user", new string('c', 64), "sample", "1.1",
            [new("dependency", "2", null)], [new("other", null, null)], fields);
        var effective = new MmcResolvedComponent("sample", "1.1", true, false, MmcComponentSourceKind.UserPatch, patch, original);
        var row = Assert.Single(ManagedInstances.ComponentRows([effective], [new("sample", Version: "1.1")], default));
        Assert.Equal("1.0", row.AuthorVersion);
        Assert.Equal("1.1", row.Version);
        Assert.True(row.Overridden);
        Assert.Equal("个人补丁", row.Source);
        Assert.Equal("dependency 2", row.Requires);
        Assert.Equal("other", row.Conflicts);
    }

    [Fact]
    public void ForeignHistoryIsRejectedEvenWhenTheFolderNameMatches()
    {
        Publish();
        var details = Assert.IsType<ManagedDetails>(ManagedInstances.Read(Game, default).Details);
        var point = new MmcInstanceHistoryPoint(Guid.NewGuid(), new string('a', 64), id, 1, details.PrimarySha256,
            3, "创建副本前", DateTime.UtcNow, details.GameLeaf, 4, 200);
        Assert.Equal(point.PointId, Assert.Single(ManagedInstances.HistoryRows(details, [point])).Id);
        Assert.Throws<IOException>(() => ManagedInstances.HistoryRows(details, [point with { InstanceId = Guid.NewGuid() }]));
        Assert.Throws<IOException>(() => ManagedInstances.HistoryRows(details, [point with { GameRootLeaf = "minecraft" }]));
    }

    [Fact]
    public void DoesNotAssumeOwnershipFromLooseMetadataOrAnUnreadableRecord()
    {
        Directory.CreateDirectory(Pcl);
        File.WriteAllText(Path.Combine(Game.Folder, "mmc-pack.json"), "{}");
        var unowned = Game with { ManagedId = null };
        Assert.Equal(ManagedStatus.Unavailable, ManagedInstances.Read(unowned, default).Status);
        File.WriteAllText(Path.Combine(Pcl, "InstanceDefinition.json"), """{"schemaVersion":42,"managementKind":"Mmc","formatProfile":"prism-v1"}""");
        Assert.Equal(ManagedStatus.Unsupported, ManagedInstances.Read(unowned, default).Status);
        File.WriteAllText(Path.Combine(Pcl, "InstanceDefinition.json"), "{");
        Assert.Equal(ManagedStatus.NeedsRepair, ManagedInstances.Read(unowned, default).Status);
        Assert.Throws<OperationCanceledException>(() => ManagedInstances.Read(unowned, new CancellationToken(true)));
        Assert.Throws<IOException>(() => ManagedInstances.Read(unowned with { Id = "../other" }, default));
        Assert.Throws<IOException>(() => ManagedInstances.Read(unowned with { Problem = null }, default));
    }
}
