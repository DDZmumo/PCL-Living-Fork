// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed partial class BundleTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pcllf-bundle 发布-").FullName;
    private string Distribution => Path.Combine(root, "launcher");
    private string Output => Path.Combine(root, "share.zip");
    private static readonly IProgress<Transfer> Silent = new Progress<Transfer>();
    private sealed class Observer(Action<Transfer> report) : IProgress<Transfer>
    {
        public void Report(Transfer value) => report(value);
    }

    public void Dispose() => Directory.Delete(root, true);

    private static string Put(string root, string name, string body = "fixture")
    {
        string file = LibraryFiles.Child(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, body);
        return file;
    }

    private ExportCatalog Catalog()
    {
        var game = new Instance(root, "Local", "1.20.1", null) { Isolated = true };
        Put(game.Data, "mods/approved.jar");
        Put(game.Data, "saves/Personal/level.dat");
        Put(game.Data, "logs/latest.log", "private");
        Put(game.Data, "config/token.json", """{"refreshToken":"private"}""");
        Put(game.Data, "PCL/Setup.ini", "LoginMsJson:private");
        return ExportCatalog.Scan(game, default);
    }

    private StandalonePayload Fixture(string rid = "win-x64")
    {
        string host = StandalonePayload.Entry(rid);
        string assembly = rid == "win-x64" ? "PCLLF.Desktop.Windows" : host;
        var names = new[] { host, assembly + ".dll", assembly + ".deps.json", assembly + ".runtimeconfig.json",
            "PCLLF.Desktop.Backend.dll", "PCLLF.Avalonia.Modern.dll", "PCLCS.dll", "Avalonia.Base.dll",
            "System.Private.CoreLib.dll", rid == "win-x64" ? "coreclr.dll" : "libcoreclr.so",
            "LICENCE", "LICENSE-MPL-2.0.txt", "NOTICE.md", "THIRD-PARTY-NOTICES.md", "install.py",
            "licenses/THIRD-PARTY-NOTICES.txt", "licenses/HarmonyOS-Sans.txt", "licenses/manifest.json" };
        bool mac = rid == "osx-arm64";
        string app = mac ? Path.Combine(Distribution, "Preview.app") : Distribution;
        string runtime = mac ? Path.Combine(app, "Contents", "MacOS") : app;
        if (mac)
        {
            names = names.Select(name => name.StartsWith("licenses/", StringComparison.Ordinal) ||
                name is "NOTICE.md" or "LICENCE" or "LICENSE-MPL-2.0.txt" or "THIRD-PARTY-NOTICES.md" or "install.py"
                    ? "Contents/Resources/" + name : "Contents/MacOS/" + name.Replace(".so", ".dylib"))
                .Concat(["Contents/Info.plist", "Contents/Resources/PCLLF.icns", "Contents/MacOS/libAvaloniaNative.dylib",
                    "Contents/MacOS/libhostfxr.dylib"]).ToArray();
        }
        var files = names.ToDictionary(name => name, name =>
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Put(app, name)))));
        Put(runtime, "preview.json", JsonConvert.SerializeObject(new
            { product = "org.pcllf.ModernPreview", channel = "preview", rid, mode = mac ? "app" : "standalone", files }));
        Put(runtime, "settings.json", "private");
        Put(runtime, "logs/local.log", "private");
        return new(runtime, rid);
    }

    private async Task CheckOnlyPublicFiles(ZipArchive content)
    {
        Assert.Equal(new[] { "modrinth.index.json", "overrides/PCL/Setup.ini", "overrides/mods/approved.jar" },
            content.Entries.Select(entry => entry.FullName));
        foreach (var entry in content.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            string text = await reader.ReadToEndAsync();
            Assert.DoesNotContain(root, text);
            Assert.DoesNotContain("private", text);
        }
    }

    private sealed class PackagedHostFactAttribute : FactAttribute
    {
        public PackagedHostFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_TEST_PAYLOAD")) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_TEST_BUNDLES")))
                Skip = "Invoked by the installed-package check in an isolated temporary directory.";
        }
    }

    [PackagedHostFact]
    public async Task ExportInstalledPreviewInAllThreeModes()
    {
        string rid = Assert.IsType<string>(StandalonePayload.CurrentRid);
        var payload = new StandalonePayload(Environment.GetEnvironmentVariable("PCLLF_TEST_PAYLOAD")!, rid);
        string destination = Environment.GetEnvironmentVariable("PCLLF_TEST_BUNDLES")!;
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        var catalog = Catalog();
        string[] selected = catalog.Items.Where(item => item.Default).Select(item => item.Key).ToArray();
        foreach (var mode in Enum.GetValues<ExportDelivery>())
        {
            var options = new ExportOptions("测试世界", "1", Delivery: mode);
            string path = Path.Combine(destination, mode + ".zip");
            if (mode == ExportDelivery.Content)
            {
                await catalog.WriteAsync(path, options, selected, Silent, default);
                using var zip = ZipFile.OpenRead(path);
                await CheckOnlyPublicFiles(zip);
                continue;
            }
            await catalog.WriteBundleAsync(path, options, selected, Silent, default, payload);
            string target = Path.Combine(destination, mode.ToString());
            ZipFile.ExtractToDirectory(path, target);
            string app = Path.Combine(target, "PCLLF");
            string runtime = PackRuntime(app, rid);
            var bundle = Assert.IsType<DesktopBundle>(DesktopBundle.Read(runtime, rid));
            if (rid == "osx-arm64")
            {
                var original = Environment.GetEnvironmentVariable("PCLLF_TEST_PAYLOAD")!;
                Assert.Equal(File.ReadAllBytes(Path.Combine(original, "preview.json")),
                    File.ReadAllBytes(Path.Combine(runtime, "preview.json")));
                Assert.False(Directory.Exists(Path.Combine(runtime, DesktopBundle.Folder)));
            }
            Assert.Equal(mode == ExportDelivery.Restricted, bundle.Restricted);
            using var buffer = new MemoryStream();
            await bundle.CopyVerifiedAsync(buffer, Silent, default);
            buffer.Position = 0;
            using var content = new ZipArchive(buffer);
            await CheckOnlyPublicFiles(content);
        }
        Assert.Empty(Directory.EnumerateFiles(destination, "*.partial"));
    }

    private static string PackRuntime(string root, string rid) => rid == "osx-arm64"
        ? Path.Combine(root, StandalonePayload.PackApp, "Contents", "MacOS") : root;

    [Fact]
    public async Task MacPackCompanionCannotCaptureAnOrdinaryAppOrStripSigningFiles()
    {
        const string rid = "osx-arm64";
        var payload = Fixture(rid);
        Put(Distribution, DesktopBundle.Folder + "/bundle.json", "foreign");
        string normal = Path.Combine(Distribution, "Preview.app", "Contents", "MacOS");
        Assert.Null(DesktopBundle.Read(normal, rid));
        Put(Distribution, "Preview.app/Contents/_CodeSignature/CodeResources", "fixture");
        using var stream = new MemoryStream();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        await Assert.ThrowsAsync<InvalidDataException>(() => payload.VerifyAsync(zip, Silent, default));
        Directory.Move(Path.Combine(Distribution, "Preview.app"), Path.Combine(Distribution, StandalonePayload.PackApp));
        Directory.Delete(Path.Combine(Distribution, DesktopBundle.Folder), true);
        Assert.Throws<IOException>(() => DesktopBundle.Read(PackRuntime(Distribution, rid), rid));
    }

    [Theory]
    [InlineData("osx-arm64", ExportDelivery.Restricted)]
    [InlineData("win-x64", ExportDelivery.Launcher)]
    [InlineData("win-x64", ExportDelivery.Restricted)]
    [InlineData("linux-x64", ExportDelivery.Restricted)]
    public async Task BundleRoundTripsOnlyReviewedPayloadAndTypedPolicy(string rid, ExportDelivery delivery)
    {
        var rules = new ModpackPolicy { [PackFeature.Java] = PackAccess.ReadOnly };
        var options = new ExportOptions("测试世界", "1", Delivery: delivery, Policy: rules.Serialize());
        var catalog = Catalog();
        string[] selected = catalog.Items.Where(item => item.Default).Select(item => item.Key).ToArray();
        var config = Path.Combine(root, "selection.txt");
        catalog.SaveConfiguration(config, new(options, false, selected), default);
        var loaded = catalog.ReadConfiguration(config, default);
        Assert.True(loaded.Zip);
        Assert.Equal(delivery, loaded.Options.Delivery);
        await catalog.WriteBundleAsync(Output, loaded.Options, loaded.Selection, Silent, default, Fixture(rid));
        string target = Path.Combine(root, "新目录");
        ZipFile.ExtractToDirectory(Output, target);
        string app = Path.Combine(target, "PCLLF");
        string runtime = PackRuntime(app, rid);
        var bundle = Assert.IsType<DesktopBundle>(DesktopBundle.Read(runtime, rid));
        Assert.True(File.Exists(Path.Combine(runtime, bundle.Entry)));
        if (rid == "osx-arm64")
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(Distribution, "Preview.app", "Contents", "MacOS", "preview.json")),
                File.ReadAllBytes(Path.Combine(runtime, "preview.json")));
            Assert.False(File.Exists(Path.Combine(runtime, "settings.json")));
            Assert.False(Directory.Exists(Path.Combine(runtime, "logs")));
            Assert.True(File.Exists(Path.Combine(app, StandalonePayload.PackApp, "Contents", "Resources", "licenses", "manifest.json")));
        }
        Assert.Equal(delivery == ExportDelivery.Restricted, bundle.Restricted);
        if (bundle.Restricted) Assert.Equal(PackAccess.ReadOnly, bundle.ReadRules()![PackFeature.Java]);
        Assert.False(File.Exists(Path.Combine(app, "settings.json")));
        Assert.False(File.Exists(Path.Combine(app, "install.py")));
        Assert.False(Directory.Exists(Path.Combine(app, "logs")));
        var marker = Path.Combine(app, DesktopBundle.Folder, DesktopBundle.Descriptor);
        Assert.DoesNotContain(root, File.ReadAllText(marker));
        using var buffer = new MemoryStream();
        await bundle.CopyVerifiedAsync(buffer, Silent, default);
        buffer.Position = 0;
        using var content = new ZipArchive(buffer);
        await CheckOnlyPublicFiles(content);
        Put(app, DesktopBundle.Folder + "/" + DesktopBundle.Archive, "tamper");
        await Assert.ThrowsAsync<InvalidDataException>(() => bundle.CopyVerifiedAsync(Stream.Null, Silent, default));
        Put(app, DesktopBundle.Folder + "/" + ModpackPolicy.FileName, "{}");
        Assert.Throws<InvalidDataException>(() => DesktopBundle.Read(runtime, rid));
    }

    [Theory]
    [InlineData("logs/local.log")]
    [InlineData("../passwords.dll")]
    [InlineData("profile.json")]
    [InlineData("C:/system.dll")]
    [InlineData("licenses/../../data.txt")]
    [InlineData("Avalonia.BASE.dll")]
    public void RejectsForeignAndAmbiguousDistributionFiles(string name)
    {
        Fixture();
        string path = Path.Combine(Distribution, "preview.json");
        var manifest = JObject.Parse(File.ReadAllText(path));
        manifest["files"]![name] = new string('0', 64);
        File.WriteAllText(path, manifest.ToString());
        Assert.Throws<InvalidDataException>(() => new StandalonePayload(Distribution, "win-x64"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrSourceReplacementLeavesNoArchives(bool cancel)
    {
        var payload = Fixture();
        var catalog = Catalog();
        using var stop = new CancellationTokenSource();
        if (!cancel) Put(Distribution, "PCLCS.dll", "changed");
        var report = new Observer(t => { if (cancel && t.Label == "校验随包启动器") stop.Cancel(); });
        var failure = await Record.ExceptionAsync(() => catalog.WriteBundleAsync(Output,
            new("Pack", "1", Delivery: ExportDelivery.Restricted), [], report, stop.Token, payload));
        if (cancel) Assert.IsAssignableFrom<OperationCanceledException>(failure);
        else Assert.IsType<InvalidDataException>(failure);
        Assert.Empty(Directory.EnumerateFiles(root));
    }
}
