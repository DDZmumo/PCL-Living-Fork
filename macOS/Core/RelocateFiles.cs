// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private static List<RelocationFile> RelocationTree(Relocation move,CancellationToken token) {
        var entries = new List<RelocationFile>();
        var names = new HashSet<string>(CaseSensitive(move.NewRoot) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        long size = 0;
        void Visit(string folder,int level) {
            if (level>128) throw new IOException("版本目录嵌套过深。");
            foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderBy(x=>x.Name,StringComparer.Ordinal)) {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(move.Folder,child.FullName);
                if (entries.Count >= 250000 || !names.Add(relative.Normalize()))
                    throw new IOException("实例文件过多，或存在目标磁盘无法区分的名称。");
                PackageBoundary(move.Folder,child.FullName);
                if (child is DirectoryInfo dir) {
                    entries.Add(new(relative,ResourceStamp(dir),0,true));
                    Visit(dir.FullName,level+1);
                } else {
                    var file = (FileInfo)child;
                    size = checked(size+file.Length);
                    if (size > 512L<<30) throw new IOException("单次迁移超过 512 GiB。");
                    entries.Add(new(relative,ResourceStamp(file),file.Length));
                }
            }
        }
        Visit(move.Folder,0);
        return entries;
    }

    private static string RelocationDigest(string root,string relative,CancellationToken token,HashAlgorithmName kind) {
        using var source = ReportSource.Read(root,relative,long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("无法读取游戏文件，请检查链接与文件权限。");
        using var hash = IncrementalHash.CreateHash(kind);
        byte[] bytes = new byte[65536];
        while (true) {
            token.ThrowIfCancellationRequested();
            int count = source.Read(bytes,0,bytes.Length);
            if (count == 0) break;
            TransferMetrics.Read(count);
            hash.AppendData(bytes,0,count);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static List<RelocationFile> RelocationAssets(Relocation move,CancellationToken token) {
        Report("检查依赖库和资源索引",0.05);
        var profile = ReadProfile(move.Root,move.Id);
        var files = CheckFiles(move.Root,profile,verify:true,token);
        var selected = new SortedDictionary<string,string?>(StringComparer.Ordinal);
        foreach (string path in files.Classpath.Split(Path.PathSeparator)) {
            if (path == Under(move.Folder,move.Id+".jar")) continue;
            string key = Path.GetRelativePath(move.Root,path);
            if (!key.StartsWith("libraries/",StringComparison.Ordinal)) throw new IOException("版本仍依赖另一个客户端。");
            selected[key] = null;
        }
        if (profile.ForgeLike) foreach (var coordinate in ForgeOutputs(profile)) selected["libraries/"+LibraryPath(coordinate)] = null;
        if (files.Logging is string config) selected[Path.GetRelativePath(move.Root,config)] = null;
        string index = "assets/indexes/"+Name(files.AssetIndex)+".json";
        selected[index] = null;
        using (var input = ReportSource.Read(move.Root,index,long.MinValue,long.MaxValue,out _) ??
                            throw new IOException("资源索引不可读。")) {
            if (input.Length is <=0 or > 16777216) throw new IOException("资源索引大小异常。");
            var data = new byte[input.Length];
            input.ReadExactly(data);
            string code = Convert.ToHexStringLower(SHA256.HashData(data));
            var snapshot = MmcAssetIndexReader.Read(new(code,data),code);
            if (snapshot.HasErrors || snapshot.Index is not { Virtual:false, MapToResources:false } assets)
                throw new IOException("资源索引损坏，或需要旧版布局。");
            foreach (var asset in assets.Objects.DistinctBy(x=>x.Sha1))
                selected["assets/objects/"+asset.Sha1[..2]+"/"+asset.Sha1] = asset.Sha1;
        }
        var result = new List<RelocationFile>();
        foreach (var (key,expected) in selected) {
            token.ThrowIfCancellationRequested();
            if (result.Count % 128 == 0) Report("校验共享文件",0.1+0.22*result.Count/selected.Count);
            string source = Under(move.Root,key);
            string target = Under(move.NewRoot,key);
            var current = new FileInfo(source);
            if (!current.Exists) throw new IOException("缺少游戏资源。请先补全文件。");
            string stamp = ResourceStamp(current);
            string digest = RelocationDigest(move.Root,key,token,HashAlgorithmName.SHA256);
            if (expected != null && RelocationDigest(move.Root,key,token,HashAlgorithmName.SHA1) != expected)
                throw new IOException("游戏资源校验失败，请先补全文件。");
            if (Directory.Exists(target) || File.Exists(target) && RelocationDigest(move.NewRoot,key,token,HashAlgorithmName.SHA256) != digest)
                throw new IOException("目标游戏目录已有不同内容的依赖文件，未覆盖："+Path.GetFileName(target));
            result.Add(new(key,stamp,current.Length,false,digest));
        }
        return result;
    }

    private static void CopyVerifiedFile(string origin,RelocationFile entry,string destination,CancellationToken token,
        Action<DirectoryBinding>? opened=null) {
        string path = Under(origin,entry.Relative);
        var file = new FileInfo(path);
        if (ResourceStamp(file) != entry.Stamp) throw new IOException("源文件已改变，已停止迁移。");
        using var source = ReportSource.Read(origin,entry.Relative,long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("不能迁移链接或特殊文件。");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = new byte[65536];
        using (var output = new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            opened?.Invoke(DirectoryBinding.Capture(destination));
            while (true) {
                token.ThrowIfCancellationRequested();
                int count = source.Read(bytes,0,bytes.Length);
                if (count == 0) break;
                if (output.Position+count > entry.Size) throw new IOException("源文件在复制期间发生变化。");
                hash.AppendData(bytes,0,count);
                output.Write(bytes,0,count);
                TransferMetrics.Read(count);
                TransferMetrics.Write(count);
            }
            output.Flush(true);
        }
        string copied = Convert.ToHexStringLower(hash.GetHashAndReset());
        file.Refresh();
        if (ResourceStamp(file) != entry.Stamp || entry.Digest != null && copied != entry.Digest ||
            new FileInfo(destination).Length != entry.Size ||
            RelocationDigest(Path.GetDirectoryName(destination)!,Path.GetFileName(destination),token,HashAlgorithmName.SHA256) != copied)
            throw new IOException("迁移副本校验失败，已停止。");
        File.SetLastWriteTimeUtc(destination,file.LastWriteTimeUtc);
    }

    private static string CopyInstanceToLibrary(Relocation move,string profile,List<RelocationFile> local,
        List<RelocationFile> assets,CancellationToken token) {
        move.Source.Verify();
        move.Destination.Verify();
        var parent = DirectoryBinding.Capture(Directory.CreateDirectory(Under(move.NewRoot,"versions")).FullName);
        string tag = Guid.NewGuid().ToString("N");
        string stage = Under(parent.Path,".pcl-relocate-"+tag);
        var staging = DirectoryBinding.Capture(Directory.CreateDirectory(stage).FullName);
        string backup = Under(move.Root,".workbench",".relocation-backups",tag);
        string original = Under(backup,move.Id);
        bool published = false,retired = false,success = false;
        var created = new List<DirectoryBinding>();
        try {
            int count = 0,total = local.Count+assets.Count;
            void Progress() {
                token.ThrowIfCancellationRequested();
                move.Destination.Verify();
                if (++count % Math.Max(1,total/100)==0) Report($"复制并核对游戏文件（{count}/{total}）",0.32+0.54*count/total);
            }
            foreach (var entry in local) {
                Progress();
                staging.Verify();
                string destination = Under(stage,entry.Relative);
                if (entry.Directory) Directory.CreateDirectory(destination);
                else CopyVerifiedFile(move.Folder,entry,destination,token);
            }
            if (move.Id != move.NewId) {
                foreach (var suffix in new[]{".jar","-natives"}) {
                    string from = Under(stage,move.Id+suffix);
                    if (Path.Exists(from)) MoveExclusive(from,Under(stage,move.NewId+suffix));
                }
                File.Delete(Under(stage,move.Id+".json"));
                using var output = new FileStream(Under(stage,move.NewId+".json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                output.Write(System.Text.Encoding.UTF8.GetBytes(profile));output.Flush(true);
            }
            foreach (var entry in assets) {
                Progress();
                string dest = Under(move.NewRoot,entry.Relative);
                if (File.Exists(dest)) {
                    if (RelocationDigest(move.NewRoot,entry.Relative,token,HashAlgorithmName.SHA256) != entry.Digest)
                        throw new IOException("目标游戏资源已改变，未覆盖。");
                    continue;
                }
                string folder = Directory.CreateDirectory(Path.GetDirectoryName(dest)!).FullName;
                var location = DirectoryBinding.Capture(folder);
                string temp = Under(folder,".pcl-relocate-"+tag);
                DirectoryBinding? pending = null;
                try {
                    CopyVerifiedFile(move.Root,entry,temp,token,handle=>pending=handle);
                    location.Verify();
                    pending!.Verify();
                    MoveExclusive(temp,Under(move.NewRoot,entry.Relative));
                    created.Add(pending with {Path=dest});
                } finally {
                    location.Verify();
                    if (pending != null && File.Exists(temp) && DirectoryBinding.Capture(temp) == pending) File.Delete(temp);
                }
            }
            Report("核对实例和还原记录",0.9);
            CheckRelocation(move,token);
            if (!local.SequenceEqual(RelocationTree(move,token))) throw new IOException("复制期间版本文件发生变化，请重新迁移。");
            staging.Verify();
            parent.Verify();
            PublishDirectory(stage,move.Target);
            published = true;
            _ = CheckFiles(move.NewRoot,ReadProfile(move.NewRoot,move.NewId),true,token);
            move.Source.Verify();
            move.Destination.Verify();
            if (DirectoryBinding.Capture(move.Target) with {Path=stage} != staging)
                throw new IOException("目标目录已被更换。");
            // Never delete the source. Preserve it as a recoverable sibling
            // of launcher's history, separate from the active version list.
            Directory.CreateDirectory(backup);
            MoveExclusive(move.Folder,original);
            retired = true;
            RelocateInstanceHistory(move.Root,move.Id,move.NewRoot,move.NewId,token);
            success = true;
            return original;
        } finally {
            if (!success) {
                if (retired && DirectoryBinding.Capture(original) with {Path=move.Folder} == move.Source)
                    MoveExclusive(original,move.Folder);
                if (published) {
                    parent.Verify();
                    if (DirectoryBinding.Capture(move.Target) with {Path=stage} != staging)
                        throw new IOException("目标已被其他操作修改，原版本已保留。");
                    PublishDirectory(move.Target,stage);
                }
                foreach (var added in created) {
                    move.Destination.Verify();
                    if (File.Exists(added.Path) && DirectoryBinding.Capture(added.Path) == added) File.Delete(added.Path);
                }
                if (Directory.Exists(stage)) {staging.Verify();Directory.Delete(stage,true);}
                if (Directory.Exists(backup) && !Directory.EnumerateFileSystemEntries(backup).Any()) Directory.Delete(backup);
            }
        }
    }
}
