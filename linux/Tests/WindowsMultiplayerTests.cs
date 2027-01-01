// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using PCL;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WindowsMultiplayerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("terracotta-win-");
    private const string Version = "0.10.0";
    private static string Architecture => TerracottaComponent.PlatformArchitecture;
    private static string Executable => $"terracotta-{Version}-windows-{Architecture}.exe";
    private const string Runtime = "VCRUNTIME140.DLL";
    private string Installed => Path.Combine(root.FullName, Version + "-" + Architecture);
    private string Receipt => Path.Combine(root.FullName, "selected.json");
    public void Dispose() => root.Delete(true);

    private static byte[] Archive(params string[] names)
    {
        using var memory = new MemoryStream();
        using (var zip = new GZipStream(memory, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(zip, TarEntryFormat.Pax))
        {
            foreach (var name in names)
            {
                using var data = new MemoryStream("fixture only"u8.ToArray());
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
            }
        }
        return memory.ToArray();
    }

    private static RoomUpdate Release(byte[] archive, string? url = null, string? digest = null,
        object? size = null, string? architecture = null, string tag = "v" + Version)
    {
        string name = $"terracotta-{Version}-windows-{architecture ?? Architecture}-pkg.tar.gz";
        var json = JsonSerializer.SerializeToElement(new
        {
            tag_name = tag, assets = new[] { new { name, size = size ?? archive.Length,
                digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(archive)),
                browser_download_url = url ?? TerracottaComponent.ReleasePrefix + tag + "/" + name } }
        });
        return new(TerracottaUpdates.Parse(json, Architecture));
    }

    [Fact]
    public void ReleaseSelectionRequiresAPlatformMatchAndPinnedMetadata()
    {
        var pinned = TerracottaComponent.Bundled();
        Assert.Equal(2, pinned.Sources.Count);
        Assert.EndsWith("-windows-" + Architecture + "-pkg.tar.gz", pinned.ArchiveName);
        Assert.True(TerracottaComponent.IsSha256(pinned.RuntimeHash));
        Assert.True(TerracottaComponent.IsSha256(pinned.ExecutableHash));
        Assert.True(Release([1]).CanInstall("0.9.1"));
        Assert.False(Release([1]).CanInstall("0.11.0"));
        foreach (var bad in new[] { Release([1], url: "https://example.invalid/x"), Release([1], digest: "sha1:1"),
            Release([1], size: "bad"), Release([1], size: 0), Release([1], size: 1L << 30),
            Release([1], architecture: "x86"), Release([1], tag: Version) })
        {
            Assert.False(bad.CanInstall(pinned.Version));
            Assert.False(string.IsNullOrWhiteSpace(bad.Unavailable));
        }
    }

    [Fact]
    public async Task VerifiedUpdateRepairsRuntimeAndUninstallsOnlyItsOwnFiles()
    {
        byte[] package = Archive(Executable, Runtime);
        using var transport = new LocalPackage(package);
        using var http = new HttpClient(transport);
        var component = new WindowsRoomComponent(root.FullName, http);
        Assert.Equal(ComponentHealth.Missing, await component.VerifyAsync(default));
        await component.InstallAsync(Release(package), null, default);
        Assert.Equal(Version, TerracottaComponent.Selected(root.FullName).Version);
        Assert.Equal(ComponentHealth.Verified, await component.VerifyAsync(default));
        await component.EnsureAsync(null, default);
        Assert.Single(transport.Calls);
        await File.WriteAllTextAsync(Path.Combine(Installed, Runtime), "tampered");
        Assert.Equal(ComponentHealth.Invalid, await component.VerifyAsync(default));
        await component.EnsureAsync(null, default);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Equal(ComponentHealth.Verified, await component.VerifyAsync(default));
        string keep = Path.Combine(Installed, "keep.txt");
        await File.WriteAllTextAsync(keep, "keep");
        await component.UninstallAsync(default);
        Assert.Equal(keep, Assert.Single(Directory.GetFiles(Installed)));
        Assert.False(File.Exists(Receipt));
        Assert.True(TerracottaComponent.Selected(root.FullName).IsBundled);
    }

    [Fact]
    public async Task RefusedPackagesDoNotSelectAReleaseOrLeaveStagedFiles()
    {
        var clean = Archive(Executable, Runtime);
        foreach (var package in new[] { Archive(Executable), Archive(Runtime), Archive(Executable, Runtime, "../other"),
            Archive(Runtime, Runtime, Executable), clean.Select(b => (byte)(b ^ 1)).ToArray() })
        {
            using var transport = new LocalPackage(package);
            using var http = new HttpClient(transport);
            var component = new WindowsRoomComponent(root.FullName, http);
            var update = Release(package.Length == clean.Length ? clean : package);
            var error = await Record.ExceptionAsync(() => component.InstallAsync(update, null, default));
            Assert.True(error is InvalidDataException or IOException, error?.ToString());
            Assert.Empty(root.EnumerateFiles("*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateDirectories(Installed));
        }
    }

    [Fact]
    public async Task CanceledUpdateDrainsStageAndRetryOwnsItsOwnAttempt()
    {
        byte[] package = Archive(Executable, Runtime);
        using var transport = new LocalPackage(package) { BlockFirst = true };
        using var http = new HttpClient(transport);
        var component = new WindowsRoomComponent(root.FullName, http);
        var session = new LauncherSession();
        var queue = new DesktopJobQueue(title => new DesktopJob(session, title), default);
        var request = component.UpdateJob(session.Multiplayer, Release(package));
        var item = queue.Enqueue(request);
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(TerracottaOperation.Install, session.Multiplayer.ReadSnapshot().Operation);
        Assert.Equal(TerracottaResult.Rejected, await session.Multiplayer.EnableAsync(_ => throw new InvalidOperationException()));
        Assert.True(queue.Cancel(item));
        await item.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(DesktopJobState.Canceled, item.State);
        Assert.True(item.CanRetry);
        Assert.True(session.Multiplayer.ReadSnapshot().CanChangeComponent);
        Assert.Empty(root.EnumerateFiles("*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(Installed));
        var retry = Assert.IsType<DesktopJobItem>(queue.Retry(item));
        Assert.False(queue.Cancel(item));
        await retry.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(DesktopJobState.Succeeded, retry.State);
        Assert.False(retry.CanRetry);
        Assert.Equal(package.Length, retry.Bytes.DownloadedBytes);
        Assert.Equal(package.Length, retry.Bytes.WrittenBytes);
        Assert.Equal(0, retry.Bytes.ActiveThreads);
        Assert.Equal(ComponentHealth.Verified, await component.VerifyAsync(default));
        var obsolete = queue.Enqueue(request);
        await obsolete.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(DesktopJobState.Failed, obsolete.State);
        Assert.Equal(2, transport.Calls.Count);
        Assert.False(session.Tasks.HasActiveWork);
        await session.Multiplayer.ShutdownAsync(false);
    }

    [Fact]
    public async Task StartUsesSelectedProtocolAndOnlyActualFailureRevertsToBundled()
    {
        byte[] package = Archive(Executable, Runtime);
        using var transport = new LocalPackage(package);
        using var http = new HttpClient(transport);
        var component = new WindowsRoomComponent(root.FullName, http);
        await component.InstallAsync(Release(package), null, default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => component.ConnectAsync(
            (_, _, _) => throw new OperationCanceledException(), null, default));
        Assert.True(File.Exists(Receipt));
        string? observed = null, executable = null;
        await Assert.ThrowsAsync<IOException>(() => component.ConnectAsync((path, version, _) =>
        {
            observed = version;
            executable = path;
            throw new InvalidDataException("simulated handshake mismatch");
        }, null, default));
        Assert.Equal(Version, observed);
        Assert.Equal(Path.Combine(Installed, Executable), executable);
        Assert.False(File.Exists(Receipt));
        Assert.True(TerracottaComponent.Selected(root.FullName).IsBundled);
        Assert.Equal(2, Directory.GetFiles(Installed).Length);
        await component.InstallAsync(Release(package), null, default);
        await component.UseBundledAsync(default);
        Assert.Empty(Directory.GetFiles(Installed));
        Assert.False(File.Exists(Receipt));
    }

    [Fact]
    public async Task CorruptSelectedReceiptFallsBackAndBundledSourcesRejectUnverifiedBytes()
    {
        foreach (string invalid in new[] { "[]", "not json", "{\"version\":\"0.8.0\",\"architecture\":\"" +
            Architecture + "\",\"size\":\"wrong type\"}", new string('x', 8193) })
        {
            await File.WriteAllTextAsync(Receipt, invalid);
            Assert.True(TerracottaComponent.Selected(root.FullName).IsBundled);
        }
        using var transport = new LocalPackage([0, 1]);
        using var http = new HttpClient(transport);
        var component = new WindowsRoomComponent(root.FullName, http);
        await Assert.ThrowsAsync<InvalidDataException>(() => component.EnsureAsync(null, default));
        Assert.Equal(TerracottaComponent.Bundled().Sources, transport.Calls);
        Assert.Equal(ComponentHealth.Missing, await component.VerifyAsync(default));
        Assert.Equal(Receipt, Assert.Single(Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories)));
    }

    [Fact]
    public async Task GuestDiagnosticsOnlyAcceptMinecraftStatusAndSupportCancellation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string address = listener.LocalEndpoint.ToString()!;
        foreach (bool valid in new[] { false, true })
        {
            var check = TerracottaDiagnostics.CheckGameAsync(address, deadline.Token);
            using var server = await listener.AcceptTcpClientAsync(deadline.Token);
            var stream = server.GetStream();
            var request = new byte[22];
            await stream.ReadExactlyAsync(request, deadline.Token);
            Assert.Equal(new byte[] { 1, 1, 0 }, request[19..]); // status handshake and query only
            var response = valid ? """{"version":{"protocol":765}}"""u8.ToArray() : "{}"u8.ToArray();
            await stream.WriteAsync(new byte[] { (byte)(response.Length + 2), 0, (byte)response.Length }, deadline.Token);
            await stream.WriteAsync(response, deadline.Token);
            Assert.Equal(valid, (await check).Title == "游戏端口可达");
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var pending = TerracottaDiagnostics.CheckGameAsync(address, stop.Token);
        using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private sealed class LocalPackage(byte[] package) : HttpMessageHandler
    {
        internal List<string> Calls { get; } = [];
        internal bool BlockFirst { get; init; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            if (BlockFirst && Calls.Count == 1)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(package) };
        }
    }
}
