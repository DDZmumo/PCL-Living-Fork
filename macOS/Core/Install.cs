// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string VersionManifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string FabricMeta = "https://meta.fabricmc.net/v2/versions/loader/";

    private static async Task<JObject[]> InstallCatalog(CancellationToken token) {
        var manifest = InstallJson(await InstallText(VersionManifest, token));
        if (manifest["versions"] is not JArray versions) throw new InvalidDataException("无法读取 Minecraft 版本列表。");
        // 1.19-pre1 was the first profile with macOS ARM64 natives. Check the actual
        // libraries as well before installing, including for experimental snapshots.
        return versions.OfType<JObject>().Where(v =>
            v.Value<string>("type") is "release" or "snapshot" &&
            DateTimeOffset.TryParse(v.Value<string>("releaseTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var release) && release.UtcDateTime >= new DateTime(2022, 5, 18)).ToArray();
    }

    static async Task<object> Catalog(JObject input, CancellationToken token) {
        var entries = await InstallCatalog(token);
        return new { versions = entries.Select(v => new {
            id = v.Value<string>("id"), type = v.Value<string>("type"), date = v.Value<string>("releaseTime")![..10]
        }).ToArray() };
    }

    private static async Task<JObject> InstallProfile(string version, string id, bool fabric,
        string? loaderVersion, CancellationToken token) {
        Report("读取 Minecraft 版本清单", 0.01);
        var entry = (await InstallCatalog(token)).SingleOrDefault(v => v.Value<string>("id") == version)
            ?? throw new IOException("请选择支持 Apple 芯片的 Minecraft 版本（1.19 起）。");
        string text = await InstallText(entry.Value<string>("url") ?? "", token, InstallDigest(entry.Value<string>("sha1")));
        if (InstallJson(text) is not JObject profile || profile.Value<string>("id") != version ||
            profile.Value<string>("mainClass") != VanillaMain || profile["libraries"] is not JArray libraries ||
            profile["arguments"] is not JObject arguments || arguments["game"] is not JArray || arguments["jvm"] is not JArray)
            throw new InvalidDataException("Minecraft 版本清单缺少完整的启动参数。");
        profile["id"] = id;
        profile["clientVersion"] = version;

        if (fabric) {
            Report("读取 Fabric Loader 配置", 0.025);
            string baseUrl = FabricMeta + Uri.EscapeDataString(version);
            if (loaderVersion == null) {
                var releases = InstallJson(await InstallText(baseUrl + "?limit=20", token));
                loaderVersion = releases.Select(v => v["loader"]).FirstOrDefault(v => v?.Value<bool>("stable") == true)
                    ?.Value<string>("version") ?? throw new IOException("此版本暂时没有稳定的 Fabric Loader。");
            }
            string url = $"{baseUrl}/{Uri.EscapeDataString(Name(loaderVersion))}/profile/json";
            var loader = InstallJson(await InstallText(url, token));
            if (loader.Value<string>("inheritsFrom") != version || loader.Value<string>("mainClass") != FabricMain ||
                loader["libraries"] is not JArray extra || !extra.Any(lib =>
                    lib.Value<string>("name") == "net.fabricmc:fabric-loader:" + loaderVersion))
                throw new InvalidDataException("Fabric 配置与所选游戏版本不匹配。");
            foreach (JObject lib in MacLibraries((JObject)loader)) {
                await CompleteFabricLibrary(lib, token);
                libraries.Add(lib);
            }
            if (loader["arguments"] is JObject additions) arguments.Merge(additions);
            profile["mainClass"] = FabricMain;
            profile["fabricLoaderVersion"] = loaderVersion;
        }
        return profile;
    }

    // Fabric's launcher endpoint omits download coordinates and sometimes the
    // checksum (notably for loader and intermediary). Resolve them at its Maven origin.
    private static async Task CompleteFabricLibrary(JObject library, CancellationToken token) {
        var artifact = library["downloads"]!["artifact"]!;
        string url = "https://maven.fabricmc.net/" + artifact.Value<string>("path");
        string hash = library.Value<string>("sha1") ?? (await InstallText(url + ".sha1", token, limit: 256)).Trim();
        artifact["url"] = url;
        artifact["sha1"] = InstallDigest(hash);
    }

    static async Task<object> Install(JObject input, CancellationToken token) {
        string root = Root(input);
        string version = Name(input.Value<string>("id") ?? "");
        bool fabric = input.Value<string>("loader") switch {
            null or "vanilla" => false, "fabric" => true, _ => throw new IOException("不支持所选加载器。")
        };
        string? custom = input.Value<string>("name")?.Trim();
        string id = Name(string.IsNullOrEmpty(custom) ? (fabric ? version + "-Fabric" : version) : custom);
        string target = Under(root, "versions", id);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("已存在同名实例，请选择其他名称。");

        var profile = await InstallProfile(version, id, fabric, null, token);
        // The external game volume may have been disconnected during the requests.
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("游戏目录已移走，请重新连接磁盘。");
        string stage = "versions/.pcl-install-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Under(root, stage));
        try {
            await InstallContents(root, stage, id, profile, token);
            var components = new McComponents(version, []);
            if (fabric) {
                components.ModLoaderVersions.Add(ModLoaders.Fabric, profile.Value<string>("fabricLoaderVersion")!);
                Directory.CreateDirectory(Under(root, stage, "mods"));
            }
            var manifest = new McInstallManifest(Versions.McInstallManifestVersion, components, DateTime.UtcNow, []);
            var config = new JObject { ["pcllfMacInstall"] = 1,
                [MmcManagementReader.ConfigManifestPropertyName] = JObject.FromObject(manifest) };
            Directory.CreateDirectory(Under(root, stage, "PCL"));
            await File.WriteAllTextAsync(Under(root, stage, "PCL/config.json"), config.ToString(), token);
            await File.WriteAllTextAsync(Under(root, stage, id + ".json"), profile.ToString(), token);
            token.ThrowIfCancellationRequested();
            PublishDirectory(Under(root, stage), Under(root, "versions", id));
        } finally {
            string pending = Under(root, stage);
            if (Directory.Exists(pending)) Directory.Delete(pending, true);
        }
        Report("安装完成", 1);
        return new { id };
    }

    static async Task<object> Repair(JObject input, CancellationToken token) {
        string root = Root(input);
        string id = Name(input.Value<string>("id") ?? "");
        string folder = Under(root, "versions", id);
        if (!Directory.Exists(folder)) throw new IOException("找不到要修复的实例。");
        if (!MmcManagementProbe.Read(folder).CanUseLegacyBackend)
            throw new IOException("实例配置无法安全读取，或此实例由其他安装后端管理。");

        // Local files identify components only. Never use an imported instance's
        // URLs, filenames or checksums to replace files in the shared caches.
        string configPath = Under(folder, "PCL/config.json");
        var config = File.Exists(configPath) ? InstallJson(await File.ReadAllTextAsync(configPath, token)) : null;
        bool owned = config?.Value<int>("pcllfMacInstall") == 1;
        string version;
        string? fabric;
        if (owned) {
            var manifest = config![MmcManagementReader.ConfigManifestPropertyName]?.ToObject<McInstallManifest>();
            if (manifest?.SchemaVersion != Versions.McInstallManifestVersion ||
                manifest.Components?.ModLoaderVersions == null || manifest.Components.ModLoaderVersions.Keys.Any(k => k != ModLoaders.Fabric))
                throw new IOException("无法识别原有的安装清单。");
            version = Name(manifest.Components.MinecraftVersion);
            if (manifest.Components.ModLoaderVersions.TryGetValue(ModLoaders.Fabric, out fabric) && string.IsNullOrWhiteSpace(fabric))
                throw new InvalidDataException("原有安装清单中的 Fabric 版本无效。");
        } else {
            var local = (JObject)InstallJson(await File.ReadAllTextAsync(Under(folder, id + ".json"), token));
            var existing = new McVersion(id, local);
            if (local["inheritsFrom"] != null || local["jar"] != null ||
                local.Value<string>("mainClass") is not (VanillaMain or FabricMain) ||
                existing.ModLoaders is not (ModLoaders.None or ModLoaders.Fabric))
                throw new IOException("仅可修复独立的原版或 Fabric 实例。");
            version = Name(existing.VanillaName);
            existing.ModLoaderVersions.TryGetValue(ModLoaders.Fabric, out fabric);
            if ((fabric != null) != (local.Value<string>("mainClass") == FabricMain))
                throw new IOException("本地 Fabric 配置不完整。");
        }

        var profile = await InstallProfile(version, id, fabric != null, fabric, token);
        await InstallContents(root, "versions/" + id, id, profile, token);
        if (owned) {
            string temp = Under(root, "versions", id, $".pcl-repair-{Guid.NewGuid():N}.json");
            try {
                await File.WriteAllTextAsync(temp, profile.ToString(), token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, Under(root, "versions", id, id + ".json"), true);
            } finally {
                boundDirectory?.Verify();
                File.Delete(temp);
            }
        }
        Report("修复完成", 1);
        return new { id };
    }
}
