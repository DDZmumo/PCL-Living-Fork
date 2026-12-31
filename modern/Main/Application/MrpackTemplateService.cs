// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MeloongCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCL;

internal sealed record MrpackTemplateInfo(string Id, string Name, string Summary, string GameVersion, string Loader, string LoaderVersion,
    IReadOnlyList<string> IndexedFiles, IReadOnlyList<string> OverrideFiles, string ArchivePath, long ArchiveBytes, DateTime UpdatedUtc);

/// <summary>
/// Local instance templates are standards-compliant Modrinth modpacks (.mrpack ZIP): root modrinth.index.json,
/// optional overrides/, dependencies.minecraft and loader id/version. Import uses the launcher's existing ModpackInstall.
/// </summary>
internal static class MrpackTemplateService
{
    internal static string Folder => Path.Combine(Paths.Base, "PCL", "InstanceTemplates");
    private static readonly string[] ResourceFolders = ["mods", "resourcepacks", "shaderpacks"];

    internal static IReadOnlyList<MrpackTemplateInfo> List()
    {
        if (!Directory.Exists(Folder)) return Array.Empty<MrpackTemplateInfo>();
        var result = new List<MrpackTemplateInfo>();
        foreach (string file in Directory.EnumerateFiles(Folder, "*.mrpack", SearchOption.TopDirectoryOnly).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try { result.Add(ReadInfo(file)); } catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { Logger.Warn(error, "忽略无法读取的实例模板：" + file); }
        }
        return result;
    }

    internal static MrpackTemplateInfo CreateFromInstance(ModMinecraft.McInstance instance, string name, string summary, bool preferRemoteIndex, bool includeSaves, bool allowRemoteLookup = true)
    {
        name = ValidateName(name, null); summary = (summary ?? "").Trim();
        if (summary.Length > 500) throw new ArgumentException("模板简介不能超过 500 个字符。");
        if (ModWatcher.HasRunningMinecraft) throw new InvalidOperationException("游戏正在运行，请退出后再把当前实例保存为模板。");
        string id = Guid.NewGuid().ToString("N"); Directory.CreateDirectory(Folder);
        string archive = Path.Combine(Folder, id + ".mrpack"), stage = archive + ".building";
        try
        {
            var files = new JArray(); var indexed = new List<string>(); var overrides = new List<string>();
            string indexJson;
            using (ZipArchive zip = ZipFile.Open(stage, ZipArchiveMode.Create)) {
                foreach ((string relative, string full) in EnumerateResources(instance, includeSaves))
                {
                    byte[] sha1, sha512, sha256; long length;
                    using (FileStream input = File.OpenRead(full)) { sha1 = SHA1.HashData(input); input.Position = 0; sha512 = SHA512.HashData(input); input.Position = 0; sha256 = SHA256.HashData(input); length = input.Length; }
                    string hashSha1 = Convert.ToHexString(sha1).ToLowerInvariant();
                    bool putInIndex = false;
                    if (preferRemoteIndex && allowRemoteLookup && relative.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) || preferRemoteIndex && allowRemoteLookup && (relative.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("shaderpacks/", StringComparison.OrdinalIgnoreCase))) {
                        try {
                            JObject version = ModDownload.DlModRequest($"https://api.modrinth.com/v2/version_file/{hashSha1}?algorithm=sha1") as JObject ?? throw new InvalidDataException();
                            JObject? remote = (version["files"] as JArray)?.OfType<JObject>().FirstOrDefault(item => string.Equals((string?)item["hashes"]?["sha1"], hashSha1, StringComparison.OrdinalIgnoreCase));
                            JArray? urls = remote?["url"] is not null ? new JArray((string)remote["url"]!) : null;
                            if (urls is { Count: > 0 } && ((string?)urls[0] ?? "").StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
                                files.Add(new JObject { ["path"] = relative.Replace('\\', '/'), ["hashes"] = new JObject { ["sha1"] = hashSha1, ["sha512"] = Convert.ToHexString(sha512).ToLowerInvariant() }, ["env"] = new JObject { ["client"] = "required", ["server"] = "required" }, ["downloads"] = urls, ["fileSize"] = length });
                                indexed.Add(relative); putInIndex = true;
                            }
                        } catch (Exception error) when (error is not OutOfMemoryException) { Logger.Warn(error, "Modrinth 哈希索引查询失败，资源改为 overrides：" + relative); }
                    }
                    if (!putInIndex) {
                        ZipArchiveEntry entry = zip.CreateEntry("overrides/" + relative.Replace('\\', '/'), CompressionLevel.Optimal);
                        using Stream output = entry.Open(); using FileStream input = File.OpenRead(full); input.CopyTo(output); overrides.Add(relative);
                    }
                }
                var dependencies = new JObject { ["minecraft"] = instance.Version?.VanillaName ?? instance.Name };
                if (instance.Version?.ModLoaderVersions is { Count: > 0 } loaders) foreach ((ModLoaders kind, string version) in loaders) {
                    string key = kind switch { ModLoaders.Fabric => "fabric-loader", ModLoaders.Forge => "forge", ModLoaders.NeoForge => "neoforge", _ => kind.ToString().ToLowerInvariant() };
                    dependencies[key] = version;
                }
                var index = new JObject { ["formatVersion"] = 1, ["game"] = "minecraft", ["versionId"] = id + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), ["name"] = name, ["summary"] = summary, ["files"] = files, ["dependencies"] = dependencies };
                indexJson = index.ToString(Formatting.Indented);
                ZipArchiveEntry indexEntry = zip.CreateEntry("modrinth.index.json", CompressionLevel.Optimal); using var writer = new StreamWriter(indexEntry.Open(), new UTF8Encoding(false)); writer.Write(indexJson);
            }
            File.Move(stage, archive, overwrite: false);
            Logger.Info($"实例模板已打包：{archive}；索引资源 {indexed.Count}，overrides {overrides.Count}；" + indexJson.Replace("\r", "").Replace("\n", " "));
            return ReadInfo(archive);
        }
        finally { try { if (File.Exists(stage)) File.Delete(stage); } catch (IOException) { } }
    }

    internal static MrpackTemplateInfo Duplicate(string id)
    {
        MrpackTemplateInfo source = Find(id); string name = source.Name + " 副本"; int suffix = 2; IReadOnlyList<MrpackTemplateInfo> all = List(); while (all.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))) name = source.Name + " 副本 " + suffix++;
        string newId = Guid.NewGuid().ToString("N"), output = Path.Combine(Folder, newId + ".mrpack"), stage = output + ".building";
        using (ZipArchive input = ZipFile.OpenRead(source.ArchivePath)) using (ZipArchive target = ZipFile.Open(stage, ZipArchiveMode.Create)) {
            foreach (ZipArchiveEntry item in input.Entries) {
                ZipArchiveEntry copy = target.CreateEntry(item.FullName, CompressionLevel.Optimal); using Stream src = item.Open(), dst = copy.Open(); if (item.FullName == "modrinth.index.json") { using var reader = new StreamReader(src, Encoding.UTF8); JObject json = JObject.Parse(reader.ReadToEnd()); json["name"] = name; json["versionId"] = newId + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"); using var writer = new StreamWriter(dst, new UTF8Encoding(false)); writer.Write(json.ToString(Formatting.Indented)); } else src.CopyTo(dst);
            }
        }
        File.Move(stage, output); return ReadInfo(output);
    }

    internal static void Delete(string id) => File.Delete(Find(id).ArchivePath);
    internal static MrpackTemplateInfo Find(string id) => List().FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException("实例模板不存在或已被删除。");

    internal static ModLoader.LoaderCombo<string> Import(MrpackTemplateInfo template, string instanceName)
    {
        instanceName = (instanceName ?? "").Trim(); string error = new ValidateFolderName().Validate(instanceName); if (error.Length > 0) throw new ArgumentException("实例名称无效：" + error);
        if (!File.Exists(template.ArchivePath)) throw new FileNotFoundException("模板压缩包不存在。", template.ArchivePath);
        return ModModpack.ModpackInstall(template.ArchivePath, instanceName, null, null, ModMinecraft.McFolderSelected);
    }

    private static IEnumerable<(string Relative, string Full)> EnumerateResources(ModMinecraft.McInstance instance, bool includeSaves)
    {
        foreach (string folder in ResourceFolders) { string root = Path.Combine(instance.PathIndie, folder); if (!Directory.Exists(root)) continue; foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) yield return (folder + "/" + Path.GetRelativePath(root, file).Replace('\\', '/'), file); }
        string config = Path.Combine(instance.PathIndie, "config"); if (Directory.Exists(config)) foreach (string file in Directory.EnumerateFiles(config, "*", SearchOption.AllDirectories)) yield return ("config/" + Path.GetRelativePath(config, file).Replace('\\', '/'), file);
        if (includeSaves) { string saves = Path.Combine(instance.PathIndie, "saves"); if (Directory.Exists(saves)) foreach (string file in Directory.EnumerateFiles(saves, "*", SearchOption.AllDirectories)) yield return ("saves/" + Path.GetRelativePath(saves, file).Replace('\\', '/'), file); }
    }

    private static MrpackTemplateInfo ReadInfo(string archive)
    {
        using ZipArchive zip = ZipFile.OpenRead(archive); ZipArchiveEntry index = zip.GetEntry("modrinth.index.json") ?? throw new InvalidDataException("模板缺少 modrinth.index.json。"); using var reader = new StreamReader(index.Open(), Encoding.UTF8); JObject json = JObject.Parse(reader.ReadToEnd());
        if ((int?)json["formatVersion"] != 1 || (string?)json["game"] != "minecraft") throw new InvalidDataException("不是 formatVersion=1 的 Modrinth 模板。");
        IReadOnlyList<string> indexed = (json["files"] as JArray)?.OfType<JObject>().Select(item => (string?)item["path"] ?? "").Where(path => path.Length > 0).ToArray() ?? Array.Empty<string>(); IReadOnlyList<string> overrides = zip.Entries.Where(entry => entry.FullName.StartsWith("overrides/", StringComparison.Ordinal) && !entry.FullName.EndsWith('/')).Select(entry => entry.FullName[10..]).ToArray();
        string loader = "Vanilla", loaderVersion = ""; if (json["dependencies"] is JObject deps) { if (deps["fabric-loader"] is not null) { loader = "Fabric"; loaderVersion = (string)deps["fabric-loader"]!; } else if (deps["forge"] is not null) { loader = "Forge"; loaderVersion = (string)deps["forge"]!; } else if (deps["neoforge"] is not null) { loader = "NeoForge"; loaderVersion = (string)deps["neoforge"]!; } }
        return new(Path.GetFileNameWithoutExtension(archive), (string?)json["name"] ?? "未命名模板", (string?)json["summary"] ?? "", (string?)json["dependencies"]?["minecraft"] ?? "", loader, loaderVersion, indexed, overrides, archive, new FileInfo(archive).Length, File.GetLastWriteTimeUtc(archive));
    }

    private static string ValidateName(string? name, string? except)
    {
        name = (name ?? "").Trim(); if (name.Length is < 1 or > 60 || Regex.IsMatch(name, "[\\r\\n\\0]")) throw new ArgumentException("模板名称需为 1 到 60 个字符，且不能包含换行。");
        if (List().Any(item => !string.Equals(item.Id, except, StringComparison.Ordinal) && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("已经存在同名模板。"); return name;
    }
}
