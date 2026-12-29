// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using History = PCLCS.EnvironmentHistoryEngine<string>;
using Recent = PCLCS.RecentEnvironmentChangesEngine<string, PCLCS.RecentEnvironmentChangeData, PCLCS.RecentEnvironmentChangesReportData<PCLCS.RecentEnvironmentChangeData>>;

namespace PCLLF.Mac;

internal static partial class Host {
    // Per-instance preferences are resolved in Swift before a task enters the queue.
    // A missing field also keeps older workbench profiles on LF's original defaults.
    private sealed record Protection(bool AutoHistory, int HistoryLimit, bool AutoWorld, int WorldLimit) {
        internal static Protection Read(JObject input) {
            var value = input["protection"] as JObject ?? new JObject();
            int history = value.Value<int?>("historyLimit") ?? 0;
            int world = value.Value<int?>("worldLimit") ?? 5;
            if (history is < 0 or > 100 || world is < 0 or > 50)
                throw new IOException("备份保留份数超出范围。");
            return new(value.Value<bool?>("autoHistory") ?? true, history,
                       value.Value<bool?>("autoWorld") ?? true, world);
        }
    }

    private static string HistoryRelative(string name) {
        if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name) || name.Contains('\\') ||
            name.Split('/').Any(s=>s is "" or "." or ".." || s.Contains(':') || s.Any(char.IsControl)))
            throw new IOException("还原点包含无效的相对路径。");
        return name;
    }
    private static bool IsHistoryPayload(string relative, bool version) {
        HistoryRelative(relative);
        return version ?
            (!relative.Contains('/') && Path.GetExtension(relative).ToLowerInvariant() is ".jar" or ".json") ||
                relative is "PCL/Setup.ini" or "PCL/config.json" or "PCL/ModpackOrigin.json" :
            EnvironmentHistoryRules.IsGameFileCovered(relative,EnvironmentHistoryRules.ResourcePackCoverage);
    }
    private static string HistoryRoot(string root,string version) =>
        Under(BackupLocationRoot(root),Path.GetFileName(version));
    private static string HistoryTarget(string folder,string relative) {
        string path = Under(folder,HistoryRelative(relative));
        if (Directory.Exists(path)) throw new IOException("还原文件的位置已被文件夹占用。");
        if (File.Exists(path)) PackageBoundary(folder,path);
        return path;
    }

    private static void VerifyNoLinks(string address) {
        var current = new FileInfo(Path.GetFullPath(address));
        if (current.LinkTarget != null) throw new IOException("还原点不支持符号链接。");
        for (var d=current.Directory;d!=null;d=d.Parent)
            if (d.LinkTarget != null) throw new IOException("还原点目录不能经过链接。");
        if (current.Exists && current.DirectoryName != null) PackageBoundary(current.DirectoryName,current.FullName);
    }

    private static void ValidateDependencyPath(string relative) {
        var parts = HistoryRelative(relative).Split('/');
        if (parts.Length >= 3 && parts[0]=="libraries" && parts[^1].EndsWith(".jar",StringComparison.OrdinalIgnoreCase)) return;
        if (parts.Length==3 && parts[0]=="versions" && Name(parts[1])==parts[1] &&
            (parts[2]==parts[1]+".jar" || parts[2]==parts[1]+".json")) return;
        throw new IOException("还原点的支持库文件不在正常版本路径中。");
    }

    private static History NewHistory(JObject input) {
        string root = Root(input), version = VersionDirectory(input), game = InstanceDirectory(input);
        var setting = Protection.Read(input);
        string id = Path.GetFileName(version);
        string storage = HistoryRoot(root,version);
        var device = DirectoryBinding.Capture(version);
        var comparison = CaseSensitive(version) ? StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase;
        static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        bool SamePath(string left,string right) => string.Equals(Full(left),Full(right),comparison);
        bool Parent(string left,string right) => Full(right).StartsWith(Full(left)+"/",comparison);
        MacProfile? profile = null;
        MacProfile Profile() => profile ??= ReadProfile(root,id);
        IEnumerable<string> Libraries() {
            var current = Profile();
            foreach (var item in MacLibraries(current.Json)) {
                var file = HistoryTarget(root,"libraries/"+item["downloads"]!["artifact"]!.Value<string>("path"));
                if (File.Exists(file)) yield return file;
            }
            var jar = HistoryTarget(root,"versions/"+current.Jar+"/"+current.Jar+".jar");
            if (File.Exists(jar)) yield return jar;
        }
        return new History(new object(),new EnvironmentHistoryHost<string> {
            IncludeResourcePacks = true,
            PathComparer = comparison == StringComparison.Ordinal ? StringComparer.Ordinal:StringComparer.OrdinalIgnoreCase,
            DataRoot = () => storage, Hash = LocalGameDataStore.Hash,
            EnsureNoLinks = VerifyNoLinks, EnsureWithin = PackageBoundary,
            SamePath = SamePath, IsParentOf = Parent, SafeName = Name, RemoveExtendedPrefix = path=>path,
            AddSlashSuffix = p => Full(p)+"/", RelativePath = HistoryRelative, Target = HistoryTarget,
            Digest = file => FileTaskProgress.Digest(file,CancellationToken.None,null),
            AtomicWrite = (path,bytes) => {
                device.Verify();
                Boundary(storage,path);
                VerifyNoLinks(path);
                LocalGameDataStore.AtomicWrite(path,bytes,null,false);
            },
            VersionPath = _ => version, GameFolder = _ => game,
            VanillaName = _ => Profile().Json.Value<string>("clientVersion") ?? Profile().Json.Value<string>("id") ?? id,
            LibraryPaths = _ => Libraries(),
            ModLoaderVersions = _ => [Profile().LoaderLabel],
            JsonObject = _ => JObject.Parse(File.ReadAllText(HistoryTarget(version,id+".json"))),
            AutoCleanup = _ => setting.HistoryLimit>0, Retention = _ => setting.HistoryLimit,
            ApplyTransactionWithProgress = (folder,owner,operations,token,progress,before) => {
                device.Verify();
                if (!SamePath(game,folder) || !SamePath(version,owner)) throw new IOException("实例目录已变化。");
                PackEngine().ApplyTransactionWithProgress(folder,owner,operations,token,progress,before,
                    validatePolicy:()=>{device.Verify();boundDirectory?.Verify();});
            },
            Info = _=>{}, Hint = _=>{}, OpenFolder = _=>{}, Warn = (_,message)=>Report(message,0.99)
        });
    }

    static JObject[] ReadInstanceHistory(JObject input) {
        string version = VersionDirectory(input);
        return NewHistory(input).Points(version).ToArray();
    }

    static string[] RecentInstanceChanges(JObject input,CancellationToken token) {
        var history = NewHistory(input);
        string game = InstanceDirectory(input), version = VersionDirectory(input);
        var engine = new Recent(history,new RecentEnvironmentHost<string> {
            NormalizeRoot = Path.TrimEndingDirectorySeparator, RelativePath = HistoryRelative,
            EnsureNoLinks = VerifyNoLinks, EnsureWithin = PackageBoundary, Target = HistoryTarget,
            Digest = (p,t) => FileTaskProgress.Digest(p,t,null)!,
            SamePath = (a,b) => a != null && Path.TrimEndingDirectorySeparator(a) == Path.TrimEndingDirectorySeparator(b),
            VersionPath = _ => version, GameRootForInstance = _ => game
        },()=>new(),()=>new());
        var report = engine.Build(version,game,token);
        return report.Changes.Take(200).Select(c=>$"{c.Category} · {c.Kind} · {c.Relative?[2..]}").ToArray();
    }

    // Mandatory safety point for deliberate component or pack replacement,
    // independent of the optional automatic pre-launch snapshot.
    static string ProtectInstance(JObject input,string label,CancellationToken token,bool includeWorlds = true) {
        string game = InstanceDirectory(input);
        var prefs = Protection.Read(input);
        if (includeWorlds && prefs.AutoWorld)
            Backups(Root(input),game).CaptureFolderWithProgress(game,label,prefs.WorldLimit,token,
                p=>Report("备份世界",0.1*p));
        token.ThrowIfCancellationRequested();
        return NewHistory(input).CaptureAutomaticInstance(VersionDirectory(input),label,token);
    }

    private static object ReviewHistory(JObject input,History engine,string version,string game,
                                        string root,string store,CancellationToken token,bool restore) {
        string id=PointId(input);
        var point=engine.Points(version).SingleOrDefault(p=>p.Value<string>("id")==id)
            ?? throw new IOException("还原点已移动，请刷新。");
        if (point.Value<string>("gameRoot")!=game) throw new IOException("请先恢复创建还原点时的版本隔离设置。");
        if (point["files"] is not JObject files || files.Count>100000 ||
            files["v/"+Path.GetFileName(version)+".json"]==null)
            throw new IOException("还原点的文件范围或版本清单无效。");
        int coverage=engine.CoverageVersion(point);
        var current=engine.FilesWithCoverage(version,game,coverage);
        var seen=new HashSet<string>(current.Comparer);
        var expected=new Dictionary<string,string?>(current.Comparer);
        var changes=new List<string>();
        long bytes=0;
        int index=0;
        foreach (var pair in files.Properties()) {
            token.ThrowIfCancellationRequested();
            string key=pair.Name;
            if (key.Length<3 || key[1]!='/' || !seen.Add(key)) throw new IOException("还原点的文件路径重复或无效。");
            string path=HistoryRelative(key[2..]);
            string folder=key[0] switch {
                'v' when IsHistoryPayload(path,true) => version,
                'g' when engine.IsGameFileCovered(path,coverage) => game,
                'm' => root, _ => throw new IOException("还原点包含不允许的文件。")
            };
            if (key[0]=='m') ValidateDependencyPath(path);
            string target=HistoryTarget(folder,path);
            string hash=pair.Value.ToString();
            var blob=engine.FindArchiveObject(version,hash) ?? throw new IOException("还原点的对象文件缺失。");
            VerifyNoLinks(blob);
            bytes=checked(bytes+new FileInfo(blob).Length);
            string? actual=FileTaskProgress.Digest(target,token,null);
            expected.Add(target,actual);
            if (actual!=hash) {
                if (key[0]=='m' && actual!=null) throw new IOException("共享支持库内容已改变，不会覆盖："+path);
                changes.Add((actual==null?"恢复":"替换")+" · "+path);
            }
            if ((++index%64)==0 && !restore) Report("对比实例环境",(double)index/Math.Max(1,files.Count));
        }
        foreach (var (key,path) in current) {
            if (seen.Contains(key)) continue;
            expected.Add(path,FileTaskProgress.Digest(path,token,null));
            changes.Add("移除 · "+key[2..]);
        }
        string proof=PackageSignature(new {id,point,expected=expected.OrderBy(p=>p.Key,StringComparer.Ordinal)});
        if (!restore) return new {id,bytes,proof,count=files.Count,changeCount=changes.Count,changes=changes.Take(300),
            label=point.Value<string>("label"),path=Under(store,"points",id+".json")};
        if (input.Value<bool?>("approved")!=true || input.Value<string>("proof")!=proof)
            throw new IOException("实例或还原点已变化，请重新查看差异后确认。");
        if (changes.Count==0) throw new IOException("当前环境与还原点一致。");
        // Validate the same source and target set a second time at the mutation boundary.
        // A recovery point must remain available even with a retention limit of one.
        var newFiles=engine.Files(version,game);
        var undo=engine.RestoreWithProgress(version,game,root,id,token,p=>Report("校验并还原环境",p),
            captureBefore:()=>{
                var undoId=engine.CaptureWithProgress(version,game,"恢复前自动保存",token,
                    v=>Report("保存当前环境",0.32+v*0.30));
                if (!new HashSet<string>(newFiles.Keys,current.Comparer).SetEquals(engine.Files(version,game).Keys) ||
                    !JToken.DeepEquals(engine.Points(version).SingleOrDefault(p=>p.Value<string>("id")==id),point))
                    throw new IOException("还原前检测到文件已变化，当前实例未修改。");
                foreach (var (file,digest) in expected) {
                    VerifyNoLinks(file);
                    if (FileTaskProgress.Digest(file,token,null)!=digest)
                        throw new IOException("还原前文件发生变化，请重新预览。");
                }
                return undoId;
            });
        return new {id=undo,warning="已还原，可通过「恢复前自动保存」撤回。"};
    }
}
