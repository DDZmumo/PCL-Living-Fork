// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string CurseOrigin = "https://api.curseforge.com/v1/";
    private const string CurseVariable = "PCL_CURSEFORGE_API_KEY";
    private const string NoDistribution = "作者未授权通过第三方启动器下载此文件，请在 CurseForge 项目页面查看。";

    private static bool IsCurse(string id) => id.StartsWith("cf:",StringComparison.Ordinal);
    private static string CurseID(string value) {
        string id = IsCurse(value) ? value[3..] : value;
        if (id.Length is < 1 or > 19 || id[0] == '0' || !id.All(char.IsAsciiDigit) || !long.TryParse(id,out _))
            throw new IOException("无效的 CurseForge 项目或文件编号。");
        return id;
    }

    private static string? CurseKey(JObject input) => input.Value<string>("curseForgeKey") ?? Environment.GetEnvironmentVariable(CurseVariable);

    // Only the API receives the header. Never attach it to default request headers,
    // CDN requests, errors or launch arguments. Host.Net disables auto-redirects.
    private static async Task<JObject> CurseRequest(JObject input,string url,CancellationToken token,JObject? body=null) {
        var key = CurseKey(input);
        if (!CurseAvailable(input))
            throw new IOException("未配置 CurseForge API Key，请在「设置 → 下载与资源」中设置。");
        if (key!=null && (key.Length > 512 || key.Any(c => c is < '!' or > '~'))) throw new IOException("CurseForge API Key 格式无效。");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.IdnHost != "api.curseforge.com" || uri.UserInfo != "" || uri.Fragment != "" ||
            !uri.AbsolutePath.StartsWith("/v1/",StringComparison.Ordinal)) throw new IOException("无效的 CurseForge 接口地址。");
        var method=body==null ? HttpMethod.Get : HttpMethod.Post;
        return await WithCommunitySources(uri,method,!string.IsNullOrWhiteSpace(key),token,(endpoint,stop)=>
            CurseResponse(endpoint,body,endpoint.IdnHost=="api.curseforge.com" ? key:null,stop));
    }

    private static async Task<JObject> CurseResponse(Uri uri,JObject? body,string? key,CancellationToken token) {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,uri);
        if (!string.IsNullOrEmpty(key) && uri.IdnHost=="api.curseforge.com") request.Headers.Add("x-api-key",key);
        if (body != null) request.Content = new StringContent(body.ToString(Formatting.None),Encoding.UTF8,"application/json");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        using var slot = new TransferMetrics.DownloadSlot();
        using var response = await Net.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        if ((int)response.StatusCode>=500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("CurseForge 服务暂时不可用，请稍后重试。",null,response.StatusCode);
        if (!response.IsSuccessStatusCode) throw new IOException(response.StatusCode switch {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "CurseForge 未授权，请检查 API Key 和应用权限。",
            HttpStatusCode.TooManyRequests => "CurseForge 请求次数过多，请稍后重试。",
            HttpStatusCode.NotFound => "该 CurseForge 项目或版本已不存在。",
            _ => $"CurseForge 请求失败（HTTP {(int)response.StatusCode}）。"
        });
        const int limit = 16*1024*1024;
        if (response.Content.Headers.ContentLength > limit) throw new IOException("CurseForge 响应过大。");
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await stream.ReadAsync(buffer,deadline.Token)) > 0) {
            TransferMetrics.Download(count);
            if (memory.Length + count > limit) throw new IOException("CurseForge 响应过大。");
            memory.Write(buffer,0,count);
        }
        return InstallJson(new UTF8Encoding(false,true).GetString(memory.GetBuffer(),0,(int)memory.Length)) as JObject
            ?? throw new IOException("无法解析 CurseForge 响应。");
    }

    private static ResourceTypes CurseKind(int id) => id switch {
        6 => ResourceTypes.Mod, 4471 => ResourceTypes.ModPack, 6945 => ResourceTypes.DataPack,
        6552 => ResourceTypes.Shader, 12 => ResourceTypes.ResourcePack, 17 => ResourceTypes.Map,
        _ => throw new IOException("不支持此 CurseForge 项目类型。")
    };
    private static ResourceTypes CurseKind(string kind) => kind == "map" ? ResourceTypes.Map:ProjectType(kind).Type;
    private static string CurseExtension(ResourceTypes type) => type == ResourceTypes.Mod ? ".jar":".zip";

    private static async Task<JObject> CurseMetadata(JObject input,string project,CancellationToken token) {
        var id = CurseID(project);
        var reply = await CurseRequest(input,CurseOrigin+"mods/"+id,token);
        if (reply["data"] is not JObject data || data["id"]?.ToString() != id ||
            data.Value<int>("gameId") != 432 || data.Value<bool?>("isAvailable") == false)
            throw new IOException("CurseForge 项目身份不匹配或不可用。");
        if (data.Value<bool?>("allowModDistribution") == false) throw new IOException(NoDistribution);
        return data;
    }

    private static ResourceVersionModel CurseVersion(JObject data, ResourceTypes type) =>
        ResourceVersionRules.FromPlatformJson(data, type, () => new ResourceVersionModel(
            new ResourceVersionServices { MirrorUrl = url => url, DebugMode = () => false }));

    private static ResourceProjectModel CurseModel(JObject data) => new(data,new ResourceProjectServices {
        ReadVersion = CurseVersion, MirrorUrl = url => url, StoreCache = _=>{}, AllDrops = () => null,
        Info = _=>{},ImageRoot = () => ""
    });
    static async Task<ResourceProjectModel> CurseProject(JObject input,string project,CancellationToken token) =>
        CurseModel(await CurseMetadata(input,project,token));

    private static Uri CurseSource(string address,string id,string name) {
        if (!Uri.TryCreate(address,UriKind.Absolute,out var uri) || uri.Scheme != "https" ||
            uri.IdnHost is not ("edge.forgecdn.net" or "media.forgecdn.net" or "mediafilez.forgecdn.net") ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "" ||
            Uri.UnescapeDataString(uri.AbsolutePath).Split('/') is not ["","files",var main,var sub,var leaf] ||
            leaf != name || !main.All(char.IsAsciiDigit) || !sub.All(char.IsAsciiDigit) ||
            !long.TryParse(main,out var a) || !int.TryParse(sub,out var b) ||
            !long.TryParse(id,out var number) || a != number/1000 || b != number%1000)
            throw new IOException("CurseForge 文件地址与版本或名称不匹配。");
        return uri;
    }

    private static ResourceVersionModel? CurseParse(JObject file,string project,ResourceTypes type) {
        // LF can synthesize fallback URLs for legacy caches. Require the API's
        // own explicit URL first and retain only that verified origin.
        if (file.Value<int>("gameId") != 432 || file["modId"]?.ToString() != CurseID(project) ||
            file.Value<bool?>("isAvailable") != true || file.Value<bool?>("isServerPack") == true ||
            file.Value<bool?>("isEarlyAccessContent") == true || file.Value<bool?>("isEarlyAccess") == true ||
            file.Value<string>("downloadUrl") is not {Length:>0} url ||
            file.Value<string>("fileName") is not {Length:>0} name ||
            !name.EndsWith(CurseExtension(type),StringComparison.OrdinalIgnoreCase) ||
            file.Value<long>("fileLength") is <=0 or > MaxPackFile ||
            file["gameVersions"] is not JArray || file["hashes"] is not JArray hashes ||
            hashes.OfType<JObject>().FirstOrDefault(h => h.Value<int>("algo")==1)?.Value<string>("value") is not {Length:40} digest ||
            !digest.All(char.IsAsciiHexDigit)) return null;
        string id = CurseID(file["id"]?.ToString() ?? "");
        var uri = CurseSource(url,id,Name(name));
        var version = CurseVersion(file,type);
        version.DownloadUrls = [uri.AbsoluteUri];
        return version;
    }

    static async Task<ResourceVersionModel> CurseExact(JObject input,string project,string revision,CancellationToken token,
        ResourceTypes kind = ResourceTypes.Mod) {
        var metadata = await CurseMetadata(input,project,token);
        if (CurseKind(metadata.Value<int>("classId")) != kind) throw new IOException("CurseForge 项目类型已变化。");
        string id = CurseID(project), file = CurseID(revision);
        var result = await CurseRequest(input,CurseOrigin+$"mods/{id}/files/{file}",token);
        if (result["data"] is not JObject entry || entry["id"]?.ToString() != file) throw new IOException("CurseForge 文件编号不匹配。");
        return CurseParse(entry,id,kind) ?? throw new IOException(NoDistribution);
    }

    static async Task<ResourceVersionModel[]> CurseCompatible(JObject input,string project,string game,string loader,
        CancellationToken token, ResourceTypes kind = ResourceTypes.Mod,int start=0,Action<int?>? nextPage=null) {
        if (start is <0 or >=10000) throw new IOException("版本列表游标超出范围。");
        var metadata = await CurseMetadata(input,project,token);
        if (CurseKind(metadata.Value<int>("classId")) != kind) throw new IOException("CurseForge 资源类型与项目不符。");
        string id = CurseID(project);
        var versions = new List<ResourceVersionModel>();
        var seen = new HashSet<string>();
        var filter = game.Length == 0 ? "":"&gameVersion="+Uri.EscapeDataString(game);
        if (kind == ResourceTypes.Mod && loader.Length != 0) {
            if (!Enum.TryParse<ModLoaders>(loader,true,out var selected) ||
                selected is not (ModLoaders.Forge or ModLoaders.Fabric or ModLoaders.NeoForge))
                throw new IOException("请选择受支持的加载器。");
            filter += "&modLoaderType=" + Resource.ToCurseForgeModLoaderType(selected);
        }
        for (int offset=start;offset<10000;) {
            int size = Math.Min(50,10000-offset);
            var data = await CurseRequest(input,CurseOrigin+$"mods/{id}/files?index={offset}&pageSize={size}"+filter,token);
            if (data["data"] is not JArray files || files.Count>size) throw new IOException("无法读取 CurseForge 文件列表。");
            if (files.Count == 0) break;
            foreach (var entry in files.OfType<JObject>()) {
                token.ThrowIfCancellationRequested();
                if (entry["id"] == null || !seen.Add(entry["id"]!.ToString())) continue;
                var version = CurseParse(entry,id,kind);
                if (version == null || !CurseMatches(version,game,loader)) continue;
                versions.Add(version);
            }
            offset += files.Count;
            if (offset >= Math.Min(10000,data["pagination"]?.Value<int?>("totalCount") ?? offset)) break;
            if (nextPage!=null) {nextPage(offset);break;}
        }
        return versions.OrderBy(v=>v.ReleaseTypeCode).ThenByDescending(v=>v.ReleaseDate).ToArray();
    }

    private static bool CurseMatches(ResourceVersionModel file,string game,string loader) =>
        (game == "" || file.ExactGameVersions?.Contains(game) == true) &&
        (loader == "" || file.ResourceType != ResourceTypes.Mod || file.ModLoaders.ToString().Split(", ").Any(s =>
            s.Equals(loader,StringComparison.OrdinalIgnoreCase)));

    static async Task CurseDownload(ResourceVersionModel release,Stream output,CancellationToken token,bool report=false) {
        var uri = CurseSource(release.DownloadUrls!.Single(),release.Id!,release.FileName!);
        await DownloadCommunityFile(uri,output,token,(endpoint,stop)=>CurseFileAttempt(endpoint,release,output,stop,report));
    }
    static async Task CurseFileAttempt(Uri uri,ResourceVersionModel release,Stream output,CancellationToken token,bool report) {
        var expected = InstallDigest(release.Hash);
        using var slot = new TransferMetrics.DownloadSlot();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        // No credentials are sent to file hosts. Restrict CDN redirects to the
        // same file and refuse URL substitutions or redirect loops.
        for (int redirects=0;redirects<=3;redirects++) {
            deadline.CancelAfter(timeout);
            using var response = await Net.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) {
                if (response.Headers.Location is not Uri next) throw new IOException("CurseForge 文件重定向无效。");
                uri = CurseSource(new Uri(uri,next).AbsoluteUri,release.Id!,release.FileName!);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"CurseForge 文件请求失败（HTTP {(int)response.StatusCode}）。",null,response.StatusCode);
            if (response.Content.Headers.ContentLength is long length && length != release.Size)
                throw new InvalidDataException("CurseForge 文件大小不匹配。");
            await using var data = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            byte[] bytes = new byte[65536];
            long received = 0, percent = -1;
            while (true) {
                deadline.CancelAfter(timeout);
                int count = await data.ReadAsync(bytes,deadline.Token);
                if (count==0) break;
                if ((received+=count)>release.Size) throw new InvalidDataException("CurseForge 文件超过声明大小。");
                await MeterFileDownload(count,deadline,token);
                sha1.AppendData(bytes,0,count);
                await output.WriteAsync(bytes.AsMemory(0,count),token);
                TransferMetrics.Write(count);
                if (report && received*100/release.Size > percent) {
                    percent = received*100/release.Size;
                    Report("下载并校验 CurseForge 文件",0.08+0.85*received/release.Size);
                }
            }
            if (received!=release.Size || Convert.ToHexStringLower(sha1.GetHashAndReset()) != expected)
                throw new InvalidDataException("CurseForge 文件大小或 SHA-1 校验失败。");
            return;
        }
        throw new IOException("CurseForge 文件重定向次数过多。");
    }

    static async Task<ResourceVersionModel?> CurseInstalled(JObject input,string path,ResourceTypes type,CancellationToken token) {
        if (!CurseAvailable(input) || (string.IsNullOrEmpty(CurseKey(input)) && input.Value<bool?>("useCurseForge")!=true)) return null;
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Length is <=0 or > MaxPackFile) return null;
        var local = new LocalResourceFileData<ResourceProjectModel, ResourceVersionModel>(file,new() {
            ReadHashCache = _ => "", WriteHashCache = (_,_) => {},OpenFingerprintStream = File.OpenRead
        });
        uint fingerprint = local.GetCurseForgeHash(() => token.IsCancellationRequested);
        var result = await CurseRequest(input,CurseOrigin+"fingerprints/432",token,
            new JObject { ["fingerprints"] = new JArray(fingerprint) });
        if (result["data"]?["exactMatches"] is not JArray matches) return null;
        await using var source = File.OpenRead(path);
        string digest = Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(source),token));
        foreach (var match in matches.OfType<JObject>()) {
            if (match["file"] is not JObject item || item.Value<uint>("fileFingerprint") != fingerprint) continue;
            var release = CurseParse(item,CurseID(match["id"]?.ToString() ?? ""),type);
            if (release?.Size == source.Length && digest == release.Hash) return release;
        }
        return null;
    }
}
