// SPDX-License-Identifier: MPL-2.0
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // The shared synchronous resolver owns traversal, pin propagation, cycle
    // detection and duplicate-name checks. The adapter only supplies verified
    // provider metadata, installed-file evidence and the selected file bytes.
    private sealed class DependencyCatalog(JObject input, string game, ModLoaders loader,
        Dictionary<string,InstalledMod> inventory, CancellationToken token) {
        private readonly Dictionary<(ResourcePlatforms,string),ResourceProjectModel> projects = [];
        private readonly Dictionary<(ResourcePlatforms,string),ResourceVersionModel[]> versions = [];
        private readonly Dictionary<(ResourcePlatforms,string),ResourceVersionModel> exact = [];
        private readonly Dictionary<ResourceVersionModel,string> digests = [];
        private readonly Dictionary<(long,string),InstalledMod> local = inventory.Values
            .OrderByDescending(file=>file.Enabled).DistinctBy(file=>(file.Size,file.Hash)).ToDictionary(file=>(file.Size,file.Hash));
        private int lookups;

        private void Lookup() {
            token.ThrowIfCancellationRequested();
            if (++lookups > 256) throw new IOException("依赖查询数量超过上限，请分批补全。");
        }

        private static string Id(string value) => ProjectID(value) ? value : throw new IOException("平台项目或版本 ID 无效。");

        private ResourceVersionModel Parse(JObject raw) {
            if (raw["dependencies"] is not JArray || raw["files"] is not JArray {Count:>0} files ||
                raw.Value<string>("status") != "listed" || !ProjectID(raw.Value<string>("id")) ||
                !ProjectID(raw.Value<string>("project_id")))
                throw new IOException("无法验证 Modrinth 模组版本或依赖声明。");
            var selected = files.OfType<JObject>().FirstOrDefault(f=>f.Value<bool>("primary")) ?? files[0];
            var version = ResourceVersionRules.FromPlatformJson(raw,ResourceTypes.Mod,()=>
                new ResourceVersionModel(new ResourceVersionServices {MirrorUrl=url=>url}));
            if (selected?["hashes"]?.Value<string>("sha512") is not {Length:128} sha || !sha.All(char.IsAsciiHexDigit))
                throw new IOException("模组文件缺少有效的 SHA-512 校验值。");
            digests[version] = sha;
            return version;
        }

        private ResourceProjectModel Project(ResourcePlatforms source,string id,CancellationToken stop) {
            if (projects.TryGetValue((source,id),out var saved)) return saved;
            Lookup();
            ResourceProjectModel project;
            if (source == ResourcePlatforms.CurseForge) {
                project = CurseProject(input,id,stop).GetAwaiter().GetResult();
            } else {
                var data = ProjectJson("https://api.modrinth.com/v2/project/"+Id(id),stop).GetAwaiter().GetResult() as JObject;
                if (data?.Value<string>("id") != id || data.Value<string>("project_type") != "mod" ||
                    data.Value<string>("client_side") == "unsupported")
                    throw new IOException("无法确认前置的项目类型或客户端支持。");
                project = new ResourceProjectModel(data,new ResourceProjectServices {
                    MirrorUrl=url=>url,StoreCache=_=>{},Info=_=>{},ImageRoot=()=>"",AllDrops=()=>null
                });
            }
            if (project.Id != id || !project.Types.HasFlag(ResourceTypes.Mod) || project.Platform != source)
                throw new IOException("模组项目的平台或类型不匹配。");
            return projects[(source,id)] = project;
        }

        internal ResourceVersionModel[] Compatible(ResourcePlatforms source,string id,CancellationToken stop) {
            if (versions.TryGetValue((source,id),out var cached)) return cached;
            Lookup();
            var key = loader.ToString().ToLowerInvariant();
            if (source==ResourcePlatforms.CurseForge)
                return versions[(source,id)] = CurseCompatible(input,id,game,key,stop).GetAwaiter().GetResult();
            var entries = CompatibleVersions(Id(id),ProjectType("mod") with {Loader=key},game,stop).GetAwaiter().GetResult();
            return versions[(source,id)] = entries.Select(Parse).ToArray();
        }

        internal ResourceVersionModel Exact(ResourcePlatforms source,string? id,string revision,CancellationToken stop) {
            if (exact.TryGetValue((source,revision),out var cached) && (id == null || cached.ProjectId == id)) return cached;
            Lookup();
            ResourceVersionModel version;
            if (source == ResourcePlatforms.CurseForge) {
                version = CurseExact(input,id ?? "",revision,stop).GetAwaiter().GetResult();
            } else {
                if (ProjectJson("https://api.modrinth.com/v2/version/"+Id(revision),stop).GetAwaiter().GetResult() is not JObject raw)
                    throw new IOException("无法读取 Modrinth 版本。");
                version = Parse(raw);
            }
            if (version.Id != revision || (id != null && version.ProjectId != id))
                throw new IOException("平台返回的项目或版本已变化。");
            return exact[(source,revision)] = version;

        }

        internal bool IsInstalled(ResourceVersionModel release,CancellationToken stop) {
            stop.ThrowIfCancellationRequested();
            return release.Hash != null && local.TryGetValue((release.Size,release.Hash),out var match) && match.Enabled;
        }

        internal void CheckFile(ResourceVersionModel release) {
            if (!release.ResourceType.HasFlag(ResourceTypes.Mod) || !release.DownloadAvailable ||
                !release.ModLoaders.HasFlag(loader) || !(release.ExactGameVersions ?? release.GameVersions).Contains(game) ||
                release.Hash is not {Length:40} digest || !digest.All(char.IsAsciiHexDigit) ||
                release.Size is <=0 or > 1_073_741_824 || !Name(release.FileName!).EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new IOException("模组或前置不兼容当前 Minecraft 版本和加载器，或缺少文件校验。");
            if (local.TryGetValue((release.Size,digest),out var file) && !file.Enabled)
                throw new IOException("前置已安装但处于禁用状态，请在模组页确认后启用："+file.Name);
        }

        internal string FileDigest(ResourcePlatforms source,ResourceVersionModel version) =>
            source == ResourcePlatforms.Modrinth ? digests[version]:version.Hash!;

        internal ModDownloadDependencyPlan<ResourceVersionModel> Propose(ResourcePlatforms platform,ResourceVersionModel root) {
            var project = Project(platform,root.ProjectId!,token);
            var resolver = new ModDownloadDependencyResolver<ResourceVersionModel> {
                Project = Project,Versions = Compatible,ExactVersion = Exact,Installed = IsInstalled
            };
            return resolver.Resolve(project,root,game,loader,token);
        }

        internal ModDownloadDependencyPlan<ResourceVersionModel> Resolve(ResourcePlatforms platform,ResourceVersionModel root) {
            var plan = Propose(platform,root);
            if (!plan.CanInstall) {
                var messages = plan.Problems.Concat(plan.Dependencies.Where(item=>item.Failure != null)
                    .Select(item=>item.ProjectId+" · "+item.Failure));
                throw new IOException("无法自动补全必需前置："+string.Join("；",messages.Take(4)));
            }
            return plan;
        }

        // Match only the owners of missing required edges. The request sends
        // hexadecimal SHA-1s, never paths, names, JAR contents or credentials.
        internal async Task<Dictionary<string,ResourceVersionModel>> MatchInstalled(InstalledMod[] owners) {
            if (owners.Length>128) throw new IOException("需要查询的模组过多，请分批处理。");
            if (owners.Length==0) return [];
            var hashes = owners.Select(file=>file.Hash).Distinct().ToArray();
            var data = await Fingerprints(hashes,"",token);
            Dictionary<string,ResourceVersionModel> matches = [];
            foreach (var owner in owners) {
                if (data[owner.Hash] is not JObject entry || entry["files"] is not JArray files) continue;
                var file = files.OfType<JObject>().FirstOrDefault(f=>f["hashes"]?.Value<string>("sha1") == owner.Hash &&
                    f.Value<long>("size") == owner.Size);
                if (file == null) continue;
                var snapshot = (JObject)entry.DeepClone();
                snapshot["files"] = new JArray(file.DeepClone());
                var release = Parse(snapshot);
                await using var stream = File.OpenRead(owner.Path);
                string full = Convert.ToHexStringLower(await SHA512.HashDataAsync(new TransferMetrics.Reader(stream),token));
                if (!string.Equals(full,digests[release],StringComparison.OrdinalIgnoreCase)) continue;
                matches[owner.Hash] = release;
            }
            return matches;
        }

        internal async Task Download(ResourcePlatforms source,ResourceVersionModel release,string path,CancellationToken stop) {
            await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
            if (source == ResourcePlatforms.CurseForge) await CurseDownload(release,output,stop);
            else {
                var url = ProjectAddress(release.DownloadUrls![0],"cdn.modrinth.com");
                if (Uri.UnescapeDataString(url.AbsolutePath).Split('/') is not ["","data",var project,"versions",var tag,var file] ||
                    project != release.ProjectId || (tag != release.Id && tag != release.Version) || file != release.FileName)
                    throw new IOException("前置文件地址与已核对的项目或版本不一致。");
                await ReadProjectData(url,output,release.Size,stop,digests[release]);
            }
            output.Position = 0;
            if (output.Length != release.Size ||
                Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(output),stop)) != release.Hash)
                throw new IOException("前置文件大小或 SHA-1 校验失败。");
        }
    }

    private static async Task<JObject> Fingerprints(object hashes,string suffix,CancellationToken token) {
        using var slot = new TransferMetrics.DownloadSlot();
        using var request = new HttpRequestMessage(HttpMethod.Post,"https://api.modrinth.com/v2/version_files"+suffix) {
            Content = JsonContent.Create(new {hashes,algorithm="sha1"})
        };
        using var response = await Net.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(16L<<20,token);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(token);
        TransferMetrics.Download(bytes.Length);
        if (InstallJson(new UTF8Encoding(false,true).GetString(bytes)) is not JObject data)
            throw new IOException("无法读取 Modrinth 文件指纹匹配结果。");
        return data;
    }
}
