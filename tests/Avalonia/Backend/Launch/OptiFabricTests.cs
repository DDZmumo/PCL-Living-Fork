// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class OptiFabricTests
{
    private static readonly Release Minecraft = new("1.20.1", default, Channel.Stable, "", "", true);
    private const string File = "OptiFine_1.20.1_HD_U_I6.jar";
    private static JObject Row() => new()
    {
        ["modId"] = PCLCS.MinecraftDownloadSources.OptiFabricProject, ["id"] = 5025647, ["isAvailable"] = true,
        ["gameVersions"] = new JArray("Fabric", "1.20.1", "1.20.4"), ["fileName"] = "optifabric-1.14.3.jar",
        ["fileLength"] = 612786, ["hashes"] = new JArray(new JObject { ["algo"] = 1, ["value"] = new string('e', 40) }),
        ["downloadUrl"] = "https://edge.forgecdn.net/files/5025/647/optifabric-1.14.3.jar"
    };

    private static OptiFabricRelease[] Parse(params JObject[] files) =>
        Downloads.ParseOptiFabric(new JObject { ["data"] = new JArray(files) }, Minecraft.Id);

    [Theory]
    [InlineData("0.16.10", false)]
    [InlineData("0.18.4", true)]
    [InlineData("0.20.1", true)]
    [InlineData("0.20.10", false)]
    public void RemappingAdviceRequiresTheObservedCombinationAndUnfinishedOutput(string loader, bool affected)
    {
        const string api = "0.92.13+1.20.1";
        Assert.Equal(affected, OptiFabricRemapping.Matches(Minecraft.Id, loader, File, api, "1.14.3"));
        Assert.False(OptiFabricRemapping.Matches(Minecraft.Id, loader, File, api, "1.14.30"));
        Assert.False(OptiFabricRemapping.Matches(Minecraft.Id, loader, File, "0.92.1", "1.14.3"));
        Assert.False(OptiFabricRemapping.Matches(Minecraft.Id, loader, "other.jar", api, "1.14.3"));
        var instance = new Instance("sample", "test", Minecraft.Id, null) { Fabric = loader, OptiFineFile = File };
        var log = new GameLogBuffer(instance);
        using var output = new DesktopGameOutput(log, null, null);
        output.Receive(false, "\t- fabric-api 0.92.13+1.20.1\n\t- optifabric 1.14.3\n");
        output.Receive(false, "Remapping optifine from offi");
        Assert.False(log.WaitingForOptiFabric);
        output.Receive(false, "cial to intermediary\n");
        for (int i = 0; i < 200; i++) output.Receive(true, "another line\n");
        Assert.Equal(affected, log.WaitingForOptiFabric);
        output.Receive(false, "Found 412 patched classes\n");
        Assert.False(log.WaitingForOptiFabric);
        output.Receive(false, "Remapping optifine from official to intermediary\n");
        Assert.False(log.WaitingForOptiFabric);
    }

    [Fact]
    public void CacheHitAndUnrelatedOutputNeverReportStalledRemapping()
    {
        var instance = new Instance("sample", "test", Minecraft.Id, null) { Fabric = "0.18.4", OptiFineFile = File };
        var log = new GameLogBuffer(instance);
        log.Report("- fabric-api 0.92.13+1.20.1");
        log.Report("- optifabric 1.14.30");
        log.Report("Remapping optifine from official to intermediary");
        Assert.False(log.WaitingForOptiFabric);
        log.Report("- optifabric 1.14.3");
        log.Report("Found existing patched optifine jar, using that");
        log.Report("Remapping optifine from official to intermediary");
        Assert.False(log.WaitingForOptiFabric);
    }

    [Fact]
    public void FilesMustMatchProjectReleaseAndArtifact()
    {
        var row = Row();
        var file = Assert.Single(Parse(row, Row()));
        Assert.Equal("1.14.3", file.Version);
        Assert.Equal("mediafilez.forgecdn.net", Downloads.Trusted(file.Url).Host);
        Assert.Throws<IOException>(() => Downloads.Trusted(file.Url.Replace("optifabric-", "unrelated-")));
        Assert.Throws<IOException>(() => Downloads.Trusted(file.Url + "?next=other"));
        foreach (var bad in new Action<JObject>[] {
            r => r["modId"] = 777, r => r["isAvailable"] = false, r => r["fileLength"] = 99999999,
            r => r["downloadUrl"] = "https://fake.invalid/files/5025/647/optifabric-1.14.3.jar",
            r => r["id"] = 5025648, r => r["fileName"] = "../optifabric-1.14.3.jar",
            r => r["hashes"]![0]!["value"] = "bad", r => r["gameVersions"] = new JArray("Fabric", "1.20.4"),
            r => r["gameVersions"] = new JArray("Forge", "1.20.1") })
        {
            var invalid = Row();
            bad(invalid);
            Assert.Empty(Parse(invalid));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BridgeIsRequiredInEitherSelectionOrderAndRetiredOnChange(bool optiFirst)
    {
        var form = new InstallConfiguration(Minecraft, false, null);
        if (optiFirst) form.SelectOptiFine(File);
        form.SelectFabric("0.16.9");
        if (!optiFirst) form.SelectOptiFine(File);
        Assert.True(form.NeedsOptiFabric);
        Assert.False(form.Ready);
        var file = Assert.Single(Parse(Row()));
        form.SelectOptiFabric(file);
        Assert.True(form.Ready);
        form.SelectOptiFine(null);
        Assert.True(form.Ready);
        Assert.Null(form.OptiFabric);
        Assert.Throws<InvalidOperationException>(() => form.SelectOptiFabric(file));
        form.SelectOptiFine(File);
        form.SelectOptiFabric(file);
        form.SelectFabric("0.16.10");
        Assert.Null(form.OptiFabric);
        Assert.False(form.Ready);
        form.ChangeMinecraft(Minecraft with { Id = "1.20.4" });
        form.SelectFabric("0.16.9");
        form.SelectOptiFine("OptiFine_1.20.4_HD_U_I7.jar");
        Assert.Throws<InvalidOperationException>(() => form.SelectOptiFabric(file));
    }

    [Fact]
    public void InstallerRechecksBridgeEvenForDirectRequests()
    {
        var file = Assert.Single(Parse(Row()));
        Downloads.ValidateOptiFabricSelection("1.20.1", "0.16.9", null, File, file, false);
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateOptiFabricSelection("1.20.1", "0.16.9", null, File, null, false));
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateOptiFabricSelection("1.20.4", "0.16.9", null, File, file, false));
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateOptiFabricSelection("1.20.1", null, null, null, file, false));
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateOptiFabricSelection("1.20.1", null, new("Fabric", "0.16.9"), File, null, false));
        Assert.Throws<InvalidDataException>(() => Downloads.ValidateOptiFabricSelection("1.15.2", "0.16.9", null, File, null, false));
        Downloads.ValidateOptiFabricSelection("1.15.2", "0.16.9", null, "OptiFine_1.15.2_HD_U_G6.jar", null, true);
        Assert.False(Downloads.AllowsOptiFine("1.20.5", "Fabric"));
        Assert.False(Downloads.AllowsOptiFine("1.14.3", "Forge"));
        Assert.True(Downloads.AllowsOptiFine("1.14.4", "Forge"));
        Assert.False(Downloads.AllowsOptiFine("1.20.1", "Quilt"));
    }
}
