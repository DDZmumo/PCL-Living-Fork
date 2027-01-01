// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record ComponentVersion(string Version, bool Stable, string? Detail = null);

public static partial class Downloads
{
    private const string ForgeGroup = "net/minecraftforge/forge/";
    private const string NeoGroup = "net/neoforged/neoforge/";
    private const string EarlyNeoGroup = "net/neoforged/forge/";
    internal const string QuiltMain = "org.quiltmc.loader.impl.launch.knot.KnotClient";
    internal const string QuiltMeta = "https://meta.quiltmc.org/v3/versions/loader/";
    private const string LiteTweaker = "com.mumfrey.liteloader.launch.LiteLoaderTweaker";

    public static bool SupportsComponent(string game, string component)
    {
        if (Release.SupportedSnapshot(game)) return component is "Fabric" or "Quilt";
        if (!InstanceService.SupportedRelease(game) || !Version.TryParse(game, out var version)) return false;
        return component switch
        {
            "Fabric" => version >= new Version(1, 14),
            "Quilt" => version >= new Version(1, 14),
            "NeoForge" => version >= new Version(1, 20, 1),
            "Forge" => version >= new Version(1, 6, 1),
            "OptiFine" => version >= new Version(1, 7, 2),
            "OptiFabric" => version >= new Version(1, 16, 1) && version <= new Version(1, 20, 4),
            "LiteLoader" => LiteCatalogue.Value[game] != null,
            _ => false
        };
    }

    internal static XDocument MavenMetadata(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 4 << 20, MaxCharactersFromEntities = 1024 };
        using var source = new StringReader(xml);
        using var reader = XmlReader.Create(source, settings);
        while (reader.Read()) if (reader.Depth > 16) throw new InvalidDataException("加载器目录嵌套过深。");
        using var input = new StringReader(xml);
        using var data = XmlReader.Create(input, settings);
        return XDocument.Load(data, LoadOptions.None);
    }

    internal static MinecraftForgelikeEntryData ForgeEntry(string game, LoaderComponent loader)
    {
        if (!SupportsComponent(game, loader.Name) || !ValidLoader(loader.Version))
            throw new InvalidDataException("所选加载器版本格式无效。");
        if (loader.Name == "Forge")
        {
            var parts = loader.Version.Split('-', 2);
            if (!Version.TryParse(parts[0], out var number) || number.Build < 0 ||
                game == "1.7.10" && number.Revision < 0)
                throw new InvalidDataException("无效的 Forge 版本。");
            return new MinecraftForgeVersionEntry(parts[0], parts.ElementAtOrDefault(1), game) { Category = "installer" };
        }
        if (loader.Name != "NeoForge" || !Version.TryParse(loader.Version.Split('-')[0], out _))
            throw new InvalidDataException("无效的 NeoForge 版本。");
        var entry = new MinecraftNeoForgeEntry((game == "1.20.1" ? "1.20.1-" : "") + loader.Version);
        if (entry.Inherit != game) throw new InvalidDataException("NeoForge 与游戏版本不匹配。");
        return entry;
    }

    internal static ComponentVersion[] ForgeVersions(string xml, string game, string name)
    {
        var source = MavenMetadata(xml).Root?.Element("versioning")?.Element("versions")
            ?? throw new InvalidDataException("加载器目录格式无效。");
        var result = new List<(ComponentVersion Row, Version Sort)>();
        string prefix = name == "Forge" || game == "1.20.1" ? game + "-" : "";
        foreach (var node in source.Elements("version"))
        {
            var text = node.Value.Trim();
            if (!text.StartsWith(prefix, StringComparison.Ordinal) || text.Contains('+')) continue;
            var version = text[prefix.Length..];
            if (!ValidLoader(version) || !Version.TryParse(version.Split('-')[0], out var number)) continue;
            if (name == "NeoForge" && game != "1.20.1" &&
                (number.Major < 20 || number.Build < 0 || !game.StartsWith(number.Major < 24 ? $"1.{number.Major}" : $"{number.Major}.", StringComparison.Ordinal))) continue;
            if (name == "Forge" && version.EndsWith("-" + game, StringComparison.Ordinal)) version = version[..^(game.Length + 1)];
            bool stable = !version.Contains("beta", StringComparison.OrdinalIgnoreCase) &&
                !version.Contains("alpha", StringComparison.OrdinalIgnoreCase) && !version.Contains("rc", StringComparison.OrdinalIgnoreCase);
            try
            {
                if (ForgeEntry(game, new(name, version)) is MinecraftForgeVersionEntry forge && forge.FileVersion != text[prefix.Length..]) continue;
                result.Add((new(version, stable), number));
            }
            catch (Exception e) when (e is InvalidDataException or FormatException or ArgumentException or OverflowException) { }
        }
        return result.OrderByDescending(r => r.Sort).Select(r => r.Row).DistinctBy(row => row.Version).ToArray();
    }

    internal static ComponentVersion[] QuiltVersions(JToken rows) => rows
        .Select(row => (string?)row["loader"]?["version"]).OfType<string>().Where(ValidLoader).Distinct()
        .OrderByDescending(v => Version.TryParse(v.Split('-')[0], out var parsed) ? parsed : null)
        .ThenBy(v => v.Contains('-'))
        .ThenByDescending(v => v, Comparer<string>.Create(McUtils.CompareVersion))
        .Select(v => new ComponentVersion(v, !v.Contains('-'))).ToArray();

    public static async Task<ComponentVersion[]> ComponentVersions(string game, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SupportsComponent(game, name)) return [];
        switch (name)
        {
            case "Forge":
            case "NeoForge":
                string repo = name == "Forge" ? MavenLibrary.Forge + ForgeGroup :
                    MavenLibrary.NeoForge + (game == "1.20.1" ? EarlyNeoGroup : NeoGroup);
                var xml = await TextAsync(repo + "maven-metadata.xml", 4 << 20, token).ConfigureAwait(false);
                return ForgeVersions(xml, game, name);
            case "Quilt":
                var rows = await Json(QuiltMeta + game, token).ConfigureAwait(false);
                return QuiltVersions(rows);
            case "Fabric":
                return (await FabricVersions(game, token).ConfigureAwait(false))
                    .Select(v => new ComponentVersion(v.Version, v.Stable)).ToArray();
            case "LiteLoader":
                var lite = LiteCatalogue.Value[game]?.Value<string>("version");
                return lite == null ? [] : [new(lite, !lite.Contains("-SNAPSHOT"))];
            default: throw new InvalidDataException("不支持的加载器。");
        }
    }

    // Retired releases. Version and dependency metadata from BMCLAPI's LiteLoader list.
    // These hashes pin the distributed, bundled jars (verified against the published
    // build MD5s), not the thin development snapshots which omit MixinBootstrap.
    private static readonly Lazy<JObject> LiteCatalogue = new(() =>
    {
        using var stream = typeof(Downloads).Assembly.GetManifestResourceStream("PCLLF.LiteLoader.json")!;
        using var reader = new StreamReader(stream);
        return JObject.Parse(reader.ReadToEnd());
    });

    internal static string LiteUrl(string version)
    {
        string path = version.Split('_')[0];
        return MavenLibrary.Lite + path + "/liteloader-" + path + ".jar";
    }

    private static readonly Lazy<Dictionary<string, string>> optiFineFiles = new(() =>
        OptiFineCatalog.FilesByHash.DistinctBy(pair => pair.Value)
            .ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal));

    private static IReadOnlyDictionary<string, string> KnownOptiFine() => optiFineFiles.Value;

    public static bool AllowsOptiFine(string game, string? loader)
    {
        if (!SupportsComponent(game, "OptiFine") || loader == "Quilt") return false;
        if (loader == "Fabric") return SupportsComponent(game, "OptiFabric") || NeedsOptiFabricOrigins(game);
        if (loader != "Forge") return true;
        var version = Version.Parse(game);
        return version < new Version(1, 13) || version > new Version(1, 14, 3);
    }

    public static bool NeedsOptiFabricOrigins(string game) =>
        Version.TryParse(game, out var v) && v >= new Version(1, 14) && v < new Version(1, 16);

    public static async Task<ComponentVersion[]> OptiFineVersions(string game, LoaderComponent? loader, CancellationToken token)
    {
        if (!AllowsOptiFine(game, loader?.Name)) return [];
        var upstream = game is "1.8" or "1.9" ? game + ".0" : game;
        var rows = await Json("https://bmclapi2.bangbang93.com/optifine/" + upstream, token).ConfigureAwait(false);
        return ParseOptiFine(rows, game, loader);
    }

    internal static ComponentVersion[] ParseOptiFine(JToken rows, string game, LoaderComponent? loader)
    {
        var known = KnownOptiFine();
        var forge = loader?.Name is "Forge" or "NeoForge" ? ForgeEntry(game, loader) : null;
        var result = new List<ComponentVersion>();
        foreach (var item in rows.OfType<JObject>())
        {
            if ((string?)item["filename"] is not { } file || !known.ContainsKey(file) ||
                !Regex.IsMatch(file, @"\A(?:preview_)?OptiFine_[0-9.]+_[a-zA-Z0-9_.]+\.jar\z")) continue;
            var entry = new MinecraftOptiFineEntryData { Inherit = item.Value<string>("mcversion") ?? "" };
            if (entry.Inherit != game || !file.Contains("OptiFine_" + item["mcversion"] + "_", StringComparison.Ordinal)) continue;
            string requirement = item.Value<string>("forge") ?? "";
            entry.SetForgeRequirement(requirement);
            if (forge != null && !(forge.IsNeoForge ? entry.MatchesNeoForge(forge) : entry.MatchesForge(forge))) continue;
            result.Add(new(file, !file.StartsWith("preview_", StringComparison.Ordinal), requirement));
        }
        return result.DistinctBy(v => v.Version).Reverse().OrderByDescending(v => v.Stable).ToArray();
    }
}
