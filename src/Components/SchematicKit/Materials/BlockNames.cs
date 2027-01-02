using System.IO;
using System.Text.Json;

namespace SchematicKit;

/// <summary>
///     方块名称本地化：优先读实例 assets 索引里的语言文件，取不到时退回客户端 JAR 自带的 en_us，
///     最后退回方块 ID。预览中的译名随当次打开的资源索引一起释放。
/// </summary>
public static class BlockNames
{
    private const int MaxJsonBytes = 16 * 1024 * 1024;
    private readonly record struct Source(string Path, string Language, long Length, DateTime Modified);
    private static readonly Dictionary<Source, Dictionary<string, string>> Cache = [];

    /// <summary>取方块的显示名称；<paramref name="blockId" /> 可以带命名空间、状态与空白。</summary>
    public static string Get(string blockId, string? jarPath) => Get(blockId, jarPath, null);

    internal static string Get(string blockId, string? jarPath, SchematicAssets? assets)
    {
        var id = SchematicAssets.NormalizeBlockId(blockId);
        if (id.Length == 0) return blockId;
        var (scope, path) = SchematicAssets.SplitId(id);
        var language = SchematicOptions.EffectiveBlockLanguage.ToLowerInvariant().Replace('-', '_');
        if (language.Length is 0 or > 32 || language.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) language = "en_us";

        if (assets != null && (assets.Layered || scope != "minecraft"))
        {
            // Try the complete locale stack before falling back to English, even when a higher
            // priority pack only translated some of the blocks in this namespace.
            string? Lookup(string locale)
            {
                var translations = assets.Translations(scope, locale);
                if (scope != "minecraft")
                    return translations.GetValueOrDefault($"block.{scope}.{path.Replace('/', '.')}");
                foreach (var key in CandidateKeys(id))
                    if (translations.TryGetValue(key, out var value)) return value;
                return null;
            }
            return Lookup(language) ?? (language == "en_us" ? null : Lookup("en_us")) ?? id;
        }
        if (scope != "minecraft") return id;
        var map = GetLanguage(jarPath, language);
        foreach (var key in CandidateKeys(id))
            if (map.TryGetValue(key, out var name)) return name;
        return id;
    }

    private static IEnumerable<string> CandidateKeys(string id)
    {
        yield return "block.minecraft." + id;
        yield return "block." + id;
        yield return "tile." + id + ".name";
        // 墙上的变体等没有独立翻译时，退回基方块名
        if (id.Contains("_wall_", StringComparison.Ordinal))
            yield return "block.minecraft." + id.Replace("_wall_", "_", StringComparison.Ordinal);
        if (id.StartsWith("wall_", StringComparison.Ordinal))
            yield return "block.minecraft." + id[5..];
    }

    private static Dictionary<string, string> GetLanguage(string? jarPath, string language)
    {
        if (string.IsNullOrEmpty(jarPath) || !SchematicAssets.IsLocalPath(jarPath)) return [];
        try
        {
            var file = new FileInfo(jarPath);
            var key = new Source(file.FullName, language, file.Length, file.LastWriteTimeUtc);
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
                var map = language == "en_us" ? LoadFromJar(jarPath, language) : LoadFromAssets(jarPath, language);
                if (map.Count == 0 && language != "en_us") map = LoadFromJar(jarPath, "en_us");
                if (map.Count == 0 && language != "en_us") map = LoadFromJar(jarPath, language);
                if (Cache.Count >= 8) Cache.Clear();
                Cache[key] = map;
                return map;
            }
        }
        catch (Exception ex)
        {
            SchematicOptions.Log(ex, "读取方块名称翻译失败");
            return [];
        }
    }

    #region 从 assets 索引读取（zh_cn 等非内置语言）

    internal static Dictionary<string, string> LoadFromAssets(string? jarPath, string language)
    {
        if (string.IsNullOrEmpty(jarPath)) return [];
        var minecraft = GetMinecraftDirectory(jarPath);
        if (minecraft is null) return [];
        var assets = Path.Combine(minecraft, "assets");
        if (!SchematicAssets.IsLocalPath(assets, directory: true)) return [];

        var entry = "minecraft/lang/" + language + ".json";
        var hash = FindHashInIndex(assets, GetAssetIndexId(jarPath), entry);
        hash ??= FindHashInAnyIndex(assets, entry);
        if (hash is not { Length: 40 } || !hash.All(Uri.IsHexDigit)) return [];

        var objectPath = Path.Combine(assets, "objects", hash[..2], hash);
        return File.Exists(objectPath) ? ReadLanguageFile(objectPath) : [];
    }

    /// <summary>从 <c>版本\版本.jar</c> 反推 <c>.minecraft</c> 目录。</summary>
    private static string? GetMinecraftDirectory(string jarPath)
    {
        try
        {
            var versionDir = Path.GetDirectoryName(Path.GetFullPath(jarPath));
            if (versionDir is null) return null;
            var versionsDir = Path.GetDirectoryName(versionDir);
            if (versionsDir is null || !Path.GetFileName(versionsDir).Equals("versions", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.GetDirectoryName(versionsDir);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>版本 JSON 里记录的资源索引编号。</summary>
    private static string? GetAssetIndexId(string? jarPath)
    {
        if (string.IsNullOrEmpty(jarPath)) return null;
        try
        {
            var versionJson = Path.ChangeExtension(jarPath, ".json");
            if (!File.Exists(versionJson)) return null;
            using var document = ReadJsonFile(versionJson);
            var root = document.RootElement;
            if (root.TryGetProperty("assetIndex", out var assetIndex) &&
                assetIndex.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
                return value;
            if (root.TryGetProperty("assets", out var assets) && assets.GetString() is { Length: > 0 } legacy)
                return legacy;
        }
        catch
        {
            // 版本 JSON 缺失或损坏时退回扫描索引目录
        }

        return null;
    }

    private static string? FindHashInIndex(string assets, string? indexId, string entry)
    {
        if (string.IsNullOrEmpty(indexId) || indexId.Length > 80 ||
            indexId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))) return null;
        var path = Path.Combine(assets, "indexes", indexId + ".json");
        return File.Exists(path) ? FindHashInIndexFile(path, entry) : null;
    }

    private static string? FindHashInAnyIndex(string assets, string entry)
    {
        try
        {
            var directory = Path.Combine(assets, "indexes");
            if (!SchematicAssets.IsLocalPath(directory, directory: true)) return null;
            foreach (var file in Directory.EnumerateFiles(directory, "*.json")
                         .OrderByDescending(path => Path.GetFileNameWithoutExtension(path).Length)
                         .ThenByDescending(path => Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal).Take(16))
            {
                var hash = FindHashInIndexFile(file, entry);
                if (hash is not null) return hash;
            }
        }
        catch
        {
            // 索引目录不可读时忽略
        }

        return null;
    }

    private static string? FindHashInIndexFile(string path, string entry)
    {
        try
        {
            using var document = ReadJsonFile(path);
            if (!document.RootElement.TryGetProperty("objects", out var objects)) return null;
            if (!objects.TryGetProperty(entry, out var item)) return null;
            if (item.TryGetProperty("hash", out var hash) && hash.GetString() is { Length: > 0 } value)
                return value;
        }
        catch
        {
            // 单个索引损坏不影响其它索引
        }

        return null;
    }

    #endregion

    #region 从 JAR 读取（内置 en_us）

    private static Dictionary<string, string> LoadFromJar(string? jarPath, string language)
    {
        if (string.IsNullOrEmpty(jarPath) || !File.Exists(jarPath)) return [];
        try
        {
            using var jar = SchematicAssets.OpenArchive(jarPath);
            var entry = jar.GetEntry("assets/minecraft/lang/" + language + ".json");
            if (entry is null || entry.Length > MaxJsonBytes || SchematicAssets.IsArchiveLink(entry)) return [];
            using var stream = SchematicAssets.ReadEntry(entry, MaxJsonBytes);
            using var document = JsonDocument.Parse(stream);
            return ReadLanguage(document.RootElement);
        }
        catch (Exception ex)
        {
            SchematicOptions.Log(ex, $"读取内置语言文件失败（{language}）");
            return [];
        }
    }

    private static Dictionary<string, string> ReadLanguageFile(string path)
    {
        try
        {
            using var document = ReadJsonFile(path);
            return ReadLanguage(document.RootElement);
        }
        catch (Exception ex)
        {
            SchematicOptions.Log(ex, $"解析语言文件失败（{path}）");
            return [];
        }
    }

    private static JsonDocument ReadJsonFile(string path)
    {
        if (!SchematicAssets.IsLocalPath(path)) throw new IOException("语言资源路径无效。");
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxJsonBytes) throw new InvalidDataException("语言资源超过读取上限。");
        var buffer = new byte[(int)stream.Length];
        stream.ReadExactly(buffer);
        return JsonDocument.Parse(buffer);
    }

    private static Dictionary<string, string> ReadLanguage(JsonElement root)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        MergeLanguage(root, map);
        return map;
    }

    internal static void MergeLanguage(JsonElement root, Dictionary<string, string> map)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.Name.StartsWith("block.", StringComparison.Ordinal) &&
                !property.Name.StartsWith("tile.", StringComparison.Ordinal))
                continue;
            if (property.Value.ValueKind != JsonValueKind.String) continue;
            var value = property.Value.GetString();
            if (!string.IsNullOrWhiteSpace(value)) map.TryAdd(property.Name, value);
        }
    }

    #endregion
}
