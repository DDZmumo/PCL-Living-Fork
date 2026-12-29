// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string VersionManifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string FabricMeta = "https://meta.fabricmc.net/v2/versions/loader/";

    private static async Task<JObject[]> InstallCatalog(CancellationToken token, bool browse = false, bool displayOnly = false) {
        var manifest = InstallJson(await InstallText(VersionManifest, token, catalog:displayOnly));
        if (manifest["versions"] is not JArray versions) throw new InvalidDataException("无法读取 Minecraft 版本列表。");
        // Earlier releases need a verified ARM library set. Old experimental
        // snapshots without a supported mapping remain download-only.
        return versions.OfType<JObject>().Where(v =>
            v.Value<string>("id") is {Length: > 0} &&
            DateTimeOffset.TryParse(v.Value<string>("releaseTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var release) && (browse || CanInstall(v,release))).ToArray();
    }

    private static bool CanInstall(JObject entry, DateTimeOffset time) =>
        entry.Value<string>("type") == "release" && CompatibleLegacy(entry.Value<string>("id")) ||
        entry.Value<string>("type") is "release" or "snapshot" && time.UtcDateTime >= new DateTime(2022,5,18);

    static async Task<object> Catalog(JObject input, CancellationToken token) {
        var entries = await InstallCatalog(token, browse:true, displayOnly:true);
        return new { versions = entries.Select(CatalogEntry).OrderByDescending(v => v.published) };
    }

    private static async Task<JObject> InstallProfile(string version, string id, bool fabric,
        string? loaderVersion, CancellationToken token) {
        Report("读取 Minecraft 版本清单", 0.01);
        var catalog = await InstallCatalog(token);
        var entry = catalog.SingleOrDefault(v => v.Value<string>("id") == version)
            ?? throw new IOException("请选择支持 Apple 芯片的 Minecraft 版本。");
        string text = await InstallText(entry.Value<string>("url") ?? "", token, InstallDigest(entry.Value<string>("sha1")));
        if (InstallJson(text) is not JObject profile || profile.Value<string>("id") != version ||
            profile.Value<string>("mainClass") != VanillaMain || profile["libraries"] is not JArray libraries)
            throw new InvalidDataException("Minecraft 版本清单缺少客户端信息。");
        await AdaptLegacyProfile(version,profile,catalog,token);
        if (profile["arguments"] is not JObject arguments || arguments["game"] is not JArray || arguments["jvm"] is not JArray)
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
        McComponents components, CancellationToken token, IReadOnlyList<McInstallManifest.ManagedFile> managed) {
        var manifest = new McInstallManifest(Versions.McInstallManifestVersion, components, DateTime.UtcNow, managed);
        var config = new JObject { ["pcllfMacInstall"] = 1,
            [MmcManagementReader.ConfigManifestPropertyName] = JObject.FromObject(manifest) };
        Directory.CreateDirectory(Under(root, stage, "PCL"));
        await File.WriteAllTextAsync(Under(root, stage, "PCL/config.json"), config.ToString(), token);
        await File.WriteAllTextAsync(Under(root, stage, id + ".json"), profile.ToString(), token);
    }

    // A component edit and a new install build exactly the same verified
    // launch profile. The caller alone owns publication or transaction commit.
    private static async Task BuildInstall(JObject input, string root, string stage, DirectoryBinding staged,
        string id, string version, ModLoaders loader, string? pin, string? api, CancellationToken token,
        ForgeProcessor process, ForgeProcessor? patch = null, string? bundledBridge = null) {
        bool fabric = loader == ModLoaders.Fabric;
        var bridge = input["optiFabric"] as JObject;
        if ((bridge != null || bundledBridge != null) && (!fabric || input.Value<string>("optiFine") == null) ||
            bridge != null && bundledBridge != null) throw new IOException("OptiFabric 需要与 Fabric 和 OptiFine 一起安装。");
        CheckLegacyChoice(input,version,loader,pin);
        var opti = await ResolveOptiFine(input,version,loader,pin,input.Value<string>("optiFine"),token,bridge != null || bundledBridge != null);
        var profile = await InstallProfile(version, id, fabric, pin, token);
        if (loader == ModLoaders.LiteLoader) AddLiteLoader(profile,version,pin);
        var forge = await PrepareInstaller(input, profile, loader, pin, token);
        staged.Verify();
        await InstallContents(root, stage, id, profile, token, forge != null || api != null || opti != null);
        var components = new McComponents(version, []);
        if (forge != null) {
            await InstallForge(root, stage, id, profile, forge, process, token);
            components.ModLoaderVersions.Add(loader, forge.Version);
        } else if (fabric)
            components.ModLoaderVersions.Add(ModLoaders.Fabric, profile.Value<string>("fabricLoaderVersion")!);
        else if (loader == ModLoaders.LiteLoader) components.ModLoaderVersions.Add(loader,pin!);
        if (loader != ModLoaders.None)
            Directory.CreateDirectory(Under(root, stage, "mods"));
        var managed = new List<McInstallManifest.ManagedFile>();
        if (bridge != null) {
            staged.Verify();
            var installed = await InstallOptiFabric(input,bridge,Under(root,stage),components,token);
            components = installed.Item1;
            managed.Add(installed.Item2);
        } else if (bundledBridge != null) components = components with {OptiFabricVersion=bundledBridge};
        if (opti != null) {
            staged.Verify();
            var mod = await InstallOptiFine(root,stage,id,profile,opti,patch ?? PatchOptiFine,token);
            if (mod != null) managed.Add(mod);
            components = components with { OptiFineEntry = JObject.FromObject(opti.Entry) };
        }
        if (api != null) {
            staged.Verify();
            var installed = await InstallFabricApi(Under(root,stage),components,api,token);
            components = installed.Item1;
            managed.Add(installed.Item2);
        }
        await WriteInstallMetadata(root, stage, id, profile, components, token,managed);
    }

    static Task<object> Install(JObject input, CancellationToken token) => Install(input, token, RunInstaller);
    private static async Task<object> Install(JObject input, CancellationToken token, ForgeProcessor process, ForgeProcessor? patch = null) {
        string root = Root(input);
        string version = Name(input.Value<string>("id") ?? "");
        var loader = input.Value<string>("loader") switch {
            null or "vanilla" => ModLoaders.None, "fabric" => ModLoaders.Fabric,
            "forge" => ModLoaders.Forge, "neoforge" => ModLoaders.NeoForge, "liteloader" => ModLoaders.LiteLoader,
            _ => throw new IOException("不支持所选加载器。")
        };
        bool fabric = loader == ModLoaders.Fabric;
        var api = input.Value<string>("fabricApi");
        if (api != null && (!fabric || !ProjectID(api))) throw new InvalidDataException("请选择有效的 Fabric 和 Fabric API 版本。");
        string? pin = input.Value<string>("loaderVersion");
        if (pin == "") pin = null;
        if (pin != null && !(loader == ModLoaders.LiteLoader ? pin == LitePin(version) : VersionTag(pin))) throw new IOException("加载器版本号无效。");
        if (loader is ModLoaders.Forge or ModLoaders.NeoForge) ConfirmInstaller(input);
        string? custom = input.Value<string>("name")?.Trim();
        string id = Name(string.IsNullOrEmpty(custom) ? (loader == ModLoaders.None ? version : version + "-" + loader) : custom);
        string target = Under(root, "versions", id);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("已存在同名实例，请选择其他名称。");

        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("游戏目录已移走，请重新连接磁盘。");
        string stage = "versions/.pcl-install-" + Guid.NewGuid().ToString("N");
        var staged = DirectoryBinding.Capture(Directory.CreateDirectory(Under(root, stage)).FullName);
        bool published = false;
        try {
            await BuildInstall(input,root,stage,staged,id,version,loader,pin,api,token,process,patch);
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
                kv.Key == ModLoaders.LiteLoader ? kv.Value != LitePin(manifest.Components.MinecraftVersion) :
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
                else if (loader != ModLoaders.LiteLoader) ConfirmInstaller(input);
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

        CheckLegacyChoice(input,version,loader,pin);
        if (components?.OptiFabricVersion != null) {
            string mods = Under(folder,"mods");
            var candidates = Directory.Exists(mods) ? Directory.GetFiles(mods,"optifabric-*.jar") : [];
            if (candidates.Length != 1 || (await InspectBridge(candidates[0],version,pin ?? "",token)).Version != components.OptiFabricVersion)
                throw new IOException("原有 OptiFabric 已更改或缺失，请在「修改组件」中重新选择。");
        }
        var opti = await ResolveOptiFine(input,version,loader,pin,components?.OptiFineEntry?.Value<string>("FileName"),token,
            components?.OptiFabricVersion != null);
        var profile = await InstallProfile(version, id, fabric != null, fabric, token);
        if (loader == ModLoaders.LiteLoader) AddLiteLoader(profile,version,pin);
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
