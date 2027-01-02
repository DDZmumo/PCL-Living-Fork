// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

// The desktop key is prefixed so that a numeric Modrinth ID can coexist with
// an identically numbered CurseForge project, including in pre-existing profiles.
public static class CatalogIdentity
{
    internal const string Prefix = "cf:";
    public static bool IsCurseForge(string key) => key?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public static ResourceFavoriteIdentity Parse(string key)
    {
        bool cf = IsCurseForge(key);
        string id = cf ? key[Prefix.Length..] : key;
        if (!ResourceFavoriteIdentity.TryCreate(cf ? ResourcePlatforms.CurseForge : ResourcePlatforms.Modrinth, id, out var value)
            || id != value.ProjectId) throw new InvalidDataException("无效的资源平台或项目编号。");
        return value;
    }

    internal static string Key(ResourcePlatforms platform, string id) => platform == ResourcePlatforms.CurseForge ? Prefix + id : id;
    public static string Source(Favorite item) => IsCurseForge(item.Id) || item.Type == "map" ? "CurseForge" : "Modrinth";
    public static string Website(Favorite item)
    {
        var identity = Parse(item.Id);
        if (identity.Platform == ResourcePlatforms.CurseForge)
            return "https://www.curseforge.com/projects/" + identity.ProjectId;
        return "https://modrinth.com/" + Uri.EscapeDataString(item.Type) + "/" + Uri.EscapeDataString(identity.ProjectId);
    }
}

internal sealed class CurseForgeCatalog(Func<string, CancellationToken, JToken>? get = null)
{
    internal const string Api = "https://api.curseforge.com/v1/mods/";
    private readonly Func<string, CancellationToken, JToken> read = get ??
        ((url, token) => CurseForgePackFiles.Official(url, HttpMethod.Get, null, token));
    private static (string Kind, ResourceTypes Type) Kind(int category) => category switch
    {
        6 => ("mod", ResourceTypes.Mod), 4471 => ("modpack", ResourceTypes.ModPack),
        12 => ("resourcepack", ResourceTypes.ResourcePack), 6552 => ("shader", ResourceTypes.Shader),
        6945 => ("datapack", ResourceTypes.DataPack), 17 => ("map", ResourceTypes.Map),
        _ => throw new InvalidDataException("不支持这个 CurseForge 资源类型。")
    };

    internal static Favorite Card(JObject row, string? kind = null, string? id = null)
    {
        var (type, _) = Kind((int?)row["classId"] ?? -1);
        if (kind != null && kind != type || (int?)row["gameId"] != 432 || (bool?)row["isAvailable"] == false ||
            row["id"]?.Type != JTokenType.Integer || !CurseForgePackFiles.Id((string?)row["id"]) ||
            id != null && id != (string?)row["id"] || row.Value<string>("name") is not { Length: > 0 and <= 500 } title)
            throw new InvalidDataException("无法核实 CurseForge 项目身份。");
        var indices = row["latestFilesIndexes"]?.OfType<JObject>().Take(512) ?? [];
        string[] versions = indices.Select(i => (string?)i["gameVersion"]).OfType<string>()
            .Where(id => Version.TryParse(id, out _)).Distinct().OrderBy(Version.Parse).ToArray();
        string[] loaders = indices.Select(i => (int?)i["modLoader"] switch
        {
            1 => "Forge", 3 => "LiteLoader", 4 => "Fabric", 5 => "Quilt", 6 => "NeoForge", _ => ""
        }).Where(name => name.Length > 0).Distinct().ToArray();
        return new(CatalogIdentity.Prefix + (string)row["id"]!, type, title, (string?)row["summary"] ?? "")
        {
            Downloads = (long?)row["downloadCount"] ?? 0, Updated = (DateTimeOffset?)row["dateModified"],
            IconUrl = (string?)row["logo"]?["thumbnailUrl"] ?? (string?)row["logo"]?["url"],
            GameVersions = versions.Length switch { 0 => "", 1 => versions[0], _ => versions[0] + " – " + versions[^1] },
            Tags = row["categories"]?.OfType<JObject>().Select(c => (string?)c["name"]).OfType<string>().Distinct().Take(6).ToArray(),
            Loaders = string.Join(" / ", loaders)
        };
    }

    internal Favorite Project(string id, CancellationToken token, string? expected = null, bool download = true)
    {
        token.ThrowIfCancellationRequested();
        if (!CurseForgePackFiles.Id(id) || read(Api + id, token)["data"] is not JObject row)
            throw new InvalidDataException("未找到 CurseForge 项目。");
        var result = Card(row, expected, id);
        if (download && (bool?)row["allowModDistribution"] == false)
            throw new IOException("作者未开放第三方下载。请前往 CurseForge 项目页面。");
        return result;
    }

    internal static IEnumerable<Favorite> SharedProjects(string[] ids, CancellationToken token)
    {
        if (ids.Length is < 1 or > 50 || ids.Any(id => !CurseForgePackFiles.Id(id)))
            throw new InvalidDataException("收藏项目编号无效。");
        var post = new JObject { ["modIds"] = new JArray(ids.Select(id => long.Parse(id,
            System.Globalization.CultureInfo.InvariantCulture))) };
        var reply = CurseForgePackFiles.Official(Api.TrimEnd('/'), HttpMethod.Post, post.ToString(), token);
        if (reply["data"] is not JArray rows || rows.Count > ids.Length)
            throw new InvalidDataException("收藏项目列表无效。");
        foreach (var row in rows.OfType<JObject>())
        {
            token.ThrowIfCancellationRequested();
            if (!ids.Contains((string?)row["id"]) || (bool?)row["isAvailable"] == false) continue;
            Favorite item;
            try { item = Card(row); }
            catch (InvalidDataException) { continue; }
            yield return item;
        }
    }

    internal Results Search(string kind, string query, string version, string loader, int offset, int size,
        int order, CancellationToken token)
    {
        if (offset is < 0 or > 10000 || size is < 1 or > 100 || query.Length > 256 || query.Any(char.IsControl) ||
            version.Length > 64 || version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+')))
            throw new IOException("搜索条件无效。");
        var request = new ResourceSearchRequestData<ResourceProjectModel, ResourceSearchResultData<ResourceProjectModel>>(
            Enum.Parse<ResourceTypes>(kind, ignoreCase: true), new(), size)
        {
            GameVersion = Uri.EscapeDataString(version), Sources = ResourcePlatforms.CurseForge,
            ModLoaders = loader switch { "Forge" => ModLoaders.Forge, "Fabric" => ModLoaders.Fabric,
                "NeoForge" => ModLoaders.NeoForge, _ => ModLoaders.None }
        };
        var cards = new List<Favorite>();
        int total = 10000, remaining = size;
        while (remaining > 0 && offset < total)
        {
            token.ThrowIfCancellationRequested();
            int take = Math.Min(50, Math.Min(remaining, total - offset));
            request.Storage.CurseForgeOffset = offset;
            var url = request.GetCurseForgeAddress(query.Trim(), false, take);
            if (loader == "Quilt") url += "&modLoaderType=5";
            if (order is >= 1 and <= 4) url = url.Replace("&sortField=2&", "&sortField=" +
                (order switch { 1 => 6, 2 => 12, 3 => 11, _ => 3 }) + "&", StringComparison.Ordinal);
            var reply = read(url, token);
            if (reply["data"] is not JArray rows || rows.Count > take || reply["pagination"] is not JObject pagination ||
                (int?)pagination["index"] != offset || (int?)pagination["totalCount"] is not >= 0 ||
                (int?)pagination["resultCount"] != rows.Count)
                throw new IOException("CurseForge 搜索结果不完整。");
            total = Math.Min(10000, (int)pagination["totalCount"]!);
            foreach (var row in rows)
                cards.Add(Card(row as JObject ?? throw new InvalidDataException("项目格式无效。"), kind));
            if (rows.Count == 0) break;
            offset += rows.Count;
            remaining -= rows.Count;
        }
        return new(cards.ToArray(), total);
    }

    internal static CatalogFile ParseFile(JObject row, string project, string kind)
    {
        if ((string?)row["modId"] != project || !CurseForgePackFiles.Id(project) ||
            kind == "mod" && row["dependencies"] is not JArray ||
            row["dependencies"] is JArray dep && (dep.Count > 1024 ||
                dep.Any(edge => edge is not JObject || (int?)edge["relationType"] == 3 &&
                    !CurseForgePackFiles.Id((string?)edge["modId"]))))
            throw new InvalidDataException("CurseForge 文件归属或依赖信息无效。");
        var file = CurseForgePackFiles.Parse(row, Enum.Parse<ResourceTypes>(kind, true));
        if (!file.FileName!.EndsWith(kind == "mod" ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载文件与项目类型不符。");
        string[] loaders = row["gameVersions"]!.Values<string>().OfType<string>()
            .Where(name => name is "Forge" or "NeoForge" or "Fabric" or "Quilt" or "LiteLoader" or "Iris" or "OptiFine" or "Canvas")
            .Distinct().ToArray();
        var refs = file.RequiredDependencyReferences?.Select(d => d.ProjectId).OfType<string>().Distinct().ToArray() ?? [];
        return new(file.Id!, file.Display!, LibraryFiles.Leaf(file.FileName), file.DownloadUrls![0], file.Hash!, file.Size, refs)
        {
            Platform = ResourcePlatforms.CurseForge, ProjectId = project, Loaders = loaders,
            GameVersions = file.ExactGameVersions?.ToArray() ?? [], Published = new(file.ReleaseDate.ToUniversalTime()),
            Channel = ((ResourceReleaseTypes)file.ReleaseTypeCode).ToString(), Downloads = file.DownloadCount
        };
    }

    internal CatalogFile Exact(Favorite project, CatalogFile selected, CancellationToken token)
    {
        string id = CatalogIdentity.Parse(project.Id).ProjectId;
        if (selected.Platform != ResourcePlatforms.CurseForge || selected.ProjectId != id ||
            !CurseForgePackFiles.Id(selected.VersionId)) throw new InvalidDataException("平台文件标识无效。");
        Project(id, token, project.Type);
        var data = read(Api + id + "/files/" + selected.VersionId, token)["data"] as JObject;
        var verified = ParseFile(data ?? throw new IOException("文件已下架。"), id, project.Type);
        if (verified.VersionId != selected.VersionId || verified.Hash != selected.Hash || verified.Name != selected.Name ||
            verified.Size != selected.Size) throw new IOException("CurseForge 文件信息已经改变，请刷新版本列表。");
        return verified;
    }

    internal CatalogFile[] Files(string id, string version, string loader, CancellationToken token, string? kind = null)
    {
        var project = Project(id, token, kind);
        var rows = new Dictionary<string, CatalogFile>();
        // Browse up to 500 files. A specific game filter is sent to the provider
        // so an older release is not silently lost to newer Minecraft versions.
        for (int offset = 0; offset < 500;)
        {
            token.ThrowIfCancellationRequested();
            string url = Api + id + "/files?pageSize=50&index=" + offset;
            if (version.Length > 0) url += "&gameVersion=" + Uri.EscapeDataString(version);
            var page = read(url, token);
            if (page["data"] is not JArray { Count: <= 50 } entries || page["pagination"] is not JObject pagination ||
                (int?)pagination["index"] != offset || (int?)pagination["resultCount"] != entries.Count ||
                (int?)pagination["totalCount"] is not >= 0)
                throw new InvalidDataException("CurseForge 版本列表无效。");
            foreach (var entry in entries)
            {
                if (entry is not JObject raw || (string?)raw["modId"] != id) throw new InvalidDataException("文件项目不符。");
                if ((bool?)raw["isAvailable"] != true || string.IsNullOrWhiteSpace((string?)raw["downloadUrl"]) ||
                    raw.Value<string>("fileName") is not { } name ||
                    !name.EndsWith(project.Type == "mod" ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase)) continue;
                var file = ParseFile(raw, id, project.Type);
                if (!ProjectCompatibility.Matches(file, version, loader)) continue;
                if (!rows.TryAdd(file.VersionId, file) && rows[file.VersionId].Hash != file.Hash)
                    throw new InvalidDataException("同一平台文件的校验值不一致。");
            }
            offset += entries.Count;
            if (entries.Count == 0 || offset >= (int)pagination["totalCount"]!) break;
        }
        return rows.Values.OrderByDescending(v => v.Published).ToArray();
    }
}
