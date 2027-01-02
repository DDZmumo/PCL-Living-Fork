// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.MMCC.Core;

namespace PCLLF.Desktop.TestFixtures;

internal static class ManagedInstanceFixture
{
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected network request.");
    }

    internal static readonly byte[] Index = "{\"objects\":{}}"u8.ToArray();

    internal static string CreateArchive(string root, bool command = false, byte[]? testJar = null, bool revised = false)
    {
        var zipPath = Path.Combine(root, revised ? "second.zip" : "fixture.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry("pack/" + name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            Add("mmc-pack.json", """{"formatVersion":1,"components":[{"uid":"net.minecraft","version":"1.7.10","important":true},{"uid":"fixture.custom","version":"1"}]}""");
            Add("instance.cfg", "name=Fixture\n" + (command ? "OverrideCommands=true\nPreLaunchCommand=fixture-template-only\n" : ""));
            Add("patches/net.minecraft.json", $$"""{"formatVersion":1,"uid":"net.minecraft","version":"1.7.10","mainClass":"fixture.Base","mainJar":{"name":"fixture:game:1","MMC-hint":"local","MMC-filename":"game.jar"},"assetIndex":{"id":"fixture","url":"https://files.invalid/index.json","sha1":"{{Convert.ToHexStringLower(SHA1.HashData(Index))}}","size":{{Index.Length}}},"compatibleJavaMajors":[8,21]}""");
            Add("patches/fixture.custom.json", """{"formatVersion":1,"uid":"fixture.custom","version":"1","mainClass":"fixture.Custom","+jvmArgs":["-Dfixture=1"]}""");
            if (testJar == null) Add("libraries/game.jar", "fixture bytes only");
            else
            {
                using var output = zip.CreateEntry("pack/libraries/game.jar").Open();
                output.Write(testJar);
            }
            Add("minecraft/config/test.cfg", revised ? "revision 2" : "fixture");
            if (revised) Add("minecraft/config/new.cfg", "added");
        }
        return zipPath;
    }

    // No real pack, Java, executable, profile or network. The source includes an
    // inert command *template* only in the admission refusal test.
    internal static async Task<ManagedView> Publish(string root, bool command = false, int javaMajor = 8)
    {
        string folder = Path.Combine(root, "versions", "fixture");
        if (Directory.Exists(folder)) throw new IOException("Expected an empty fixture location.");
        var zipPath = CreateArchive(root, command);
        using var client = new HttpClient(new Offline());
        var backend = new MmcInstanceBackend<MmcArtifactDownloadSpec>(
            new(Path.Combine(root, "metadata"), new("https://metadata.invalid/"), client),
            new(Path.Combine(root, "libraries"), Path.Combine(root, "assets"), Path.Combine(root, "sources")), file => file,
            async (files, ct) =>
            {
                var file = files.Single();
                if (file.Artifact.Role != MmcArtifactRole.AssetIndex) throw new IOException("Unexpected fixture asset.");
                await File.WriteAllBytesAsync(file.DownloadPath, Index, ct);
            });
        var result = await backend.ImportAsync(new(zipPath, folder, "fixture", new("windows", "x86_64", javaMajor)));
        if (result.Status != MmcInstanceBackendStatus.Succeeded) throw new IOException(result.Failure);
        var instance = new Instance(root, "fixture", "1.7.10", null) { ManagedId = result.Definition!.InstanceId };
        var view = ManagedInstances.Read(instance, default);
        if (view.Status != ManagedStatus.Consistent) throw new IOException("Fixture was not published.");
        return view;
    }
}
