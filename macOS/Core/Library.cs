// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using System.Runtime.InteropServices;

namespace PCLLF.Mac;

internal static partial class Host {
    static string InstanceDirectory(JObject input) {
        string id = Name(input.Value<string>("id") ?? "");
        string folder = Under(Root(input), "versions", id);
        if (!File.Exists(Under(folder, id + ".json"))) throw new IOException("实例已移走，请重新扫描。");
        return folder;
    }

    static void Boundary(string root, string file) => Under(root,Path.GetRelativePath(root,file));

    // _PC_CASE_SENSITIVE is a property of a mounted volume, not of macOS.
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "pathconf", SetLastError = true)]
    private static extern long PathConf([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int name);

    private static bool CaseSensitive(string path) {
        const int pcCaseSensitive = 11; // Darwin sys/unistd.h
        return PathConf(path, pcCaseSensitive) switch {
            0 => false, 1 => true, _ => throw new IOException("无法确定存档所在卷的大小写规则。")
        };
    }

    static WorldBackupEngine<string> Backups(string root, string instance) => new(new WorldBackupHost<string> {
        CaseSensitivePaths = CaseSensitive(instance),
        RemoveExtendedPrefix = p => p, ProfileAddress = key => Under(root,".workbench",Path.GetFileName(instance),key),
        GameFolder = p => p, VersionPath = p => p, Retention = _ => 0, AutoEnabled = _ => false,
        Watchers = () => [], WorldLabel = path => WorldMetadataFiles.Read(path, false, Boundary)?.Name,
        FormatSize = bytes => bytes.ToString(), Warn = (_,_) => {}, UiBusy = () => false,
        Dispatch = action => action(), NotifyChanged = () => {}, Hint = (_,_) => {}, OpenFolder = _ => {}
    });

    static object InspectInstance(JObject input, CancellationToken token) {
        string dir = InstanceDirectory(input);
        string saves = Under(dir,"saves"), mods = Under(dir,"mods");
        var worlds = new List<object>();
        var files = new List<object>();
        if (Directory.Exists(saves)) foreach (var world in new DirectoryInfo(saves).EnumerateDirectories().OrderByDescending(d=>d.LastWriteTimeUtc)) {
            token.ThrowIfCancellationRequested();
            if (world.Name.StartsWith('.') || world.LinkTarget != null || !File.Exists(Under(world.FullName,"level.dat"))) continue;
            WorldMetadataInfo? metadata = null;
            try { metadata = WorldMetadataFiles.Read(world.FullName, true, Boundary); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { }
            worlds.Add(new { id=world.Name, name=metadata?.Name ?? world.Name, version=metadata?.VersionName ?? "",
                seed=metadata?.Seed?.ToString() ?? "", played=metadata?.LastPlayedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "" });
        }
        if (Directory.Exists(mods)) foreach (var file in new DirectoryInfo(mods).EnumerateFiles().OrderBy(f=>f.Name)) {
            token.ThrowIfCancellationRequested();
            if (file.LinkTarget != null || file.Name.StartsWith('.')) continue;
            bool disabled = file.Name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            if (!disabled && !file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            files.Add(new { id=file.Name, enabled=!disabled, size=file.Length, stamp=file.LastWriteTimeUtc.Ticks.ToString() });
        }
        var backups = Backups(Root(input),dir).Summaries(dir).Select(p => new {
            id=p.Value<string>("id"), name=p.Value<string>("label") ?? p.Value<string>("world"),
            created=p.Value<DateTime>("created").ToLocalTime().ToString("yyyy-MM-dd HH:mm"), size=p.Value<long>("archiveBytes")
        });
        return new { worlds, mods=files, backups };
    }

    static object ToggleMod(JObject input) {
        string mods = Under(InstanceDirectory(input), "mods");
        string file = input.Value<string>("file") ?? "";
        bool enable = file.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
        string jar = Name(enable ? file[..^9] : file);
        if (!jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择模组文件。");
        string path = Under(mods,file);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != input.Value<long>("size") ||
            info.LastWriteTimeUtc.Ticks.ToString() != input.Value<string>("stamp")) throw new IOException("模组已变化，请刷新列表。");
        string target = Under(mods,enable ? file[..^9] : file+".disabled");
        File.Move(path,target,overwrite:false);
        return new { id=file };
    }

    static Task<object> Backup(JObject input,CancellationToken token) {
        string dir = InstanceDirectory(input);
        string world = Name(input.Value<string>("world") ?? "");
        string id = Backups(Root(input),dir).CaptureWorldWithProgress(dir,world,"手动备份",0,token,
            value=>Report("备份世界",value));
        return Task.FromResult<object>(new { id });
    }

    static Task<object> Restore(JObject input,CancellationToken token) {
        string dir = InstanceDirectory(input);
        string pointID = input.Value<string>("point") ?? "";
        var engine = Backups(Root(input),dir);
        var point = engine.Metadata(dir,pointID);
        string saves = Under(dir,"saves");
        Directory.CreateDirectory(saves);
        string stage = Under(saves,".restore-"+Guid.NewGuid().ToString("N"));
        string id = Name(point.Value<string>("world")!)+"-恢复-"+DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string destination = Under(saves,id);
        Directory.CreateDirectory(stage);
        try {
            engine.ReadArchive(Under(engine.Store(dir),"points",pointID),point,token,stage,p=>Report("校验备份并恢复到新目录",p));
            if (!File.Exists(Under(stage,"level.dat"))) throw new IOException("备份缺少世界数据。");
            token.ThrowIfCancellationRequested();
            PublishDirectory(stage,destination);
        } finally {
            boundDirectory?.Verify();
            if (Directory.Exists(stage) && new DirectoryInfo(stage).LinkTarget == null) Directory.Delete(stage,true);
        }
        return Task.FromResult<object>(new { id });
    }
}
