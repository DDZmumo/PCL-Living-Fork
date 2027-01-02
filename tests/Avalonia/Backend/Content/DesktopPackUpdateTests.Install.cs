// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed partial class DesktopPackUpdateTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FreshInstallCanReopenItsOwnAuthorBaseline(bool curse, bool online)
    {
        var selected = curse ? CursePack("old", 3000001, "old", true) : Package("old", "old");
        var stage = DirectoryBinding.Capture(Directory.CreateDirectory(Path.Combine(root, "work")).FullName);
        string output = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        byte[] jar = "deterministic fixture"u8.ToArray();
        var files = new CurseForgePackFiles((_, _, _, _) =>
        {
            var row = FileRow(4000009, 99, "mod.jar");
            row["fileLength"] = jar.Length;
            row["hashes"]![0]!["value"] = Convert.ToHexStringLower(SHA1.HashData(jar));
            return new JObject { ["data"] = new JArray(row) };
        });
        var content = new PlatformPackInstall(selected.Url, stage, online ? selected : null, files, default);
        if (curse)
        {
            await content.ApplyCurseForge(output, "demo", 1, progress, default, (pending, _, _, token) =>
            {
                var file = Assert.Single(pending);
                Assert.Equal("4000009", file.CurseForgeFileId);
                Assert.Equal("https://mediafilez.forgecdn.net/files/4000/9/mod.jar", file.Url);
                Directory.CreateDirectory(Path.GetDirectoryName(file.Target)!);
                return File.WriteAllBytesAsync(file.Target, jar, token);
            });
        }
        else
        {
            string extracted = Path.Combine(root, "extracted");
            await LibraryFiles.ExtractNew(selected.Url, extracted, default);
            await Modpacks.Populate(extracted, output, "demo", 1, progress, default);
        }
        content.RecordOrigin(output, default);
        var baseline = DesktopPackUpdate.Engine().ReadManifest(output)!;
        Assert.Equal(online ? selected.ProjectId : null, (baseline["source"] as JObject)?["project"]?.ToString());
        Assert.Equal(online ? selected.VersionId : null, (baseline["source"] as JObject)?["version"]?.ToString());
        Assert.Equal("old", File.ReadAllText(Path.Combine(output, "config", "example.txt")));
        var original = DesktopPackUpdate.Engine(files).ReadPackage(selected.Url, Path.Combine(root, "reopen"), default);
        Assert.True(DesktopPackPreview.VerifiedDeclaration(baseline, original));
        Assert.Equal("player=one", File.ReadAllText(config));
        Assert.Equal("world data", File.ReadAllText(world));
    }

    [Fact]
    public void InitialInstallRefusesStaleArchiveOrPlatformMismatchBeforeResolvingReferences()
    {
        var selected = CursePack("old", 3000001, "old", true);
        var stage = DirectoryBinding.Capture(Directory.CreateDirectory(Path.Combine(root, "fresh")).FullName);
        var files = new CurseForgePackFiles((_, _, _, _) => throw new InvalidOperationException("Unexpected API access"));
        Assert.ThrowsAny<IOException>(() => new PlatformPackInstall(selected.Url, stage,
            selected with { Hash = new string('0', 40) }, files, default));
        var other = Package("wrong", "old");
        Assert.ThrowsAny<IOException>(() => new PlatformPackInstall(other.Url, stage, null, files, default));
        Assert.ThrowsAny<OperationCanceledException>(() => new PlatformPackInstall(selected.Url, stage, selected, files, new(true)));
        Assert.Empty(Directory.GetFileSystemEntries(stage.LogicalPath));
    }
}
