// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Never load a redirect from an imported game directory. The application
    // support directory is outside the game and is not included in a pack.
    private sealed class BackupPreference(string gameRoot) : IBackupStoragePreference {
        private const string OwnerName=".pcllf-backup-owner";
        private string Profile => Under(gameRoot,".workbench");
        private string Registry {
            get {
                var home=Environment.GetEnvironmentVariable("PCLLF_BACKUP_SUPPORT") ??
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                 "Library/Application Support/PCL Living Fork Mac/BackupLocations");
                if (!Path.IsPathFullyQualified(home)) throw new IOException("工作台目录无效。");
                string path=Path.Combine(home,PackageSignature(gameRoot)+".json");
                VerifyNoLinks(path);
                return path;
            }
        }
        private string? expectedHash;
        private string? owner;
        private DirectoryBinding? current;
        private string? active;
        public DirectoryBinding? Target;
        public string Read() {
            string file=Registry;
            if (!File.Exists(file)) {
                if (Directory.Exists(file)) throw new IOException("备份位置配置被目录占用。");
                expectedHash=null;
                return active=Profile;
            }
            if (new FileInfo(file).Length>32768) throw new IOException("备份位置配置过大。");
            byte[] data=File.ReadAllBytes(file);
            expectedHash=LocalGameDataStore.Hash(data);
            var json=JObject.Parse(Encoding.UTF8.GetString(data),new JsonLoadSettings {
                DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error
            });
            if (json.Value<int>("schema")!=1 || json.Value<string>("game")!=gameRoot ||
                json.Value<string>("sourceKey")!=DirectoryBinding.Capture(gameRoot).StableKey())
                throw new IOException("原游戏磁盘或目录已改变。请连接原游戏目录后再管理备份。");
            active=Root(new JObject {["root"]=json["target"]});
            current=DirectoryBinding.Capture(active);
            owner=json.Value<string>("owner");
            if (current.StableKey()!=json.Value<string>("targetKey") || owner?.Length!=32 || !Owned(active,owner))
                throw new IOException("原备份目录已移动或被替换。请恢复原目录后再试。");
            return active;
        }

        private static bool Owned(string root,string marker) {
            string path=Under(root,OwnerName);
            var info=new FileInfo(path);
            return info.Exists && info.Length==32 && File.ReadAllText(path)==marker;
        }

        public void Verify() {
            current?.Verify();
            string file=Registry;
            if ((expectedHash==null && File.Exists(file)) ||
                (expectedHash!=null && (!File.Exists(file) || new FileInfo(file).Length>32768 ||
                    LocalGameDataStore.Hash(File.ReadAllBytes(file))!=expectedHash)))
                throw new IOException("备份位置已改变，请刷新后重试。");
            if (owner!=null && !Owned(active!,owner)) throw new IOException("备份目录已更改。");
        }
        public void Write(string root,string? expected) {
            if (Target==null || root!=Target.Path || expected!=active)
                throw new IOException("请先确认本次备份迁移。");
            string file=Registry,marker=Guid.NewGuid().ToString("N"),path=Under(root,OwnerName);
            string? oldOwner=owner;
            Verify();
            Target.Verify();
            var json=new JObject {
                ["schema"]=1,["game"]=gameRoot,["sourceKey"]=DirectoryBinding.Capture(gameRoot).StableKey(),
                ["target"]=root,["targetKey"]=Target.StableKey(),["owner"]=marker
            };
            byte[] bytes=Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            VerifyNoLinks(file);
            using (var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                output.Write(Encoding.ASCII.GetBytes(marker));output.Flush(true);
            }
            try {
                Verify();Target.Verify();
                LocalGameDataStore.AtomicWrite(file,bytes,expectedHash,false);
            } catch (Exception error) {
                // A failure with an ambiguous durable state must retain both
                // copies for recovery, including the target ownership marker.
                try {
                    Verify();
                    if (Owned(root,marker)) File.Delete(path);
                } catch {throw new BackupStoragePreferenceUncertainException(error);}
                throw;
            }
            active=root;current=Target;owner=marker;
            expectedHash=LocalGameDataStore.Hash(bytes);
            if (oldOwner!=null && expected!=null) {
                try {if (Owned(expected,oldOwner)) File.Delete(Under(expected,OwnerName));}
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string BackupLocationRoot(string gameRoot) => new BackupPreference(gameRoot).Read();

    private static IDisposable? GuardBackupStorage(string command,JObject input) {
        if (command is not ("components" or "packUpdate" or "packExport" or "history" or "worldBackup" or "backupStorage" or
            "restore" or "backup" or "launch" or "repair" or "toggle" or "setEnabled" or "setResourceLock" or "clone" or
            "relocateInstance" or "localImport" or "resource" or "updateLocal" or "completeDependencies" or "worldResource" or
            "bindKey" or "renameResource" or "inspect" or "runReport") || input["root"]==null) return null;
        var lease=new InstanceLease();
        try {
            string root=Root(input);
            lease.Acquire(root,".storage",command!="backupStorage" || input.Value<string>("action")!="move");
            if (command=="relocateInstance" && input["destination"] is JObject other && Root(other)!=root)
                lease.Acquire(Root(other),".storage",true);
            return lease;
        } catch {lease.Dispose();throw;}
    }

    private static void VerifyBackupIdle(string root,CancellationToken token) {
        string versions=Under(root,"versions");
        IEnumerable<string> games=Directory.Exists(versions) ? Directory.EnumerateDirectories(versions) : [];
        foreach (string game in games.Prepend(root)) {
            token.ThrowIfCancellationRequested();
            if (game!=root && Path.GetFileName(game).StartsWith('.')) continue;
            VerifyNoLinks(game);
            var worlds=Backups(root,game);
            if (worlds.HasActiveGame(game) || worlds.HasPendingRecovery(game) ||
                game!=root && PackEngine().Pending(game).Count!=0)
                throw new IOException("请先关闭游戏并完成未结束的还原或整合包事务。");
        }
    }

    private static object BackupStorage(JObject input,CancellationToken token) {
        string root=Root(input),profile=Under(root,".workbench"),action=input.Value<string>("action") ?? "status";
        var preference=new BackupPreference(root);
        var location=BackupStorageLocation.ForGroupedProfiles(profile,preference);
        string source=location.Root;
        bool external=source!=profile && Path.GetDirectoryName(source)!=profile;
        if (action=="status") return new {path=source,external};
        if (action is not ("preview" or "move")) throw new IOException("未知的备份位置操作。");
        VerifyBackupIdle(root,token);
        var original=DirectoryBinding.Capture(source);
        bool local=input.Value<bool>("local");
        string destination;
        DirectoryBinding? selected=null;
        if (local) {
            if (!external) throw new IOException("备份已经保存在游戏磁盘上。");
            destination=Under(profile,".backups-"+PackageSignature(source)[..12]);
            if (Directory.Exists(destination)) _=location.ValidateDestination(destination);
        } else {
            if (input["destination"] is not JObject folder || folder.Value<uint?>("device") is not uint device ||
                folder.Value<ulong?>("inode") is not ulong inode)
                throw new IOException("请重新选择备份文件夹。");
            selected=new DirectoryBinding(Root(folder),device,inode);
            selected.Verify();
            destination=selected.Path;
            if (destination==root || destination==source || destination.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase) ||
                root.StartsWith(destination+"/",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择游戏目录以外的独立空文件夹。");
            _=location.ValidateDestination(destination);
        }
        var records=new List<(string File,long Size,long Stamp)>();
        long bytes=0;
        foreach (string dir in Directory.EnumerateDirectories(source).Order(StringComparer.Ordinal)) {
            string scope=Path.GetFileName(dir);
            if (scope.StartsWith('.') && scope!=".shared") continue;
            foreach (string category in new[]{"world-backups","environment-history"}) {
                string start=Under(source,scope,category);
                if (Directory.Exists(start)) Inspect(start,0);
            }
        }
        void Inspect(string dir,int depth) {
            if (depth>128) throw new IOException("备份目录嵌套过深。");
            foreach (var file in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal)) {
                token.ThrowIfCancellationRequested();
                PackageBoundary(source,file);
                if (Directory.Exists(file)) {Inspect(file,depth+1);continue;}
                var info=new FileInfo(file);
                records.Add((Path.GetRelativePath(source,file),info.Length,info.LastWriteTimeUtc.Ticks));
                bytes=checked(bytes+info.Length);
            }
        }
        string proof=PackageSignature(new {original,destination,selected,records});
        if (action=="preview") return new {path=source,destination,count=records.Count,bytes,proof};
        if (!input.Value<bool>("approved") || input.Value<string>("proof")!=proof)
            throw new IOException("备份或目录已变化，请重新检查后确认。");
        if (local) Directory.CreateDirectory(destination);
        var target=selected ?? DirectoryBinding.Capture(destination);
        preference.Target=target;
        void Verify() {
            boundDirectory?.Verify();original.Verify();target.Verify();preference.Verify();
        }
        Verify();
        var result=location.MoveTo(destination,token,p=>Report("复制并校验备份数据",p),()=>{
            Verify();
            VerifyBackupIdle(root,token);
        });
        // Only remove empty, now-unused group directories in our former managed location.
        if (source!=profile && result.CleanupComplete) {
            foreach (var group in records.Select(f=>f.File.Split('/')[0]).Distinct(StringComparer.Ordinal)) {
                try {original.Verify();Directory.Delete(Under(source,group),false);}
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return new {path=result.Root,count=result.Files,bytes=result.Bytes,clean=result.CleanupComplete};
    }
}
