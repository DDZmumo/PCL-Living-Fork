// SPDX-License-Identifier: MPL-2.0
using System.Net;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // The existing desktop list uses 0 = MCIM first, 1 = slow fallback and
    // 2 = official preferred. 'direct' is the prior Mac mode for users who
    // want to keep third-party services out of all community requests.
    private enum CommunityMode { Mirror, Adaptive, Preferred, Direct }
    private static CommunityMode communityMode=CommunityMode.Direct;
    private const string CommunityMirror="mod.mcimirror.top";

    private static bool CurseAvailable(Newtonsoft.Json.Linq.JObject input) =>
        communityMode!=CommunityMode.Direct || !string.IsNullOrWhiteSpace(CurseKey(input));

    private static IReadOnlyList<Tuple<string,int>> CommunityCandidates(Uri source,bool authenticated,HttpMethod method) {
        if (source.Scheme!=Uri.UriSchemeHttps || !source.IsDefaultPort || source.UserInfo.Length!=0 ||
            source.Fragment.Length!=0 || source.IdnHost is not ("api.curseforge.com" or "api.modrinth.com" or
                "cdn.modrinth.com" or "edge.forgecdn.net" or "mediafilez.forgecdn.net" or "media.forgecdn.net"))
            throw new IOException("资源来源不受支持。");
        if (communityMode==CommunityMode.Direct) return [Tuple.Create(source.AbsoluteUri,45)];
        var policy=new MinecraftDownloadSources(new() {
            SettingInteger=_=>(int)communityMode,HasCurseForgeApiKey=()=>authenticated
        });
        var mapped=policy.DlSourceModGet(source.AbsoluteUri);
        var choices=policy.DlModSources(source.AbsoluteUri,method);
        foreach (var item in choices) {
            if (item.Item1==source.AbsoluteUri) {
                if (!authenticated && source.IdnHost=="api.curseforge.com") throw new IOException("缺少 CurseForge 凭据。");
                continue;
            }
            var uri=new Uri(item.Item1);
            if (mapped!=item.Item1 || uri.IdnHost!=CommunityMirror || uri.Scheme!="https" || !uri.IsDefaultPort ||
                uri.UserInfo.Length!=0 || uri.Fragment.Length!=0)
                throw new IOException("无法确认资源镜像地址。");
        }
        return choices;
    }

    // No auth header is shared across candidates. A failed file attempt is
    // rewound only inside the caller's unpublished staging file. Validation
    // and permission failures from the official source remain authoritative.
    private static async Task<T> WithCommunitySources<T>(Uri source,HttpMethod method,bool authenticated,
        CancellationToken token,Func<Uri,CancellationToken,Task<T>> read,Stream? stage=null) {
        var candidates=CommunityCandidates(source,authenticated,method);
        long start=stage?.CanSeek==true ? stage.Position:0;
        for (int i=0;i<candidates.Count;i++) {
            token.ThrowIfCancellationRequested();
            var item=candidates[i];
            var endpoint=new Uri(item.Item1);
            bool mirror=endpoint.IdnHost==CommunityMirror;
            // Apply LF's deadline to small metadata calls. Large transfers
            // have a separate idle timer that excludes user rate limiting.
            using var timer=CancellationTokenSource.CreateLinkedTokenSource(token);
            if (stage==null) {
                // LF deduplicates identical URLs for interactive searches.
                // With no second origin to fall back to, allow for cold cache
                // population without slowing the first attempt on dual origins.
                int seconds=mirror && candidates.Count==1 ? Math.Max(item.Item2,20):item.Item2;
                timer.CancelAfter(TimeSpan.FromSeconds(seconds));
            }
            try {
                return await read(endpoint,timer.Token);
            } catch (Exception error) when (!token.IsCancellationRequested &&
                (error is OperationCanceledException or TimeoutException or HttpRequestException ||
                 mirror && error is IOException or InvalidDataException or Newtonsoft.Json.JsonException)) {
                if (error is HttpRequestException {StatusCode:HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                        or HttpStatusCode.NotFound} && !mirror) throw;
                if (i+1==candidates.Count || stage is {CanSeek:false}) {
                    if (error is OperationCanceledException) throw new IOException("社区资源请求超时，请稍后重试。");
                    throw;
                }
                if (stage!=null) {stage.Position=start;stage.SetLength(start);}
            }
        }
        throw new IOException("没有可用的社区资源来源。");
    }

    private static Task DownloadCommunityFile(Uri official,Stream output,CancellationToken token,
        Func<Uri,CancellationToken,Task> operation) =>
        WithCommunitySources(official,HttpMethod.Get,false,token,async (address,stop)=>{
            await operation(address,stop);
            return true;
        },output);
}
