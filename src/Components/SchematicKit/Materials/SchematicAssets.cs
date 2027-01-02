using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace SchematicKit;

/// <summary>
///     已启用的资源包、KubeJS、模组和原版 JAR 的只读索引。模型和贴图按路径覆盖，语言按键合并。
/// </summary>
public sealed class SchematicAssets : IDisposable
{
    private const int MaxIndexedResources = 200_000;
    private const int MaxPackFileBytes = 8 * 1024 * 1024;
    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxLanguageBytes = 4 * 1024 * 1024;
    private const int MaxArchiveBytes = 512 * 1024 * 1024;
    private readonly List<ZipArchive> _archives = [];
    private readonly Dictionary<string, JsonDocument?> _json = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _packFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ZipArchiveEntry?> _packEntries = new(StringComparer.OrdinalIgnoreCase);
    // Entries follow lookup order. A null slot means a loose KubeJS file, opened on demand.
    private readonly Dictionary<string, List<ZipArchiveEntry?>> _languages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> _translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _namespaces = new(StringComparer.OrdinalIgnoreCase) { "minecraft" };
    private readonly string? _jarPath;
    private ZipArchive? _vanilla;
    private int _indexed;
    private long _languageBudget = 32 * 1024 * 1024;
    private long _modelBudget = 64 * 1024 * 1024;
    private long _looseFileBudget = 64 * 1024 * 1024;
    internal bool Layered { get; }

    internal bool HasNamespace(string scope) => _namespaces.Contains(scope);

    public SchematicAssets(string? jarPath) : this(jarPath, null, default) { }

    internal SchematicAssets(string? jarPath, string? modsDirectory, CancellationToken token)
        : this(jarPath, modsDirectory, token, null, layered: false) { }

    internal SchematicAssets(string? jarPath, string? modsDirectory, CancellationToken token, IReadOnlyList<string>? resourcePacks)
        : this(jarPath, modsDirectory, token, resourcePacks, layered: true) { }

    private SchematicAssets(string? jarPath, string? modsDirectory, CancellationToken token,
        IReadOnlyList<string>? resourcePacks, bool layered)
    {
        Layered = layered;
        try {
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(jarPath) && (!layered || Path.IsPathFullyQualified(jarPath)) &&
                IsLocalPath(jarPath)) _jarPath = jarPath;
            // Index highest priority first. Only the explicit ZIP list is eligible, never its siblings.
            if (resourcePacks != null) {
                var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                for (int i = resourcePacks.Count - 1; i >= Math.Max(0, resourcePacks.Count - 128); i--) {
                    token.ThrowIfCancellationRequested();
                    string path = resourcePacks[i];
                    if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
                        !Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) continue;
                    IndexArchive(path, token);
                }
            }
            bool withMods = !string.IsNullOrEmpty(modsDirectory) && (!layered || Path.IsPathFullyQualified(modsDirectory));
            if (withMods) IndexKubeJs(modsDirectory!, token);
            // The original WPF entry point resolves collisions between JARs in client-first order.
            if (!layered && _jarPath != null) IndexArchive(_jarPath, token, vanilla: true);
            if (withMods && IsLocalPath(modsDirectory!, directory: true)) IndexMods(modsDirectory!, token);
            if (layered && _jarPath != null) IndexArchive(_jarPath, token, vanilla: true);
        } catch {
            Dispose();
            throw;
        }
    }

    private void IndexMods(string modsDirectory, CancellationToken token)
    {
        try {
            var mods = Directory.EnumerateFiles(modsDirectory, "*", new EnumerationOptions {
                IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Where(path => Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(2048);
            foreach (var mod in mods) {
                token.ThrowIfCancellationRequested();
                if (_indexed >= MaxIndexedResources) break;
                IndexArchive(mod, token);
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            SchematicOptions.Log(error, "读取实例的模组资源列表失败");
        }
    }

    internal static bool IsLocalPath(string path, bool directory = false)
    {
        try {
            if (path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Contains("..")) return false;
            string fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) || fullPath.StartsWith("//", StringComparison.Ordinal))
                return false;
            // Reject a linked parent before asking the OS for attributes of any child beneath it.
            string current = Path.GetPathRoot(fullPath)!;
            foreach (var component in fullPath[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)) {
                current = Path.Combine(current, component);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return ((File.GetAttributes(current) & FileAttributes.Directory) != 0) == directory;
        } catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) {
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var document in _json.Values) document?.Dispose();
        foreach (var archive in _archives) archive.Dispose();
    }

    /// <summary>按键名（如 <c>block/oak_planks</c>、<c>entity/chest/normal</c>）取贴图条目。</summary>
    public bool TryGetTextureEntry(string key, out ZipArchiveEntry entry)
    {
        var (scope, path) = SplitId(key);
        if (TryGetEntry($"assets/{scope}/textures/{path}.png", out entry)) return true;
        return path.StartsWith("block/", StringComparison.Ordinal) &&
            TryGetEntry($"assets/{scope}/textures/blocks/{path[6..]}.png", out entry);
    }

    public JsonElement? GetBlockState(string id) => GetJsonForId("blockstates", NormalizeBlockId(id));

    /// <summary>读取模型 JSON，<paramref name="path" /> 形如 <c>block/oak_stairs</c> 或 <c>minecraft:block/oak_stairs</c>。</summary>
    public JsonElement? GetModel(string path) => GetJsonForId("models", NormalizeModelPath(path));

    // The cache belongs to this preview and this locale. Reopening the same path always uses the
    // newly opened archive, even when the replacement preserved both size and modification time.
    internal IReadOnlyDictionary<string, string> Translations(string scope, string locale)
    {
        string path = $"assets/{scope}/lang/{locale}.json";
        if (_translations.TryGetValue(path, out var cached)) return cached;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        bool useIndex = scope == "minecraft" && locale != "en_us" && _jarPath != null;
        void IncludeIndex()
        {
            if (!useIndex) return;
            useIndex = false;
            foreach (var (key, value) in BlockNames.LoadFromAssets(_jarPath, locale)) map.TryAdd(key, value);
        }
        if (_languages.TryGetValue(path, out var sources)) {
            foreach (var source in sources) {
                var entry = source;
                if (entry == null && !TryGetPackEntry(path, out entry)) continue;
                if (entry.Archive == _vanilla) IncludeIndex();
                if (entry.Length > _languageBudget) continue;
                _languageBudget -= entry.Length;
                try {
                    using var stream = ReadEntry(entry, MaxLanguageBytes);
                    using var document = JsonDocument.Parse(stream);
                    BlockNames.MergeLanguage(document.RootElement, map);
                } catch (Exception error) when (error is IOException or InvalidDataException or JsonException) {
                    SchematicOptions.Log(error, $"读取方块语言失败（{path}）");
                }
            }
        }
        IncludeIndex();
        _translations[path] = map;
        return map;
    }

    private void AddLanguage(string path, ZipArchiveEntry? source)
    {
        if (!_languages.TryGetValue(path, out var layers)) _languages[path] = layers = [];
        layers.Add(source);
    }

    // An indexed KubeJS file has already been checked for higher-priority ZIP overrides.
    private bool TryGetEntry(string entryPath, out ZipArchiveEntry entry) =>
        TryGetPackEntry(entryPath, out entry) || _entries.TryGetValue(entryPath, out entry!);

    private JsonElement? GetJsonForId(string kind, string id)
    {
        if (id.Length == 0) return null;
        var (scope, path) = SplitId(id);
        string entryPath = $"assets/{scope}/{kind}/{path}.json";
        if (_json.TryGetValue(entryPath, out var cached)) return cached?.RootElement;
        if (!TryGetEntry(entryPath, out var entry)) return null;
        if (Layered && entry.Length > _modelBudget) return null;
        _modelBudget -= entry.Length;
        JsonDocument? document = null;
        try
        {
            using var stream = ReadEntry(entry, MaxJsonBytes);
            document = JsonDocument.Parse(stream);
        }
        catch (Exception ex)
        {
            SchematicOptions.Log(ex, $"解析资源失败（{entryPath}）");
        }

        _json[entryPath] = document;
        return document?.RootElement;
    }

    // kubejs/assets sits next to the instance's mods folder. Only the paths are indexed here.
    private void IndexKubeJs(string modsDirectory, CancellationToken token)
    {
        string? gameFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(modsDirectory));
        if (string.IsNullOrEmpty(gameFolder)) return;
        string root = Path.Combine(gameFolder, "kubejs", "assets");
        if (!IsLocalPath(root, directory: true)) return;
        try {
            foreach (string file in Directory.EnumerateFiles(root, "*", new EnumerationOptions {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden
            })) {
                token.ThrowIfCancellationRequested();
                if (_indexed >= MaxIndexedResources) break;
                string entryPath = "assets/" + Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!Supported(entryPath)) continue;
                bool language = IsLanguage(entryPath);
                if ((!language && _entries.ContainsKey(entryPath)) || !_packFiles.TryAdd(entryPath, file)) continue;
                if (language) AddLanguage(entryPath, null);
                _indexed++;
                _namespaces.Add(entryPath.Split('/', 3)[1]);
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            SchematicOptions.Log(error, "读取 KubeJS 资源列表失败");
        }
    }

    // Reads a KubeJS file the first time it is asked for, as a one-entry archive so it is used like a JAR entry.
    private bool TryGetPackEntry(string entryPath, out ZipArchiveEntry entry)
    {
        entry = null!;
        if (_packEntries.TryGetValue(entryPath, out var known)) { entry = known!; return known is not null; }
        if (!_packFiles.TryGetValue(entryPath, out var file)) return false;
        ZipArchiveEntry? made = null;
        try {
            int limit = Layered ? (int)Math.Min(Limit(entryPath), _looseFileBudget) : Limit(entryPath);
            if (IsLocalPath(file) && new FileInfo(file).Length <= limit) {
                var buffer = new MemoryStream();
                using (var writer = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
                    using var target = writer.CreateEntry(entryPath, CompressionLevel.NoCompression).Open();
                    using var source = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    CopyBounded(source, target, limit);
                }
                buffer.Position = 0;
                var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
                _archives.Add(archive);
                made = archive.Entries[0];
                _looseFileBudget -= made.Length;
            }
        } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) {
            SchematicOptions.Log(error, $"读取 KubeJS 资源失败（{entryPath}）");
        }
        _packEntries[entryPath] = made;
        entry = made!;
        return made is not null;
    }

    // assets/<namespace>/<textures|models|blockstates|lang>/<path> with a valid id, the same kinds a JAR is indexed for.
    private static bool Supported(string entryPath)
    {
        if (entryPath.Length > 1200) return false;
        var parts = entryPath.Split('/', 4);
        if (parts.Length != 4 || parts[0] != "assets" || !ValidId(parts[1], parts[3])) return false;
        return parts[2] == "textures" ? parts[3].EndsWith(".png", StringComparison.OrdinalIgnoreCase) :
            (parts[2] is "models" or "blockstates" or "lang") && parts[3].EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLanguage(string path) =>
        path.AsSpan(path.IndexOf('/', "assets/".Length) + 1).StartsWith("lang/", StringComparison.Ordinal);

    private int Limit(string path)
    {
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return Layered ? 2 * 1024 * 1024 : MaxPackFileBytes;
        return IsLanguage(path) ? MaxLanguageBytes : MaxJsonBytes;
    }

    private static void CopyBounded(Stream source, Stream target, int limit)
    {
        byte[] buffer = new byte[8192];
        int count;
        while ((count = source.Read(buffer, 0, buffer.Length)) != 0) {
            if (count > limit) throw new InvalidDataException("客户端资源超过读取上限。");
            target.Write(buffer, 0, count);
            limit -= count;
        }
    }

    internal static MemoryStream ReadEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length > limit) throw new InvalidDataException("客户端资源超过读取上限。");
        using var source = entry.Open();
        var result = new MemoryStream();
        try {
            CopyBounded(source, result, (int)entry.Length);
            result.Position = 0;
            return result;
        } catch { result.Dispose(); throw; }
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

    private void IndexArchive(string path, CancellationToken token, bool vanilla = false)
    {
        if (_indexed >= MaxIndexedResources || !IsLocalPath(path)) return;
        ZipArchive? archive = null;
        bool keep = false;
        try {
            archive = OpenArchive(path);
            if (vanilla) _vanilla = archive;
            foreach (var entry in archive.Entries) {
                token.ThrowIfCancellationRequested();
                if (_indexed >= MaxIndexedResources) break;
                string name = entry.FullName;
                if (!name.StartsWith("assets/", StringComparison.Ordinal) || !Supported(name) ||
                    entry.Length > Limit(name) || IsArchiveLink(entry)) continue;
                if (IsLanguage(name)) AddLanguage(name, entry);
                else if (!_entries.TryAdd(name, entry)) continue;
                _indexed++;
                _namespaces.Add(name.Split('/', 3)[1]);
                if (!keep) {
                    _archives.Add(archive);
                    keep = true;
                }
            }
        } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) {
            SchematicOptions.Log(error, "读取方块资源归档失败");
        } finally {
            if (!keep) archive?.Dispose();
        }
    }

    internal static bool IsArchiveLink(ZipArchiveEntry entry) =>
        ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
        (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0;

    internal static ZipArchive OpenArchive(string path)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try {
            if (stream.Length > MaxArchiveBytes) throw new InvalidDataException("客户端资源归档超过读取上限。");
            return new ZipArchive(stream, ZipArchiveMode.Read);
        } catch { stream.Dispose(); throw; }
    }
}
