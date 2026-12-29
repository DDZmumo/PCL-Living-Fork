// SPDX-License-Identifier: MPL-2.0
// macOS arm64 host for the original PCL Living Fork 1.8.3 PCLCS assembly.
// Local stdin/stdout only. Map and lobby sessions live for the lifetime of their client pipes.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Mac;

internal static partial class Program {
    static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web) { MaxDepth = 48 };
    static void Print(object response) => Console.WriteLine(JsonSerializer.Serialize(response, Format));
    static int Main(string[] args) {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        try {
            if (args.Length != 1) throw new ArgumentException("缺少 PCLLF 操作。");
            if (args[0] == "lobby") return Lobby().GetAwaiter().GetResult();
            if (args[0] == "mapSession") return MapSession().GetAwaiter().GetResult();
            var request = args[0] == "identity" ? new JObject() : JObject.Parse(Console.In.ReadToEnd());
            object value = args[0] switch {
                "linkComponent" => Component(request).GetAwaiter().GetResult(),
                "search" => Search(request),
                "history" => History(request),
                "options" => GameOptions(request),
                "map" => Map(request).GetAwaiter().GetResult(),
                "schematic" => Schematic(request),
                "favorites" => Favorites(request),
                "identity" => new {
                    version = "1.8.3", assembly = typeof(McVersion).Assembly.GetName().Name,
                    arch = RuntimeInformation.ProcessArchitecture.ToString(), mac = OperatingSystem.IsMacOS(),
                    runtime = RuntimeInformation.FrameworkDescription,
                    resources = typeof(McVersion).Assembly.GetManifestResourceNames().Order().ToArray()
                },
                "manifest" => ParseManifest(request),
                "loaders" => LoaderVersions(request),
                "versions" => Versions(request),
                "instances" => Instances(request),
                "name" => new { message = OfflineLoginPolicy.ValidateName(request.Value<string>("name"),
                    () => McVersion.NameToVersion(request.Value<string>("version"))) },
                "ram" => Memory(request),
                "modcheck" => CheckDependencies(request),
                "world" => ReadWorld(request),
                "skin" => Skins(request),
                "locks" => Locks(request),
                "luck" => Daily(request),
                _ => throw new ArgumentException("未知的 PCLLF 操作。")
            };
            Print(new { ok = true, value });
            return 0;
        } catch (Exception ex) {
            string reason = ex.Message;
            Print(new { ok = false, error = reason.Length < 600 ? reason : "PCLLF 核心无法处理该数据。" });
            return 1;
        }
    }
    static string Absolute(JObject request, string field) {
        string raw = request.Value<string>(field) ?? "";
        if (!Path.IsPathFullyQualified(raw)) throw new IOException("请指定绝对路径。");
        string path = Path.GetFullPath(raw);
        // macOS exposes its own temporary locations through /var and /tmp. Only
        // normalise these two known aliases. Keep rejecting user-supplied links.
        if (OperatingSystem.IsMacOS()) foreach (var prefix in new[]{"/var","/tmp"}) {
            if (path.StartsWith(prefix+"/",StringComparison.Ordinal) &&
                new DirectoryInfo(prefix).ResolveLinkTarget(true)?.FullName == "/private"+prefix) {
                path = "/private"+path;
                break;
            }
        }
        if (File.Exists(path) || Directory.Exists(path))
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("不能使用链接路径。");
        return path;
    }
    static object Versions(JObject request) {
        var names = request["names"]?.Values<string>() ?? [];
        return new { versions = names.Select(name => {
            var v = new McVersion(name ?? "");
            return new { name, number = v.Vanilla.ToString(), v.Valid, v.Drop, standard = McVersion.IsStandardFormat(name) };
        }).ToArray() };
    }
    static object Instances(JObject request) {
        var entries = request["entries"] as JArray ?? throw new InvalidDataException("缺少实例。");
        return new { entries = entries.Cast<JObject>().Select(entry => {
            string name = entry.Value<string>("name") ?? "";
            string id = entry.Value<string>("id") ?? "";
            try {
                var json = entry["json"] as JObject ?? throw new InvalidDataException();
                var metadata = new McVersion(name, json);
                return new { id, version = metadata.VanillaName, metadata.Valid, metadata.Reliable,
                    metadata.IsSnapshot, metadata.IsFool, metadata.HasOptiFine, metadata.Drop,
                    loaders = metadata.ModLoaderVersions.ToDictionary(k => k.Key.ToString(), k => k.Value) };
            } catch (Exception) { return null; }
        }).Where(x => x != null).ToArray() };
    }
    static object ParseManifest(JObject request) {
        // The macOS network adapter fetches Mojang v2 over HTTPS. Keep SHA-1 fields for integrity checks.
        string manifest = request.Value<string>("payload") ?? throw new InvalidDataException("缺少版本列表。");
        var service = new MinecraftDownloadSources(new MinecraftDownloadSourceHost {
            RetryRequest = _ => manifest, Clock = () => Environment.TickCount64, Info = _ => {},
            SettingInteger = _ => 2, SettingString = _ => "", SetSetting = (_,_) => {},
            VersionToDrop = McVersion.VersionToDrop
        });
        var result = service.DlClientListMojangMain();
        service.ExtractDrops(result.Value);
        return ClassicVersions((JArray)result.Value["versions"]!);
    }
    static object Memory(JObject request) {
        double total = Math.Clamp(request.Value<double>("total"), 1, 4096);
        double available = Math.Clamp(request.Value<double>("available"), 0, total);
        int? modCount = request.Value<int?>("count");
        double automatic = InstanceRamPolicy.Automatic(available, modCount, request.Value<bool>("optifine"));
        int max = InstanceRamPolicy.SliderMaximum(total);
        double[] steps = Enumerable.Range(1, max).Select(InstanceRamPolicy.Manual).Select(x => Math.Round(x, 1)).ToArray();
        return new { automatic, steps, max };
    }
    static object ReadWorld(JObject request) {
        string path = Absolute(request, "folder");
        static void Check(string folder, string file) {
            if (!Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("无法读取链接的存档。");
        }
        var info = WorldMetadataFiles.Read(path, true, Check);
        if (info == null) throw new IOException("无法读取存档详情。");
        return new { info, description = WorldMetadataFiles.Describe(path, Check, (_,_) => {}) };
    }
    static object Daily(JObject request) {
        int score = LegacyDailyLuck.Score(DateTime.Today, request.Value<string>("installation") ?? "");
        return new { score, description = LegacyDailyLuck.Description(score) };
    }
    static object Locks(JObject request) {
        string[] paths = request["files"]?.ToObject<string[]>() ?? [];
        if (paths.Length > 10000 || paths.Any(value => !Path.IsPathFullyQualified(value)))
            throw new IOException("缺少有效的资源文件。");
        if (request.Value<bool?>("locked") is bool locked)
            ResourceUpdateLocks.SetLocked(paths, locked);
        return new { states = paths.Select(ResourceUpdateLocks.IsLocked).ToArray() };
    }
    static object Skins(JObject request) {
        string root = Absolute(request, "root");
        string id = request.Value<string>("id") ?? "";
        string name = request.Value<string>("name") ?? "";
        string player = request.Value<string>("player") ?? "";
        var kind = request.Value<bool>("cape") ? SkinTextureKind.Cape : SkinTextureKind.Skin;
        var model = request.Value<bool>("slim") ? SkinModel.Slim : SkinModel.Classic;
        // AppKit has already decoded the supplied PNG. LF validates all texture size and model rules.
        var store = new SkinLibraryStore(root, bytes => SkinLibraryStore.TextureSize(bytes, kind));
        switch (request.Value<string>("operation")) {
            case "add": store.ImportTexture(name, Convert.FromBase64String(request.Value<string>("png") ?? ""), kind, model); break;
            case "rename": store.Rename(id, name, kind); break;
            case "model": store.SetModel(id, model); break;
            case "assign": store.SetOfflineTexture(player, kind, id == "" ? null : id); break;
            case "remove": store.Remove(id, kind); break;
            case "list": break;
            default: throw new IOException("皮肤库操作无效。");
        }
        var entries = store.List(kind);
        return new { entries, appearance = player == "" ? null : store.GetOfflineAppearance(player), directory = store.DirectoryFor(kind) };
    }
}
