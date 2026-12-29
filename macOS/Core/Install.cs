// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string VersionManifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string FabricMeta = "https://meta.fabricmc.net/v2/versions/loader/";

    private static async Task<JObject[]> InstallCatalog(CancellationToken token, bool browse = false) {
        var manifest = InstallJson(await InstallText(VersionManifest, token));
        if (manifest["versions"] is not JArray versions) throw new InvalidDataException("无法读取 Minecraft 版本列表。");
        // 1.19-pre1 was the first profile with macOS ARM64 natives. Check the actual
        // libraries as well before installing, including for experimental snapshots.
        return versions.OfType<JObject>().Where(v =>
            v.Value<string>("id") is {Length: > 0} &&
            DateTimeOffset.TryParse(v.Value<string>("releaseTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var release) && (browse || CanInstall(v,release))).ToArray();
    }

    private static bool CanInstall(JObject entry, DateTimeOffset time) =>
        entry.Value<string>("type") is "release" or "snapshot" && time.UtcDateTime >= new DateTime(2022,5,18);

    static async Task<object> Catalog(JObject input, CancellationToken token) {
        var entries = await InstallCatalog(token, browse:true);
        return new { versions = entries.Select(CatalogEntry).OrderByDescending(v => v.published) };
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

    private static async Task WriteInstallMetadata(string root, string stage, string id, JObject profile,
        McComponents components, CancellationToken token, McInstallManifest.ManagedFile? api = null) {
        var manifest = new McInstallManifest(Versions.McInstallManifestVersion, components, DateTime.UtcNow, api == null ? []:[api]);
        var config = new JObject { ["pcllfMacInstall"] = 1,
            [MmcManagementReader.ConfigManifestPropertyName] = JObject.FromObject(manifest) };
        Directory.CreateDirectory(Under(root, stage, "PCL"));
        await File.WriteAllTextAsync(Under(root, stage, "PCL/config.json"), config.ToString(), token);
        await File.WriteAllTextAsync(Under(root, stage, id + ".json"), profile.ToString(), token);
    }

    static Task<object> Install(JObject input, CancellationToken token) => Install(input, token, RunInstaller);
    private static async Task<object> Install(JObject input, CancellationToken token, ForgeProcessor process, ForgeProcessor? patch = null) {
        string root = Root(input);
        string version = Name(input.Value<string>("id") ?? "");
        var loader = input.Value<string>("loader") switch {
            null or "vanilla" => ModLoaders.None, "fabric" => ModLoaders.Fabric,
            "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge,
            _ => throw new IOException("不支持所选加载器。")
        };
        bool fabric = loader == ModLoaders.Fabric;
        var api = input.Value<string>("fabricApi");
        if (api != null && (!fabric || !ProjectID(api))) throw new InvalidDataException("请选择有效的 Fabric 和 Fabric API 版本。");
        string? pin = input.Value<string>("loaderVersion");
        if (pin == "") pin = null;
        if (pin != null && !VersionTag(pin)) throw new IOException("加载器版本号无效。");
        if (loader is ModLoaders.Forge or ModLoaders.NeoForge) ConfirmInstaller(input);
        string? custom = input.Value<string>("name")?.Trim();
        string id = Name(string.IsNullOrEmpty(custom) ? (loader == ModLoaders.None ? version : version + "-" + loader) : custom);
        string target = Under(root, "versions", id);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("已存在同名实例，请选择其他名称。");

        var opti = await ResolveOptiFine(input,version,loader,pin,input.Value<string>("optiFine"),token);
        var profile = await InstallProfile(version, id, fabric, pin, token);
        var forge = await PrepareInstaller(input, profile, loader, pin, token);
        // The external game volume may have been disconnected during the requests.
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("游戏目录已移走，请重新连接磁盘。");
        string stage = "versions/.pcl-install-" + Guid.NewGuid().ToString("N");
        var staged = DirectoryBinding.Capture(Directory.CreateDirectory(Under(root, stage)).FullName);
        bool published = false;
        try {
            await InstallContents(root, stage, id, profile, token, forge != null || api != null || opti != null);
            var components = new McComponents(version, []);
            if (forge != null) {
                await InstallForge(root, stage, id, profile, forge, process, token);
                components.ModLoaderVersions.Add(loader, forge.Version);
            } else if (fabric)
                components.ModLoaderVersions.Add(ModLoaders.Fabric, profile.Value<string>("fabricLoaderVersion")!);
            if (loader != ModLoaders.None)
                Directory.CreateDirectory(Under(root, stage, "mods"));
            McInstallManifest.ManagedFile? managed = null;
            if (opti != null) {
                staged.Verify();
                managed = await InstallOptiFine(root,stage,id,profile,opti,patch ?? PatchOptiFine,token);
                components = components with { OptiFineEntry = JObject.FromObject(opti.Entry) };
            }
            if (api != null) {
                staged.Verify();
                (components,managed) = await InstallFabricApi(Under(root,stage),components,api,token);
            }
            await WriteInstallMetadata(root, stage, id, profile, components, token,managed);
            token.ThrowIfCancellationRequested();
            staged.Verify();
            PublishDirectory(Under(root, stage), Under(root, "versions", id));
            published = true;
        } finally {
            if (!published) {
                string pending = Under(root, stage);
                if (Directory.Exists(pending)) {
                    staged.Verify();
                    Directory.Delete(pending, true);
                }
            }
        }
        Report("安装完成", 1);
        return new { id };
    }

    private static McComponents? OwnedComponents(string folder) {
        string configPath = Under(folder, "PCL/config.json");
        var file = new FileInfo(configPath);
        if (!file.Exists) return null;
        if (file.Length > MmcManagementReader.MaximumDocumentBytes) throw new IOException("实例配置过大。");
        var config = InstallJson(File.ReadAllText(configPath));
        if (config.Value<int>("pcllfMacInstall") != 1) return null;
        var manifest = config[MmcManagementReader.ConfigManifestPropertyName]?.ToObject<McInstallManifest>();
        if (manifest?.SchemaVersion != Versions.McInstallManifestVersion ||
            manifest.Components?.ModLoaderVersions == null || manifest.Components.ModLoaderVersions.Count > 1 ||
            manifest.Components.ModLoaderVersions.Any(kv =>
                kv.Key is not (ModLoaders.Fabric or ModLoaders.Forge or ModLoaders.NeoForge) || !VersionTag(kv.Value)))
            throw new IOException("无法识别原有的安装清单。");
        return manifest.Components;
    }

    static Task<object> Repair(JObject input, CancellationToken token) => Repair(input, token, RunInstaller);
    private static async Task<object> Repair(JObject input, CancellationToken token, ForgeProcessor process, ForgeProcessor? patch = null) {
        string root = Root(input);
        string id = Name(input.Value<string>("id") ?? "");
        string folder = Under(root, "versions", id);
        if (!Directory.Exists(folder)) throw new IOException("找不到要修复的实例。");
        if (!MmcManagementProbe.Read(folder).CanUseLegacyBackend)
            throw new IOException("实例配置无法安全读取，或此实例由其他安装后端管理。");

        // Local files identify components only. Never use an imported instance's
        // URLs, filenames or checksums to replace files in the shared caches.
        var components = OwnedComponents(folder);
        string version;
        string? fabric = null, pin = null;
        ModLoaders loader = ModLoaders.None;
        if (components != null) {
            version = Name(components.MinecraftVersion);
            if (components.ModLoaderVersions.Count == 1) {
                (loader, pin) = components.ModLoaderVersions.Single();
                if (loader == ModLoaders.Fabric) fabric = pin;
                else ConfirmInstaller(input);
            }
        } else {
            var local = (JObject)InstallJson(await File.ReadAllTextAsync(Under(folder, id + ".json"), token));
            var existing = new McVersion(id, local);
            if (local["inheritsFrom"] != null || local["jar"] != null ||
                local.Value<string>("mainClass") is not (VanillaMain or FabricMain) ||
                existing.ModLoaders is not (ModLoaders.None or ModLoaders.Fabric))
                throw new IOException("此实例并非工作台安装且无法独立修复，请使用原安装工具或安装新实例。");
            version = Name(existing.VanillaName);
            existing.ModLoaderVersions.TryGetValue(ModLoaders.Fabric, out fabric);
            if ((fabric != null) != (local.Value<string>("mainClass") == FabricMain))
                throw new IOException("本地 Fabric 配置不完整。");
        }

        var opti = await ResolveOptiFine(input,version,loader,pin,components?.OptiFineEntry?.Value<string>("FileName"),token);
        var profile = await InstallProfile(version, id, fabric != null, fabric, token);
        var forge = await PrepareInstaller(input, profile, loader, pin, token);
        await InstallContents(root, "versions/" + id, id, profile, token, forge != null || opti != null);
        if (forge != null) await InstallForge(root, "versions/" + id, id, profile, forge, process, token);
        if (opti != null) await InstallOptiFine(root,"versions/" + id,id,profile,opti,patch ?? PatchOptiFine,token);
        if (components != null) {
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
