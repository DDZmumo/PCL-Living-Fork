using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class LocalResourceLoaderEngine<TLocal, TProject, TVersion>
    where TLocal : LocalResourceFileData<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    private void LoadModrinth(List<PendingMod> mods, string vanillaVersion, ModLoaders targetLoaders, LocalResourceOnlineTask<TLocal> task, Thread currentTaskThread,
            Dictionary<TLocal, (TVersion File, string Log)> candidates) {
        var hashes = mods.Select(m => m.Hash);
        JObject versions = (JObject)host.Request("https://api.modrinth.com/v2/version_files", HttpMethod.Post,
            "{\"hashes\": [\"" + string.Join("\",\"", hashes) + "\"], \"algorithm\": \"sha1\"}", "application/json");
        host.Info($"从 Modrinth 获取到 {versions.Count} 个本地 Mod 的对应信息");
        if (versions.Count == 0) return;
        Dictionary<string, List<PendingMod>> mapping = new();
        Dictionary<TLocal, List<string>> loaders = new();
        Dictionary<TLocal, TVersion> installed = new();
        foreach (var mod in mods) {
            var (entry, hash) = mod;
            if (versions[hash] is not JObject version) continue;
            JToken? matchingFile = version["files"]?.FirstOrDefault(file => (string?)file["hashes"]?["sha1"] == hash);
            if (matchingFile is null) continue;
            string projectId = version["project_id"]!.ToString();
            string key = ResourceProjectKey.Get(ResourcePlatforms.Modrinth, projectId);
            if (host.ProjectCache().TryGetValue(key, out TProject? cached) && cached.Platform == ResourcePlatforms.Modrinth && entry.Project is null) entry.Project = cached;
            if (!mapping.TryGetValue(projectId, out var matches)) mapping[projectId] = matches = new();
            matches.Add(mod);
            JObject matchedVersion=(JObject)version.DeepClone();
            matchedVersion["files"]=new JArray(matchingFile.DeepClone());
            TVersion file = host.ReadVersion(matchedVersion, ResourceTypes.Mod);
            installed[entry]=file;
            loaders[entry] = targetLoaders==ModLoaders.None ? version["loaders"]!.Select(l => l.ToString().Lower()).Distinct().OrderBy(l => l).ToList()
                : Enum.GetValues<ModLoaders>().Where(loader=>loader!=ModLoaders.None && loader!=ModLoaders.All && (loader & targetLoaders)!=0)
                    .Select(loader=>loader.ToString().ToLowerInvariant()).ToList();
            if (entry.ProjectVersion is null || entry.ProjectVersion.ReleaseDate < file.ReleaseDate) entry.ProjectVersion = file;
            else entry.ProjectVersion.Version = file.Version;
        }
        if (task.IsCanceledWithThread(currentTaskThread)) return;
        host.Info($"需要从 Modrinth 获取 {mapping.Count} 个本地 Mod 的工程信息");
        if (!mapping.Any()) return;
        JArray projects = (JArray)host.Request("https://api.modrinth.com/v2/projects?ids=[\"" + string.Join("\",\"", mapping.Keys) + "\"]", null, null, null);
        foreach (JToken json in projects) {
            TProject project = host.CreateProject((JObject)json);
            foreach (var mod in mapping[project.Id!]) mod.Entry.Project = project;
        }
        host.Info("已从 Modrinth 获取本地 Mod 信息，继续获取更新信息");
        var toUpdate = mapping.Values.SelectMany(list => list);
        string updateData = string.Join(",", toUpdate.Select(m => "{\"hash\": \"" + m.Hash + "\", \"loaders\": [\"" + string.Join("\",\"", loaders[m.Entry]) + "\"], \"game_versions\": [\"" + vanillaVersion + "\"]}"));
        JObject updates = (JObject)host.Request("https://api.modrinth.com/v2/version_files/update_individual", HttpMethod.Post,
            "{\"algorithm\": \"sha1\", \"hashes\": [" + updateData + "]}", "application/json");
        foreach (var (entry, hash) in mods) {
            if (updates[hash] is not JObject newer || !installed.TryGetValue(entry,out TVersion? current)) continue;
            if (newer["game_versions"]?.Any(version=>version.ToString()==vanillaVersion)!=true) continue;
            TVersion update = host.ReadVersion(newer, ResourceTypes.Mod);
            if (!update.DownloadAvailable) continue;
            if (!SupportsUpdateLoader(update.ModLoaders,targetLoaders,current.ModLoaders)) continue;
            host.Trace(() => $"本地文件 {current.FileName} 在 Modrinth 上的最新版为 {update.FileName}");
            if (current.ReleaseDate >= update.ReleaseDate || (current.Hash ?? "") == (update.Hash ?? "")) continue;
            string changelog = $"https://modrinth.com/mod/{newer["project_id"]}/changelog?g={vanillaVersion}";
            candidates[entry] = (update, changelog);
        }
        host.Info("从 Modrinth 获取本地 Mod 信息结束");
    }
}
