// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text.Json;

namespace PCLLF.Mac.Rendering;

// Read-only assets index for a single render request. No extraction, class
// loading, generated URLs or evaluation of JSON-supplied commands.
internal sealed class ClientAssets : IDisposable {
    private readonly CancellationToken token;
    private readonly List<ZipArchive> archives = [];
    private readonly Dictionary<string,ZipArchiveEntry> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,JsonDocument?> json = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> loose = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string,string> check;
    private readonly string? game;
    private long remaining = 80L<<20;
    internal bool Limited {get;private set;}
    internal int Archives => archives.Count;
    internal int Translated => json.Count;
    internal ClientAssets(string? client,string? game,Action<string,string> check,CancellationToken token) {
        this.check=check;
        this.game=game;
        this.token=token;
        try {
            if (client!=null) Index(client);
            if (game==null) return;
            string mods=Path.Combine(game,"mods");
            check(game,mods);
            if (Directory.Exists(mods)) {
                var options = new EnumerationOptions {IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden};
                foreach (string jar in Directory.EnumerateFiles(mods,"*",options)
                         .Where(p=>p.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(2048)) {
                    token.ThrowIfCancellationRequested();
                    if (archives.Count>=160 || files.Count>=200000) {Limited=true;break;}
                    check(game,jar);
                    Index(jar);
                }
            }
            string assets=Path.Combine(game,"kubejs","assets");
            check(game,assets);
            if (Directory.Exists(assets)) {
                foreach (var file in Directory.EnumerateFiles(assets,"*",new EnumerationOptions {
                     AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden,RecurseSubdirectories=true,
                     MaxRecursionDepth=20,IgnoreInaccessible=true
                }).Take(50000)) {
                    token.ThrowIfCancellationRequested();
                    var relative="assets/"+Path.GetRelativePath(assets,file);
                    if (Supported(relative)) loose.TryAdd(relative,file);
                }
            }
        } catch {Dispose();throw;}
    }
    private void Index(string path) {
        ZipArchive? archive=null;
        try {
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget!=null || file.Length is <=0 or > 1073741824) return;
            archive=ZipFile.OpenRead(path);
            int before=files.Count;
            foreach (var entry in archive.Entries) {
                token.ThrowIfCancellationRequested();
                if (files.Count>=200000) {Limited=true;break;}
                if (entry.FullName.StartsWith("assets/",StringComparison.Ordinal) && Supported(entry.FullName) &&
                    entry.Length is >0 and <=4194304) files.TryAdd(entry.FullName,entry);
            }
            if (files.Count!=before) {archives.Add(archive);archive=null;}
        } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) {Limited=true;}
        finally {archive?.Dispose();}
    }
    internal byte[]? Texture(string key) {
        var (scope,path)=SplitId(NormalizeTexturePath(key));
        if (!ValidId(scope,path)) return null;
        return Read($"assets/{scope}/textures/{path}.png",2<<20) ??
            (path.StartsWith("block/",StringComparison.Ordinal) ? Read($"assets/{scope}/textures/blocks/{path[6..]}.png",2<<20):null);
    }
    internal JsonElement? GetBlockState(string id) => Resolve("blockstates",NormalizeBlockId(id));
    internal JsonElement? GetModel(string id) => Resolve("models",NormalizeModelPath(id));
    internal string? Label(string name) {
        var (scope,path)=SplitId(NormalizeBlockId(name));
        if (!ValidId(scope,path)) return null;
        string key=$"block.{scope}."+path.Replace('/','.');
        foreach (var locale in new[] {"zh_cn","en_us"}) {
            if (Resolve("lang",WithNamespace(scope,locale)) is {ValueKind:JsonValueKind.Object} lang &&
                lang.TryGetProperty(key,out var label) && label.ValueKind==JsonValueKind.String &&
                label.GetString() is {Length:>0 and <=128} text && !text.Any(char.IsControl)) return text;
        }
        return null;
    }
    private JsonElement? Resolve(string kind,string id) {
        var (scope,path)=SplitId(id);
        if (!ValidId(scope,path)) return null;
        string key=$"assets/{scope}/{kind}/{path}.json";
        if (json.TryGetValue(key,out var found)) return found?.RootElement;
        if (json.Count>=32768) {Limited=true;return null;}
        JsonDocument? value=null;
        try {
            if (Read(key,kind=="lang" ? 4<<20:1<<20) is { } data) value=JsonDocument.Parse(data);
        } catch (JsonException) {Limited=true;}
        json[key]=value;
        return value?.RootElement;
    }
    private byte[]? Read(string key,int cap) {
        token.ThrowIfCancellationRequested();
        try {
            Stream source;
            long size;
            if (loose.TryGetValue(key,out var path)) {
                check(game!,path);
                var file = new FileInfo(path);
                if (!file.Exists || file.LinkTarget!=null || file.Length>cap) return null;
                size=file.Length;
                source=file.OpenRead();
            } else {
                if (!files.TryGetValue(key,out var entry) || entry.Length>cap) return null;
                size=entry.Length;
                source=entry.Open();
            }
            using (source) {
                if (size<=0 || remaining<size) {Limited=true;return null;}
                remaining-=size;
                byte[] bytes=new byte[checked((int)size)];
                source.ReadExactly(bytes);
                return source.ReadByte()==-1 ? bytes:null;
            }
        } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) {Limited=true;return null;}
    }
    public void Dispose() {
        foreach (var document in json.Values) document?.Dispose();
        foreach (var archive in archives) archive.Dispose();
    }
    private static bool Supported(string entryPath)
    {
        var parts = entryPath.Split('/', 4);
        if (parts.Length != 4 || parts[0] != "assets" || !ValidId(parts[1], parts[3])) return false;
        return parts[2] == "textures" ? parts[3].EndsWith(".png", StringComparison.OrdinalIgnoreCase) :
            (parts[2] is "models" or "blockstates" or "lang") && parts[3].EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeModelPath(string path)
    {
        var (scope, value) = SplitId(path.Trim().ToLowerInvariant());
        if (value.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) value = value[..^5];
        if (value.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        return ValidId(scope, value) ? WithNamespace(scope, value) : "";
    }

    /// <summary>模型里写的贴图引用（minecraft:block/oak_planks）转成贴图表里的键（block/oak_planks）。</summary>
    internal static string NormalizeTexturePath(string path)
    {
        var (scope, value) = SplitId(path.Trim().ToLowerInvariant());
        if (value.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        if (value.StartsWith("textures/", StringComparison.OrdinalIgnoreCase)) value = value[9..];
        if (value.StartsWith("blocks/", StringComparison.OrdinalIgnoreCase)) value = "block/" + value[7..];
        return ValidId(scope, value) ? WithNamespace(scope, value) : "";
    }

    internal static string NormalizeBlockId(string name)
    {
        int cut = name.IndexOfAny(['[', '{']);
        if (cut >= 0) name = name[..cut];
        var (scope, path) = SplitId(name.Trim().ToLowerInvariant());
        return ValidId(scope, path) ? WithNamespace(scope, path) : "";
    }

    internal static (string Namespace, string Path) SplitId(string id)
    {
        int separator = id.IndexOf(':');
        return separator < 0 ? ("minecraft", id) : (id[..separator], id[(separator + 1)..]);
    }

    internal static string WithNamespace(string scope, string path) => scope == "minecraft" ? path : scope + ":" + path;

    private static bool ValidId(string scope, string path) => scope.Length is > 0 and <= 128 && scope is not ("." or "..") && scope.All(IdCharacter) &&
        path.Length is > 0 and <= 1024 && path.Split('/').All(segment =>
            segment.Length > 0 && segment is not ("." or "..") && segment.All(IdCharacter));

    private static bool IdCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.';

}
