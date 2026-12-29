// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal static partial class Host {
    static Task<object> CursePack(JObject input,CancellationToken token) {
        input["cursePack"] = true;
        return Modpack(input,token);
    }

    private static async Task<PackDocument> ReadCursePack(JObject input,ZipArchive zip,CancellationToken token,string baseFolder = "") {
        if (zip.Entries.Count > 50000) throw new IOException("整合包内文件数量过多。");
        var index = zip.GetEntry(baseFolder+"manifest.json");
        if (index == null || index.Length is <= 0 or > 8*1024*1024 || zip.GetEntry(baseFolder+"modrinth.index.json") != null)
            throw new IOException("请选择包含 manifest.json 的 CurseForge 客户端整合包。");
        byte[] bytes = new byte[(int)index.Length];
        await using (var stream = index.Open()) {
            await stream.ReadExactlyAsync(bytes,token);
            if (stream.ReadByte()!=-1 || PackCrc(0,bytes,(uint)bytes.Length)!=index.Crc32)
                throw new IOException("CurseForge 清单校验失败。");
        }
        if (InstallJson(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF')) is not JObject data ||
            data.Value<string>("manifestType") != "minecraftModpack" || data.Value<int>("manifestVersion") != 1 ||
            data["minecraft"] is not JObject game || data["files"] is not JArray files || files.Count > 10000)
            throw new IOException("不是支持的 CurseForge 整合包。");
        var pack = new PackDocument {
            Format="CurseForge",
            Name=data.Value<string>("name")?.Trim(),Version=data.Value<string>("version")?.Trim(),
            Minecraft=Name(game.Value<string>("version") ?? "")
        };
        if (pack.Name is not {Length:>0 and <=200} || pack.Version is not {Length:>0 and <=200} ||
            pack.Name.Any(char.IsControl) || pack.Version.Any(char.IsControl)) throw new IOException("整合包名称或版本无效。");
        foreach (var loader in game["modLoaders"] ?? new JArray()) {
            string[] pair = (loader.Value<string>("id") ?? "").Split('-',2);
            if (pair.Length != 2 || !VersionTag(pair[1]) || pack.Loaders.Count!=0)
                throw new IOException("加载器配置不受支持。");
            pack.Loaders.Add(pair[0] switch {
                "forge"=>ModLoaders.Forge,"neoforge"=>ModLoaders.NeoForge,"fabric"=>ModLoaders.Fabric,
                _=>throw new IOException("不支持该 CurseForge 加载器。")
            },pair[1]);
        }
        var engine = new PackRules(new());
        long total = 0;
        // LF's manifest file IDs are author pins. Resolve files and project
        // distribution permissions in batches, never from arbitrary ZIP URLs.
        foreach (var chunk in files.Chunk(50)) {
            var ids = chunk.Select(x=>long.Parse(CurseID(x["fileID"]?.ToString() ?? ""))).ToArray();
            var projects = chunk.Select(x=>long.Parse(CurseID(x["projectID"]?.ToString() ?? ""))).Distinct().ToArray();
            var modReply = await CurseRequest(input,CurseOrigin+"mods",token,new JObject {["modIds"]=new JArray(projects)});
            var fileReply = await CurseRequest(input,CurseOrigin+"mods/files",token,new JObject {["fileIds"]=new JArray(ids)});
            if (fileReply["data"] is not JArray rows || modReply["data"] is not JArray mods) throw new IOException("整合包文件无法解析。");
            foreach (var item in chunk) {
                token.ThrowIfCancellationRequested();
                string project = item["projectID"]!.ToString(),id = item["fileID"]!.ToString();
                var info = mods.OfType<JObject>().SingleOrDefault(v=>v["id"]?.ToString()==project);
                if (info == null || info.Value<int>("gameId")!=432 || info.Value<bool?>("allowModDistribution")==false ||
                    info.Value<bool?>("isAvailable")==false) throw new IOException($"{NoDistribution}（项目 {project}）");
                var file = rows.OfType<JObject>().SingleOrDefault(v=>v["id"]?.ToString()==id);
                var type = CurseKind(info.Value<int>("classId"));
                string folder = type switch {
                    ResourceTypes.Mod=>"mods", ResourceTypes.ResourcePack=>"resourcepacks",ResourceTypes.Shader=>"shaderpacks",
                    _=>throw new IOException("整合包中含有无法确定安装目录的文件。")
                };
                if (file == null || CurseParse(file,project,type) is not {} release)
                    throw new IOException($"项目 {project} 的文件 {id} 不可用或不允许第三方分发。");
                if ((total+=release.Size)>MaxPackBytes) throw new IOException("整合包下载大小超出限制。");
                var member = new PackMember {
                    Relative=PackPath(folder+"/"+release.FileName), Hash=PackRules.ValidHash("sha1",release.Hash),
                    Bytes=release.Size, OptionalFile=item.Value<bool?>("required")==false,
                    Identity="curseforge:"+project,FileIdentity="curseforge:"+id,CurseFile=release
                };
                member.Urls.Add(release.DownloadUrls!.Single());
                engine.AddFile(pack,member);
            }
        }
        string prefix = PackPath((data.Value<string>("overrides") ?? "overrides").TrimEnd('/')) + "/";
        ReadOverrides(zip,pack,ref total,[baseFolder+prefix],token);
        return pack;
    }
}
