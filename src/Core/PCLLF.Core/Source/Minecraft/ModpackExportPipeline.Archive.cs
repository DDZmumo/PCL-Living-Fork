using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class ModpackExportPipeline<TInstance, TLocal, TProject, TVersion>
    where TInstance : class where TLocal : LocalResourceFileData<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    public void Online(ModpackExportRequest<TInstance> request, ModpackExportOnlineTask<TLocal> task) {
        task.SetOutput(new Dictionary<TLocal, List<string>>());
        if (!request.CheckHostedAssets) { host.InfoLog("要求跳过联网获取步骤"); return; }
        if (!task.Input().Any()) { host.InfoLog("没有需要联网检查的文件，跳过联网获取步骤"); return; }
        // Hash on the owning loader thread. Only files with a usable SHA-1 can
        // be referenced in the manifest, even when CurseForge supplies the URL.
        List<TLocal> readable = new();
        Dictionary<uint, List<TLocal>> fingerprints = new();
        Exception? readError = null;
        foreach (TLocal mod in task.Input()) {
            if (task.IsCanceled()) return;
            try {
                _ = mod.ModrinthHash;
                readable.Add(mod);
                if (request.ModrinthUploadMode) continue;
                uint hash = mod.GetCurseForgeHash(task.IsCanceled);
                if (!fingerprints.TryGetValue(hash, out var group)) fingerprints.Add(hash, group = new());
                group.Add(mod);
            } catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                readError ??= ex;
                host.Warn(ex, $"计算导出资源哈希失败：{mod.File.Name}");
            }
        }
        if (task.IsCanceled()) return;
        int ended = 0;
        Exception? mrError = null, cfError = null;
        var output = task.Output();
        host.StartThread(() => {
            try {
                if (readable.Count == 0) return;
                var hashes = readable.Select(m => m.ModrinthHash);
                JObject raw = (JObject)host.Request("https://api.modrinth.com/v2/version_files", HttpMethod.Post,
                    "{\"hashes\": [\"" + string.Join("\",\"", hashes) + "\"], \"algorithm\": \"sha1\"}", "application/json");
                foreach (TLocal mod in readable) {
                    if (raw[mod.ModrinthHash]?["files"] is not JArray files) continue;
                    var match = files.OfType<JObject>().FirstOrDefault(file =>
                        string.Equals((string?)file["hashes"]?["sha1"], mod.ModrinthHash, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace((string?)file["url"]));
                    if (match is not null) AddUrl(output, mod, (string)match["url"]!);
                }
                host.InfoLog($"从 Modrinth 获取到 {raw.Count} 个本地资源项的对应信息");
            } catch (Exception ex) { host.Warn(ex, "从 Modrinth 获取本地 Mod 信息失败"); mrError = ex; }
            finally { Interlocked.Increment(ref ended); }
        }, "Modrinth - " + request.LoaderName);
        host.StartThread(() => {
            try {
                if (fingerprints.Count == 0) return;
                JContainer raw = (JContainer)host.Request("https://api.curseforge.com/v1/fingerprints/432", HttpMethod.Post,
                    "{\"fingerprints\": [" + string.Join(",", fingerprints.Keys) + "]}", "application/json")["data"]!["exactMatches"]!;
                foreach (JObject result in raw) {
                    if (!result.ContainsKey("file")) continue;
                    JObject file = (JObject)result["file"]!;
                    if (string.IsNullOrEmpty((string?)file["downloadUrl"])) continue;
                    if (!fingerprints.TryGetValue(file["fileFingerprint"]!.ToObject<uint>(), out var matches)) continue;
                    string? sha1 = (string?)file["hashes"]?.FirstOrDefault(x => (int?)x["algo"] == 1)?["value"];
                    // A fingerprint cannot tell different file contents apart.
                    if (sha1 is null && matches.Any(mod => !string.Equals(mod.ModrinthHash, matches[0].ModrinthHash, StringComparison.OrdinalIgnoreCase))) continue;
                    foreach (TLocal mod in matches) {
                        if (sha1 is not null && !string.Equals(mod.ModrinthHash, sha1, StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (string url in ResourceVersionRules.ParseCurseForgeDownloadUrls(file["downloadUrl"]!.ToString())) AddUrl(output, mod, url);
                    }
                }
                host.InfoLog($"从 CurseForge 获取到 {raw.Count} 个本地资源项的对应信息");
            } catch (Exception ex) { host.Warn(ex, "从 CurseForge 获取本地 Mod 信息失败"); cfError = ex; }
            finally { Interlocked.Increment(ref ended); }
        }, "CurseForge - " + request.LoaderName);
        while (Volatile.Read(ref ended) != 2) { if (task.IsCanceled()) return; Thread.Sleep(10); }
        if (task.IsCanceled()) return;
        task.SetProgress(task.Progress() + 0.9);
        var errors = new[] { mrError, cfError }.OfType<Exception>().ToList();
        if (errors.Count == 0 && readError is not null) errors.Add(readError);
        if (errors.Count == 1) {
            if (host.Confirm("联网获取部分文件信息失败，是否继续导出？\r\n\r\n若继续，无法获取信息的文件将被直接打包。\r\n由于二次分发可能违反使用协议，请尽量不要公开发布导出的整合包！", "部分文件信息获取失败", "继续", "取消") == 2) throw errors.First();
        } else if (errors.Count > 1) {
            if (host.Confirm("联网获取文件信息失败，是否继续导出？\r\n\r\n若继续，所有文件都将被直接打包。\r\n由于二次分发可能违反使用协议，请尽量不要公开发布导出的整合包！", "文件信息获取失败", "继续", "取消") == 2) throw errors.First();
        }
    }
    private static void AddUrl(Dictionary<TLocal, List<string>> output, TLocal file, string url) {
        lock (output) output.AddIntoValueCollection(file, url);
    }
    public void Archive(ModpackExportRequest<TInstance> request, ModpackExportArchiveTask<TLocal> task) {
        JArray files = new();
        foreach (var pair in task.Input()) {
            TLocal mod = pair.Key;
            files.Add(new JObject {
                ["path"] = PathUtils.RemoveExtendedPrefix(mod.File.FullName).AfterFirst(request.OverridesFolder).Replace("\\", "/"),
                ["hashes"] = new JObject { ["sha1"] = mod.ModrinthHash, ["sha512"] = CryptographyUtils.ComputeFileHash(mod.File.FullName, CryptographyUtils.HashMethod.Sha512) },
                ["downloads"] = new JArray(pair.Value.OrderBy(url => url.Contains("modrinth.com"))),
                ["fileSize"] = mod.File.Length
            });
            // Copies can inherit readonly attributes from the game files. Only
            // the staged copy is removed after its hosted metadata is recorded.
            FileUtils.Delete(mod.File.FullName);
        }
        task.SetProgress(0.2);
        JObject dependencies = new() { ["minecraft"] = host.Version(request.Instance).VanillaName };
        if (host.Version(request.Instance).ModLoaders.HasFlagF(ModLoaders.Forge)) dependencies.Add("forge", host.Version(request.Instance).ModLoaderVersions[ModLoaders.Forge]);
        if (host.Version(request.Instance).ModLoaders.HasFlagF(ModLoaders.Fabric)) dependencies.Add("fabric-loader", host.Version(request.Instance).ModLoaderVersions[ModLoaders.Fabric]);
        if (host.Version(request.Instance).ModLoaders.HasFlagF(ModLoaders.NeoForge)) dependencies.Add("neoforge", host.Version(request.Instance).ModLoaderVersions[ModLoaders.NeoForge]);
        JObject result = new() { ["game"] = "minecraft", ["formatVersion"] = 1, ["versionId"] = request.Version, ["name"] = request.Name, ["summary"] = host.Info(request.Instance), ["files"] = files, ["dependencies"] = dependencies };
        // Optional launcher hint. Keep icon.png for clients that discover the file by convention.
        if (request.IconPng is { Length: > 0 }) result["icon"] = "icon.png";
        FileUtils.Write(request.CacheFolder + @"modpack\modrinth.index.json", result.ToString(Formatting.Indented));
        if (request.IncludeLauncher) {
            FileUtils.CreateZipFromDirectory(request.CacheFolder + "modpack.mrpack", request.CacheFolder + @"modpack\"); task.SetProgress(0.5);
            DirectoryUtils.Delete(request.CacheFolder + @"modpack\"); task.SetProgress(0.6);
            FileUtils.CreateZipFromDirectory(request.PackPath, request.CacheFolder); task.SetProgress(0.9);
        } else { FileUtils.CreateZipFromDirectory(request.PackPath, request.CacheFolder + @"modpack\"); task.SetProgress(0.8); }
        host.Explorer(request.PackPath);
    }
}
