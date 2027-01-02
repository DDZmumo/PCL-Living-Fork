// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCL;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class UnixRoomTests
{
    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Requires a Unix component directory and process.";
        }
    }

    private static (RoomUpdate Update, byte[] Archive) Fixture(bool mac, bool wrong = false)
    {
        string system = mac ? "macos" : "linux";
        string cpu = mac ? "arm64" : "x86_64";
        string name = $"terracotta-0.4.3-{system}-{cpu}";
        byte[] binary = new byte[96];
        byte[] header = mac != wrong ? [0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1, 0, 0, 0, 0, 2] :
            [127, 69, 76, 70, 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 62];
        header.CopyTo(binary, 0);
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(gzip))
        {
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(binary) });
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name + ".pkg") { DataStream = new MemoryStream(binary) });
        }
        byte[] archive = bytes.ToArray();
        string file = name + "-pkg.tar.gz";
        var release = JsonSerializer.SerializeToElement(new
        {
            tag_name = "v0.4.3",
            assets = new[] { new { name = file, size = archive.Length, digest = "sha256:" + Convert.ToHexString(SHA256.HashData(archive)),
                browser_download_url = DesktopTerracotta.ProjectUrl + "/releases/download/v0.4.3/" + file } }
        });
        Assert.Null(TerracottaUpdates.Parse(release, cpu).Package);
        return (new RoomUpdate(TerracottaUpdates.ParseFor(release, system, cpu)), archive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectOnlyTheNativeExecutableAndRejectSubstitution(bool mac)
    {
        var (update, archive) = Fixture(mac);
        var package = Assert.IsType<TerracottaRelease>(update.Release.Package);
        var binary = await UnixRoomPlatform.ExtractAsync(package, archive, default);
        Assert.Equal(96, binary.Length);
        archive[1] ^= 16;
        await Assert.ThrowsAsync<InvalidDataException>(() => UnixRoomPlatform.ExtractAsync(package, archive, default));
        var wrong = Fixture(mac, wrong: true);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UnixRoomPlatform.ExtractAsync(wrong.Update.Release.Package!, wrong.Archive, default));
    }

    private sealed class Transport(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
    }

    [UnixFact]
    public async Task VerifiedUpdateRejectsStaleRetryPreservesUnknownFilesAndRollsBack()
    {
        var root = Directory.CreateTempSubdirectory("TCP 组件 ");
        try
        {
            bool mac = OperatingSystem.IsMacOS();
            var (update, archive) = Fixture(mac);
            using var http = new HttpClient(new Transport(archive));
            var platform = new UnixRoomPlatform(root.FullName, root.FullName, mac, http);
            var session = new LauncherSession();
            var queue = new DesktopJobQueue(title => new DesktopJob(session, title), default);
            var job = platform.UpdateJob(session.Multiplayer, update);
            async Task Run(DesktopJobState expected)
            {
                var item = queue.Enqueue(job);
                await item.Completion.WaitAsync(TimeSpan.FromSeconds(8));
                Assert.Equal(expected, item.State);
            }
            await Run(DesktopJobState.Succeeded);
            Assert.Equal("0.4.3", platform.SelectedVersion);
            Assert.Equal(ComponentHealth.Verified, await platform.VerifyAsync(default));
            Assert.Empty(root.EnumerateFiles("*.pkg"));
            Assert.Empty(root.EnumerateDirectories());
            await Run(DesktopJobState.Failed);
            var executable = root.EnumerateFiles("terracotta-*").Single();
            await File.AppendAllTextAsync(executable.FullName, "unrelated");
            Assert.Equal(ComponentHealth.Invalid, await platform.VerifyAsync(default));
            await Assert.ThrowsAsync<IOException>(() => platform.UninstallAsync(default));
            await platform.UseBundledAsync(default);
            Assert.Equal("0.4.2", platform.SelectedVersion);
            Assert.True(File.Exists(executable.FullName));
            archive[0] ^= 8;
            await Run(DesktopJobState.Failed);
            Assert.Equal("0.4.2", platform.SelectedVersion);
            Assert.Empty(root.EnumerateDirectories());
        }
        finally { root.Delete(true); }
    }

    [UnixFact]
    public async Task PrivateDaemonUsesOnlyItsOwnHandshakeAndCleansUpAfterQuit()
    {
        var root = Directory.CreateTempSubdirectory("陶瓦 本地 ");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            bool mac = OperatingSystem.IsMacOS();
            var program = Path.Combine(root.FullName, "fixture");
            static string Octal(int n) => Convert.ToString(n, 8).PadLeft(3, '0');
            string handshake = mac
                ? $"test \"$1\" = --daemon\nmkdir terracotta\nprintf '\\{Octal(port / 256)}\\{Octal(port % 256)}' >terracotta/terracotta.lock"
                : $"test \"$1\" = --hmcl\nprintf '{{\"port\":{port}}}' > \"$2\"";
            File.WriteAllText(program, "#!/bin/sh\nset -eu\ntest \"$HOME\" = \"$PWD\"\n" + handshake +
                "\nwhile test ! -f quit; do sleep 0.05; done\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            async Task Respond(string route, string json)
            {
                using var request = await listener.AcceptTcpClientAsync(token);
                var stream = request.GetStream();
                using var reader = new StreamReader(stream);
                Assert.StartsWith("GET /" + route + " HTTP/", await reader.ReadLineAsync(token));
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                if (route.StartsWith("panic", StringComparison.Ordinal))
                {
                    var home = root.EnumerateDirectories(".session-*", SearchOption.AllDirectories).Single();
                    File.WriteAllText(Path.Combine(home.FullName, "quit"), "");
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
                    $"Content-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"), token);
            }
            var pending = TerracottaConnection.StartAsync(root.FullName, program, "0.4.2", token);
            await Respond("meta", JsonSerializer.Serialize(new { version = "v0.4.2", target_os = mac ? "macos" : "linux" }));
            var connection = await pending;
            var closing = connection.DisposeAsync();
            await Respond("panic?peaceful=true", "{}");
            await closing;
            Assert.Empty(root.EnumerateDirectories(".session-*", SearchOption.AllDirectories));
        }
        finally { root.Delete(true); }
    }
}
