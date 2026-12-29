// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PCLLF.Mac;

internal static partial class Host {
    // Release requests never share Minecraft account headers or redirect to a
    // source selected by downloaded metadata. Re-read a release before install.
    private sealed record ReleaseAsset(string Project,string Tag,string FileName,long Size,string Digest,bool Cnb=false) {
        internal string Address => Cnb ? $"https://cnb.cool/{Project}/-/releases/download/{Tag}/{FileName}" :
            $"https://github.com/{Project}/releases/download/{Tag}/{FileName}";
        internal static ReleaseAsset Parse(JObject asset,string project,string tag,string name,long limit,bool cnb=false) {
            string digest=cnb ? (asset.Value<string>("hash_algo")=="sha256" ? "sha256:"+asset.Value<string>("hash_value") : "") :
                asset.Value<string>("digest") ?? "";
            long size=asset.Value<long?>("size") ?? -1;
            if (asset.Value<string>("name")!=name || size<=0 || size>limit ||
                !digest.StartsWith("sha256:",StringComparison.Ordinal) || digest.Length!=71 ||
                !digest[7..].All(char.IsAsciiHexDigit))
                throw new IOException("发行文件缺少有效的大小或 SHA-256 校验值。");
            var result=new ReleaseAsset(project,tag,name,size,digest[7..].ToLowerInvariant(),cnb);
            if (result.Address!=asset.Value<string>("browser_download_url"))
                throw new IOException("发行文件不属于指定的官方项目。");
            return result;
        }
    }

    private static async Task<JToken> ReleaseMetadata(string project,string endpoint,CancellationToken token,bool cnb=false) {
        using var request = new HttpRequestMessage(HttpMethod.Get,cnb ?
            $"https://cnb.cool/{project}/-/releases{endpoint}":$"https://api.github.com/repos/{project}/releases{endpoint}");
        request.Headers.Accept.ParseAdd(cnb ? "application/json":"application/vnd.github+json");
        using var response = await Net.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        using var buffer=new MemoryStream();
        await using var source=await response.Content.ReadAsStreamAsync(token);
        var chunk=new byte[65536];
        int count;
        while ((count=await source.ReadAsync(chunk,token))>0) {
            if (buffer.Length+count>8*1024*1024) throw new IOException("发行信息过大。");
            buffer.Write(chunk,0,count);
        }
        return JToken.Parse(Encoding.UTF8.GetString(buffer.GetBuffer(),0,checked((int)buffer.Length)));
    }

    private static async Task DownloadRelease(ReleaseAsset release,Stream target,string label,CancellationToken token) {
        var address=new Uri(release.Address);
        TransferMetrics.BeginBatch(1);
        using var slot=new TransferMetrics.DownloadSlot();
        for (int hop=0;hop<5;hop++) {
            if (address.Scheme!="https" || !address.IsDefaultPort || address.UserInfo!="" ||
                (release.Cnb ? address.Host!="cnb.cool" :
                    address.Host is not ("github.com" or "release-assets.githubusercontent.com" or
                    "objects.githubusercontent.com" or "github-releases.githubusercontent.com")))
                throw new IOException("发行文件的下载来源发生变化。");
            using var response=await Net.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri redirect) {
                address=new Uri(address,redirect);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long size && size!=release.Size)
                throw new IOException("发行文件大小不符。");
            await using var stream=await response.Content.ReadAsStreamAsync(token);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] block=new byte[131072];
            int n; long total=0;
            while ((n=await stream.ReadAsync(block,token))>0) {
                total+=n;
                if (total>release.Size) throw new IOException("下载超过了确认的文件大小。");
                await LimitDownload(n,token);
                TransferMetrics.Download(n);
                hash.AppendData(block,0,n);
                await target.WriteAsync(block.AsMemory(0,n),token);
                TransferMetrics.Write(n);
                Report(label,0.85*total/release.Size);
            }
            if (total!=release.Size || Convert.ToHexStringLower(hash.GetHashAndReset())!=release.Digest)
                throw new IOException("下载校验失败，已保留当前版本。");
            TransferMetrics.FileDone();
            return;
        }
        throw new IOException("下载跳转次数超出限制。");
    }
}
