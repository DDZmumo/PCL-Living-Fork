// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

// The mutable local source record is only an index. Both ZIPs and every
// referenced file are resolved against the same platform before publication.
internal sealed class CurseForgePackFiles
{
    private const string Api = "https://api.curseforge.com/v1/mods";
    private readonly Func<string, HttpMethod, string?, CancellationToken, JToken> send;
    private readonly Dictionary<string, Fetch> downloads = new(StringComparer.Ordinal);
    internal CurseForgePackFiles(Func<string, HttpMethod, string?, CancellationToken, JToken>? send = null) =>
        this.send = send ?? Official;

    internal static bool Id(string? id) => ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.CurseForge, id, out var parsed)
        && parsed.ProjectId == id;

    internal static JToken Official(string endpoint, HttpMethod method, string? body, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? key = Environment.GetEnvironmentVariable("PCL_CURSEFORGE_API_KEY");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 1024 || key.Any(c => c < 33 || c > 126))
            throw new IOException("核实 CurseForge 来源需要设置 PCL_CURSEFORGE_API_KEY 并重启预览版。");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            // Do not use an unsigned mirror to certify ownership, or forward
            // the key to the archive server. The shared client refuses redirects.
            return ModDependencyTransport.DefaultRequest(endpoint, method, body, stop.Token, (address, request) =>
            {
                if (address != endpoint || !(address.StartsWith(Api + "/", StringComparison.Ordinal) ||
                    address == Api && method == HttpMethod.Post))
                    throw new IOException("CurseForge 请求地址无效。");
                request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/ModernPreview");
                request.Headers.Add("x-api-key", key);
            }, (code, retry) => new(code, retry));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("CurseForge 请求超时。未修改当前实例。"); }
        catch (ModDependencyHttpFailure e)
        {
            throw new IOException(e.Code switch
            {
                401 or 403 => "CurseForge 拒绝核实文件，请检查 API Key 或项目下载权限。",
                404 => "CurseForge 未找到所记录的项目或文件。",
                429 => "CurseForge 请求过于频繁，请稍后再试。",
                _ => "CurseForge 暂时不可用，未修改当前实例。"
            });
        }
        catch (HttpRequestException) { throw new IOException("无法连接 CurseForge，未修改当前实例。"); }
    }

    // This exception to the download allowlist belongs only to an API-issued
    // file ID. Do not allow arbitrary forgecdn URLs in normal downloads.
    internal static Uri Cdn(string url, string fileId, string? name = null)
    {
        if (!Id(fileId) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host is not ("edge.forgecdn.net" or "media.forgecdn.net" or "mediafilez.forgecdn.net") ||
            uri.AbsolutePath.Split('/') is not ["", "files", var high, var low, var leaf] ||
            high.Length is < 1 or > 16 || low.Length is < 1 or > 3 ||
            !high.All(char.IsAsciiDigit) || !low.All(char.IsAsciiDigit) || high + low.PadLeft(3, '0') != fileId)
            throw new IOException("CurseForge 下载地址与文件 ID 不一致。");
        var filename = Uri.UnescapeDataString(leaf);
        if (filename.Length is < 1 or > 255 || filename.Any(char.IsControl) || filename.IndexOfAny(['/', '\\', ':', '?', '#']) >= 0 ||
            name != null && filename != name || Path.GetExtension(filename).ToLowerInvariant() is not (".zip" or ".jar"))
            throw new IOException("CurseForge 下载文件名无效。");
        return new UriBuilder(uri) { Host = "mediafilez.forgecdn.net" }.Uri;
    }

    internal static ResourceVersionModel Parse(JObject row, ResourceTypes kind)
    {
        if (row["gameId"]?.Type != JTokenType.Integer || (int?)row["gameId"] != 432 ||
            row["id"]?.Type != JTokenType.Integer || !Id((string?)row["id"]) ||
            row["modId"]?.Type != JTokenType.Integer || !Id((string?)row["modId"]) ||
            row["isAvailable"]?.Type != JTokenType.Boolean || (bool?)row["isAvailable"] != true ||
            row["downloadUrl"]?.Type != JTokenType.String || row["fileName"]?.Type != JTokenType.String ||
            row["gameVersions"] is not JArray { Count: <= 256 } || row["hashes"] is not JArray { Count: > 0 and <= 16 } ||
            row["fileDate"] == null || row["fileLength"] == null || row["releaseType"] == null || row["downloadCount"] == null)
            throw new IOException("CurseForge 文件缺失、不可下载或未提供完整校验信息。");
        var url = Cdn((string)row["downloadUrl"]!, (string)row["id"]!, (string)row["fileName"]!);
        var file = ResourceVersionRules.FromPlatformJson(row, kind, () => new ResourceVersionModel(
            new ResourceVersionServices { MirrorUrl = x => x, DebugMode = () => false, ImageRoot = () => "" }));
        if (file.Hash is not { Length: 40 } || !file.Hash.All(char.IsAsciiHexDigit) ||
            file.Size is <= 0 or > (1L << 30) || file.ReleaseTypeCode is < 1 or > 3)
            throw new IOException("CurseForge 文件缺少有效的 SHA-1 或尺寸。");
        file.DownloadUrls = [url.AbsoluteUri];
        return file;
    }

    internal CatalogFile[] Versions(string project, string? current, CancellationToken token)
    {
        if (!Id(project) || current != null && !Id(current)) throw new IOException("CurseForge 来源编号无效。");
        var url = Api + "/" + project;
        token.ThrowIfCancellationRequested();
        if (send(url, HttpMethod.Get, null, token)["data"] is not JObject detail ||
            (string?)detail["id"] != project || (int?)detail["gameId"] != 432 || (int?)detail["classId"] != 4471 ||
            (bool?)detail["isAvailable"] == false || (bool?)detail["allowModDistribution"] == false)
            throw new IOException("无法核实 CurseForge 整合包项目或下载权限。");
        // Always look up the exact installed file, even outside the latest page.
        var result = new Dictionary<string, CatalogFile>(StringComparer.Ordinal);
        void Add(JObject row, string? expected)
        {
            token.ThrowIfCancellationRequested();
            if ((string?)row["modId"] != project || expected != null && expected != (string?)row["id"])
                throw new IOException("CurseForge 文件与所记录的整合包项目不一致。");
            if (expected == null && ((bool?)row["isAvailable"] != true || string.IsNullOrWhiteSpace((string?)row["downloadUrl"]) ||
                (string?)row["fileName"] is not { } name || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) return;
            var version = Parse(row, ResourceTypes.ModPack);
            if (!version.FileName!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new IOException("所记录的 CurseForge 文件不是整合包 ZIP。");
            var file = new CatalogFile(version.Id!, version.Display!, version.FileName, version.DownloadUrls![0],
                version.Hash!, version.Size, [])
            {
                ProjectId = project, Platform = ResourcePlatforms.CurseForge, Downloads = version.DownloadCount,
                Published = new DateTimeOffset(version.ReleaseDate.ToUniversalTime()),
                Channel = ((ResourceReleaseTypes)version.ReleaseTypeCode).ToString(),
                GameVersions = version.ExactGameVersions?.ToArray() ?? []
            };
            if (result.TryGetValue(file.VersionId, out var saved) && (file.Hash != saved.Hash || file.Size != saved.Size))
                throw new IOException("CurseForge 同一文件出现不一致的校验信息。");
            result[file.VersionId] = file;
        }
        if (send(url + "/files?pageSize=50", HttpMethod.Get, null, token)["data"] is not JArray { Count: <= 50 } rows)
            throw new IOException("CurseForge 版本列表无效。");
        foreach (var row in rows) Add(row as JObject ?? throw new IOException("CurseForge 版本数据无效。"), null);
        if (current != null)
            Add(send(url + "/files/" + current, HttpMethod.Get, null, token)["data"] as JObject ??
                throw new IOException("无法核实 CurseForge 原始版本。"), current);
        return result.Values.OrderByDescending(file => file.Published).ToArray();
    }

    // The shared planner emits just one POST. Canonicalize and bound it before
    // sending; no path, configuration or account data leaves this process.
    internal JToken Request(string address, HttpMethod? method, string? body, CancellationToken token)
    {
        if (address != Api + "/files" || method != HttpMethod.Post || body == null ||
            JObject.Parse(body)["fileIds"] is not JArray { Count: > 0 and <= 5000 } ids ||
            ids.Any(id => id.Type != JTokenType.Integer || !Id(id.ToString())))
            throw new IOException("整合包文件查询无效。");
        var result = new JArray();
        foreach (var chunk in ids.Select(x => x.ToString()).Distinct().Chunk(100))
        {
            token.ThrowIfCancellationRequested();
            var pending = chunk.ToHashSet(StringComparer.Ordinal);
            var query = JsonConvert.SerializeObject(new { fileIds = chunk.Select(x => long.Parse(x, CultureInfo.InvariantCulture)) });
            if (send(address, method, query, token)["data"] is not JArray rows || rows.Count != pending.Count)
                throw new IOException("CurseForge 未返回所有必需文件。");
            foreach (var row in rows)
            {
                if (row is not JObject || !pending.Remove((string?)row["id"] ?? ""))
                    throw new IOException("CurseForge 文件查询结果与请求不符。");
                result.Add(row);
            }
        }
        return new JObject { ["data"] = result };
    }

    internal ResourceVersionModelData Resolve(JObject row, ResourceTypes type)
    {
        var file = Parse(row, type);
        string url = file.DownloadUrls![0];
        downloads[url] = new Fetch(url, "", file.Hash!, file.Size) { CurseForgeFileId = file.Id };
        return file;
    }

    internal Fetch Download(List<string> urls, string path, string hash)
    {
        foreach (var url in urls)
            if (downloads.TryGetValue(url, out var file) && file.Hash == hash) return file with { Target = path };
        throw new IOException("更新文件缺少已核实的平台来源。");
    }
}
