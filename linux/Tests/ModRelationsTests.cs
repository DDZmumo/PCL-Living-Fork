// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ModRelationsTests : IDisposable
{
    private readonly Instance game = new(Directory.CreateTempSubdirectory("pcllf-mod-stars-").FullName,
        "test", "1.20.1", null) { Fabric = "0.16.10", Isolated = true };
    public void Dispose() => Directory.Delete(game.Root, true);

    private static byte[] Jar(string id, JObject? needs = null, byte[]? nested = null)
    {
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, true))
        {
            var data = new JObject { ["schemaVersion"] = 1, ["name"] = id, ["id"] = id, ["version"] = "2.0.0" };
            if (needs != null) data["depends"] = needs;
            if (nested != null)
            {
                const string entry = "META-INF/jars/inside.jar";
                data["jars"] = new JArray(new JObject { ["file"] = entry });
                using var child = zip.CreateEntry(entry).Open();
                child.Write(nested);
            }
            using var meta = zip.CreateEntry("fabric.mod.json").Open();
            meta.Write(Encoding.UTF8.GetBytes(data.ToString()));
        }
        return result.ToArray();
    }

    private string Save(string name, byte[] jar)
    {
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(game.Data, "mods")).FullName, name);
        File.WriteAllBytes(path, jar);
        return path;
    }

    [Fact]
    public void IncrementalScanPreservesBreaksAndOptionalDeclarationsAcrossUnrelatedChanges()
    {
        var path = Save("bridge.jar", Jar("bridge"));
        using (var jar = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            jar.GetEntry("fabric.mod.json")!.Delete();
            using var writer = new StreamWriter(jar.CreateEntry("fabric.mod.json").Open());
            writer.Write("""{"schemaVersion":1,"id":"bridge","version":"1.0","breaks":{"unrelated":"*"},"suggests":{"extra":"*"}}""");
        }
        var folder = Path.GetDirectoryName(path)!;
        void Verify(bool conflict)
        {
            var review = DependencyReview.Inspect(folder, "fabric", game.Fabric, game.Version, "17");
            Assert.Equal(conflict, review.NeedsDecision);
            Assert.DoesNotContain(review.Issues, i => i.Kind == "MissingRequired");
            if (conflict) Assert.Contains(review.Issues, i => i.Kind == "Incompatible" && i.Requirement == "unrelated");
            var graph = ModRelations.ForLocal(game, path, default);
            Assert.DoesNotContain(graph.Required, r => r.DependencyId is "unrelated" or "extra");
            Assert.Equal(conflict, graph.Issues.Any(i => i.Warning));
        }
        Verify(false);
        Verify(false);
        Save("other.jar", Jar("other"));
        Verify(false);
        string conflict = Save("unrelated.jar", Jar("unrelated"));
        Verify(true);
        Verify(true);
        File.Move(conflict, conflict + ".disabled");
        Verify(false);
        File.Move(conflict + ".disabled", conflict);
        Verify(true);
    }

    [Fact]
    public void LocalGraphUsesTheResolvedArchiveAndSupportsReverseLookupWithoutChangingFiles()
    {
        var original = Jar("bundle", new JObject { ["embedded_lib"] = ">=2" }, Jar("embedded_lib"));
        string bundle = Save("bundle.jar", original);
        string addon = Save("addon.jar", Jar("addon", new JObject { ["embedded_lib"] = ">=1.5" }));
        Save("unrelated.jar", Jar("unrelated"));
        var data = ModRelations.ForLocal(game, bundle, default);
        Assert.True(data.Local);
        Assert.Contains(data.Contents, row => row.DependencyId == "embedded_lib" && row.Detail.Contains("inside.jar"));
        Assert.Contains(data.Dependents, row => row.Name.Contains("addon") && row.Detail.Contains(">=1.5"));
        Assert.Contains(data.Required, row => row.DependencyId == "embedded_lib" && !row.Warning);
        var group = Assert.Single(data.Candidates(default), g => g.Id == "embedded_lib");
        Assert.True(Assert.Single(group.Candidates).IsNested);
        Assert.Contains(group.VersionRules, rule => rule.OwnerId == "addon" && rule.Range.Contains("1.5"));
        var selection = data.Stars.Select(data.Stars.Origin, 15);
        Assert.Equal(2, selection.Total);
        var link = Assert.Single(selection.Links);
        Assert.Equal(data.Stars.Origin, link.Provider);
        Assert.Equal(addon, selection.Nodes.Single(n => n.Key == link.Owner).Archive);
        Assert.False(link.Uncertain);
        Assert.Contains("embedded_lib", data.Details(default));
        Assert.NotEqual(ModReplacementStatus.Available, data.Preview("embedded_lib", default).Status);
        Assert.Equal(original, File.ReadAllBytes(bundle));
        Assert.Equal(3, Directory.EnumerateFiles(Path.GetDirectoryName(bundle)!).Count());
    }

    [Fact]
    public void MissingRequirementIsUncertainAndDisabledFileIsOnlyACandidate()
    {
        string owner = Save("owner.jar", Jar("owner", new JObject { ["absent_lib"] = ">=3" }));
        Save("inactive.jar.disabled", Jar("absent_lib"));
        var result = ModRelations.ForLocal(game, owner, default);
        Assert.Contains(result.Required, row => row.Warning && row.Name.Contains(">=3"));
        Assert.Contains(result.Issues, row => row.Warning);
        var map = result.Stars.Select(result.Stars.Origin, 15);
        Assert.True(Assert.Single(map.Links).Uncertain);
        Assert.Contains(map.Nodes, n => n.Name == "absent_lib" && n.Archive == null);
        var group = Assert.Single(result.Candidates(default), g => g.Id == "absent_lib");
        Assert.False(Assert.Single(group.Candidates).Enabled);
    }

    [Fact]
    public void EffectiveOverridesDoNotReintroduceRemovedRequirements()
    {
        string owner = Save("owner.jar", Jar("owner", new JObject { ["removed_lib"] = "*" }));
        string mods = Path.GetDirectoryName(owner)!;
        DependencyReport Review() => DependencyReview.Inspect(mods, "fabric", game.Fabric, game.Version, "17");
        Assert.Null(DependencyReview.ReadFabricOverrides(mods));
        Assert.True(Review().NeedsDecision);
        string config = FabricDependencyOverrideFile.PathIn(game.Data);
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, """{"version":1,"overrides":{"owner":{"depends":{}}}}""");
        Assert.False(Review().NeedsDecision);
        var data = ModRelations.ForLocal(game, owner, default);
        Assert.Empty(data.Required);
        Assert.Empty(data.Stars.Select(data.Stars.Origin, 15).Links);
        File.WriteAllText(config, """{"version":1,"overrides":{"owner":{"depends":{"new_lib":"*"}}}}""");
        Assert.Contains(Review().Issues, issue => issue.Error && issue.Requirement == "new_lib");
        Assert.Contains(ModRelations.ForLocal(game, owner, default).Required, row => row.DependencyId == "new_lib");
    }

    [Fact]
    public void SharedInspectionRejectsOversizeAndMalformedOverridesAndObservesCancellation()
    {
        string owner = Save("owner.jar", Jar("owner", new JObject { ["must_keep"] = "*" }));
        string mods = Path.GetDirectoryName(owner)!;
        string config = FabricDependencyOverrideFile.PathIn(game.Data);
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        const string remove = """{"version":1,"overrides":{"owner":{"depends":{}}}}""";
        File.WriteAllText(config, remove.PadRight(256 * 1024 + 1));
        Assert.Equal("", DependencyReview.ReadFabricOverrides(mods));
        Assert.True(DependencyReview.Inspect(mods, "fabricloader", game.Fabric, game.Version, "17").NeedsDecision);
        File.WriteAllBytes(config, [0xff, 0xfe, 0x00]);
        Assert.Equal("", DependencyReview.ReadFabricOverrides(mods));
        Assert.Throws<OperationCanceledException>(() => DependencyReview.ReadFabricOverrides(mods, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedInspectionDoesNotApplyLinkedOverrideFileOrConfigDirectory(bool parent)
    {
        string owner = Save("owner.jar", Jar("owner", new JObject { ["must_keep"] = "*" }));
        string mods = Path.GetDirectoryName(owner)!;
        string file = FabricDependencyOverrideFile.PathIn(game.Data);
        string other = FabricDependencyOverrideFile.PathIn(game.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, """{"version":1,"overrides":{"owner":{"depends":{}}}}""");
        try
        {
            if (parent) Directory.CreateSymbolicLink(Path.GetDirectoryName(file)!, Path.GetDirectoryName(other)!);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.CreateSymbolicLink(file, other);
            }
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            // An unprivileged Windows account can lack the symlink creation right.
            return;
        }
        Assert.Equal("", DependencyReview.ReadFabricOverrides(mods));
        Assert.True(DependencyReview.Inspect(mods, "fabric", game.Fabric, game.Version, "17").NeedsDecision);
        Assert.Contains(ModRelations.ForLocal(game, owner, default).Required, row => row.DependencyId == "must_keep");
    }

    [Fact]
    public void CancellationAndOutsideSelectionNeverReadUnrelatedArchives()
    {
        string path = Save("owner.jar", Jar("owner"));
        var canceled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => ModRelations.ForLocal(game, path, canceled));
        var report = ModRelations.ForLocal(game, path, default);
        Assert.Throws<OperationCanceledException>(() => report.Candidates(canceled));
        Assert.Throws<OperationCanceledException>(() => report.Preview("owner", canceled));
        Assert.Throws<OperationCanceledException>(() => report.Details(canceled));
        string foreign = Path.Combine(game.Root, "other.jar");
        File.WriteAllBytes(foreign, Jar("outsider"));
        Assert.Throws<IOException>(() => ModRelations.ForLocal(game, foreign, default));
    }

    [Fact]
    public void DownloadStarsUseTheExactFileAndRetainProjectAndVersionOnlyPins()
    {
        var project = new Favorite("Root1234", "mod", "Mod", "");
        var file = new CatalogFile("file0001", "1.0", "mod.jar", "", "", 0, ["other"])
        {
            ProjectId = project.Id, Dependencies = [new("api00001", "pinned01"), new(null, "only0001")]
        };
        var result = ModRelations.ForProject(project, file);
        Assert.False(result.Local);
        var view = result.Stars.Select(result.Stars.Origin, 15);
        Assert.Equal(3, view.Total);
        Assert.Contains(view.Nodes, n => n.Name == "api00001" && n.Detail.Contains("pinned01"));
        Assert.Contains(view.Nodes, n => n.Name == "only0001");
        Assert.DoesNotContain(view.Nodes, n => n.Name == "other");
        var cached = ModRelations.ForProject(project, file,
            [new Favorite("api00001", "mod", "API", ""), new Favorite("other", "mod", "Other", "")]);
        var labeled = cached.Stars.Select(cached.Stars.Origin, 15);
        Assert.Contains(labeled.Nodes, n => n.Name == "API" && n.Detail.Contains("pinned01"));
        Assert.DoesNotContain(labeled.Nodes, n => n.Name == "Other");
        Assert.Throws<InvalidDataException>(() => ModRelations.ForProject(project, file with { ProjectId = "sibling" }));
    }
}
