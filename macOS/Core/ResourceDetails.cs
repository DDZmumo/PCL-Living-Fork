// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // The app passes a project/version pair, never a URL or a target directory.
    // Fetch only on demand so the version list never fans out into N requests.
    private static async Task<object> ReleaseDetails(JObject input,string project,CancellationToken token) {
        string id = input.Value<string>("revision") ?? "", kind = input.Value<string>("kind") ?? "";
        ResourceVersionModel release;
        string? notes;
        string digest;
        if (IsCurse(project)) {
            string mod = CurseID(project), file = CurseID(id);
            release = await CurseExact(input,mod,file,token,CurseKind(kind));
            digest = release.Hash!;
            var change = await CurseRequest(input,CurseOrigin+$"mods/{mod}/files/{file}/changelog",token);
            notes = change.Value<string>("data");
        } else {
            var type = ProjectType(kind);
            if (!ProjectID(project) || !ProjectID(id)) throw new IOException("项目或版本编号无效。");
            if (await ProjectJson($"https://api.modrinth.com/v2/version/{id}",token) is not JObject data ||
                data.Value<string>("id") != id || data.Value<string>("project_id") != project ||
                data.Value<string>("status") != "listed" || data.ContainsKey("gameId") ||
                data["loaders"] is not JArray || data["game_versions"] is not JArray {Count:>0 and <=2048} ||
                data["files"] is not JArray {Count:>0} files)
                throw new IOException("所选版本已失效，请刷新版本列表。");
            release = ResourceVersionRules.FromPlatformJson(data,type.Type,() => new ResourceVersionModel(
                new ResourceVersionServices { MirrorUrl=url=>url, DebugMode=()=>false }));
            var file = files.OfType<JObject>().FirstOrDefault(f=>f.Value<bool>("primary")) ?? files.First;
            if (!Name(release.FileName ?? "").EndsWith(type.Extension,StringComparison.OrdinalIgnoreCase) ||
                release.Size is <=0 or > 1_073_741_824 || file?.Value<string>("filename") != release.FileName ||
                file?["hashes"]?.Value<string>("sha512") is not {Length:128} hash || !hash.All(char.IsAsciiHexDigit))
                throw new IOException("所选资源的类型、大小或校验值无效。");
            digest = hash.ToLowerInvariant();
            notes = data.Value<string>("changelog");
        }
        token.ThrowIfCancellationRequested();
        return new {
            project, revision=release.Id, title=release.Display, file=release.FileName, digest,
            channel=release.ReleaseTypeDisplay, size=release.Size, downloads=release.DownloadCount,
            date=release.ReleaseDate.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture),
            games=release.ExactGameVersions ?? release.GameVersions, notes=ReleaseNotes(notes)
        };
    }

    // Text only. Never pass third-party HTML to WebKit or load embedded URLs.
    private static string ReleaseNotes(string? value) {
        if (string.IsNullOrWhiteSpace(value)) return "";
        const int limit=65536;
        var shortened = value.Length>limit;
        if (shortened) value=value[..(char.IsHighSurrogate(value[limit-1]) ? limit-1 : limit)];
        const RegexOptions options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
        var text=Regex.Replace(value,@"<(?:br|hr|/p|/li|/div|/h[1-6]|/tr)\b[^>]*>","\n",options);
        text=Regex.Replace(text,@"<li\b[^>]*>","• ",options);
        text=Regex.Replace(text,@"</?[a-z][\w:-]*(?:\s[^>]*|/)?>","",options);
        text=WebUtility.HtmlDecode(text).ReplaceLineEndings("\n");
        text=Regex.Replace(text,@"\n{3,}","\n\n",options);
        return text.Trim()+(shortened ? "\n…（内容较长，请前往项目网站阅读完整日志）":"");
    }
}
