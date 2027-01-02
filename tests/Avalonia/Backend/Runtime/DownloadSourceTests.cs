// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public class DownloadSourceTests
{
    private const string Hash = "aabbccdd11223344aabbccdd11223344aabbccdd";
    private static Uri[] Candidates(string url, string hash = Hash) =>
        Downloads.GameFileCandidates(new(url), hash, GameDownloadSource.MirrorFirst);

    [Theory]
    [InlineData("piston-meta.mojang.com", "/packages/version.json")]
    [InlineData("piston-data.mojang.com", "/v1/objects/client.jar")]
    [InlineData("libraries.minecraft.net", "/maven/loader.jar")]
    [InlineData("resources.download.minecraft.net", "/assets/aa/asset")]
    public void OnlyPinnedGameFilesAreMirrored(string host, string path)
    {
        string url = "https://" + host + path.Replace("/assets/", "/").Replace("/maven/", "/");
        var candidates = Candidates(url);
        Assert.Equal("https://bmclapi2.bangbang93.com" + path, candidates[0].AbsoluteUri);
        Assert.Equal(url, candidates[^1].AbsoluteUri);
        Assert.Equal(url, Downloads.GameFileCandidates(new(url), Hash, GameDownloadSource.OfficialFirst)[0].AbsoluteUri);
        Assert.Equal(url, Assert.Single(Downloads.GameFileCandidates(new(url), Hash, GameDownloadSource.Official)).AbsoluteUri);
        foreach (string untouched in new[] { url + "?key=x", url + "#tag", "https://other.invalid/" + url,
                     "https://api.modrinth.com/v2/project/x", "https://api.curseforge.com/v1/mods", "https://login.live.com/" })
            Assert.Equal(untouched, Assert.Single(Candidates(untouched)).AbsoluteUri);
        Assert.Equal(url, Assert.Single(Candidates(url, "abc")).AbsoluteUri);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("fd00::10")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("100.64.0.1")]
    public void PrivateNodesAreNotContacted(string ip) =>
        Assert.False(GameMirror.PublicAddress(System.Net.IPAddress.Parse(ip)));

    [Fact]
    public void OnlyBoundNodeRedirectsCanBeRead()
    {
        string url = "https://node.example/download/" + Hash + "?e=1&s=2";
        Assert.Equal(Hash, GameMirror.ValidateRedirect(new(url), Hash, false));
        Assert.Throws<InvalidDataException>(() => GameMirror.ValidateRedirect(new(url), new string('b', 40), false));
        foreach (string invalid in new[] { url.Replace("https", "http"), url.Replace("node.example", "127.0.0.1"),
                     url.Replace("node.example", "a@node.example"), url.Replace("download", "admin"),
                     url.Replace("s=", "x="), url + "&s=3", url + "#x" })
            Assert.Throws<InvalidDataException>(() => GameMirror.ValidateRedirect(new(invalid), null, true));
        Assert.False(GameMirror.KnownNode("bmclapi22.sakura.sld.tw.example"));
    }

    [Fact]
    public async Task CorruptionFallsBackButCancellationAndDiskFailureStop()
    {
        var sources = Candidates("https://piston-meta.mojang.com/x");
        var host = await Downloads.TrySources(sources, uri => uri == sources[0]
            ? throw new InvalidDataException() : Task.FromResult(uri.Host), default);
        Assert.Equal("piston-meta.mojang.com", host);
        int requests = 0;
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloads.TrySources<int>(sources, uri =>
        {
            requests++;
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        }, cancel.Token));
        await Assert.ThrowsAsync<IOException>(() => Downloads.TrySources<int>(sources, uri =>
        {
            requests++;
            throw new IOException("out of space");
        }, default));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task MirrorCanSuggestAVersionButNotAHashOrExecutable()
    {
        JObject Entry(string origin) => new()
        {
            ["id"] = "1.20.1", ["releaseTime"] = DateTimeOffset.UnixEpoch, ["type"] = "release",
            ["url"] = "https://" + origin + "/file.json", ["sha1"] = origin
        };
        var list = await Downloads.BrowseFrom(GameDownloadSource.MirrorFirst, (url, _) =>
        {
            Assert.StartsWith("https://bmclapi2.bangbang93.com/", url);
            return Task.FromResult<JToken>(new JObject { ["versions"] = new JArray(Entry("other.invalid")) });
        }, default);
        var menu = Assert.Single(list);
        Assert.True(menu.FromMirror);
        Assert.Empty(menu.Url);
        Assert.Empty(menu.Hash);
        var trusted = await Downloads.ResolveRelease("1.20.1", menu,
            _ => Task.FromResult<JToken[]>([Entry("piston-meta.mojang.com")]), default);
        Assert.Equal("piston-meta.mojang.com", trusted.Hash);
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloads.ResolveRelease("1.20.1", menu,
            _ => Task.FromResult<JToken[]>([]), default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloads.ResolveRelease("1.20.2", menu,
            _ => throw new InvalidOperationException(), default));
        var retry = await Downloads.BrowseFrom(GameDownloadSource.MirrorFirst, (url, _) =>
            Task.FromResult<JToken>(url.Contains("bmclapi") ? new JObject() :
                new JObject { ["versions"] = new JArray(Entry("piston-meta.mojang.com")) }), default);
        Assert.False(Assert.Single(retry).FromMirror);
    }
}
