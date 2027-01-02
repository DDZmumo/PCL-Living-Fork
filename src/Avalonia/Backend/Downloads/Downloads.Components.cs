// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public static partial class Downloads
{
    internal static async Task AddLoader(JObject json, string version, LoaderComponent loader, string root,
        string client, int workers, IProgress<Transfer> progress, CancellationToken token, Action? validate = null, IJavaDiscoverySource? javaSource = null)
    {
        if (!ValidLoader(loader.Version) || !SupportsComponent(version, loader.Name))
            throw new InvalidDataException("加载器名称、版本或目标版本无效。");
        progress.Report(Transfer.Phase("正在获取 " + loader.Name + " 组件"));
        switch (loader.Name)
        {
            case "Fabric":
            case "Quilt":
                bool fabric = loader.Name == "Fabric";
                string meta = fabric ? "https://meta.fabricmc.net/v2/versions/loader/" : QuiltMeta;
                var item = await Json($"{meta}{version}/{loader.Version}/profile/json", token).ConfigureAwait(false);
                if (fabric) ValidateFabricProfile(item, version, loader.Version);
                else if (item.Value<string>("mainClass") != QuiltMain || item.Value<string>("inheritsFrom") != version ||
                    item["libraries"] is not JArray libs || !libs.Select(lib => lib.Value<string>("name"))
                        .Where(name => name?.StartsWith("org.quiltmc:quilt-loader:", StringComparison.Ordinal) == true)
                        .SequenceEqual(["org.quiltmc:quilt-loader:" + loader.Version]))
                    throw new InvalidDataException("Quilt 配置与所选 Minecraft 或加载器版本不符。");
                var profile = (JObject)item;
                await CompleteCoordinates((JArray)profile["libraries"]!, null, workers, token).ConfigureAwait(false);
                if (fabric) json["pcllfFabric"] = loader.Version;
                MergeVersion(json, profile, version);
                break;
            case "LiteLoader":
                await AddLiteLoader(root, json, version, loader.Version, workers, token).ConfigureAwait(false);
                break;
            case "Forge":
            case "NeoForge":
                using (var home = new InstallerHome(root, version))
                {
                    var component = await ForgeProfile(home, loader, json, client, workers, progress, token, javaSource).ConfigureAwait(false);
                    MergeVersion(json, component, version);
                    validate?.Invoke();
                    await home.PublishLibraries(json, token).ConfigureAwait(false);
                }
                break;
            default: throw new IOException("不支持的模组加载器。");
        }
        json["pcllfLoader"] = JObject.FromObject(loader);
    }

    private static async Task AddLiteLoader(string root, JObject game, string version, string loader,
        int workers, CancellationToken token)
    {
        var row = LiteCatalogue.Value[version];
        if (row == null || row.Value<string>("version") != loader || row["libraries"] is not JArray dependencies)
            throw new InvalidDataException("LiteLoader 版本与游戏不兼容。");
        var libs = new JArray(dependencies.Select(item => new JObject { ["name"] = item.Value<string>() }));
        string name = "com.mumfrey:liteloader:" + loader;
        string url = LiteUrl(loader);
        var hash = row.Value<string>("sha1")!;
        var path = MavenLibrary.Coordinate(name);
        await GetAsync(new(url, Child(root, "libraries/" + path), hash, row.Value<long>("size")), token).ConfigureAwait(false);
        await CompleteCoordinates(libs, null, workers, token).ConfigureAwait(false);
        libs.Add(new JObject { ["name"] = name, ["downloads"] = new JObject {
            ["artifact"] = new JObject { ["path"] = path, ["url"] = url, ["sha1"] = hash }
        } });
        MergeVersion(game, new JObject {
            ["libraries"] = libs, ["mainClass"] = "net.minecraft.launchwrapper.Launch", ["inheritsFrom"] = version,
            ["arguments"] = new JObject { ["game"] = new JArray("--tweakClass", LiteTweaker) }
        }, version);
    }

    private static async Task DownloadOptiFine(string name, string target, string sha, CancellationToken token)
    {
        if (!KnownOptiFine().TryGetValue(name, out var expected) || expected != sha)
            throw new InvalidDataException("未找到此 OptiFine 的文件校验记录。");
        // A pinned content address also avoids sending a general-purpose HTTP
        // client through arbitrary redirects returned by the mirror.
        try
        {
            var doc = await TextAsync("https://optifine.net/adloadx?f=" + Uri.EscapeDataString(name), 512 << 10, token)
                .ConfigureAwait(false);
            var match = Regex.Match(doc, @"downloadx\?f=" + Regex.Escape(name) + @"(?:&[a-zA-Z0-9=_-]+)*",
                RegexOptions.NonBacktracking);
            if (match.Success)
            {
                await GetAsync(new("https://optifine.net/" + match.Value, target, sha), token).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        { token.ThrowIfCancellationRequested(); }
        await GetAsync(new("https://bmclapi2.mcsw.io/download/" + sha, target, sha), token).ConfigureAwait(false);
    }

    private static async Task AddOptiFine(string root, JObject game, string version, LoaderComponent? loader,
        string filename, string stage, string client, int workers, IProgress<Transfer> progress, CancellationToken token,
        Action? validate = null, IJavaDiscoverySource? javaSource = null)
    {
        var matches = await OptiFineVersions(version, loader, token).ConfigureAwait(false);
        if (!matches.Any(candidate => candidate.Version == filename) || !KnownOptiFine().TryGetValue(filename, out var hash))
            throw new InvalidDataException("此 OptiFine 与游戏或加载器不兼容，请重新选择。");
        progress.Report(Transfer.Phase("正在下载 OptiFine"));
        if (loader != null)
        {
            await DownloadOptiFine(filename, Child(stage, "mods/" + Leaf(filename)), hash, token).ConfigureAwait(false);
            game["pcllfOptiFine"] = filename;
            return;
        }
        using var home = new InstallerHome(root, version);
        await home.Seed(game, client, token).ConfigureAwait(false);
        await DownloadOptiFine(filename, home.Installer, hash, token).ConfigureAwait(false);
        var java = await InstallerJavaAsync(game["javaVersion"]?.Value<int?>("majorVersion") ?? 8, workers, progress, token, javaSource)
            .ConfigureAwait(false);
        if (!await Valid(new("", home.Installer, hash), home.Installer, token).ConfigureAwait(false))
            throw new IOException("安装前 OptiFine 文件已变化。");
        await RunInstaller(home, java, "OptiFine", progress, token).ConfigureAwait(false);
        var versions = Child(home.Game, "versions");
        var ids = Directory.EnumerateDirectories(versions).Select(Path.GetFileName).OfType<string>()
            .Where(id => id.StartsWith(version + "-OptiFine", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (ids.Length != 1) throw new IOException("未找到唯一的 OptiFine 安装结果。");
        var profile = InstanceService.Read(Child(versions, Leaf(ids[0])), ids[0]);
        if (profile.Value<string>("mainClass") != "net.minecraft.launchwrapper.Launch" || profile["libraries"] is not JArray libraries)
            throw new InvalidDataException("OptiFine 安装结果缺少启动入口。");
        await CompleteCoordinates(libraries, home.Repository, workers, token).ConfigureAwait(false);
        MergeVersion(game, profile, version);
        validate?.Invoke();
        await home.PublishLibraries(game, token).ConfigureAwait(false);
        game["pcllfOptiFine"] = filename;
    }

    internal static DesktopGameProfile InstallationProfile(string root, string name, JObject json)
    {
        var version = new McVersion(name, json);
        var specified = json["pcllfLoader"]?.ToObject<LoaderComponent>();
        var loader = specified?.Name == "Fabric" ? null : specified;
        var instance = new Instance(root, name, version.VanillaName, null)
        {
            Component = loader, OptiFine = version.OptiFine, Fabric = (string?)json["pcllfFabric"]
        };
        var profile = new DesktopGameProfile(instance, json, version);
        _ = profile.MainClass();
        return profile;
    }
}
