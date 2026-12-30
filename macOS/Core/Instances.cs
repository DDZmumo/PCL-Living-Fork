// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Cloner = PCLCS.InstanceCloneEngine<string, PCLCS.InstanceCloneOptionsData, PCLCS.InstanceCloneResultData,
    PCLCS.InstanceCloneMigrationChangeData, PCLCS.InstanceCloneMigrationPlanData<PCLCS.InstanceCloneMigrationChangeData>>;

namespace PCLLF.Mac;

internal static partial class Host {
    static Task<object> CloneInstance(JObject input, CancellationToken token) {
        string root = Root(input), dir = VersionDirectory(input), game = InstanceDirectory(input);
        bool sensitive = CaseSensitive(dir);
        var backups = Backups(root,game);
        var host = new InstanceCloneHost<string> {
            CaseSensitivePaths = sensitive,
            VersionPath = p => p, RemoveExtendedPrefix = p => p, SafeName = Name,
            SamePath = (a,b) => string.Equals(a,b,sensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase),
            RelativePath = p => InstanceCloneExportIsolationRules.NormalizeRelative(p).Replace('\\','/'),
            AddSlashSuffix = p => p + Path.DirectorySeparatorChar,
            EnsureWithin = Boundary, HasPending = backups.HasPendingRecovery,
            HasActiveGame = p => backups.HasActiveGame(p),
            HasRunningGame = () => false, HasRunningSessions = () => false,
            LaunchLoading = () => false, WorldBackupBusy = () => backups.IsBusy,
            PublishClone = (stage, destination) => {
                // The shared cloner has changed id to the new display name. Keep
                // standalone profiles tied to the source game, even for numeric names.
                string manifest = Under(stage, Path.GetFileName(destination) + ".json");
                var clone = (JObject)InstallJson(File.ReadAllText(manifest));
                if (string.IsNullOrEmpty(clone.Value<string>("clientVersion")) &&
                    string.IsNullOrEmpty(clone.Value<string>("inheritsFrom"))) {
                    string version = ReadProfile(root, Path.GetFileName(dir)).Game.VanillaName;
                    if (!string.IsNullOrEmpty(version) && version != "Unknown") {
                        clone["clientVersion"] = version;
                        File.WriteAllText(manifest, clone.ToString());
                    }
                }

                // The shared cloner intentionally drops launcher-private config. Re-bind
                // the Mac install marker only if the shared manifest survived the copy.
                string source = Under(dir,"PCL/config.json");
                string metadata = Under(stage,"PCL/config.json");
                if (File.Exists(source) && File.Exists(metadata)) {
                    JObject original = JObject.Parse(File.ReadAllText(source));
                    JObject copied = JObject.Parse(File.ReadAllText(metadata));
                    if (original.Value<int?>("pcllfMacInstall") == 1 &&
                        copied[MmcManagementReader.ConfigManifestPropertyName] is JObject) {
                        copied["pcllfMacInstall"] = 1;
                        File.WriteAllText(metadata,copied.ToString());
                    }
                }
                token.ThrowIfCancellationRequested();
                PublishDirectory(stage,destination);
            }
        };
        var engine = new Cloner(new(),host,() => new(),() => new(),() => new(),() => new());
        // PCLCS takes the version folder and game-data folder separately.
        // Its inventory only walks known game resources, never the entire root.
        var result = engine.CloneWithProgress(dir,game,Name(input.Value<string>("name") ?? ""),new() {
            CopySaves = input.Value<bool>("saves"), CopyScreenshots = input.Value<bool>("screenshots"),
            CopyServers = input.Value<bool>("servers")
        },token,fraction => Report("克隆实例",fraction));
        return Task.FromResult<object>(new { id = result.Name, count = result.FileCount, size = result.Bytes });
    }

    static object RecentWorld(JObject input, CancellationToken token) {
        string dir = InstanceDirectory(input);
        string saves = Under(dir,"saves");
        DateTime latest = DateTime.MinValue;
        object? world = null;
        if (Directory.Exists(saves)) foreach (var candidate in new DirectoryInfo(saves).EnumerateDirectories()) {
            token.ThrowIfCancellationRequested();
            if (candidate.Name.StartsWith('.') || candidate.LinkTarget != null) continue;
            try {
                string path = QuickPlayWorldRules.WorldPath(dir,Name(candidate.Name),Boundary);
                var metadata = WorldMetadataFiles.Read(path,true,Boundary);
                if (metadata == null || metadata.LastPlayedUtc <= latest) continue;
                string icon = Under(path,"icon.png");
                byte[]? image = new FileInfo(icon) is { Exists:true, Length: > 0 and <= 262144 }
                    ? File.ReadAllBytes(icon) : null;
                latest = metadata.LastPlayedUtc;
                world = new { id = candidate.Name, name = metadata.Name ?? candidate.Name, image,
                    played = latest.ToLocalTime().ToString("yyyy-MM-dd HH:mm") };
            } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) {
                // An unrelated corrupt save must not hide the last valid world.
            }
        }
        return new { world };
    }
}
