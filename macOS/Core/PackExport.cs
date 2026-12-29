// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task ResolveExportLinks(JObject input, string folder, string format, PackExportFile[] files,
        CancellationToken token) {
        var assets = files.Where(file=>file.IsResource).ToArray();
        if (format == "modrinth") {
            foreach (var chunk in assets.Chunk(80)) {
                token.ThrowIfCancellationRequested();
                var revisions = await Fingerprints(chunk.Select(file=>file.Sha1!).Distinct().ToArray(),"",token);
                foreach (var file in chunk) {
                    if (revisions[file.Sha1!] is not JObject release || release["files"] is not JArray members ||
                        release.Value<string>("status") != "listed" || !ProjectID(release.Value<string>("project_id")) ||
                        !ProjectID(release.Value<string>("id"))) continue;
                    var matches = members.OfType<JObject>().Where(item =>
                        item["hashes"]?.Value<string>("sha1") == file.Sha1 &&
                        item["hashes"]?.Value<string>("sha512") == file.Sha512 && item.Value<long>("size") == file.Bytes).ToArray();
                    if (matches.Length != 1 || matches[0].Value<string>("url") is not string address) continue;
                    var url = PackSource(address);
                    if (url.Query.Length > 0 ||
                        Uri.UnescapeDataString(url.AbsolutePath).Split('/') is not ["","data",var owner,"versions",var tag,var leaf] ||
                        owner != release.Value<string>("project_id") ||
                        tag != release.Value<string>("id") && tag != release.Value<string>("version_number") ||
                        leaf != matches[0].Value<string>("filename")) continue;
                    file.Hosted = new JObject {
                        ["path"] = file.Path.Normalize(),["fileSize"] = file.Bytes,
                        ["hashes"] = new JObject {["sha1"]=file.Sha1,["sha512"]=file.Sha512},
                        ["downloads"] = new JArray(url.AbsoluteUri)
                    };
                }
            }
        } else if (format == "curseforge") {
            foreach (var file in assets) {
                token.ThrowIfCancellationRequested();
                var type = file.Group switch {
                    "mods" => ResourceTypes.Mod, "shaders" => ResourceTypes.Shader, _ => ResourceTypes.ResourcePack
                };
                var found = await CurseInstalled(input,Under(folder,file.Path),type,token);
                if (found == null || found.FileName != Path.GetFileName(file.Path)) continue;
                var selected = await CurseExact(input,found.ProjectId!,found.Id!,token,type);
                if (selected.Hash != file.Sha1 || selected.Size != file.Bytes || selected.FileName != found.FileName) continue;
                file.Hosted = new JObject {
                    ["projectID"]=long.Parse(CurseID(selected.ProjectId!)),
                    ["fileID"]=long.Parse(CurseID(selected.Id!)),["required"]=true
                };
            }
        }
    }

    private static Dictionary<string,byte[]> ExportManifest(string format, Edition edition,
        string title, string version, string author, string summary, PackExportFile[] files, byte[]? icon) {
        string? key = edition.Loader == ModLoaders.None ? null : edition.Key;
        var linked = new JArray(files.Where(file=>file.Hosted != null).Select(file=>file.Hosted!));
        var result = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        void Json(string path,JObject json) {
            byte[] bytes = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            if (bytes.Length > 8L<<20) throw new IOException("整合包索引过大，请减少导出文件。");
            result.Add(path,bytes);
        }
        if (icon != null) result["icon.png"] = icon;
        switch (format) {
            case "modrinth": {
                var deps = new JObject {["minecraft"]=edition.Minecraft};
                if (key != null) deps[key=="fabric" ? "fabric-loader":key] = edition.Pin;
                var index = new JObject {["formatVersion"]=1,["game"]="minecraft",["name"]=title,["versionId"]=version,
                    ["summary"]=summary,["files"]=linked,["dependencies"]=deps};
                if (icon != null) index["icon"] = "icon.png";
                Json("modrinth.index.json",index);
                break;
            }
            case "curseforge": {
                var loaders = new JArray();
                if (key != null) loaders.Add(new JObject {["id"]=key+"-"+edition.Pin,["primary"]=true});
                Json("manifest.json",new JObject {
                    ["minecraft"]=new JObject {["version"]=edition.Minecraft,["modLoaders"]=loaders},
                    ["manifestType"]="minecraftModpack",["manifestVersion"]=1,["name"]=title,["version"]=version,
                    ["author"]=author,["files"]=linked,["overrides"]="overrides"
                });
                break;
            }
            case "mcbbs": {
                var addons = new JArray(new JObject {["id"]="game",["version"]=edition.Minecraft});
                if (key != null) addons.Add(new JObject {["id"]=key,["version"]=edition.Pin});
                if (edition.OptiFine != null)
                    addons.Add(new JObject {["id"]="optifine",["version"]="HD_"+edition.OptiFine.Split("_HD_").Last()[..^4]});
                var entries = new JArray(files.Select(file=>new JObject {
                    ["type"]="addon",["path"]=file.Path.Normalize(),["hash"]=file.Sha1
                }));
                Json("mcbbs.packmeta",new JObject {
                    ["packtype"]="minecraft",["packver"]=1,["name"]=title,["version"]=version,
                    ["author"]=author,["description"]=summary,["addons"]=addons,["files"]=entries
                });
                break;
            }
            case "mmc": {
                var components = new JArray(new JObject {["uid"]="net.minecraft",["version"]=edition.Minecraft,["important"]=true});
                if (key == "fabric") components.Add(new JObject {
                    ["uid"]="net.fabricmc.intermediary",["version"]=edition.Minecraft,["dependencyOnly"]=true
                });
                if (key != null) components.Add(new JObject {
                    ["uid"]=key switch {"forge"=>"net.minecraftforge","neoforge"=>"net.neoforged","liteloader"=>"com.mumfrey.liteloader",_=>"net.fabricmc.fabric-loader"},
                    ["version"]=edition.Pin
                });
                Json("mmc-pack.json",new JObject {["formatVersion"]=1,["components"]=components});
                static string Field(string value) => value.Replace("\\","\\\\");
                result["instance.cfg"]=Encoding.UTF8.GetBytes($"[General]\nInstanceType=OneSix\nname={Field(title)}\nManagedPackVersionName={Field(version)}\n");
                break;
            }
        }
        return result;
    }

    private static async Task<object> PackExport(JObject input,CancellationToken token) {
        Report("检查可导出的文件",0.01);
        var inventory = ScanPackExport(input,token);
        var state = inventory.State;
        var edition = state.Current;
        if (input.Value<string>("action") == "scan") {
            var pack = PackEngine().Detect(state.Folder);
            return new {
                signature = inventory.Signature, omitted = inventory.Omitted, minecraft = edition.Minecraft,
                loader = edition.Label, optiFine = edition.OptiFine,
                name = pack?.Value<string>("name") ?? state.Id, version = pack?.Value<string>("version") ?? "1.0.0",
                files = inventory.Files.Select((file,i)=>new {id=i,path=file.Path,group=file.Group,bytes=file.Bytes})
            };
        }
        if (input.Value<string>("signature") != inventory.Signature)
            throw new IOException("实例文件已变化，请刷新后重新导出。");
        string Field(string key,bool required = false,int limit = 200) {
            string value = input.Value<string>(key)?.Trim() ?? "";
            if (value.Length>limit || required && value.Length==0 || value.Any(char.IsControl) ||
                value.IndexOfAny(['\u0085','\u2028','\u2029']) >= 0)
                throw new IOException("整合包名称、版本、作者或简介不符合要求。");
            return value;
        }
        string title = Field("title",true), version = Field("version",true), author = Field("author"), summary = Field("summary",limit:1000);
        string format = input.Value<string>("format") ?? "";
        if (format is not ("modrinth" or "curseforge" or "mmc" or "mcbbs")) throw new IOException("请选择导出格式。");
        if (edition.Loader==ModLoaders.LiteLoader && format is not ("mcbbs" or "mmc"))
            throw new IOException("LiteLoader 实例请导出为 MultiMC / Prism 或 MCBBS。");
        if (edition.OptiFine != null && format != "mcbbs")
            throw new IOException("此实例含有 OptiFine，请选择 MCBBS 格式，仅记录组件版本。");
        byte[]? icon = input["icon"]?.ToObject<byte[]>();
        if (icon != null && (icon.Length is < 32 or > 524288 || !icon.AsSpan().StartsWith(new byte[] {137,80,78,71,13,10,26,10})))
            throw new IOException("请选择不超过 512 KiB 的 PNG 图标。");
        if (input["files"] is not JArray selected || selected.Count > inventory.Files.Length)
            throw new IOException("导出选择不完整。");
        var ids = new SortedSet<int>();
        foreach (var value in selected) {
            if (value.Type != JTokenType.Integer || value.Value<int>() < 0 || value.Value<int>() >= inventory.Files.Length ||
                !ids.Add(value.Value<int>())) throw new IOException("导出清单含重复或无效的文件。");
        }
        var files = ids.Select(id=>inventory.Files[id]).ToArray();
        if (files.Sum(file=>file.Bytes) > MaxPackBytes - (16L << 20)) throw new IOException("整合包内容超过 12 GiB，请减少导出文件。");
        if (edition.Loader==ModLoaders.Fabric && edition.OptiFine!=null &&
            !files.Any(file=>file.Path.StartsWith("mods/optifabric-",StringComparison.OrdinalIgnoreCase) && file.Path.EndsWith(".jar")))
            throw new IOException("请勾选启用中的 OptiFabric 文件，以便重新导入此整合包。");
        bool hosted = input.Value<bool?>("hosted") == true;
        if (hosted && format is not ("modrinth" or "curseforge")) throw new IOException("此导出格式不支持在线资源引用。");
        TransferMetrics.BeginBatch(files.Length);
        int count = 0;
        foreach (var file in files) {
            await HashExportFile(state.Game,file,null,token);
            TransferMetrics.FileDone();
            if (++count % Math.Max(1, files.Length/100) == 0) Report("校验导出文件",0.03+0.36*count/files.Length);
        }
        if (hosted) {
            Report("匹配平台上的相同资源文件",0.42);
            await ResolveExportLinks(input,state.Game,format,files,token);
        }
        var manifest = ExportManifest(format,edition,title,version,author,summary,files,icon);
        var embedded = files.Where(file=>file.Hosted == null).ToArray();
        var unhosted = embedded.Where(file=>file.IsResource).ToArray();
        string proof = PackageSignature(new {
            inventory.Signature,format,hosted,manifest,files=files.Select(file=>new {file.Path,file.Sha512})
        });
        if (input.Value<string>("action") == "preview") {
            return new {
                proof, count = files.Length, bytes = embedded.Sum(file=>file.Bytes),
                references = files.Length - embedded.Length, bundled = unhosted.Length,
                assets = unhosted.Select(file=>file.Path).Take(100)
            };
        }
        if (input.Value<string>("action") != "export" || input.Value<string>("proof") != proof ||
            input.Value<bool?>("approved") != true || unhosted.Length > 0 && input.Value<bool?>("includeLocal") != true)
            throw new IOException("请重新预览整合包并确认内置文件的分发权限。");
        return await WriteExportArchive(input,inventory,manifest,embedded,format,token);
    }

    private static async Task<object> WriteExportArchive(JObject input,PackInventory inventory,
        Dictionary<string,byte[]> manifest,PackExportFile[] files,string format,CancellationToken token) {
        if (input["destination"] is not JObject destination ||
            destination.Value<uint?>("device") is not uint device || destination.Value<ulong?>("inode") is not ulong inode)
            throw new IOException("请选择导出位置。");
        string target = Root(destination);
        var output = new DirectoryBinding(target,device,inode);
        output.Verify();
        foreach (string folder in new[] {inventory.State.Folder,inventory.State.Game}) {
            var source = DirectoryBinding.Capture(folder);
            for (var parent = new DirectoryInfo(target); parent != null; parent=parent.Parent)
                if (DirectoryBinding.Capture(parent.FullName) with {Path=folder} == source)
                    throw new IOException("请在当前实例目录外导出整合包。");
        }
        string name = Name(input.Value<string>("name") ?? "");
        string extension = format=="modrinth" ? ".mrpack":".zip";
        if (!name.EndsWith(extension,StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用 "+extension+" 文件名。");
        string final = Under(target,name);
        if (Path.Exists(final)) throw new IOException("已有同名文件，请更换导出名称。");
        string temporary = Under(target,".pcl-pack-export-"+Guid.NewGuid().ToString("N")+extension);
        DirectoryBinding? staged = null;
        bool published = false;
        try {
            await using (var stream = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)) {
                staged = DirectoryBinding.Capture(temporary);
                using (var zip = new ZipArchive(stream,ZipArchiveMode.Create,leaveOpen:true,Encoding.UTF8)) {
                    foreach (var (key,value) in manifest) {
                        await using var entry = zip.CreateEntry(key).Open();
                        await entry.WriteAsync(value,token);
                    }
                    string prefix = format=="mmc" ? "minecraft/":"overrides/";
                    TransferMetrics.BeginBatch(files.Length);
                    int count = 0;
                    foreach (var file in files) {
                        token.ThrowIfCancellationRequested();
                        await using var member = zip.CreateEntry(prefix+file.Path.Normalize(),CompressionLevel.Fastest).Open();
                        await HashExportFile(inventory.State.Game,file,member,token);
                        TransferMetrics.FileDone();
                        if (++count % Math.Max(1,files.Length/100) == 0) Report("压缩所选文件",0.48+0.46*count/files.Length);
                    }
                }
                await stream.FlushAsync(token);
                stream.Flush(flushToDisk:true);
            }
            output.Verify();
            staged.Verify();
            if (new FileInfo(temporary).Length > MaxPackBytes) throw new IOException("生成的整合包过大，请减少导出文件。");
            Report("检查压缩包结构与源文件",0.96);
            if (format == "mmc") {
                using var checkedArchive = await MmcArchiveSourceReader.ReadAsync(temporary,legacyEntryNameEncoding:Encoding.UTF8,cancellationToken:token);
                if (checkedArchive.Package.Configuration.Name != input.Value<string>("title")?.Trim())
                    throw new IOException("MMC 整合包名称不能正确写入，请检查特殊字符。");
            }
            if (ScanPackExport(input,token).Signature != inventory.Signature)
                throw new IOException("导出期间实例文件已变化，请重新选择。");
            token.ThrowIfCancellationRequested();
            output.Verify();
            staged.Verify();
            if (RenameDirectoryExclusive(temporary, Under(target,name),4) != 0)
                throw new IOException("导出目标已被占用或无法写入。");
            published = true;
            Report("整合包导出完成",1);
            return new {id=name};
        } finally {
            if (!published && staged != null) {
                output.Verify();
                staged.Verify();
                File.Delete(temporary);
            }
        }
    }
}
