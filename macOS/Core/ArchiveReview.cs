// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task<string> ArchiveDigest(string file,bool curse,CancellationToken token) {
        await using var stream = File.OpenRead(file);
        var digest = curse ? await SHA1.HashDataAsync(new TransferMetrics.Reader(stream),token):
            await SHA512.HashDataAsync(new TransferMetrics.Reader(stream),token);
        return Convert.ToHexStringLower(digest);
    }

    private static async Task<object> ReviewArchives(JObject input,JObject[] requests,CancellationToken token) {
        string kind = input.Value<string>("kind") ?? "";
        if (kind is not ("map" or "shader" or "datapack" or "resourcepack"))
            throw new IOException("整合包需要逐个创建实例。");
        bool map = kind=="map",dataPack = kind=="datapack";
        string game = ProjectGameVersion(input);
        ProjectKind type = map ? new(ResourceTypes.Map,"minecraft","saves",".zip"):ProjectType(kind);
        string directory = ProjectInstance(input,type,game).Directory;
        if (dataPack) {
            directory = QuickPlayWorldRules.WorldPath(directory,Name(input.Value<string>("world") ?? ""),Boundary);
            if (!File.Exists(Under(directory,"level.dat"))) throw new IOException("目标存档已变化，请重新选择。");
        }
        var instance = DirectoryBinding.Capture(VersionDirectory(input));
        var binding = DirectoryBinding.Capture(directory);
        string folder = Under(directory,type.Directory);
        var review = new InstallReview();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int policy = ReleasePolicy(input);
        for (int i=0;i<requests.Length;i++) {
            token.ThrowIfCancellationRequested();
            string project = requests[i].Value<string>("project")!;
            bool cf = IsCurse(project);
            string? revision = requests[i].Value<string>("revision");
            Report($"核对资源版本（{i+1}/{requests.Length}）",0.03+0.24*i/requests.Length);
            try {
                ResourceVersionModel release;
                string digest;
                if (cf) {
                    var candidates = await CurseCompatible(input,project,game,"",token,type.Type);
                    release = candidates.FirstOrDefault(r=>(revision == null || r.Id == revision) && r.ReleaseTypeCode<=policy)
                        ?? throw new IOException("没有适用于此游戏版本的可下载文件。");
                    digest = release.Hash!;
                } else {
                    if (map) throw new IOException("仅支持来自 CurseForge 的 Java 版地图。");
                    (release,digest) = await ProjectRelease(project,type,game,revision,token);
                    if (release.ReleaseTypeCode>policy) throw new IOException("没有符合发布类型的可用版本。");
                }
                var platform = cf ? ResourcePlatforms.CurseForge:ResourcePlatforms.Modrinth;
                _ = ReviewedSource(platform,release);
                string file = ResourceLeaf(input,project,release.FileName!);
                string leaf = map ? Name(Path.GetFileNameWithoutExtension(file)):file;
                string path = Under(folder,leaf);
                if (names.Contains(leaf)) throw new IOException("本批次有同名资源，已跳过："+leaf);
                bool present = false;
                if (!map && file != release.FileName && (Path.Exists(Under(folder,release.FileName!)) ||
                    Path.Exists(Under(folder,release.FileName!+".disabled")))) throw new IOException("已有原始文件名的资源，未重复安装。");
                if (Path.Exists(path)) {
                    if (!map && File.Exists(path) && new FileInfo(path).Length==release.Size &&
                        string.Equals(await ArchiveDigest(path,cf,token),digest,StringComparison.OrdinalIgnoreCase)) present=true;
                    else throw new IOException("已存在同名文件或存档，原件将保留："+leaf);
                }
                if (!map && Path.Exists(Under(folder,leaf+".disabled"))) throw new IOException("此资源已安装并禁用。");
                names.Add(leaf);
                review.Files.Add(new(new ReviewedFile(project,release.Display ?? file,release.Id!,file,release.Size,
                    release.Display ?? file,release.ReleaseTypeDisplay,true,present,digest),platform,release));
            } catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) {
                review.Skipped.Add(new(project,ReviewFailure(error)));
            }
        }
        var selected = review.Downloads(false);
        if (selected.Sum(x=>x.Info.size)>2L<<30) review.Conflicts.Add("下载总量超过 2 GiB，请分批安装。");
        instance.Verify();binding.Verify();token.ThrowIfCancellationRequested();
        string proof = ProposalDigest(input,review,folder,new {
            directory=binding, manifest=ReadProfile(Root(input),Name(input.Value<string>("id")!)).Json.ToString(Formatting.None)
        });
        if (input.Value<string>("action")=="review") return review.Present(proof);
        VerifyReview(input,proof);
        if (selected.Length==0 || review.Conflicts.Count>0) throw new IOException("没有可安装的文件或已超出批次限制。");
        Directory.CreateDirectory(folder);
        var target = DirectoryBinding.Capture(folder);
        string stage = Under(folder,".pcl-archives-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var staged = DirectoryBinding.Capture(stage);
        var completed = new List<(string Path,DirectoryBinding Binding,ReviewCandidate File)>();
        try {
            await DownloadReview(selected,stage,staged,async (candidate,path,ct)=>{
                await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                if (candidate.Platform==ResourcePlatforms.CurseForge) await CurseDownload(candidate.Release,output,ct);
                else await ReadProjectData(ReviewedSource(candidate.Platform,candidate.Release),output,candidate.Release.Size,ct,candidate.Info.digest);
            },token);
            var moves = new List<(ReviewCandidate File,string From,string To,DirectoryBinding Source)>();
            foreach (var file in selected) {
                token.ThrowIfCancellationRequested();
                instance.Verify();binding.Verify();target.Verify();staged.Verify();
                string path = Under(stage,file.Info.file);
                string leaf = map ? Name(Path.GetFileNameWithoutExtension(file.Info.file)):file.Info.file;
                if (map) {
                    await ImportWorldFile(stage,path,leaf,token);
                    path = Under(stage,"saves",leaf);
                } else {
                    InstanceResourcePackageRules.ValidatePackage(path,type.Type==ResourceTypes.Shader ? 3:2);
                    using var archive = ZipFile.OpenRead(path);
                    if (dataPack && !archive.Entries.Any(e=>e.FullName.StartsWith("data/",StringComparison.Ordinal) && e.Name.Length>0))
                        throw new IOException("数据包缺少 data 目录。");
                    foreach (var entry in archive.Entries) CheckWorldEntry(entry);
                }
                string to = Under(folder,leaf);
                if (Path.Exists(to) || !map && Path.Exists(Under(folder,leaf+".disabled")))
                    throw new IOException("目标文件或存档已存在，请重新检查。");
                moves.Add((file,path,to,DirectoryBinding.Capture(path)));
            }
            _ = ProjectInstance(input,type,game);
            foreach (var move in moves) {
                token.ThrowIfCancellationRequested();
                instance.Verify();binding.Verify();target.Verify();staged.Verify();move.Source.Verify();
                if (map) {
                    // The validated map is nested in the batch's staging tree,
                    // on the target volume. Require Darwin's exclusive rename.
                    string from = Under(stage,"saves",Path.GetFileName(move.To));
                    string to = Under(folder,Path.GetFileName(move.To));
                    if (move.From!=from || move.To!=to || RenameDirectoryExclusive(from,to,4)!=0)
                        throw new IOException("地图名称已被占用或无法安全导入地图。");
                }
                else {
                    if (!string.Equals(await ArchiveDigest(move.From,move.File.Platform==ResourcePlatforms.CurseForge,token),
                            move.File.Info.digest,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("资源校验值已改变。");
                    move.Source.Verify();target.Verify();
                    if (Path.Exists(Under(folder,move.File.Info.file+".disabled"))) throw new IOException("同名资源已禁用。");
                    File.Move(move.From,move.To,overwrite:false);
                }
                completed.Add((move.To,move.Source with {Path=move.To},move.File));
            }
        } catch {
            // A world may be opened by another process immediately after its
            // exclusive publication. Never remove a published save on rollback.
            if (map && completed.Count>0)
                throw new IOException($"已导入 {completed.Count} 个新存档，其余地图未导入。原有存档均保留。");
            foreach (var item in completed.AsEnumerable().Reverse()) {
                try {
                    target.Verify();item.Binding.Verify();
                    if (await ArchiveDigest(item.Path,item.File.Platform==ResourcePlatforms.CurseForge,CancellationToken.None)!=item.File.Info.digest) continue;
                    item.Binding.Verify();
                    File.Delete(item.Path);
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {}
            }
            throw;
        } finally {
            target.Verify();staged.Verify();
            Directory.Delete(stage,true);
        }
        return ReviewReceipt(selected,review.Skipped.Count);
    }
}
