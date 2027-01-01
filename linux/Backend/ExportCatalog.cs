// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using ExportRules = PCLCS.ModpackExportPipeline<PCLLF.Desktop.Backend.Instance,
    PCLCS.LocalResourceFileData<PCLCS.ResourceProjectModelData, PCLCS.ResourceVersionModelData>,
    PCLCS.ResourceProjectModelData, PCLCS.ResourceVersionModelData>;

namespace PCLLF.Desktop.Backend;

public enum ExportGroup
{
    GameSettings, Mods, DisabledMods, ModSettings, PackData, ResourcePacks, ShaderPacks, ShaderSettings, License,
    Saves, Screenshots, Schematics, Replays, Servers, Maps, PersonalSettings
}

public sealed record ExportItem(string Key, ExportGroup Group, int Count, long Size)
{
    public bool Personal => Group >= ExportGroup.Saves;
    public bool Default => !Personal && Group != ExportGroup.DisabledMods;
}

// The UI selects keys, never file paths to copy. Freeze the members of each folder pack
// or save at scan time so files added while the wizard is open cannot silently join it.
public sealed partial class ExportCatalog
{
    private sealed record Source(string Relative, long Length, DateTime Modified);
    private readonly Dictionary<string, List<Source>> sources = new(StringComparer.Ordinal);
    private readonly Instance game;
    public IReadOnlyList<ExportItem> Items { get; private set; } = [];
    public int Excluded { get; private set; }
    private ExportCatalog(Instance game) => this.game = game;

    // Same ordered, last-match-wins VB Like rules as PageInstanceExport. Unlike the
    // legacy copy stage this adapter never traverses the whole launcher or copies PCL/.
    private static readonly (ExportGroup Group, string[] Rules)[] Rules =
    [
        (ExportGroup.GameSettings, Patterns("options.txt|configureddefaults/|optionsof.txt|optionsshaders.txt")),
        (ExportGroup.DisabledMods, Patterns("mods/*.jar.disabled|mods/*.jar.old|mods/*.zip.disabled|mods/*.zip.old|mods/*.litemod.disabled")),
        (ExportGroup.Mods, Patterns("mods/*.jar|mods/*.zip|mods/*.litemod|coremods/*.jar|lib/*.jar")),
        (ExportGroup.PersonalSettings, Patterns("config/jei/world/|emi.json|patchouli_data.json|hotbar.nbt")),
        (ExportGroup.ModSettings, Patterns("config/|!config/worldedit/|config/worldedit/worldedit.properties|!config/spark/|config/spark/config.json|defaultconfigs/|journeymap/config/|customfov.txt|liteloader.properties|CustomSkinLoader/CustomSkinLoader.json")),
        (ExportGroup.PackData, Patterns("hotai/|bansoukou/|addons/|multiblocked/|global_packs/|global_resource_packs/|global_data_packs/|optional_data_packs/|moonlight-global-datapacks/|mods-resourcepacks/|resource_assorts/|resource_assorts.json|patchouli_books/|datapacks/|kubejs*/|!kubejs*/probe/|!kubejs*/exported/|!kubejs*/jsconfig.json|!kubejs*/README.txt|openloader/|worldshape/|resources/|scripts/|structures/|fontfiles/|oresources/|packmenu/|craftpresence/|pointblanks/|template*/|!template*/playerdata/|!template*/stats/|tacz/|immersive_paintings/")),
        (ExportGroup.ResourcePacks, Patterns("resourcepacks/|texturepacks/")),
        (ExportGroup.ShaderSettings, Patterns("shaderpacks/*.txt")),
        (ExportGroup.ShaderPacks, Patterns("shaderpacks/")),
        (ExportGroup.License, Patterns("LICEN*")),
        (ExportGroup.Saves, Patterns("saves/")),
        (ExportGroup.Screenshots, Patterns("screenshots/*.png|screenshots/*.jpg|screenshots/*.jpeg|screenshots/*.webp")),
        (ExportGroup.Schematics, Patterns("schematics/")),
        (ExportGroup.Replays, Patterns("replay_recordings/|replay_videos/")),
        (ExportGroup.Servers, Patterns("servers.dat")),
        (ExportGroup.Maps, Patterns("journeymap/data/|xaero/|XaeroWaypoints/|XaeroWorldMap/"))
    ];

    private static string[] Patterns(string rules) => ExportRules.StandardizeLines(rules.Split('|'), true).ToArray();

    // Prefilter roots before walking. In a shared .minecraft this skips all other
    // instances, libraries, assets, backups, unrelated directories and private files.
    private static readonly Dictionary<string, (ExportGroup Group, string[] Rules)[]> ByRoot =
        Rules.SelectMany(group => group.Rules.Select(rule => (group.Group, Rule: rule,
                Root: rule.Contains('\\') ? rule.TrimStart('!').Split('\\')[0] : "")))
            .GroupBy(row => row.Root, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(bucket => bucket.Key, bucket => bucket.GroupBy(row => row.Group)
                .Select(g => (g.Key, g.Select(row => row.Rule).ToArray())).ToArray(), StringComparer.OrdinalIgnoreCase);

    private static ExportGroup? Match(string relative)
    {
        var path = relative.Replace('/', '\\');
        int slash = path.IndexOf('\\');
        var key = slash < 0 ? "" : path[..slash];
        if (!ByRoot.TryGetValue(key, out var candidates))
            candidates = ByRoot.FirstOrDefault(pair => pair.Key.Contains('*') && ExportRules.Like(key, pair.Key)).Value;
        if (candidates == null) return null;
        foreach (var (group, rules) in candidates)
        {
            bool keep = false;
            foreach (var rule in rules)
                if (ExportRules.Like(path, rule.TrimStart('!'))) keep = !rule.StartsWith('!');
            if (keep) return group;
        }
        return null;
    }

    private static readonly Regex Credentials = new(
        @"account|credential|password|passwd|access[-_. ]?key|token|private[-_. ]?key|secret|api[-_. ]?key|session|cookie|oauth|authlib|authme|keychain|keyring|keystore|webhook|user(name)?cache|launcher[-_. ]?profiles|服务器密码|密钥",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PrivateField = new(
        """(?:loginmsjson|loginlegacyname|password|secret|cookie|token|sessionid|access[-_. ]?key|api[-_. ]?key|webhook|lastServer|密钥)["']?\s*[:=：]\s*["']?[^"'\s,}\]]|Bearer\s+\S+|PRIVATE KEY-----|discord(?:app)?\.com/api/webhooks/""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool Exclude(string leaf)
    {
        if (leaf.StartsWith('.') || leaf.EndsWith('.') || leaf.EndsWith(' ') || leaf.Any(char.IsControl) ||
            leaf.IndexOfAny(['\\', ':', '<', '>', '?', '*', '|', '"']) >= 0 || Credentials.IsMatch(leaf)) return true;
        var name = leaf.ToLowerInvariant();
        if (name is "pcl" or "cache" or "caches" or "backups" or "logs" or "crash-reports" or "essential"
            or "microsoft" or "auth" or "auth.json" or "login.json" or "id_rsa" or "id_ed25519" or "multimc.cfg"
            or "prismlauncher.cfg" or "setup.ini" or "hmclversion.cfg" or "log4j2.xml" or "command_history.txt"
            or "quark programmer art.zip" or "pcl2 skin.zip" || name.StartsWith("+ euphoriapatches_")) return true;
        return Path.GetExtension(name) is ".log" or ".dat_old" or ".bakacoreinfo" or ".lock" or ".tmp" or ".bak"
            or ".pem" or ".key" or ".pfx" or ".p12" or ".jks" or ".env" or ".sqlite" or ".db" or ".exe" or ".dll";
    }

    private static bool CheckText(string path) => Path.GetExtension(path).ToLowerInvariant() is
        "" or ".txt" or ".json" or ".json5" or ".jsonc" or ".toml" or ".yaml" or ".yml" or ".ini" or ".conf" or ".cfg"
        or ".properties" or ".config" or ".xml" or ".js" or ".zs" or ".csv" or ".lua" or ".mcmeta" or ".mcfunction"
        or ".md" or ".rst" or ".html" or ".py" or ".sh" or ".ps1" or ".bat" or ".cmd";

    // Never rewrite third-party configs. Omit the complete file on a credential match
    // or an unreadable/oversize text file. Inspect the actual bytes again before writing.
    private static bool SafeText(byte[] bytes, CancellationToken ct)
    {
        var sanitizer = new LogExportBackend.LineSanitizer();
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true));
            while (reader.ReadLine() is { } line)
            {
                ct.ThrowIfCancellationRequested();
                if (line.Contains('\0') || line.Length > 1 << 20 || PrivateField.IsMatch(line) ||
                    sanitizer.Clean(line) != line) return false;
            }
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    private const int MaxTextBytes = 8 << 20;
    private static FileStream OpenSource(string path) => LauncherWorkspace.OpenRegularFile(path);

    public static ExportCatalog Scan(Instance game, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!game.HasDataDirectory || !Modpacks.SupportsGame(game.Version) ||
            game.OptiFine != null && !game.HasLoader || game.LiteLoader != null ||
            game.HasLoader && (Modpacks.Key(game.LoaderName) == null || !Downloads.SupportsComponent(game.Version, game.LoaderName)) ||
            game.LoaderVersion is { } loader && !Regex.IsMatch(loader, @"\A[0-9][0-9A-Za-z.+_-]{0,63}\z"))
            throw new IOException("此实例的加载器无法写入标准 Modrinth 整合包清单。");
        var result = new ExportCatalog(game);
        var groups = new Dictionary<string, ExportGroup>(StringComparer.Ordinal);
        var root = result.SourceRoot();
        Walk(root, "", 0);
        result.Items = result.sources.Select(pair => new ExportItem(pair.Key, groups[pair.Key], pair.Value.Count,
                pair.Value.Sum(f => f.Length))).OrderBy(item => item.Group)
            .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        return result;

        void Walk(string folder, string parent, int depth)
        {
            if (depth > 96) throw new IOException("游戏文件夹层级过深。");
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo && depth == 0 && !ByRoot.ContainsKey(entry.Name) &&
                    !ByRoot.Keys.Any(rule => rule.Contains('*') && ExportRules.Like(entry.Name, rule))) continue;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || Exclude(entry.Name))
                {
                    result.Excluded++;
                    continue;
                }
                var relative = parent + entry.Name;
                if (entry is DirectoryInfo)
                {
                    Walk(Child(root, relative), relative + "/", depth + 1);
                    continue;
                }
                if (entry is not FileInfo file || Match(relative) is not { } group) continue;
                if (group == ExportGroup.ShaderSettings && depth > 1) group = ExportGroup.ShaderPacks;
                var path = Child(root, relative);
                var text = CheckText(relative);
                if (depth == 0 && (relative.Equals(game.Id + ".jar", StringComparison.OrdinalIgnoreCase) ||
                                   relative.Equals(game.Id + ".json", StringComparison.OrdinalIgnoreCase)) ||
                    group is ExportGroup.ModSettings or ExportGroup.GameSettings or ExportGroup.License && !text ||
                    text && (file.Length > MaxTextBytes || !SafeText(ReadBounded(path, MaxTextBytes), ct)))
                {
                    result.Excluded++;
                    continue;
                }
                var key = relative;
                if (group is ExportGroup.ResourcePacks or ExportGroup.ShaderPacks or ExportGroup.Saves)
                {
                    int separator = relative.IndexOf('/', relative.IndexOf('/') + 1);
                    if (separator > 0) key = relative[..separator];
                }
                if (!result.sources.TryGetValue(key, out var members))
                {
                    result.sources.Add(key, members = []);
                    groups.Add(key, group);
                }
                members.Add(new(relative, file.Length, file.LastWriteTimeUtc));
            }
        }
    }

    internal static IEnumerable<string> StandardizeRules(IEnumerable<string> rules) =>
        ExportRules.StandardizeLines(rules, true);
    internal static bool LikeRule(string relative, string pattern) =>
        ExportRules.Like(relative, pattern);

    private string SourceRoot()
    {
        if (!Path.IsPathFullyQualified(game.Root) || new DirectoryInfo(game.Root).LinkTarget != null)
            throw new IOException("请使用真实的游戏目录。");
        return game.Isolated ? Child(game.Root, "versions/" + Leaf(game.Id)) : game.Root;
    }

    public static byte[] ReadBounded(string path, int limit)
    {
        using var stream = OpenSource(path);
        if (stream.Length > limit) throw new InvalidDataException("文件过大。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public byte[]? ReadIcon(ExportItem item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!sources.TryGetValue(item.Key, out var files)) return null;
        const int max = 2 << 20;
        var root = SourceRoot();
        var path = Child(root, item.Key);
        if (files[0].Relative != item.Key)
        {
            var icon = item.Key + (item.Group == ExportGroup.Saves ? "/icon.png" : "/pack.png");
            return files.Any(f => f.Relative == icon) ? ReadBounded(Child(root, icon), max) : null;
        }
        using var stream = OpenSource(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        byte[]? Read(string key, int limit)
        {
            ct.ThrowIfCancellationRequested();
            if (zip.GetEntry(key) is not { Length: > 0 } entry || entry.Length > limit) return null;
            var bytes = new byte[(int)entry.Length];
            using var input = entry.Open();
            input.ReadExactly(bytes);
            return bytes;
        }
        if (item.Group is ExportGroup.Mods or ExportGroup.DisabledMods &&
            PackUpdateModInspection.Read(path, game.Version, new(), ct).IconPath is { } iconPath &&
            Read(iconPath, max) is { } found) return found;
        return Read("pack.png", max) ?? Read("icon.png", max);
    }
}
