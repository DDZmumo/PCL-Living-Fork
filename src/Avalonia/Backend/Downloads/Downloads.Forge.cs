// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public static partial class Downloads
{
    internal static string ForgeInstallerUrl(string game, LoaderComponent loader)
    {
        var entry = ForgeEntry(game, loader);
        if (entry is MinecraftNeoForgeEntry neo) return neo.UrlBase + "-installer.jar";
        var forge = (MinecraftForgeVersionEntry)entry;
        var file = game + "-" + forge.FileVersion;
        return MavenLibrary.Forge + ForgeGroup + file + "/forge-" + file + "-installer.jar";
    }

    private static JObject InstallerJson(ZipArchive jar, string path)
    {
        var entry = jar.GetEntry(path) ?? throw new InvalidDataException("安装器未包含 " + path);
        if (entry.Length is <= 0 or > (8 << 20)) throw new InvalidDataException("安装器清单过大。");
        using var input = entry.Open();
        byte[] bytes = new byte[(int)entry.Length];
        input.ReadExactly(bytes);
        return JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
    }

    internal static Fetch? InstallerFile(string repo, JObject lib)
    {
        if (lib["downloads"]?["artifact"] is not JObject item || item.Value<string>("url") is not { Length: > 0 } url)
            return null; // May be embedded in the installer or produced by its processors.
        var path = MavenLibrary.Coordinate(lib.Value<string>("name") ?? "");
        var uri = Trusted(url);
        if (!MavenLibrary.IsRepository(uri) || item.Value<string>("path") != path ||
            !Uri.UnescapeDataString(url).EndsWith("/" + path, StringComparison.Ordinal) ||
            item.Value<string>("sha1") is not { Length: 40 } sha || !sha.All(Uri.IsHexDigit) ||
            item.Value<long?>("size") is not { } size || size is <= 0 or > (1L << 30))
            throw new InvalidDataException("安装器支持库地址或校验信息无效：" + path);
        return new(uri.AbsoluteUri, Child(repo, path), sha, size);
    }

    private static async Task<JObject> ForgeProfile(InstallerHome home, LoaderComponent loader, JObject vanilla,
        string client, int workers, IProgress<Transfer> progress, CancellationToken token, IJavaDiscoverySource? javaSource)
    {
        string game = home.Version;
        string url = ForgeInstallerUrl(game, loader);
        string hash = await MavenLibrary.ChecksumAsync(url, token).ConfigureAwait(false);
        var fetch = new Fetch(url, home.Installer, hash);
        await GetAsync(fetch, token).ConfigureAwait(false);
        home.Validate();
        await home.Seed(vanilla, client, token).ConfigureAwait(false);
        JObject version, install;
        using (var archive = ZipFile.OpenRead(home.Installer))
        {
            install = InstallerJson(archive, "install_profile.json");
            if (install["install"] is JObject legacy && install["versionInfo"] is JObject old)
            {
                if (loader.Name != "Forge" || legacy.Value<string>("minecraft") != game ||
                    legacy.Value<string>("path") != "net.minecraftforge:forge:" + game + "-" +
                        ((MinecraftForgeVersionEntry)ForgeEntry(game, loader)).FileVersion)
                    throw new InvalidDataException("旧版 Forge 清单与选择的版本不符。");
                string path = MavenLibrary.Coordinate(legacy.Value<string>("path")!);
                var output = Child(home.Repository, path);
                var entry = archive.GetEntry(Leaf(legacy.Value<string>("filePath") ?? "")) ??
                    throw new InvalidDataException("未找到 Forge 安装器内的游戏组件。");
                if (entry.Length is <= 0 or > (128 << 20)) throw new InvalidDataException("Forge 组件大小无效。");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using (var source = entry.Open())
                await using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                    await source.CopyToAsync(target, token).ConfigureAwait(false);
                old["inheritsFrom"] ??= game;
                if (old["libraries"] is not JArray libs || old.Value<string>("inheritsFrom") != game)
                    throw new InvalidDataException("旧版 Forge 游戏信息不完整。");
                await CompleteCoordinates(libs, home.Repository, workers, token).ConfigureAwait(false);
                return old;
            }
            version = InstallerJson(archive, "version.json");
        }
        if (install.Value<string>("minecraft") != game || version.Value<string>("inheritsFrom") != game ||
            install["libraries"] is not JArray processors || version["libraries"] is not JArray libraries ||
            string.IsNullOrEmpty(version.Value<string>("id")) || install.Value<string>("version") != version.Value<string>("id"))
            throw new InvalidDataException("安装器与选择的 Minecraft 版本不符。");

        var inputs = processors.Concat(libraries).OfType<JObject>()
            .Where(lib => LaunchPlan.IncludesLibrary(lib, DesktopTarget.Current))
            .Select(lib => InstallerFile(home.Repository, lib)).OfType<Fetch>().ToList();
        if (install["data"]?["MOJMAPS"]?["client"]?.Value<string>() is { Length: > 0 } mappings &&
            vanilla["downloads"]?["client_mappings"] is JObject clientMap)
        {
            var path = MavenLibrary.Coordinate(mappings.Trim('[', ']'));
            inputs.Add(GameFilePreparation.Official(clientMap, Child(home.Repository, path)));
        }
        await home.SeedLibraries(inputs, workers, progress, token).ConfigureAwait(false);
        int major = vanilla["javaVersion"]?.Value<int?>("majorVersion") ?? 8;
        var java = await InstallerJavaAsync(Math.Max(8, major), workers, progress, token, javaSource).ConfigureAwait(false);
        if (!await Valid(fetch, home.Installer, token).ConfigureAwait(false))
            throw new IOException("安装器已被替换，请重新下载。");
        await RunInstaller(home, java, loader.Name, progress, token).ConfigureAwait(false);
        string versionId = Leaf(version.Value<string>("id")!);
        var actual = InstanceService.Read(Child(home.Game, "versions/" + versionId), versionId);
        if (!JToken.DeepEquals(actual, version)) throw new InvalidDataException("生成的版本信息与安装器清单不符。");
        return version;
    }

    internal static void MergeVersion(JObject vanilla, JObject component, string game)
    {
        if (component.Value<string>("inheritsFrom") != game || component.Value<string>("mainClass") is not { Length: > 0 } main ||
            component["libraries"] is not JArray libs || vanilla["libraries"] is not JArray original)
            throw new InvalidDataException("组件目标或入口无效。");
        vanilla["mainClass"] = main;
        vanilla["libraries"] = new JArray(libs.Concat(original));
        if (component.Value<string>("minecraftArguments") is { Length: > 0 } legacy)
            vanilla["minecraftArguments"] = legacy;
        else if (vanilla.Value<string>("minecraftArguments") is { Length: > 0 } old && component["arguments"]?["game"] is JArray append)
        {
            var tokens = append.Values<string>().OfType<string>().ToArray();
            if (tokens.Length != append.Count || tokens.Any(t => t.Length == 0 || t.Any(char.IsWhiteSpace)))
                throw new InvalidDataException("旧版游戏参数格式无效。");
            vanilla["minecraftArguments"] = old + " " + string.Join(' ', tokens);
        }
        else if (component["arguments"] is JObject arguments)
        {
            foreach (var key in new[] { "jvm", "game" })
                if (arguments[key] is JArray added && vanilla["arguments"]?[key] is JArray current)
                    foreach (var item in added) current.Add(item.DeepClone());
        }
    }

    private static async Task CompleteCoordinates(JArray libs, string? repository, int workers, CancellationToken token)
    {
        if (libs.Count > 512) throw new InvalidDataException("加载器依赖条目过多。");
        await Parallel.ForEachAsync(libs.OfType<JObject>(), new ParallelOptions {
            CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(workers, 1, 8)
        }, async (item, ct) =>
        {
            if (item["downloads"]?["artifact"] != null || item["clientreq"]?.Value<bool>() == false) return;
            var path = MavenLibrary.Coordinate(item.Value<string>("name") ?? "");
            var dir = (item.Value<string>("url") ?? MavenLibrary.Mojang).TrimEnd('/') + "/";
            if (dir == "http://files.minecraftforge.net/maven/" || dir == "https://files.minecraftforge.net/maven/")
                dir = MavenLibrary.Forge;
            string url = dir + path;
            if (!MavenLibrary.IsRepository(Trusted(url))) throw new InvalidDataException("加载器依赖仓库无效。");
            var sha = item.Value<string>("sha1") ?? item["checksums"]?.First?.Value<string>();
            if (repository != null && File.Exists(Child(repository, path)))
            {
                await using var local = File.OpenRead(Child(repository, path));
                sha = Convert.ToHexStringLower(await SHA1.HashDataAsync(local, ct).ConfigureAwait(false));
                url = "";
            }
            else if (sha == null)
            {
                try { sha = await MavenLibrary.ChecksumAsync(url, ct).ConfigureAwait(false); }
                catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound && dir == MavenLibrary.Mojang)
                {
                    url = MavenLibrary.Central + path;
                    sha = await MavenLibrary.ChecksumAsync(url, ct).ConfigureAwait(false);
                }
            }
            if (sha.Length != 40 || !sha.All(Uri.IsHexDigit)) throw new InvalidDataException("支持库缺少 SHA-1 校验值。");
            item["downloads"] = new JObject { ["artifact"] = new JObject { ["url"] = url, ["path"] = path, ["sha1"] = sha } };
        }).ConfigureAwait(false);
    }
}
