// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Program {
    static string GameRelative(string key) {
        if (string.IsNullOrWhiteSpace(key) || key.Contains('\\') || key.Contains(':') ||
            key.Split('/').Any(p=>p is "." or ".." or "" || p.Any(char.IsControl)))
            throw new IOException("还原点包含不安全的路径。");
        return key;
    }
    static string TargetFile(string root,string relative) {
        var file = Path.Combine(root,GameRelative(relative));
        Within(root,file);
        return file;
    }
    // The upstream engine validates content hashes, chooses coverage and creates an undo point.
    // Place staging files beside their final paths so every rename stays on the same volume.
    static void CommitFiles(string game,string version,List<Tuple<string,string?,string?>> items,
        CancellationToken ct,Action<int>? before) {
        string id = Guid.NewGuid().ToString("N");
        var pending = new List<(string path,string? temp,string? old,string? expected)>();
        var changed = new List<(string path,string? old,bool updated)>();
        bool committed = false;
        try {
            foreach (var (dest,blob,hash) in items) {
                ct.ThrowIfCancellationRequested();
                string root = dest.StartsWith(game+"/",StringComparison.Ordinal) ? game:version;
                Within(root,dest);
                if (FileTaskProgress.Digest(dest,ct,null)!=hash) throw new IOException("游戏环境已经变化，请刷新后重试。");
                var item = (dest,blob == null ? null:dest+".pcl-new-"+id,hash == null ? null:dest+".pcl-old-"+id,hash);
                pending.Add(item);
                if (blob == null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                FileTaskProgress.Copy(blob,item.Item2!,ct,null);
                if (FileTaskProgress.Digest(item.Item2!,ct,null)!=FileTaskProgress.Digest(blob,ct,null))
                    throw new IOException("还原文件校验失败。");
            }
            foreach (var (path,temp,old,expected) in pending) {
                ct.ThrowIfCancellationRequested();
                before?.Invoke(changed.Count);
                if (FileTaskProgress.Digest(path,ct,null)!=expected) throw new IOException("还原时文件已变化。");
                if (old != null) File.Move(path,old);
                changed.Add((path,old,false));
                if (temp != null) {
                    File.Move(temp,path);
                    changed[^1]=(path,old,true);
                }
            }
            committed = true;
        } catch {
            bool failed = false;
            foreach (var (path,old,updated) in changed.AsEnumerable().Reverse()) {
                try {
                    if (updated) File.Delete(path);
                    if (old != null) File.Move(old,path);
                } catch { failed = true; }
            }
            if (failed) throw new IOException("还原中断，请保留 .pcl-old 文件，并从恢复前自动保存的还原点恢复。");
            throw;
        } finally {
            foreach (var (_,temp,old,_) in pending) {
                try {if (temp != null) File.Delete(temp);} catch(IOException) {}
                try {if (committed && old != null) File.Delete(old);} catch(IOException) {}
            }
        }
    }
    static object History(JObject request) {
        string folder = Absolute(request,"folder"),game = Absolute(request,"game"),backup = Absolute(request,"backup");
        string root = Path.GetDirectoryName(Path.GetDirectoryName(folder)) ?? throw new IOException("无效的游戏目录。");
        if (Path.GetFileName(Path.GetDirectoryName(folder)) != "versions" || !Directory.Exists(folder) ||
            !File.Exists(TargetFile(folder,Path.GetFileName(folder)+".json")) || Path.GetFileName(backup)!="backups")
            throw new IOException("请先选择有效的实例。");
        Within(root,folder);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var ct = timeout.Token;
        var host = new EnvironmentHistoryHost<string> {
            DataRoot = ()=>backup, Hash = LocalGameDataStore.Hash,
            AtomicWrite = (file,bytes)=>LocalGameDataStore.AtomicWrite(file,bytes,null,false),
            Target = TargetFile, RelativePath = GameRelative,
            AddSlashSuffix = p=>p.TrimEnd('/')+"/",RemoveExtendedPrefix = p=>p,SafeName = GameRelative,
            Digest = p=>FileTaskProgress.Digest(p,ct,null), EnsureNoLinks = p=>Within(backup,p),
            EnsureWithin = Within,IsParentOf = (a,b)=>Path.GetFullPath(b).StartsWith(Path.GetFullPath(a).TrimEnd('/')+"/",StringComparison.Ordinal),
            SamePath = (a,b)=>Path.GetFullPath(a).TrimEnd('/') == Path.GetFullPath(b).TrimEnd('/'),
            ApplyTransaction = CommitFiles,VersionPath = p=>p,GameFolder = _=>game,VanillaName = _=>request.Value<string>("base") ?? "",
            LibraryPaths = _=>[],ModLoaderVersions = _=>[],JsonObject = _=>new(),
            AutoCleanup = _=>false,Retention = _=>10,Info = _=>{},OpenFolder = _=>{},Hint = _=>{},Warn = (_,_)=>{}
        };
        var engine = new EnvironmentHistoryEngine<string>(new(),host);
        var store = engine.Store(folder);
        Within(backup,store);
        string action = request.Value<string>("action") ?? "list";
        string id = request.Value<string>("id") ?? "";
        if ((action == "restore" || action == "delete") && !Guid.TryParseExact(id,"N",out _))
            throw new IOException("无效的还原点。");
        switch (action) {
            case "list":break;
            case "capture":case "auto":
                id = engine.Capture(folder,game,action=="auto" ? "游戏启动前":"手动创建",ct,
                    description: request.Value<string>("description") ?? "");
                if (action=="auto" && request.Value<int>("limit") is int limit and > 0)
                    engine.PruneAutomatic(folder,Math.Clamp(limit,1,1000),id,ct);
                break;
            case "restore":id = engine.Restore(folder,game,root,id,ct);break;
            case "delete":engine.DeletePointsWithCancellation(folder,[id],ct);break;
            default:throw new ArgumentException("未知的还原点操作。");
        }
        var points = engine.Points(folder).Select(point=>new {
            id=point.Value<string>("id"),label=point.Value<string>("label"),description=point.Value<string>("description"),
            created=point.Value<DateTime>("created").ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            count=(point["files"] as JObject)?.Count ?? 0,manual=engine.IsManualPoint(point)
        });
        return new { id,store,points };
    }
}
