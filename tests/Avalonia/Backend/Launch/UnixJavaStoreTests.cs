// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class UnixJavaStoreTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Java 私有 ");
    public void Dispose() => folder.Delete(true);
    private static string Architecture => OperatingSystem.IsMacOS() ? "arm64" : "x64";
    private static JavaRuntimePackage Package => new("aabb", "temurin", "21.0.13+7", 21, Architecture,
        "jre", "release.tar.gz", 999);
    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Requires a Unix file system.";
        }
    }

    private sealed class Catalogue(string system, string architecture) : HttpMessageHandler
    {
        internal string Version = Package.Version;
        internal string Host = "github.com";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object Row(string id, string platform, string cpu, string libc) => new
            {
                id, distribution = "temurin", release_status = "ga", directly_downloadable = true,
                major_version = 21, java_version = Version, filename = Package.FileName, size = Package.Size,
                free_use_in_production = true, operating_system = platform, architecture = cpu, package_type = "jre",
                archive_type = "tar.gz", lib_c_type = libc
            };
            var uri = request.RequestUri!;
            object body;
            if (uri.AbsolutePath.EndsWith("/packages"))
            {
                Assert.Contains("operating_system=" + system, uri.Query);
                Assert.Contains("archive_type=tar.gz", uri.Query);
                if (system == "linux") Assert.Contains("lib_c_type=glibc", uri.Query);
                var rows = new List<object>
                {
                    Row("aabb", system, architecture, system == "linux" ? "glibc" : "libc"),
                    Row("11", "windows", architecture, "glibc"), Row("22", system, "x86", "glibc")
                };
                if (system == "linux") rows.Add(Row("cc", system, architecture, "musl"));
                body = new { result = rows };
            }
            else
            {
                Assert.EndsWith("/ids/aabb", uri.AbsolutePath);
                body = new { result = new[] { new
                {
                    filename = Package.FileName, checksum_type = "sha256", checksum = new string('a', 64),
                    direct_download_uri = $"https://{Host}/adoptium/temurin21-binaries/releases/download/jdk-21.0.13%2B7/{Package.FileName}"
                }}};
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }

    [Theory]
    [InlineData("linux", "x64")]
    [InlineData("macos", "aarch64")]
    public async Task CatalogueRejectsAnotherTargetStaleVersionAndWrongOrigin(string system, string arch)
    {
        var remote = new Catalogue(system, arch);
        using var http = new HttpClient(remote);
        var catalogue = new JavaRuntimeCatalog(http);
        var package = Assert.Single(await catalogue.SearchUnixArchivesAsync(system, 21, arch, "temurin", "jre", default));
        Assert.Equal("github.com", (await catalogue.ResolveUnixArchiveAsync(system, package, default)).DownloadUri.Host);
        remote.Host = "example.invalid";
        await Assert.ThrowsAsync<InvalidDataException>(() => catalogue.ResolveUnixArchiveAsync(system, package, default));
        remote.Host = "github.com";
        remote.Version = "21.0.14+1";
        await Assert.ThrowsAsync<InvalidDataException>(() => catalogue.ResolveUnixArchiveAsync(system, package, default));
        remote.Version = Package.Version;
        await Assert.ThrowsAsync<InvalidDataException>(() => catalogue.ResolveUnixArchiveAsync(system, package with { Size = 1 }, default));
    }

    [Fact]
    public void WrongArchitectureCannotBeInstalled()
    {
        Assert.Throws<InvalidDataException>(() => JavaSettingsDownloads.RequireHostArchitecture(Package with { Architecture = "x86" }));
    }

    private sealed class Probe : IJavaDiscoveryService
    {
        internal int Calls;
        internal string Arch = Architecture;
        internal string RuntimeVersion = "21.0.13+7-LTS";
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
        {
            Calls++;
            Assert.Equal("fixture", File.ReadAllText(path));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            return Task.FromResult(new JavaRuntime(path, 21, Arch) { Version = RuntimeVersion });
        }
    }

    private static byte[] Archive(string link = "release")
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(gzip))
        {
            string prefix = OperatingSystem.IsMacOS() ? "jdk/Contents/Home/" : "jdk/";
            void Write(string name) => tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, prefix + name)
            {
                DataStream = new MemoryStream("fixture"u8.ToArray()),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.SetUser | UnixFileMode.OtherExecute
            });
            Write("release");
            Write("bin/java");
            Write("lib/jspawnhelper");
            tar.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, prefix + "alias") { LinkName = link });
        }
        return bytes.ToArray();
    }

    private Task<JavaRuntime> Install(byte[] bytes, Probe probe, CancellationTokenSource? cancel = null, bool corrupt = false)
    {
        var archive = new JavaRuntimeArchive(new Uri("https://example.invalid/release.tar.gz"),
            corrupt ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(bytes)));
        return new UnixJavaStore(folder.FullName).InstallAsync(Package, path =>
        {
            File.WriteAllBytes(path, bytes);
            cancel?.Cancel();
            return Task.CompletedTask;
        }, archive, probe, new Progress<Transfer>(), cancel?.Token ?? default);
    }

    [UnixFact]
    public async Task VerifiedTarPublishesOnlyAProbedRuntimeAndPreservesChangedFiles()
    {
        var probe = new Probe();
        var runtime = await Install(Archive(), probe);
        var store = new UnixJavaStore(folder.FullName);
        Assert.Equal(runtime.Path, Assert.Single(store.Executables(default)));
        Assert.Equal(Package, store.PackageFor(runtime.Path));
        var home = Directory.GetParent(runtime.Path)!.Parent!.FullName;
        Assert.Equal("release", new FileInfo(Path.Combine(home, "alias")).LinkTarget);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(home, "release")));
        await Assert.ThrowsAsync<IOException>(() => Install(Archive(), probe));
        string extra = Path.Combine(home, "personal");
        File.WriteAllText(extra, "preserve");
        await Assert.ThrowsAsync<IOException>(() => store.UninstallAsync(runtime, default));
        Assert.Equal("preserve", File.ReadAllText(extra));
        File.Delete(extra);
        await store.UninstallAsync(runtime, default);
        Assert.Empty(folder.EnumerateFileSystemInfos());
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task FullArchiveReadsFitTheBandwidthBudget()
    {
        byte[] contents = new byte[256 * 1024 + 7];
        using var input = new MemoryStream(contents);
        using var budget = new DownloadBandwidth().BeginTransfer(default, TimeSpan.FromSeconds(5));
        string target = Path.Combine(folder.FullName, "release.tar.gz");
        await JavaSettingsDownloads.SaveVerified(input, target, contents.Length, Convert.ToHexString(SHA256.HashData(contents)),
            new Progress<Transfer>(), budget.Token, budget);
        Assert.Equal(contents.Length, new FileInfo(target).Length);
    }

    [UnixFact]
    public async Task DifferentBuildOfSameVersionCannotBePublished()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Archive(), new Probe { RuntimeVersion = "21.0.13+1-LTS" }));
        Assert.Empty(folder.EnumerateFileSystemInfos());
    }

    [UnixFact]
    public async Task CancelBadLinkDigestAndProbeCannotPublish()
    {
        var probe = new Probe();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(Archive(), probe, cancel));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Archive(), probe, corrupt: true));
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Archive("../../../../outside"), probe));
        Assert.Equal(0, probe.Calls);
        probe.Arch = "x86";
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Archive(), probe));
        Assert.Empty(folder.EnumerateFileSystemInfos());
        Assert.Equal(1, probe.Calls);
    }
}
