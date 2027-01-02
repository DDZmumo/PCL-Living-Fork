// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class OnlineHomeTests : IDisposable
{
    private const string Url = "https://example.org/主页/Custom.xaml";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("pcllf-online-home-");

    public void Dispose() => root.Delete(true);

    private sealed class Reply : HttpMessageHandler
    {
        internal string Markup = "<local:MyCard Title='初始主页'><Button Content='安全' EventType='启动游戏'/></local:MyCard>";
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Assert.Equal(new Uri(Url), request.RequestUri);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Markup) });
        }
    }

    [Fact]
    public async Task ReviewIsInertAndOldSnapshotSurvivesBadContentCancellationAndNewDraft()
    {
        using var reply = new Reply();
        using var client = new HttpClient(reply);
        var source = new LauncherContentDownload(client);
        var first = await OnlineHome.PreviewAsync(Url, source, default);
        Assert.Empty(root.GetFileSystemInfos());
        Assert.Empty(Assert.Single(first.Document.Items.Single().Children).Get("EventType"));
        first.Publish(root.FullName);
        first.Publish(root.FullName);
        reply.Markup = "<TextBlock Text='{Binding Password}'/>";
        await Assert.ThrowsAsync<InvalidDataException>(() => OnlineHome.PreviewAsync(Url, source, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OnlineHome.PreviewAsync(Url, source, new(true)));
        reply.Markup = "<TextBlock Text='第二版'/>";
        var next = await OnlineHome.PreviewAsync(Url, source, default);
        next.Publish(root.FullName);
        using var stop = new CancellationTokenSource();
        Assert.Equal("初始主页", OnlineHome.Read(first.Settings, root.FullName, stop.Token).Items.Single().Get("Title"));
        Assert.Equal("第二版", OnlineHome.Read(next.Settings, root.FullName, stop.Token).Items.Single().Get("Text"));
        Assert.Equal(3, reply.Requests);
        Assert.Throws<InvalidDataException>(() => OnlineHome.Read(first.Settings with { Address = Url + "2" }, root.FullName, default));
        Assert.Throws<InvalidDataException>(() => OnlineHome.Read(first.Settings with { ContentHash = "../x" }, root.FullName, default));
        var file = Directory.GetFiles(root.FullName, next.Settings.ContentHash + ".xaml", SearchOption.AllDirectories).Single();
        File.WriteAllText(file, "<Button/>");
        Assert.Throws<InvalidDataException>(() => OnlineHome.Read(next.Settings, root.FullName, default));
        File.Delete(file);
        Assert.Throws<InvalidDataException>(() => OnlineHome.Read(next.Settings, root.FullName, default));
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => OnlineHome.Read(first.Settings, root.FullName, stop.Token));
    }

    [Theory]
    [InlineData("http://example.org/a")]
    [InlineData("https://example.org/a?auth=secret")]
    [InlineData("https://example.org/a#token")]
    [InlineData("https://other@example.org/")]
    [InlineData("https://example.org:8080/a")]
    [InlineData("https://localhost/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("file:///tmp/home.xaml")]
    public async Task InvalidAndSensitiveUrlsAreRejectedBeforeSending(string url)
    {
        using var reply = new Reply();
        using var client = new HttpClient(reply);
        await Assert.ThrowsAsync<InvalidDataException>(() => OnlineHome.PreviewAsync(url, new(client), default));
        Assert.Equal(0, reply.Requests);
    }
}
