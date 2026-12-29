// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string ForgeBase = "https://maven.minecraftforge.net/net/minecraftforge/forge/";
    private const string NeoBase = "https://maven.neoforged.net/releases/net/neoforged/neoforge/";
    private const string Promotions = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    private sealed record LoaderEntry(string version, bool recommended);
    private static bool VersionTag(string? text) => text is { Length: > 0 and < 96 } &&
        Regex.IsMatch(text, @"\A[0-9]+(?:\.[0-9]+){1,3}(?:-(?:alpha|beta|rc)(?:[.-]?[0-9]+)?)?\z");

    private static async Task<object> LoaderVersions(JObject input, CancellationToken token) {
        string game = Name(input.Value<string>("id") ?? "");
        if (input.Value<string>("loader") == "optifabric") return await OptiFabricVersions(input,game,token);
        if (input.Value<string>("loader") == "optifine") return await OptiFineVersions(game,input,token);
        if (input.Value<string>("loader") == "fabric-api") return await FabricApiList(game,token);
        var versions = await LoaderEntries(game, input.Value<string>("loader") ?? "", token);
        return new { versions };
    }

    private static async Task<List<LoaderEntry>> LoaderEntries(string game, string loader, CancellationToken token) {
        if (loader == "liteloader") return LitePin(game) is string pin ? [new(pin,!pin.EndsWith("-SNAPSHOT"))] : [];
        if (loader == "fabric") {
            var result = InstallJson(await InstallText(FabricMeta + Uri.EscapeDataString(game), token));
            return result.Select(x => x["loader"]).OfType<JObject>()
                .Where(x => VersionTag(x.Value<string>("version")))
                .Select(x => new LoaderEntry(x.Value<string>("version")!, x.Value<bool>("stable")))
                .Distinct().OrderByDescending(x => x.recommended).Take(100).ToList();
        }
        if (loader is not ("forge" or "neoforge")) throw new IOException("未知的加载器。");
        bool neo = loader == "neoforge";
        if (!VersionTag(game) || !Version.TryParse(game, out var vanilla) ||
            vanilla < (neo ? new Version(1, 20, 2) : new Version(1, 19))) return [];
        using var xml = XmlReader.Create(new StringReader(await InstallText(
            (neo ? NeoBase : ForgeBase) + "maven-metadata.xml", token)), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4194304
            });
        XElement list = XElement.Load(xml).Element("versioning")?.Element("versions")
            ?? throw new InvalidDataException("无法读取官方 Maven 版本列表。");
        string? promoted = null;
        if (!neo) {
            try {
                var promos = InstallJson(await InstallText(Promotions, token))["promos"];
                promoted = promos?.Value<string>(game + "-recommended") ?? promos?.Value<string>(game + "-latest");
            } catch (Exception e) when (e is IOException or HttpRequestException or Newtonsoft.Json.JsonException) {
                // The Maven index is authoritative. Recommendations are optional.
            }
        }
        List<LoaderEntry> entries = [];
        foreach (string name in list.Elements("version").Select(x => x.Value).Distinct()) {
            token.ThrowIfCancellationRequested();
            if (neo) {
                if (!VersionTag(name) || !Version.TryParse(name.Split('-')[0], out _)) continue;
                var entry = new MinecraftNeoForgeEntry(name);
                if (entry.Inherit == game) entries.Add(new(name, !entry.IsBeta));
            } else if (name.StartsWith(game + "-", StringComparison.Ordinal)) {
                var tag = name[(game.Length + 1)..];
                if (VersionTag(tag) && Version.TryParse(tag, out _)) entries.Add(new(tag, tag == promoted));
            }
        }
        return entries.OrderByDescending(x => x.recommended).ThenByDescending(x => Version.Parse(x.version.Split('-')[0])).ToList();
    }

    private static string InstallerUrl(string game, ModLoaders loader, string version) {
        if (!VersionTag(game) || !VersionTag(version) || !Version.TryParse(version.Split('-')[0], out _))
            throw new IOException("无效的加载器版本。");
        if (loader == ModLoaders.NeoForge) {
            var neo = new MinecraftNeoForgeEntry(version);
            if (neo.Inherit != game) throw new IOException("NeoForge 与游戏版本不匹配。");
            return neo.UrlBase + "-installer.jar";
        }
        if (loader != ModLoaders.Forge || !Version.TryParse(version, out _)) throw new IOException("Forge 版本不受支持。");
        var forge = new MinecraftForgeVersionEntry(version, null, game);
        string artifact = $"{game}-{forge.FileVersion}";
        return $"{ForgeBase}{artifact}/forge-{artifact}-installer.jar";
    }
}
