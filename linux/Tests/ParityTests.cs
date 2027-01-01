// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class ParityTests
{
    [Theory]
    [InlineData(389, 470, 192, 388)]
    [InlineData(497, 520, 194, 388)]
    [InlineData(1200, 720, 380, 540)]
    [InlineData(184, 300, 184, 300)]
    public void CardLayersStayInsideTheDeck(double width, double height, double expectedWidth, double expectedHeight)
    {
        var layout = AccountCarousel.Fit(width, height);
        Assert.Equal(expectedWidth, layout.Width, 3);
        Assert.Equal(expectedHeight, layout.Height, 3);
        Assert.Equal(0, layout.Shift(0), 5);
        Assert.Equal(.86, AccountCarousel.Scale(1), 4);
        Assert.InRange(layout.DragStep, 92, 266);
        for (int layer = 0; layer <= AccountCarousel.Depth; layer++)
            Assert.True(layout.Shift(layer) + AccountCarousel.Scale(layer) * layout.Width / 2 <= width / 2 + .001);
    }

    [Fact]
    public async Task LivingAttachmentsOmitDirectoriesAndPreserveUnicode()
    {
        using var file = new MemoryStream("\uFEFF最新日志\nhello"u8.ToArray());
        var item = await AgentAttachment.ReadAsync("/tmp/instance/logs/latest.log", file);
        Assert.Equal("latest.log", item.Name);
        Assert.Equal("最新日志\nhello", item.Text);
        Assert.Null(item.Image);
    }

    [Theory]
    [InlineData("latest.log", 0)]
    [InlineData("latest.log", 131073)]
    [InlineData("image.jpg", 128)]
    [InlineData("app.exe", 8)]
    [InlineData("binary.txt", 256)]
    public async Task LivingRejectsInvalidAttachments(string name, int size)
    {
        using var file = new MemoryStream(new byte[size]);
        await Assert.ThrowsAsync<IOException>(() => AgentAttachment.ReadAsync(name, file));
    }

    [Fact]
    public void LivingPreferencesRemainCompatibleWithExistingProfiles()
    {
        var profile = JsonSerializer.Deserialize<WorkspaceData>("{}")!;
        Assert.True(profile.AgentPersona);
        Assert.True(profile.AgentEnabled);
        Assert.Equal(0, profile.AgentApproval);
        Assert.DoesNotContain("ApiKey", JsonSerializer.Serialize(profile));
    }

    private static Release Entry(string id, string type, int day) => Release.Parse(new JObject
    {
        ["id"] = id, ["type"] = type, ["releaseTime"] = new DateTime(2025, 3, day, 12, 0, 0, DateTimeKind.Utc),
        ["url"] = "https://piston-meta.mojang.com/example.json", ["sha1"] = "sample"
    });

    [Fact]
    public void LatestCardsOnlyPinNewerSnapshots()
    {
        var release = Entry("1.20.1", "release", 5);
        var preview = Entry("1.20.1-rc1", "snapshot", 4);
        Assert.Equal(new[] { release }, Release.Pinned([preview, release]));
        var newer = Entry("25w12a", "snapshot", 9);
        Assert.Equal(new[] { release, newer }, Release.Pinned([preview, newer, release, Entry("20w14infinite", "snapshot", 11)]));
        Assert.True(release.Installable);
        Assert.True(newer.Installable);
        Assert.Equal(Channel.Historic, Entry("b1.1", "old_beta", 2).Channel);
        Assert.Equal(Channel.Special, Entry("24w14potato", "snapshot", 2).Channel);
        Assert.True(Entry("1.8.9", "release", 2).Installable);
        Assert.True(Entry("26.3", "release", 2).Installable);
        Assert.False(Entry("b1.1", "old_beta", 2).Installable);
        Assert.False(Entry("../bad", "snapshot", 2).Installable);
    }

    [Fact]
    public void KeepsMetadataWhenSavingFavorites()
    {
        var project = Catalog.ReadProject(JObject.Parse("""
            {"project_id":"abc","title":"Example","date_modified":"2026-03-04T12:00:00Z","downloads":200000000,
             "icon_url":"https://cdn.modrinth.com/data/abc/icon.png","categories":["fabric","optimization","utility"],
             "versions":["1.9","1.21.4","1.20.1","23w22a"]}
            """), "mod");
        var saved = JsonSerializer.Deserialize<Favorite>(JsonSerializer.Serialize(project))!;
        Assert.Equal("Fabric", saved.Loaders);
        Assert.Equal("1.9 – 1.21.4", saved.GameVersions);
        Assert.Equal(new[] { "性能优化", "实用" }, saved.Tags);
        Assert.Equal(200000000, saved.Downloads);
        Assert.Equal(2026, saved.Updated!.Value.Year);
        Assert.Equal("cdn.modrinth.com", Downloads.ProjectIcon(saved.IconUrl!).Host);
        var legacy = JsonSerializer.Deserialize<Favorite>("""{"Id":"a","Title":"Old","Type":"mod","Description":""}""")!;
        Assert.Null(legacy.IconUrl);
        Assert.Equal("默认收藏夹", legacy.Folder);
    }

    [Theory]
    [InlineData("https://cdn.modrinth.com/api")]
    [InlineData("https://cdn.modrinth.com:8123/data/test.png")]
    [InlineData("https://cdn.modrinth.com.evil.invalid/data/test.png")]
    [InlineData("https://api.modrinth.com/data/abc.png")]
    [InlineData("file:///etc/hosts")]
    public void ImportedFavoritesCannotReadArbitraryIcons(string url) =>
        Assert.Throws<IOException>(() => Downloads.ProjectIcon(url));

    [Fact]
    public void JavaVendorAndBuildAreNotTruncated()
    {
        var java = JavaDiscovery.FromInstallation(new("/bin/java", new Version(17, 0, 9, 0), "x64", "HotSpot"),
            ["JAVA_VERSION=\"17.0.9\"", "JAVA_RUNTIME_VERSION=\"17.0.9+9\"", "IMPLEMENTOR=\"Eclipse Adoptium\""]);
        Assert.Equal("Eclipse Adoptium", java.Vendor);
        Assert.Equal("HotSpot", java.Machine);
        Assert.Equal("17.0.9+9", java.Version);
        Assert.True(java.Supports(17, new(DesktopFamily.Linux, System.Runtime.InteropServices.Architecture.X64)));
        Assert.Equal(DesktopTarget.Current.MatchesArchitecture("x64"), java.Supports(17));
    }

    [Theory]
    [InlineData("17.0.21+1-1~deb13u1", "17.0.21.0")]
    [InlineData("1:21.0.11+10-1", "21.0.11.0")]
    [InlineData("25.0.4-ea", "25.0.4.0")]
    [InlineData("17.0.21.1+1", "17.0.21.1")]
    [InlineData("1.8.0_372", "1.8.0.372")]
    [InlineData("(none)", null)]
    public void JavaPackageVersionsIgnoreDistroSuffixes(string input, string? expected) =>
        Assert.Equal(expected, JavaUpdates.ParseVersion(input)?.ToString());

    [Fact]
    public void ResourceFilePresentationKeepsThePrimaryFileAndReleaseType()
    {
        var file = Catalog.Parse(JObject.Parse("""
            {"id":"v1", "version_number":"0.1", "name":"An example", "version_type":"beta", "downloads":561,
             "loaders":["fabric","forge"], "date_published":"2026-01-05T11:59:00Z",
             "files":[{"filename":"other.jar"},{"primary":true,"filename":"main.jar","url":"https://cdn.modrinth.com/data/t/main.jar","size":87,"hashes":{"sha512":"a"}}],
             "dependencies":[{"dependency_type":"required","project_id":"r"},{"dependency_type":"optional","project_id":"o"}]}
            """));
        Assert.Equal("Beta", file.Channel);
        Assert.Equal("An example", file.Title);
        Assert.Equal("main.jar", file.Name);
        Assert.Equal(561, file.Downloads);
        Assert.Equal(2026, file.Published!.Value.Year);
        Assert.Equal(new[] { "Fabric", "Forge" }, file.Loaders);
        Assert.Equal(new[] { "r" }, file.Required);
    }

    [Fact]
    public void ProjectNotesAreLocalEvenWithoutAFavorite()
    {
        var workspace = new WorkspaceData();
        workspace.SetProjectNote("example", " test\r\nnotes ");
        var loaded = JsonSerializer.Deserialize<WorkspaceData>(JsonSerializer.Serialize(workspace))!;
        Assert.Empty(loaded.Favorites);
        Assert.Equal("test\nnotes", loaded.NoteFor("example"));
        loaded.Favorites.Add(new Favorite("example", "mod", "Example", "", loaded.NoteFor("example")));
        loaded.SetProjectNote("example", "changed");
        Assert.Equal("changed", loaded.Favorites.Single().Note);
        Assert.Empty(loaded.ProjectNotes);
        loaded.SetProjectNote("example", null);
        Assert.Equal("", loaded.NoteFor("example"));
    }

    private sealed class Reply(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }

    [Fact]
    public async Task DownloadDoesNotReplaceExistingFilesOrFollowLinks()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var client = new HttpClient(new Reply(_ => new(HttpStatusCode.OK) { Content = new StringContent("saved") }));
            var service = new ToolboxDownload(client);
            Task Download(string file, CancellationToken ct = default) =>
                service.Save("https://example.invalid/example", dir.FullName, file, 3, new Progress<Transfer>(), ct);
            var path = Path.Combine(dir.FullName, "sample.txt");
            await Download("sample.txt");
            Assert.Equal("saved", File.ReadAllText(path));
            File.WriteAllText(path, "keep");
            await Assert.ThrowsAsync<IOException>(() => Download("sample.txt"));
            await Assert.ThrowsAsync<IOException>(() => Download("../escaped.txt"));
            if (OperatingSystem.IsLinux())
            {
                File.CreateSymbolicLink(Path.Combine(dir.FullName, "link"), path);
                await Assert.ThrowsAsync<IOException>(() => Download("link"));
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download("cancel.txt", new(true)));
            Assert.False(File.Exists(Path.Combine(dir.FullName,"cancel.txt")));
            Assert.Equal("keep", File.ReadAllText(path));
            Assert.Empty(dir.GetFiles(".livingpcl-download-*"));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RangedDownloadRequiresConsistentParts(bool badRange)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var data = new byte[8 * 1024 * 1024 + 41];
            new Random(42).NextBytes(data);
            var tag = new EntityTagHeaderValue("\"fixture\"");
            int parts = 0;
            using var client = new HttpClient(new Reply(request =>
            {
                if (request.Headers.Range?.Ranges.Single() is not { } range)
                {
                    var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                    full.Headers.ETag = tag;
                    full.Headers.AcceptRanges.Add("bytes");
                    return full;
                }
                Interlocked.Increment(ref parts);
                Assert.Equal(tag, request.Headers.IfMatch.Single());
                var from = (int)range.From!.Value;
                var to = (int)range.To!.Value;
                var part = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(data, from, to - from + 1)
                };
                part.Headers.ETag = tag;
                part.Content.Headers.ContentRange = new ContentRangeHeaderValue(badRange ? from + 1 : from, to, data.Length);
                return part;
            }));
            var job = new ToolboxDownload(client).Save("https://example.invalid/file", dir.FullName, "output.bin", 3, new Progress<Transfer>(), default);
            if (badRange)
            {
                await Assert.ThrowsAsync<IOException>(() => job);
                Assert.Empty(dir.GetFiles());
                return;
            }
            await job;
            Assert.Equal(3, parts);
            Assert.True(data.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir.FullName, "output.bin"))));
        }
        finally { dir.Delete(true); }
    }
}
