// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Text;
using JsonSerializer = System.Text.Json.JsonSerializer;
using PCLCS;

internal static class JavaInstallerChecks {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("Java updates match distribution, major, architecture, type and build", Compare);
        yield return ("Java updates recheck replacements at the same path", () => ReplacedRuntime().GetAwaiter().GetResult());
        yield return ("MSI resolves the exact installer and its own metadata", () => Catalog().GetAwaiter().GetResult());
        yield return ("Zulu MSI checksum is bound to the exact Azul CDN asset", () => Zulu().GetAwaiter().GetResult());
        yield return ("MSI publication requires verification and explicit consent", () => Save().GetAwaiter().GetResult());
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_MSI_SAMPLE") is { Length: > 0 } path && OperatingSystem.IsWindows())
            yield return ("real MSI signer and cross-vendor rejection, no installation", () => Signer(path));
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_MSI_CATALOG") == "1")
            yield return ("live official Foojay installer metadata without installation", () => Live().GetAwaiter().GetResult());
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_JAVA_UPDATE_FOLDER") is { Length: > 0 } folders)
            yield return ("check installed Java with legacy cache metadata", () => CheckInstalled(folders).GetAwaiter().GetResult());
    }

    private static void Check(bool ok, string detail) { if (!ok) throw new Exception(detail); }
    private static async Task Reject<T>(Func<Task> action) where T : Exception {
        try { await action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static JavaRuntimePackage Msi => new("aabb", "temurin", "21.0.12+7", 21, "x64", "jdk", "OpenJDK21U-jdk_x64_windows_hotspot_21.0.12_7.msi", 8);
    private static string Url => "https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.12%2B7/" + Msi.FileName;
    private static readonly byte[] Bytes = Encoding.ASCII.GetBytes("fixture!");
    private static JavaRuntimeArchive Archive => new(new Uri(Url), Convert.ToHexString(SHA256.HashData(Bytes)));

    private static void Compare() {
        var p = Msi with { FileName = "jdk.zip" };
        JavaUpdateState Status(string current, params JavaRuntimePackage[] rows) =>
            JavaRuntimeCatalog.CompareUpdates("temurin", "x64", "jdk", current, rows).State;
        Check(Status("21.0.11+35-LTS", p) == JavaUpdateState.Available && Status("21.0.12+2", p) == JavaUpdateState.Available, "Version or build comparison.");
        Check(Status("21.0.12+7", p) == JavaUpdateState.Current && Status("21.0.13", p) == JavaUpdateState.Current, "Offered a downgrade.");
        Check(Status("21.0.12", p) == JavaUpdateState.Unknown && Status("21-ea", p) == JavaUpdateState.Unknown, "Unconfirmed build reported as current.");
        Check(Status("21.0.10", p with { Distribution = "zulu" }, p with { Architecture = "arm64" }, p with { PackageType = "jre" },
            p with { MajorVersion = 25 }, p with { Version = "25.0.1" }) == JavaUpdateState.NoPackage, "Mixed release lines.");
        Check(Status("1.8.0_471-b01", p with { Version = "8.0.472+2", MajorVersion = 8 }) == JavaUpdateState.Available, "Old Java 8 spelling.");
        Check(Status("26.0.2+10-55", p with { Version = "26.0.2+10", MajorVersion = 26 }) == JavaUpdateState.Current &&
            Status("24.0.1+9-30", p with { Version = "24.0.2+12", MajorVersion = 24 }) == JavaUpdateState.Available,
            "A stable vendor build suffix prevented the version check.");
        var patch = p with { Version = "17.0.21.0.3+1", MajorVersion = 17 };
        Check(Status("17.0.21.0.3+1-LTS-2", patch) == JavaUpdateState.Current &&
            Status("17.0.21.0.2+15-LTS-2", patch) == JavaUpdateState.Available &&
            Status("17.0.21.0.4+1-LTS-2", patch) == JavaUpdateState.Current &&
            Status("17.0.21.0.3-ea+1", patch) == JavaUpdateState.Unknown, "Lost an extended patch or accepted a preview.");
    }
    private sealed class Handler(Func<Uri, byte[]> output) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(output(req.RequestUri!)), RequestMessage = req });
        }
    }
    private static async Task ReplacedRuntime() {
        string path = Path.Combine(Path.GetTempPath(), "lf-java-update-" + Guid.NewGuid().ToString("N"));
        var cached = new Java(path);
        var folder = Directory.CreateDirectory(cached.Folder);
        int queries = 0;
        using var client = new HttpClient(new Handler(uri => {
            queries++;
            Check(uri.Query.Contains("version=17&"), "Queried the wrong Java release.");
            return JsonSerializer.SerializeToUtf8Bytes(new { result = new[] {
                new { id = "aa", operating_system = "windows", architecture = "x64", distribution = "temurin",
                    archive_type = "zip", package_type = "jdk", release_status = "ga", directly_downloadable = true,
                    free_use_in_production = true, major_version = 17, java_version = "17.0.15+6", filename = "jdk.zip", size = 42 } } });
        }));
        var catalog = new JavaRuntimeCatalog(client);
        void Replace(string version, string vendor = "Eclipse Adoptium", string architecture = "amd64") => File.WriteAllText(cached.JavaExePath, $$"""
            openjdk version "{{version}}"
            java.runtime.version = {{version}}+6-LTS
            java.vendor = {{vendor}}
            os.arch = {{architecture}}
            sun.arch.data.model = 64
            """);
        async Task CheckChanged(string field) {
            var changed = await catalog.CheckUpdateAsync(cached, default, File.ReadAllTextAsync);
            Check(changed is { State: JavaUpdateState.Unknown, Package: null } && queries == 0,
                $"Queried updates for an old Java row after a {field} change.");
        }
        try {
            string compiler = Path.Combine(cached.Folder, "javac.exe");
            File.WriteAllText(compiler, "fixture");
            Directory.CreateDirectory(Path.Combine(cached.Folder, "server"));
            File.WriteAllText(Path.Combine(cached.Folder, "server", "jvm.dll"), "fixture");
            Replace("17.0.8");
            Check(await cached.CheckForDiscoveryAsync(default, File.ReadAllTextAsync), "Initial discovery failed.");
            Replace("21.0.12");
            await CheckChanged("major version");
            Replace("17.0.8", vendor: "Microsoft");
            await CheckChanged("distribution");
            Replace("17.0.8", architecture: "aarch64");
            await CheckChanged("CPU architecture");
            Replace("17.0.8");
            File.Delete(compiler);
            await CheckChanged("JDK to JRE");
            File.WriteAllText(compiler, "fixture");
            Replace("17.0.15");
            var current = await catalog.CheckUpdateAsync(cached, default, File.ReadAllTextAsync);
            Check(current.State == JavaUpdateState.Current && queries == 1, "Ignored an in-place patch update.");
            Check(cached.RuntimeVersion == "17.0.8+6-LTS" && cached.Distribution == "Eclipse Temurin" &&
                cached.Architecture == "x64" && cached.PackageType == "jdk", "The update check changed the selected launch runtime.");
            var legacy = new Java(path, cached.Version);
            var recovered = await catalog.CheckUpdateAsync(legacy, default, File.ReadAllTextAsync);
            Check(recovered.State == JavaUpdateState.Current && queries == 2, "An incomplete cache could not recover missing metadata.");
        } finally { folder.Delete(recursive: true); }
    }

    private static async Task Catalog() {
        var p = Msi;
        var zip = p with { Id = "acca", FileName = Path.ChangeExtension(p.FileName, ".zip") };
        string link = Url, version = p.Version;
        using var client = new HttpClient(new Handler(uri => {
            if (uri.AbsolutePath.EndsWith("/packages")) {
                Check(uri.Query.Contains("archive_type=msi"), "Wrong archive filter.");
                return JsonSerializer.SerializeToUtf8Bytes(new { result = new[] {
                    new { id = p.Id, operating_system = "windows", architecture = "x64", distribution = p.Distribution,
                        archive_type = "msi", package_type = "jdk", release_status = "ga", directly_downloadable = true,
                        free_use_in_production = true, major_version = 21, java_version = version, filename = p.FileName, size = p.Size } } });
            }
            Check(uri.AbsolutePath.EndsWith("/ids/" + p.Id), "Resolved the ZIP id instead of the MSI.");
            return JsonSerializer.SerializeToUtf8Bytes(new { result = new[] {
                new { filename = p.FileName, direct_download_uri = link, checksum_type = "sha256", checksum = Archive.Sha256 } } });
        }));
        var catalog = new JavaRuntimeCatalog(client);
        var match = await catalog.ResolveInstallerAsync(zip, default);
        Check(match.Package == p && match.Archive.DownloadUri.AbsoluteUri == Url, "Wrong installer selected.");
        link = Url.Replace("adoptium", "unrelated");
        await Reject<InvalidDataException>(() => catalog.ResolveInstallerAsync(zip, default));
        link = Url;
        version = "21.0.12+8";
        await Reject<InvalidDataException>(() => catalog.ResolveInstallerAsync(zip, default));
        await Reject<ArgumentException>(() => catalog.ResolveAsync(p, default));
        Check(!JavaRuntimeCatalog.OfficialInstaller(p, new Uri(Url.Replace("github.com", "github.com.invalid"))) &&
            !JavaRuntimeCatalog.OfficialInstaller(p, new Uri(Url.Replace("https:", "http:"))), "Installer origin did not fail closed.");
    }

    private static async Task Zulu() {
        var zip = Msi with { Distribution = "zulu", FileName = "zulu21-ca-jdk21.0.12-win_x64.zip" };
        string file = Path.ChangeExtension(zip.FileName, ".msi");
        string url = "https://cdn.azul.com/zulu/bin/" + file;
        string exact = url;
        using var client = new HttpClient(new Handler(uri => {
            if (uri.Host == "api.azul.com") {
                Check(uri.Query.Contains("java_version=21.0.12&") && uri.Query.Contains("include_fields=sha256_hash"), "Wrong Azul query.");
                return JsonSerializer.SerializeToUtf8Bytes(new[] {
                    new { name = "other.msi", download_url = url, sha256_hash = new string('0', 64) },
                    new { name = file, download_url = exact, sha256_hash = Archive.Sha256 } });
            }
            if (uri.AbsolutePath.EndsWith("/packages"))
                return JsonSerializer.SerializeToUtf8Bytes(new { result = new[] {
                    new { id = "aabbcc", operating_system = "windows", architecture = "x64", distribution = "zulu",
                        archive_type = "msi", package_type = "jdk", release_status = "ga", directly_downloadable = true,
                        free_use_in_production = true, major_version = 21, java_version = zip.Version, filename = file, size = zip.Size } } });
            return JsonSerializer.SerializeToUtf8Bytes(new { result = new[] { new { filename = file, direct_download_uri = url } } });
        }));
        var catalog = new JavaRuntimeCatalog(client);
        Check((await catalog.ResolveInstallerAsync(zip, default)).Archive.Sha256 == Archive.Sha256.ToLowerInvariant(), "Wrong Azul hash.");
        exact = "https://cdn.azul.com/other/" + file;
        await Reject<InvalidDataException>(() => catalog.ResolveInstallerAsync(zip, default));
    }

    private static async Task Save() {
        var scratch = Directory.CreateTempSubdirectory("lf-msi-");
        string root = scratch.FullName;
        using var client = new HttpClient(new Handler(_ => Bytes));
        var store = new JavaWindowsInstaller(client);
        string target = Path.Combine(root, Msi.FileName);
        int ran = 0, verified = 0, exitCode = 0;
        bool badSignature = false;
        Task<JavaWindowsInstaller.Result> Publish(bool install, JavaRuntimeArchive? archive = null, CancellationToken token = default,
            Action<Action>? commit = null) => store.SaveCoreAsync(Msi, archive ?? Archive, root, install, commit ?? (run => run()), _ => {}, token,
            (file, vendor) => {
                verified++;
                if (badSignature) throw new InvalidDataException("No signature.");
                Check(Path.GetExtension(file) == ".msi" && File.ReadAllBytes(file).SequenceEqual(Bytes) && vendor == "temurin", "Wrong file verified.");
            }, start => {
                ran++;
                Check(start.ArgumentList.SequenceEqual(new[] { "/i", target, "/qn", "/norestart" }) &&
                    Path.GetFileName(start.FileName) == "msiexec.exe" && start.Verb == "runas" && start.UseShellExecute, "Unexpected command.");
                return exitCode;
            });
        try {
            await Reject<InvalidDataException>(() => Publish(true, Archive with { Sha256 = new string('0', 64) }));
            Check(verified == 0 && !Directory.EnumerateFileSystemEntries(root).Any(), "Bad checksum published a file.");
            badSignature = true;
            await Reject<InvalidDataException>(() => Publish(true));
            badSignature = false;
            await Reject<OperationCanceledException>(() => Publish(true, token: new CancellationToken(true)));
            Check(ran == 0 && !Directory.EnumerateFileSystemEntries(root).Any(), "Untrusted or canceled install ran.");
            var manual = await Publish(false);
            Check(!manual.Installed && File.ReadAllBytes(target).SequenceEqual(Bytes) && ran == 0, "Download only ran the installer.");
            await Reject<IOException>(() => Publish(true));
            Check(ran == 0 && File.ReadAllBytes(target).SequenceEqual(Bytes), "Existing file was replaced.");
            File.Delete(target);
            await Reject<IOException>(() => Publish(true, commit: publish => { File.WriteAllText(target, "user"); publish(); }));
            Check(File.ReadAllText(target) == "user" && ran == 0, "Late file creation was overwritten.");
            File.Delete(target);
            exitCode = 3010;
            var result = await Publish(true);
            Check(result.Installed && result.RestartRequired && ran == 1, "Reboot-required installation was misreported.");
            File.Delete(target);
            exitCode = 1603;
            await Reject<IOException>(() => Publish(true));
            Check(ran == 2 && File.Exists(target), "Failed installer lost the desktop file.");
        } finally { File.Delete(target); scratch.Delete(); }
    }
    private static void Signer(string path) {
        WindowsInstallerTrust.Verify(path, "temurin");
        try { WindowsInstallerTrust.Verify(path, "microsoft"); } catch (InvalidDataException) { return; }
        throw new InvalidDataException("Cross-vendor signature accepted.");
    }
    private static async Task CheckInstalled(string folders) {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        var catalog = new JavaRuntimeCatalog(client);
        foreach (string bin in folders.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
            Check(Path.IsPathFullyQualified(bin) && File.Exists(Path.Combine(bin, "java.exe")), "Expected an installed Java bin folder.");
            var installed = new Java(bin);
            Check(await installed.CheckAsync(), "Installed Java did not report its version.");
            var legacy = new Java(bin, installed.Version);
            var result = await catalog.CheckUpdateAsync(legacy, default);
            Console.WriteLine($"Local Java update: {installed.Distribution} {installed.RuntimeVersion} {installed.PackageType} => {result.State} {result.Package?.Version}");
            Check(legacy.RuntimeVersion == null && legacy.PackageType == null, "The check mutated the launch runtime.");
            Check(result.State != JavaUpdateState.Unknown, "Legacy fields prevented checking this runtime.");
        }
    }

    private static async Task Live() {
        using var client = new HttpClient();
        var catalog = new JavaRuntimeCatalog(client);
        foreach (var vendor in new[] { "temurin", "zulu" }) {
            var zip = (await catalog.SearchAsync(21, "x64", vendor, "jdk", default)).First();
            var msi = await catalog.ResolveInstallerAsync(zip, default);
            Check(msi.Package.FileName.EndsWith(".msi") && msi.Archive.HasValidChecksum && msi.Package.Version == zip.Version &&
                msi.Package.Id != zip.Id, "Wrong MSI metadata for " + zip.FileName);
        }
    }
}
