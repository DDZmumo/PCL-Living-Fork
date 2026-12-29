// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record ProjectKind(ResourceTypes Type, string Loader, string Directory, string Extension);

    private static ProjectKind ProjectType(string kind) => kind switch {
        "mod" => new(ResourceTypes.Mod, "fabric", "mods", ".jar"),
        "modpack" => new(ResourceTypes.ModPack, "", "", ".mrpack"),
        "datapack" => new(ResourceTypes.DataPack, "datapack", "datapacks", ".zip"),
        "resourcepack" => new(ResourceTypes.ResourcePack, "minecraft", "resourcepacks", ".zip"),
        "shader" => new(ResourceTypes.Shader, "iris", "shaderpacks", ".zip"),
        _ => throw new IOException("不支持此资源类型。")
    };

    private static bool ProjectID(string? id) =>
        id is { Length: > 0 and <= 32 } && id.All(char.IsAsciiLetterOrDigit);

    private static async Task<JObject[]> CompatibleVersions(string project, ProjectKind type, string version, CancellationToken token) {
        static string Filter(string item) => Uri.EscapeDataString(new JArray(item).ToString(Formatting.None));
        string url = $"https://api.modrinth.com/v2/project/{project}/version?game_versions={Filter(version)}&loaders={Filter(type.Loader)}";
        if (await ProjectJson(url, token) is not JArray versions) throw new InvalidDataException("无法读取项目版本。");
        return versions.OfType<JObject>()
            .Where(v => ProjectID(v.Value<string>("id")) && v.Value<string>("project_id") == project && v.Value<string>("status") == "listed" &&
                v["game_versions"] is JArray games && games.Values<string>().Contains(version) &&
                v["loaders"] is JArray loaders && loaders.Values<string>().Contains(type.Loader) &&
                v["files"] is JArray { Count: > 0 })
            .OrderBy(v => v.Value<string>("version_type") switch { "release" => 0, "beta" => 1, _ => 2 })
            .ThenByDescending(v => v["date_published"]!.ToObject<DateTimeOffset>())
            .ToArray();
    }

    private static async Task<(ResourceVersionModel Release, string Digest)> ProjectRelease(
        string project, ProjectKind type, string version, string? revision, CancellationToken token) {
        var entries = await CompatibleVersions(project,type,version,token);
        var selected = entries.FirstOrDefault(v => revision == null || v.Value<string>("id") == revision)
            ?? throw new IOException($"此项目暂无所选的 {version} 和 {type.Loader} 兼容版本。");

        // Use LF's primary-file selection and dependency rules. Its SHA-1 field
        // is insufficient here, so bind SHA-512 to the very same selected file.
        var release = ResourceVersionRules.FromPlatformJson(selected, type.Type,
            () => new ResourceVersionModel(new ResourceVersionServices { MirrorUrl = url => url }));
        if (!release.DownloadAvailable || release.Size is <= 0 or > 1_073_741_824 ||
            !Name(release.FileName!).EndsWith(type.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("资源文件的名称、类型或大小无效。");
        var file = selected["files"]!.OfType<JObject>().FirstOrDefault(f =>
            f.Value<string>("filename") == release.FileName && f.Value<string>("url") == release.DownloadUrls![0]);
        if (file?["hashes"]?.Value<string>("sha512") is not { Length: 128 } sha512 || !sha512.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Modrinth 未提供有效的 SHA-512 校验值。");
        return (release, sha512);
    }

    private static Uri ProjectAddress(string url, string host) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.IdnHost != host || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("仅支持 Modrinth 官方地址。");
        return uri;
    }

    private static async Task<JToken> ProjectJson(string url, CancellationToken token) {
        var official=ProjectAddress(url,"api.modrinth.com");
        return await WithCommunitySources(official,HttpMethod.Get,false,token,async (endpoint,stop)=>{
            using var memory=new MemoryStream();
            await ReadProjectAttempt(endpoint,memory,16*1024*1024,stop);
            return InstallJson(new UTF8Encoding(false,true).GetString(memory.GetBuffer(),0,(int)memory.Length));
        });
    }

    private static async Task ReadProjectData(Uri source, Stream output, long limit, CancellationToken token,
        string? sha512 = null) {
        if (sha512 is null) {await ReadProjectAttempt(source,output,limit,token);return;}
        await DownloadCommunityFile(source,output,token,(endpoint,stop)=>ReadProjectAttempt(endpoint,output,limit,stop,sha512));
    }
    private static async Task ReadProjectAttempt(Uri source, Stream output, long limit, CancellationToken token,
        string? sha512 = null) {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        using var slot = new TransferMetrics.DownloadSlot();
        using var response = await Net.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && (length > limit || sha512 != null && length != limit))
            throw new InvalidDataException("Modrinth 返回的文件大小与预期不符。");
        await using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
        using var hash = sha512 == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        byte[] buffer = new byte[65536];
        long received = 0, reported = -1;
        while (true) {
            idle.CancelAfter(timeout);
            int count = await stream.ReadAsync(buffer, idle.Token);
            if (count == 0) break;
            if (output is FileStream) await MeterFileDownload(count,idle,token);
            else TransferMetrics.Download(count);
            received += count;
            if (received > limit) throw new InvalidDataException("资源下载超过大小限制。");
            hash?.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            if (output is FileStream) TransferMetrics.Write(count);
            if (hash != null && received * 100 / limit > reported) {
                reported = received * 100 / limit;
                Report("下载并校验资源", 0.08 + 0.85 * received / limit);
            }
        }
        if (hash != null && (received != limit ||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha512, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("资源大小或 SHA-512 校验失败，未安装此文件。");
    }
}
