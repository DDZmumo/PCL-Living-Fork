// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Core IPC children run independently. A lifecycle change excludes every other
    // writer. Independent one-file transfers may overlap but never a restore.
    private sealed class InstanceLease:IDisposable {
        private readonly List<SafeFileHandle> held = [];
        [DllImport("/usr/lib/libSystem.B.dylib",EntryPoint="flock",SetLastError=true)]
        private static extern int TryLock(SafeFileHandle file,int how);

        public void Acquire(string folder,string key,bool sharedAccess) {
            string dir = Under(folder,".workbench",".locks");
            Directory.CreateDirectory(dir);
            string address = Under(folder,".workbench",".locks",key+".lock");
            SafeFileHandle handle;
            try {
                handle = File.OpenHandle(address,FileMode.OpenOrCreate,FileAccess.ReadWrite,
                    FileShare.ReadWrite|FileShare.Delete);
            } catch (IOException error) {
                throw new IOException("另一个任务正在操作此游戏目录，请稍后重试。",error);
            }
            held.Add(handle);
            const int read = 1, exclusive = 2, nonBlocking = 4;
            if (TryLock(handle,(sharedAccess ? read:exclusive)|nonBlocking)!=0)
                throw new IOException("另一个任务正在操作此游戏目录，请稍后重试。");
            VerifyNoLinks(address);
        }
        public void Dispose() {
            foreach (var item in held) item.Dispose();
            held.Clear();
        }
    }

    private static IDisposable? BeginInstanceOperation(string command,JObject input,CancellationToken token) {
        if (command is not ("components" or "packUpdate" or "packExport" or "history" or "worldBackup" or
            "restore" or "backup" or "launch" or "repair" or "toggle" or "setEnabled" or "setResourceLock" or
            "localImport" or "resource" or "updateLocal" or "completeDependencies" or "worldResource" or "bindKey" or "renameResource"))
            return null;
        if (command=="history" && input.Value<string>("action") is "list" or "details" or "changes" or "folder") return null;
        if (command=="worldBackup" && input.Value<string>("action") is "details" or "folder" or "verify") return null;
        string root = Root(input);
        string id = Name(input.Value<string>("id") ?? "");
        bool parallel = command == "resource";
        var lease = new InstanceLease();
        try {
            lease.Acquire(root,id,parallel);
            if (input.Value<bool>("shared")) lease.Acquire(root,".shared",parallel);
            string version = Under(root,"versions",id);
            if (!Directory.Exists(version)) throw new IOException("实例目录已移动。");
            string game = input.Value<bool>("shared") ? root : version;
            var backups = Backups(root,game);
            if (command!="history" || input.Value<string>("action")!="track") {
                if (backups.HasActiveGame(game)) throw new IOException("此目录的游戏正在运行，请先关闭游戏。");
                if (!parallel) {
                    RecoverInstanceUpdates(input,token);
                    backups.RecoverPending(game,token);
                    if (NeedsPoint(command,input) && Protection.Read(input).AutoHistory) {
                        Report("保存修改前的实例环境",0);
                        NewHistory(input).CaptureAutomaticInstance(version,command=="repair" ? "修复游戏前":"更新模组前",token);
                    }
                } else if (backups.HasPendingRecovery(game) || PackEngine().Pending(version).Count>0)
                    throw new IOException("实例有尚未恢复的事务，请先打开还原点页面或重新启动游戏。");
            }
            return lease;
        } catch {
            lease.Dispose();
            throw;
        }
    }

    private static bool NeedsPoint(string command,JObject input) =>
        command=="repair" || (command=="updateLocal" && input.Value<bool>("snapshotBefore"));

    static string PointId(JObject input) {
        string id = input.Value<string>("point") ?? "";
        if (id.Length!=32 || id.Any(c=>!char.IsAsciiHexDigit(c) || char.IsUpper(c)))
            throw new IOException("无效的备份编号。");
        return id;
    }
    private static string[] PointSelection(JObject input) {
        if (input.Value<bool?>("approved") != true || input["points"] is not JArray {Count:>0 and <=5000} selected)
            throw new IOException("请先确认要删除的备份。");
        return selected.Select(id=>PointId(new JObject {["point"]=id})).Distinct(StringComparer.Ordinal).ToArray();
    }

    static object WorldBackupCommand(JObject input,CancellationToken token) {
        string root=Root(input), game=InstanceDirectory(input);
        var policy=Protection.Read(input);
        var engine=Backups(root,game);
        string store=engine.Store(game);
        string action = input.Value<string>("action") ?? "details";
        switch(action) {
            case "folder":
                Directory.CreateDirectory(store);
                VerifyNoLinks(store);
                return new {path=store};
            case "all":
                var ids=engine.CaptureFolderWithProgress(game,"手动备份",0,token,p=>Report("备份所有世界",p));
                return new {id=$"已备份 {ids.Count} 个世界"};
            case "delete":
                var deleting=PointSelection(input);
                engine.DeletePointsWithCancellation(game,deleting,token);
                return new {id=$"已删除 {deleting.Length} 份存档备份"};
            case "recover":
                engine.RecoverPending(game,token);
                return new {id="存档已检查"};
        }
        string point=PointId(input);
        var meta=engine.Metadata(game,point);
        string path=Under(store,"points",point);
        if (action=="details") {
            return new {path, archive=Under(path,"world.zip"),world=meta.Value<string>("world"),
                files=(meta["files"] as JObject)?.Count ?? 0,bytes=meta.Value<long>("bytes"),
                description=meta.Value<string>("description"),signature=PackageSignature(meta)};
        }
        if (action=="verify") {
            engine.ReadArchive(path,meta,token,progress:p=>Report("检查备份内容",p));
            return new {id="存档备份校验通过"};
        }
        if (action!="restore" || input.Value<bool?>("approved") != true || input.Value<string>("signature")!=PackageSignature(meta))
            throw new IOException("请重新检查当前备份和目标存档。");
        var binding=DirectoryBinding.Capture(game);
        string? undo=engine.RestoreWithProgress(game,point,policy.WorldLimit,token,p=>Report("备份当前世界并还原",p),_=>{
            binding.Verify();
            if (InstanceDirectory(input)!=game) throw new IOException("存档目录已改变。");
        });
        return new {id=undo is null ? "已恢复存档":"已还原存档，并保留还原前的备份",undo};
    }

    static object InstanceHistory(JObject input,CancellationToken token) {
        var engine=NewHistory(input);
        string root=Root(input),version=VersionDirectory(input),game=InstanceDirectory(input);
        string store=engine.Store(version);
        var protection=Protection.Read(input);
        var backups=Backups(root,game);
        string action=input.Value<string>("action") ?? "list";
        switch(action) {
            case "list":
                var summaries=engine.Points(version).Select(p=> {
                    string key = p.Value<string>("id") ?? "";
                    var files=p["files"] as JObject ?? throw new IOException("还原点缺少文件记录。");
                    return new {
                        id=key, label=p.Value<string>("label") ?? "还原点", manual=engine.IsManualPoint(p),
                        version=p.Value<string>("description") ?? "",
                        created=p.Value<DateTime>("created").ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                        count=files.Count,healthy=p.Value<bool>("healthy"), compatible=p.Value<string>("gameRoot")==game
                    };
                }).ToArray();
                return new {points=summaries};
            case "changes":return new {changes=RecentInstanceChanges(input,token)};
            case "folder":
                Directory.CreateDirectory(store);
                VerifyNoLinks(store);
                return new {path=store};
            case "capture":
                string? name=input.Value<string>("label")?.Trim();
                if (name?.Any(char.IsControl)==true || name?.Length>100) throw new IOException("请输入不超过 100 字的名称。");
                string manual=engine.CaptureInstanceWithProgress(version,string.IsNullOrEmpty(name) ? "手动创建":"手动 · "+name,
                    token,p=>Report("记录实例环境",p));
                return new {id=manual};
            case "prepare":
                string? launch=protection.AutoHistory ? engine.CaptureAutomaticInstance(version,"游戏启动前",token):null;
                return new {point=launch};
            case "track":
                int pid=input.Value<int>("pid");
                if (pid<=0) throw new IOException("游戏进程无效。");
                using (var process=Process.GetProcessById(pid)) {
                    backups.Track(game,process);
                    return new {session=pid+"-"+process.StartTime.ToUniversalTime().Ticks};
                }
            case "complete":
                bool normal=input.Value<bool>("normal");
                if (input.Value<string>("session") is string session) {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(session,@"\A[0-9]{1,10}-[0-9]{1,20}\z"))
                        throw new IOException("无效的启动会话。");
                    string address=Under(root,".workbench",game==root ? ".shared":Path.GetFileName(game),
                        "world-backup-sessions",session+".json");
                    if (File.Exists(address)) {
                        var journal=JObject.Parse(File.ReadAllText(address));
                        if (journal.Value<string>("gameFolder")!=game || session!=journal.Value<int>("pid")+"-"+journal.Value<long>("started"))
                            throw new IOException("启动会话的目录已变化。");
                        File.Delete(address);
                    }
                }
                if (normal && input["point"]?.Type==JTokenType.String) engine.MarkHealthy(version,PointId(input),true);
                int count=normal && protection.AutoWorld
                    ? backups.CaptureFolderWithProgress(game,"正常退出后",protection.WorldLimit,token,p=>Report("自动备份世界",p)).Count
                    : 0;
                return new {id=count==0 ? "游戏会话已结束":$"已自动备份 {count} 个世界"};
            case "delete":
                var selected=PointSelection(input);
                engine.DeletePointsWithCancellation(version,selected,token);
                return new {id=$"已删除 {selected.Length} 个还原点"};
            case "recover":return new {id="已检查中断的文件事务"};
            case "details":
            case "restore":
                return ReviewHistory(input,engine,version,game,root,store,token,action=="restore");
            default:throw new IOException("未知的还原点操作。");
        }
    }
}
