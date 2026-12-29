// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task<PackDocument> IdentifyPackage(JObject input, ZipArchive zip, string path, string digest,
        bool mmc, CancellationToken token) {
        // Like LF's installation dispatcher, an MMC candidate has exactly one
        // parser. A rejected MMC archive never falls through to a ZIP importer.
        if (mmc) return await ConvertMmcPackage(zip, path, digest, token);
        string[] markers = ["mcbbs.packmeta", "manifest.json", "modrinth.index.json", "modpack.json"];
        var candidates = zip.Entries.Where(entry => markers.Contains(entry.Name, StringComparer.Ordinal) &&
            entry.FullName.Count(c => c == '/') <= 1).ToList();
        if (candidates.Any(entry => entry.FullName == entry.Name))
            candidates.RemoveAll(entry => entry.FullName != entry.Name);
        if (candidates.Count == 0) throw new InvalidDataException("未找到 Modrinth、CurseForge、MultiMC、Prism、HMCL 或 MCBBS 的整合包清单。");
        if (candidates.Count == 2 && candidates.Any(e => e.Name == "mcbbs.packmeta") &&
            candidates.Any(e => e.Name == "manifest.json") && candidates.Select(e => e.FullName[..^e.Name.Length]).Distinct().Count() == 1)
            candidates.RemoveAll(e => e.Name == "manifest.json");
        if (candidates.Count != 1) throw new InvalidDataException("压缩包中发现多份整合包清单，请每次只选择一个整合包。");
        var marker = candidates.Single();
        string prefix = marker.FullName[..^marker.Name.Length];
        if (marker.Name == "modrinth.index.json") return await ReadModpack(zip, token, prefix);
        var data = await PackageMetadata(marker,token);
        if (marker.Name == "manifest.json" && data["addons"] == null)
            return await ReadCursePack(input,zip,token,prefix);
        bool hmcl = marker.Name == "modpack.json";
        var pack = new PackDocument {
            Format = hmcl ? "HMCL" : "MCBBS", Name = data.Value<string>("name")?.Trim() ?? Path.GetFileNameWithoutExtension(path),
            Version = data.Value<string>("version")?.Trim() ?? digest[..12]
        };
        var addons = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        void Addons(JArray array) {
            if (array.Count > 64) throw new InvalidDataException("整合包组件声明过多。");
            foreach (var item in array) {
                if (item is not JObject entry || entry.Value<string>("id") is not {Length:>0} key ||
                    entry.Value<string>("version") is not {Length:>0} version ||
                    addons.TryGetValue(key,out var old) && old != version)
                    throw new InvalidDataException("整合包组件声明无效或存在冲突。");
                addons[key] = version;
            }
        }
        if (hmcl) {
            addons["game"] = data.Value<string>("gameVersion") ?? throw new IOException("HMCL 整合包没有游戏版本信息。");
            if (zip.GetEntry(prefix + "minecraft/pack.json") is {} legacy) {
                var metadata = await PackageMetadata(legacy,token);
                if (metadata["patches"] is JArray patches) Addons(patches);
            }
        }
        if (data["addons"] is JArray entries) Addons(entries);
        pack.Minecraft = Name(addons.GetValueOrDefault("game") ?? "");
        foreach (var pair in addons) {
            string key = pair.Key.ToLowerInvariant();
            if (key == "game") continue;
            if (key == "optifine") {
                string tail = pair.Value.Split("HD_",StringSplitOptions.None).Last();
                var matches = OptiFinePins.Value.Keys.Where(name => name.EndsWith(
                    $"OptiFine_{pack.Minecraft}_HD_{tail}.jar",StringComparison.Ordinal)).ToArray();
                if (matches.Length != 1) throw new IOException("无法核实整合包要求的 OptiFine 版本。");
                pack.OptiFine = matches.Single();
                continue;
            }
            AddPackLoader(pack, key, pair.Value);
        }
        if (data["launchInfo"] != null || data["javaArgument"] != null)
            pack.Notices.Add("已跳过整合包自带的启动参数，保留工作台的安全启动设置。");
        string layer = prefix + (hmcl ? "minecraft/" : "overrides/");
        long size = 0;
        ReadOverrides(zip,pack,ref size,[layer],token);
        if (hmcl) pack.Files.Remove("pack.json");
        if (pack.OptiFine != null && pack.Loader == ModLoaders.Fabric &&
            !pack.Files.Keys.Any(name=>name.StartsWith("mods/optifabric-",StringComparison.OrdinalIgnoreCase) && name.EndsWith(".jar")))
            throw new IOException("整合包需要已启用的 OptiFabric 模组。");
        if (data["files"] is JArray files) {
            if (files.Count > 50_000) throw new InvalidDataException("整合包声明的文件过多。");
            foreach (var item in files.OfType<JObject>()) {
                token.ThrowIfCancellationRequested();
                if (item.Value<string>("path") is not string raw) continue;
                if (raw.Equals("PCL/Setup.ini",StringComparison.OrdinalIgnoreCase)) continue;
                string relative = PackPath(raw);
                if (pack.Files.TryGetValue(relative,out var member) && item.Value<string>("hash") is {Length:40} hash) {
                    if (!hash.All(char.IsAsciiHexDigit) || member.DeclaredHash != null)
                        throw new InvalidDataException("整合包存在重复或无效的作者文件摘要。");
                    member.DeclaredHash = "sha1:" + hash.ToLowerInvariant();
                }
                if (!pack.Files.ContainsKey(relative) && !PrivatePackFile(relative) &&
                    (item["downloads"] != null || item["url"] != null || item.Value<string>("type") == "addon"))
                    throw new IOException("此整合包还要求从未经核实的外部地址下载文件：" + relative);
            }
        }
        return pack;
    }

    private static void AddPackLoader(PackDocument pack, string key, string version) {
        var loader = key switch {
            "fabric" or "fabric-loader" or "net.fabricmc.fabric-loader" => ModLoaders.Fabric,
            "forge" or "net.minecraftforge" => ModLoaders.Forge,
            "neoforge" or "neo-forge" or "net.neoforged" => ModLoaders.NeoForge,
            "liteloader" or "com.mumfrey.liteloader" => ModLoaders.LiteLoader,
            _ => throw new IOException("整合包使用了不支持的组件：" + key)
        };
        if (loader == ModLoaders.Forge && version.StartsWith(pack.Minecraft + "-",StringComparison.Ordinal))
            version = version[(pack.Minecraft!.Length + 1)..];
        if (!(loader == ModLoaders.LiteLoader ? version == LitePin(pack.Minecraft!) : VersionTag(version)) || pack.Loaders.Count != 0)
            throw new InvalidDataException("整合包的加载器版本无效或声明了多个加载器。");
        pack.Loaders.Add(loader,version);
    }

    private static async Task<PackDocument> ConvertMmcPackage(ZipArchive zip, string path, string digest, CancellationToken token) {
        // Parse the declared component graph and effective state through MMCC,
        // never install an archive-supplied JVM, executable, patch or classpath.
        async Task<MmcArchiveSource> Read() {
            try {
                return await MmcArchiveSourceReader.ReadAsync(path,new MmcReadLimits {
                    MaxArchiveEntries = 50_000, MaxComponents = 256, MaxArchiveBytes = MaxPackBytes,
                    MaxEntryBytes = MaxPackFile, MaxTotalMetadataBytes = 32L << 20
                }, new UTF8Encoding(false,true), cancellationToken:token);
            } catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) {
                throw new InvalidDataException("MultiMC / Prism 的组件清单或压缩包路径未通过检查。" + e.Message, e);
            }
        }
        using var archive = await Read();
        if (archive.PackageSha256 != digest) throw new IOException("MMC 整合包在检查时发生变化。");
        var mmc = archive.Package;
        var minecraft = mmc.Components.SingleOrDefault(item => item.Uid == "net.minecraft" && item.EffectiveEnabled);
        if (minecraft?.EffectiveVersion is not {Length:>0} version)
            throw new IOException("MMC 整合包缺少已启用且版本明确的 net.minecraft 组件。");
        var configuration = mmc.Configuration.Values;
        string? title = mmc.Configuration.Name?.Trim();
        if (string.IsNullOrWhiteSpace(title)) title = mmc.RelativeRoot.TrimEnd('/').Split('/').Last();
        if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(path);
        string? revision = configuration.GetValueOrDefault("ManagedPackVersionName")?.Trim();
        var pack = new PackDocument {
            Name = title, Version = string.IsNullOrWhiteSpace(revision) ? digest[..12] : revision,
            Format = "MultiMC / Prism", Minecraft = Name(version)
        };
        var components = new JArray();
        foreach (var item in mmc.Components) {
            token.ThrowIfCancellationRequested();
            components.Add(new JObject { ["uid"] = item.Uid, ["version"] = item.EffectiveVersion, ["enabled"] = item.EffectiveEnabled });
            if (!item.EffectiveEnabled) continue;
            if (item.LocalPatch != null) throw new IOException("MMC 实例依赖本地组件补丁，无法安全转换：" + item.Uid);
            switch (item.Uid) {
                case "net.minecraft": case "org.lwjgl3": case "org.lwjgl": case "net.fabricmc.intermediary": break;
                default: AddPackLoader(pack,item.Uid,item.EffectiveVersion ?? ""); break;
            }
        }
        if (mmc.Components.Any(item => item.EffectiveEnabled && item.Uid == "net.fabricmc.intermediary" &&
            item.EffectiveVersion != null && item.EffectiveVersion != version))
            throw new InvalidDataException("MMC 的 Fabric 映射与 Minecraft 版本不匹配。");
        pack.Source = new JObject { ["components"] = components };
        pack.Notices.Add("将转换为独立的工作台实例。游戏和加载器按声明版本安装，可在「修改组件」中调整。");
        pack.Notices.Add("原生库按本机平台重新选择，跳过启动命令、Java 路径和环境变量。原压缩包保持不变。");
        if (mmc.Components.Any(item => !item.EffectiveEnabled))
            pack.Notices.Add("已停用的组件只保留在原始声明中。");
        string layer = mmc.RelativeRoot + mmc.GameRootLeaf + "/";
        string other = mmc.RelativeRoot + (mmc.GameRootLeaf == "minecraft" ? ".minecraft/" : "minecraft/");
        if (zip.Entries.Any(e => !e.FullName.EndsWith('/') && e.FullName.StartsWith(other,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("MMC 包内同时存在 minecraft 和 .minecraft，无法判断应导入哪个目录。");
        long size = 0;
        ReadOverrides(zip,pack,ref size,[layer],token);
        return pack;
    }
}
