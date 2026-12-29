// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Host {
    // Version and game data are separate on shared installations. The shared
    // world's store belongs to the root, never to a version being renamed.
    static void ValidateInstanceRelocation(string sourceRoot,string sourceId,string targetRoot,string targetId) {
        string source = Under(sourceRoot,"versions",Name(sourceId));
        string dest = Under(targetRoot,".workbench",Name(targetId));
        if (Path.Exists(dest) || Path.Exists(Under(BackupLocationRoot(targetRoot),Name(targetId))))
            throw new IOException("目标实例已有备份或配置，无法合并，请使用另一个名称。");
        string store=HistoryRoot(sourceRoot,source);
        if (store != Under(sourceRoot,".workbench",sourceId) && Directory.Exists(store) &&
            Directory.EnumerateFileSystemEntries(store).Any(p=>Path.GetFileName(p) is not ("environment-history" or "world-backups")))
            throw new IOException("此实例的外部备份文件夹中有其他文件，请先移出再更改实例位置。");
        if (PackEngine().Pending(source).Count!=0)
            throw new IOException("请先恢复未完成的更新或还原事务。");
        foreach (var game in new[]{source,sourceRoot}) {
            var worlds = Backups(sourceRoot,game);
            if (worlds.HasActiveGame(game) || worlds.HasPendingRecovery(game))
                throw new IOException("请先退出游戏并完成世界恢复。");
        }
        var input = new JObject{["root"]=sourceRoot,["id"]=sourceId};
        _ = ReadInstanceHistory(input);
        VerifyNoLinks(HistoryRoot(sourceRoot,source));
    }

    // Stage a checked copy under the target volume. The original manifests are
    // untouched until all rewritten identities and history objects are durable.
    static void RelocateInstanceHistory(string sourceRoot,string sourceId,string targetRoot,string targetId,CancellationToken token) {
        string oldVersion=Under(sourceRoot,"versions",Name(sourceId)),newVersion=Under(targetRoot,"versions",Name(targetId));
        string source=HistoryRoot(sourceRoot,oldVersion),dest=HistoryRoot(targetRoot,newVersion);
        if (!Directory.Exists(source)) return;
        if (Path.Exists(dest)) throw new IOException("目标历史目录已存在。");
        var sourceHandle=DirectoryBinding.Capture(source);
        var targetHandle=DirectoryBinding.Capture(newVersion);
        var oldFolders=Snapshot(source);
        string origin=Path.GetDirectoryName(source)!;
        var parent=Directory.CreateDirectory(Path.GetDirectoryName(dest)!).FullName;
        string tag=Guid.NewGuid().ToString("N");
        string stage=Under(parent,".history-"+tag),previous=Under(origin,".history-previous-"+tag);
        var work = DirectoryBinding.Capture(Directory.CreateDirectory(stage).FullName);
        try {
            foreach ((string relative,string? stamp) in oldFolders) {
                token.ThrowIfCancellationRequested();
                var output=Under(stage,relative);
                if (stamp==null) {Directory.CreateDirectory(output);continue;}
                string original=Under(source,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                FileTaskProgress.Copy(original,output,token,null);
                if (FileTaskProgress.Digest(output,token,null)!=stamp)
                    throw new IOException("备份内容在移动期间变化，请重试。");
            }
            string oldGameKey=Path.GetFileName(Backups(sourceRoot,sourceRoot).Store(oldVersion));
            string newGameKey=Path.GetFileName(Backups(targetRoot,newVersion).Store(newVersion));
            string oldWorlds=Under(stage,"world-backups",oldGameKey);
            if (Directory.Exists(oldWorlds)) {
                var records=Under(oldWorlds,"points");
                if (Directory.Exists(records)) {
                    foreach (var save in Directory.EnumerateDirectories(records)) {
                        token.ThrowIfCancellationRequested();
                        string json=Under(save,"manifest.json");
                        if (!File.Exists(json)) continue;
                        var record=ReadRecord(json);
                        if (record.Value<string>("gameFolder")!=oldVersion)
                            throw new IOException("备份所属实例与原位置不符。");
                        record["gameFolder"]=newVersion;
                        WriteRecord(json,record);
                    }
                }
                if (oldGameKey!=newGameKey) PublishDirectory(oldWorlds,Under(stage,"world-backups",newGameKey));
            }
            var history=NewHistory(new JObject{["root"]=targetRoot,["id"]=targetId});
            string oldHistory=Under(stage,"environment-history",Path.GetFileName(history.Store(oldVersion)));
            string newHistory=Under(stage,"environment-history",Path.GetFileName(history.Store(newVersion)));
            if (Directory.Exists(oldHistory)) {
                string points=Under(oldHistory,"points");
                if (Directory.Exists(points)) foreach (var record in Directory.EnumerateFiles(points,"*.json")) {
                    token.ThrowIfCancellationRequested();
                    var data=ReadRecord(record);
                    if (data.Value<string>("gameRoot")==oldVersion) data["gameRoot"]=newVersion;
                    // A point created against a different shared root remains
                    // incompatible. Never authorize writing into a new shared root.
                    if (sourceId!=targetId) RetargetClient(data,oldHistory,sourceId,targetId,token);
                    WriteRecord(record,data);
                }
                if (oldHistory!=newHistory) PublishDirectory(oldHistory,newHistory);
            }
            var check=Snapshot(source);
            if (check.Count!=oldFolders.Count || check.Any(p=>!oldFolders.TryGetValue(p.Key,out var before)||before!=p.Value))
                throw new IOException("移动期间历史文件发生变化。");
            sourceHandle.Verify();targetHandle.Verify();work.Verify();
            token.ThrowIfCancellationRequested();
            PublishDirectory(source,previous);
            try {PublishDirectory(stage,dest);}
            catch {PublishDirectory(previous,source);throw;}
            try {
                if (DirectoryBinding.Capture(previous) with {Path=source} == sourceHandle)
                    Directory.Delete(previous,true);
            } catch (IOException) { /* retain a private copy when cleanup is blocked */ }
              catch (UnauthorizedAccessException) {}
        } finally {
            if (Directory.Exists(stage)) {
                work.Verify();
                Directory.Delete(stage,true);
            }
        }

        Dictionary<string,string?> Snapshot(string folder) {
            var result=new Dictionary<string,string?>(StringComparer.Ordinal);
            void Walk(string directory,int depth) {
                if (depth>128) throw new IOException("历史目录嵌套过深。");
                foreach (var child in Directory.EnumerateFileSystemEntries(directory)) {
                    token.ThrowIfCancellationRequested();
                    PackageBoundary(folder,child);
                    var key=Path.GetRelativePath(folder,child);
                    if (Directory.Exists(child)) {result.Add(key,null);Walk(child,depth+1);}
                    else result.Add(key,FileTaskProgress.Digest(child,token,null) ?? throw new IOException("备份文件已变化。"));
                }
            }
            Walk(folder,0);
            return result;
        }
    }

    private static JObject ReadRecord(string path) {
        if (new FileInfo(path).Length>32*1024*1024) throw new IOException("历史记录过大。");
        return JObject.Parse(File.ReadAllText(path),new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
    }
    private static void WriteRecord(string path,JObject data) =>
        LocalGameDataStore.AtomicWrite(path,System.Text.Encoding.UTF8.GetBytes(data.ToString(Formatting.None)),null,false);

    private static void RetargetClient(JObject point,string store,string oldId,string newId,CancellationToken token) {
        if (point["files"] is not JObject files) throw new IOException("还原点文件清单缺失。");
        foreach (string suffix in new[]{".json",".jar"}) {
            string from="v/"+oldId+suffix,to="v/"+newId+suffix;
            if (files[from] is not JValue digest) continue;
            if (files[to]!=null) throw new IOException("还原点中已有与新版本同名的文件。");
            string hash=digest.ToString();
            if (hash.Length!=45 || !hash.StartsWith("sha1:",StringComparison.Ordinal) || !hash[5..].All(char.IsAsciiHexDigit))
                throw new IOException("还原点文件标识无效。");
            string blob=Under(store,"objects",hash[5..]);
            if (FileTaskProgress.Digest(blob,token,null)!=hash) throw new IOException("还原点内容校验失败。");
            if (suffix==".json") {
                var profile=ReadRecord(blob);
                profile["id"]=newId;
                if (profile.Value<string>("jar")==oldId) profile["jar"]=newId;
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(profile.ToString(Formatting.None));
                hash="sha1:"+Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(bytes));
                string next=Under(store,"objects",hash[5..]);
                if (!File.Exists(next)) LocalGameDataStore.AtomicWrite(next,bytes,null,false);
                if (FileTaskProgress.Digest(next,token,null)!=hash) throw new IOException("已存在的版本记录校验失败。");
            }
            files.Remove(from);
            files[to]=hash;
        }
    }
}
