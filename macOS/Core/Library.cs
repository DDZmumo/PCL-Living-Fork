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

    // Project the shared reader's single snapshot. Missing NBT tags must remain
    // absent rather than turning an old world into survival/peaceful by default.
    private static object WorldSummary(DirectoryInfo world, WorldMetadataInfo? metadata) {
        static string? Mode(int? value) => value switch {
            null => null, 0 => "生存", 1 => "创造", 2 => "冒险", 3 => "旁观", _ => $"未知（{value}）"
        };
        static string? Difficulty(int? value) => value switch {
            null => null, 0 => "和平", 1 => "简单", 2 => "普通", 3 => "困难", _ => $"未知（{value}）"
        };
        static string? Dimension(string? value) => value switch {
            "0" or "minecraft:overworld" => "主世界",
            "-1" or "minecraft:the_nether" => "下界",
            "1" or "minecraft:the_end" => "末地",
            _ => value
        };
        return new {
            id = world.Name, name = string.IsNullOrWhiteSpace(metadata?.Name) ? world.Name : metadata.Name,
            folder = world.FullName, version = metadata?.VersionName ?? "",
            seed = metadata?.Seed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            played = metadata == null || metadata.LastPlayedUtc == DateTime.MinValue ? "" :
                metadata.LastPlayedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            metadata = metadata == null ? null : new {
                dataVersion = metadata.DataVersion, snapshot = metadata.Snapshot,
                mode = Mode(metadata.GameMode), difficulty = Difficulty(metadata.Difficulty),
                hardcore = metadata.Hardcore, commands = metadata.AllowCommands, modded = metadata.WasModded,
                day = metadata.DayTime is >= 0 ? metadata.DayTime / 24000 : null,
                ticks = metadata.Time, packs = metadata.EnabledDataPacks?.Length,
                spawn = metadata.SpawnX is int x && metadata.SpawnY is int y && metadata.SpawnZ is int z
                    ? $"{x}, {y}, {z}" : null,
                spawnDimension = Dimension(metadata.SpawnDimension),
                player = metadata.PlayerX is int px && metadata.PlayerZ is int pz ? $"{px}, {pz}" : null,
                playerDimension = Dimension(metadata.PlayerDimension)
            }
        };
    }

    static object InspectInstance(JObject input, CancellationToken token) {
        string dir = InstanceDirectory(input);
        string saves = Under(dir,"saves"), mods = Under(dir,"mods");
        var worlds = new List<object>();
        var files = new List<object>();
        if (Directory.Exists(saves)) foreach (var world in new DirectoryInfo(saves).EnumerateDirectories().OrderByDescending(d=>d.LastWriteTimeUtc)) {
            token.ThrowIfCancellationRequested();
            if (world.Name.StartsWith('.') || world.LinkTarget != null) continue;
            // A linked metadata file is ineligible, but must not hide every other save.
            try {
                if (!File.Exists(Under(world.FullName,"level.dat"))) continue;
            } catch (IOException) { continue; }
            WorldMetadataInfo? metadata = null;
            try { metadata = WorldMetadataFiles.Read(world.FullName, true, Boundary); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException) { }
            worlds.Add(WorldSummary(world, metadata));
        }
        if (Directory.Exists(mods)) foreach (var file in new DirectoryInfo(mods).EnumerateFiles().OrderBy(f=>f.Name)) {
            token.ThrowIfCancellationRequested();
            if (file.LinkTarget != null || file.Name.StartsWith('.')) continue;
            bool disabled = file.Name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            if (!disabled && !file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            files.Add(new { id=file.Name, enabled=!disabled, size=file.Length, stamp=ResourceStamp(file) });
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
            ResourceStamp(info) != input.Value<string>("stamp")) throw new IOException("模组已变化，请刷新列表。");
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
