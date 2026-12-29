// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record TrashCandidate(string Relative,string Stamp,long Size);
    private sealed record TrashGroup(string Scope,string Kind,string Proof,TrashCandidate[] Files);

    private static string? CleanupKind(string parent,string name) {
        string value = name.ToLowerInvariant();
        string ext = Path.GetExtension(value);
        if (parent == "") return LegacyGameGarbageCleaner.IsCleanupFile(name) ?
            value.StartsWith("hs_err_pid",StringComparison.Ordinal) ? "crash":"logs" : null;
        return parent.ToLowerInvariant() switch {
            "logs" when value is not ("latest.log" or "debug.log") &&
                (value.EndsWith(".log.gz",StringComparison.Ordinal) || ext == ".log") => "logs",
            "crash-reports" when value.StartsWith("crash-",StringComparison.Ordinal) && ext == ".txt" => "crash",
            "debug" when value.StartsWith("profile-",StringComparison.Ordinal) && ext is ".txt" or ".zip" => "debug",
            ".mixin.out" when ext is ".class" or ".java" => "debug",
            _ when parent.Contains("natives",StringComparison.OrdinalIgnoreCase) &&
                ext is ".dll" or ".so" or ".dylib" or ".jnilib" => "natives",
            _ => null
        };
    }

    private static List<TrashGroup> FindGameCleanup(string root,JObject input,CancellationToken token,out int skipped) {
        var directories = new List<string>();
        string versions = Under(root,"versions");
        if (!Directory.Exists(versions)) throw new IOException("游戏目录中没有可检查的版本。");
        if (input["id"] != null) directories.Add(InstanceDirectory(input));
        else {
            directories.Add(root);
            foreach (var row in new DirectoryInfo(versions).EnumerateDirectories()) {
                token.ThrowIfCancellationRequested();
                if (row.Name.StartsWith('.') || row.LinkTarget != null) continue;
                try {
                    if (File.Exists(Under(row.FullName,Name(row.Name)+".json"))) directories.Add(row.FullName);
                } catch (IOException) {boundDirectory?.Verify();}
            }
        }
        int days = input.Value<int?>("days") ?? 7;
        if (days is not (0 or 7 or 30 or 90)) throw new IOException("请选择有效的保留时间。");
        var cutoff = DateTime.UtcNow.AddDays(-days);
        var groups = new List<TrashGroup>();
        int ignored = 0,files = 0;
        var registered = (input["protected"] as JArray)?.Values<string>().OfType<string>()
            .Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).ToArray() ?? [];
        foreach (string directory in directories) {
            token.ThrowIfCancellationRequested();
            string owner = directory == root ? ".shared":Path.GetFileName(directory);
            var game = DirectoryBinding.Capture(directory);
            var records = new Dictionary<string,List<TrashCandidate>>(StringComparer.Ordinal);
            if (Backups(root,directory).HasActiveGame(directory)) {ignored++;continue;}
            void Inspect(string folder,string kind,int depth) {
                token.ThrowIfCancellationRequested();
                if (depth > 24 || depth != 0 && (registered.Any(other=>string.Equals(folder,other,StringComparison.OrdinalIgnoreCase)) ||
                    Directory.Exists(Path.Combine(folder,"versions")) || File.Exists(Path.Combine(folder,"level.dat")) ||
                    File.Exists(Path.Combine(folder,"options.txt")))) {ignored++;return;}
                foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
                    token.ThrowIfCancellationRequested();
                    if (item.LinkTarget != null) {ignored++;continue;}
                    try {
                        if (item is DirectoryInfo subfolder) {
                            bool allowed = depth == 0 ? LegacyGameGarbageCleaner.IsCleanupDirectory(directory,item.Name)
                                : kind.Equals(".mixin.out",StringComparison.OrdinalIgnoreCase) && !item.Name.StartsWith('.');
                            if (!allowed) continue;
                            Boundary(directory,subfolder.FullName);
                            Inspect(subfolder.FullName,depth == 0 ? item.Name:kind,depth+1);
                            continue;
                        }
                        if (item is not FileInfo file || CleanupKind(kind,item.Name) is not string category ||
                            file.LastWriteTimeUtc > cutoff) continue;
                        PackageBoundary(directory,item.FullName);
                        var candidate = new TrashCandidate(Path.GetRelativePath(root,item.FullName),ResourceStamp(file),file.Length);
                        if (!records.TryGetValue(category,out var list)) records[category]=list=[];
                        list.Add(candidate);
                        if (++files > 100000) throw new InvalidDataException("候选文件过多，请缩小检查范围。");
                    } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                        boundDirectory?.Verify();
                        ignored++;
                    }
                }
            }
            Inspect(directory,"",0);
            game.Verify();
            foreach (var (kind,items) in records) {
                var sorted = items.OrderBy(x=>x.Relative,StringComparer.Ordinal).ToArray();
                groups.Add(new(owner,kind,PackageSignature(new {game,kind,sorted}),sorted));
            }
        }
        skipped = ignored;
        return groups;
    }

    static object GameCleanup(JObject input,CancellationToken token) {
        string root = Root(input);
        var owner = DirectoryBinding.Capture(root);
        bool commit = input.Value<string>("action") == "stage";
        var plan = FindGameCleanup(root,input,token,out int skipped);
        if (!commit) return new {
            skipped,groups=plan.Select(group=>new {
                id=group.Proof,scope=group.Scope,kind=group.Kind,count=group.Files.Length,
                size=group.Files.Sum(file=>file.Size),examples=group.Files.Take(5).Select(file=>file.Relative)
            })
        };
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved") ||
            input["groups"] is not JArray {Count:>0 and <=4096} keys || keys.Any(k=>k.Type != JTokenType.String))
            throw new IOException("请先核对清理清单。");
        var selected = keys.Values<string>().ToHashSet(StringComparer.Ordinal);
        var chosen = plan.Where(group=>selected.Contains(group.Proof)).ToArray();
        if (keys.Count != selected.Count || selected.Count != chosen.Length) throw new IOException("清理候选已变化，请重新扫描。");
        using var lease = new InstanceLease();
        foreach (string key in chosen.Select(g=>g.Scope).Distinct()) {
            lease.Acquire(root,key,false);
            string game = key == ".shared" ? root:Under(root,"versions",Name(key));
            if (Backups(root,game).HasActiveGame(game)) throw new IOException("游戏正在运行，请退出后再清理。");
        }
        var files = chosen.SelectMany(g=>g.Files).ToArray();
        void Validate(TrashCandidate file) {
            string path = Under(root,file.Relative);
            PackageBoundary(root,path);
            if (!File.Exists(path) || ResourceStamp(new FileInfo(path)) != file.Stamp)
                throw new IOException("游戏文件在清理期间发生变化，请重新扫描。");
        }
        foreach (var file in files) {token.ThrowIfCancellationRequested();Validate(file);}
        string stage = Under(root,".workbench",".cleanup","PCL-"+Guid.NewGuid().ToString("N"));
        var directory = DirectoryBinding.Capture(Directory.CreateDirectory(stage).FullName);
        var moved = new Stack<(string Source,string Copy,DirectoryBinding Handle)>();
        try {
            foreach (var file in files) {
                token.ThrowIfCancellationRequested();
                owner.Verify();
                directory.Verify();
                string destination = Under(stage,file.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                Validate(file);
                string source = Under(root,file.Relative);
                var identity = DirectoryBinding.Capture(source);
                MoveExclusive(source,destination);
                moved.Push((source,destination,identity));
                PackageBoundary(stage,destination);
                if (DirectoryBinding.Capture(destination) with {Path=source} != identity ||
                    ResourceStamp(new FileInfo(destination)) != file.Stamp)
                    throw new IOException("清理期间候选文件已被替换。");
                if (moved.Count % Math.Max(1,files.Length/100) == 0)
                    Report($"整理游戏临时文件（{moved.Count}/{files.Length}）",0.95*moved.Count/files.Length);
            }
            token.ThrowIfCancellationRequested();
            owner.Verify();
            directory.Verify();
            return new {path=stage,device=directory.Device,inode=directory.Inode,count=moved.Count,size=files.Sum(f=>f.Size)};
        } catch {
            owner.Verify();
            directory.Verify();
            foreach (var item in moved) {
                PackageBoundary(stage,item.Copy);
                Boundary(root,item.Source);
                if (DirectoryBinding.Capture(item.Copy) with {Path=item.Source} != item.Handle || Path.Exists(item.Source))
                    throw new IOException("清理时目录被更改，已在 .workbench/.cleanup 保留受影响的文件。");
                MoveExclusive(item.Copy,item.Source);
            }
            // Remove only the empty directories we created. Never recursively
            // delete a file that another process placed in the staging area.
            foreach (var folder in moved.Select(t=>Path.GetDirectoryName(t.Copy)!).Distinct()
                         .OrderByDescending(p=>p.Length)) {
                for (var current=folder;current != stage;current=Path.GetDirectoryName(current)!) {
                    if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any()) break;
                    Boundary(stage,current);
                    Directory.Delete(current);
                }
            }
            if (!Directory.EnumerateFileSystemEntries(stage).Any()) Directory.Delete(stage);
            throw;
        }
    }
}
