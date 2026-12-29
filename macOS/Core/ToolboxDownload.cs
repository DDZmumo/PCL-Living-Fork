// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const long ToolboxDownloadLimit = 16L << 30;

    private static Uri FileAddress(string? text) {
        Uri uri = LegacyToolboxDownloadSession.ParseUrl(text);
        string host = uri.IdnHost.TrimEnd('.');
        if (text == null || text.Length > 8192 || text.Any(char.IsControl) || text.Contains('\\') ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.Fragment.Length != 0 || uri.IsLoopback ||
            uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns || !host.Contains('.') ||
            IPAddress.TryParse(host,out _) || host.Split('.').Any(label=>label.Length is 0 or >63) ||
            new[]{".local",".localhost",".localdomain",".internal",".home.arpa",".lan",".onion"}.Any(suffix=>
                host.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("请输入使用公共域名的 HTTPS 文件直链，不能包含账号或本机地址。");
        return uri;
    }

    private static string DownloadName(string text) {
        if (LegacyToolboxDownloadSession.ValidateName(text).Length != 0 || text.StartsWith('.') ||
            Encoding.UTF8.GetByteCount(text) > 255 || text.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            throw new IOException("请选择有效的文件名，不要包含路径、隐藏前缀或控制字符。");
        return text;
    }

    // Mark the completed local file as an Internet download before publication.
    // Do not put the user's URL, redirects or query string in extended metadata.
    [DllImport("/usr/lib/libSystem.B.dylib",EntryPoint="fsetxattr",SetLastError=true)]
    private static extern int SetDownloadAttribute(SafeFileHandle file,string name,byte[] value,nuint length,uint position,int options);

    private static void QuarantineDownload(FileStream stream) {
        byte[] marker = Encoding.UTF8.GetBytes($"0001;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x};PCL Living Fork;{Guid.NewGuid():D}");
        if (SetDownloadAttribute(stream.SafeFileHandle,"com.apple.quarantine",marker,(nuint)marker.Length,0,0) != 0)
            throw new IOException("此位置无法保存 macOS 下载来源标记，请选择本机文件夹。");
    }

    // The production client pins each connection to a checked network address,
    // validates TLS normally and never forwards cookies or account headers.
    static Task<object> FileDownload(JObject input,CancellationToken token) => FileDownload(input,MirrorNodes,token);

    private static async Task<object> FileDownload(JObject input,HttpClient client,CancellationToken token) {
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved"))
            throw new IOException("请确认下载地址和保存位置。");
        Uri address = FileAddress(input.Value<string>("url"));
        string name = DownloadName(input.Value<string>("name") ?? LegacyToolboxDownloadSession.SuggestName(address.AbsoluteUri));
        string root = Root(input);
        if (input.Value<uint?>("device") is not uint device || input.Value<ulong?>("inode") is not ulong inode)
            throw new IOException("请重新选择保存目录。");
        var directory = new DirectoryBinding(root,device,inode);
        directory.Verify();
        string destination = Under(root,name);
        if (Path.Exists(destination)) throw new IOException("目标位置已有同名文件，请换一个文件名。");
        string expected = input.Value<string>("sha256")?.Trim().ToLowerInvariant() ?? "";
        if (expected.Length != 0 && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
            throw new IOException("请填写 64 位十六进制 SHA-256 校验值，或留空。");
        string stage = Under(root,".pcl-download-"+Guid.NewGuid().ToString("N"));
        DirectoryBinding? pending = null;
        try {
            string digest;
            long bytes;
            int connections;
            var options = new FileStreamOptions {Mode=FileMode.CreateNew,Access=FileAccess.ReadWrite,Share=FileShare.None,
                Options=FileOptions.Asynchronous|FileOptions.RandomAccess};
            if (OperatingSystem.IsMacOS()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(stage,options)) {
                pending = DirectoryBinding.Capture(stage);
                Report("检查文件与下载方式",0.01);
                connections = await FetchToolboxFile(address,client,output,token);
                bytes = output.Length;
                output.Flush(true);
                output.Position = 0;
                Report("校验下载文件",0.94);
                digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(new TransferMetrics.Reader(output),token));
                if (expected.Length != 0 && digest != expected) throw new InvalidDataException("SHA-256 校验失败，未保存文件。");
                QuarantineDownload(output);
            }
            token.ThrowIfCancellationRequested();
            directory.Verify();
            pending.Verify();
            PackageBoundary(root,stage);
            if (RenameDirectoryExclusive(stage,Under(root,name),4) != 0)
                throw new IOException("保存位置已变化或出现同名文件。未覆盖任何已有文件。");
            pending = null;
            Report("下载已完成",1);
            return new {id=name,size=bytes,sha256=digest,connections};
        } catch (HttpRequestException error) {
            throw new IOException(error.StatusCode is { } code ? $"服务器返回 HTTP {(int)code}，请检查文件直链。":
                "无法连接公开下载地址，请检查网络和 HTTPS 证书。");
        } finally {
            if (pending != null && File.Exists(stage)) {
                directory.Verify();
                pending.Verify();
                File.Delete(stage);
            }
        }
    }

    private static async Task<int> FetchToolboxFile(Uri origin,HttpClient client,FileStream output,CancellationToken token) {
        var idleTime = TimeSpan.FromSeconds(40);
        async Task<HttpResponseMessage> Open(Uri address,RangeHeaderValue? range,EntityTagHeaderValue? tag,CancellationToken ct) {
            for (int hop=0;hop<6;hop++) {
                using var request = new HttpRequestMessage(HttpMethod.Get,address);
                request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/macOS");
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = range;
                if (tag != null) request.Headers.IfRange = new RangeConditionHeaderValue(tag);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(idleTime);
                var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
                if (!IsRedirect(response.StatusCode)) {
                    if (response.Content.Headers.ContentEncoding.Any(v=>!v.Equals("identity",StringComparison.OrdinalIgnoreCase))) {
                        response.Dispose();
                        throw new InvalidDataException("服务器返回了不支持的内容编码。");
                    }
                    return response;
                }
                using (response) {
                    if (response.Headers.Location is not Uri next) throw new IOException("服务器未提供有效跳转地址。");
                    address = FileAddress(new Uri(address,next).AbsoluteUri);
                }
            }
            throw new IOException("下载地址重定向次数过多。");
        }

        const long piece = 1L << 20;
        long received = 0,last = 0;
        object progress = new();
        async Task Copy(HttpResponseMessage response,long offset,long? count,long? total,CancellationToken ct) {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            byte[] buffer = new byte[65536];
            long current = 0;
            while (true) {
                deadline.CancelAfter(idleTime);
                int read = await stream.ReadAsync(buffer,deadline.Token);
                if (read == 0) break;
                if (current+read > (count ?? ToolboxDownloadLimit)) throw new InvalidDataException("文件超过预期大小或 16 GiB 限制。");
                await MeterFileDownload(read,deadline,ct);
                await RandomAccess.WriteAsync(output.SafeFileHandle,buffer.AsMemory(0,read),offset+current,ct);
                TransferMetrics.Write(read);
                current += read;
                lock (progress) {
                    received += read;
                    if (received >= last) {
                        last = received+Math.Max(262144,(total ?? 0)/200);
                        Report("下载自定义文件",0.04+0.88*received/(total is > 0 ? total.Value:received+4*piece));
                    }
                }
            }
            if (count.HasValue && count != current) throw new InvalidDataException("服务器提前断开，未保存残缺文件。");
            TransferMetrics.FileDone();
        }

        int limit = TransferParallelism(4);
        using var probe = await Open(origin,limit > 1 ? new RangeHeaderValue(0,0):null,null,token);
        if (probe.StatusCode == HttpStatusCode.PartialContent && probe.Headers.ETag is {IsWeak:false} tag &&
            probe.Content.Headers.ContentRange is {Unit:"bytes",From:0,To:0,Length:long size} && size >= 2*piece) {
            if (size > ToolboxDownloadLimit) throw new InvalidDataException("单个文件不能超过 16 GiB。");
            int count = Math.Min(limit,(int)(size/piece));
            Uri actual = probe.RequestMessage?.RequestUri ?? origin;
            probe.Dispose();
            output.SetLength(size);
            TransferMetrics.BeginBatch(count,count);
            await Parallel.ForEachAsync(Enumerable.Range(0,count),new ParallelOptions {
                MaxDegreeOfParallelism = count,CancellationToken = token
            },async (index,ct)=>{
                long start = size*index/count,end = size*(index+1)/count-1;
                using var slot = new TransferMetrics.DownloadSlot();
                using var reply = await Open(actual,new RangeHeaderValue(start,end),tag,ct);
                var range = reply.Content.Headers.ContentRange;
                if (reply.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" || range.From != start ||
                    range.To != end || range.Length != size || !tag.Equals(reply.Headers.ETag) ||
                    reply.Content.Headers.ContentLength is long length && length != end-start+1)
                    throw new InvalidDataException("服务器返回的分段或文件版本已变化，已停止合并。");
                await Copy(reply,start,end-start+1,size,ct);
            });
            if (received != size) throw new InvalidDataException("下载分段不完整。");
            return count;
        }
        // A server can ignore a Range request and return a complete 200 body.
        // Reuse it. Without a strong ETag, never assemble multiple responses.
        bool retry = probe.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable;
        if (retry) probe.Dispose();
        using var full = retry ? await Open(origin,null,null,token) : probe;
        full.EnsureSuccessStatusCode();
        long? expected = full.Content.Headers.ContentLength;
        if (full.StatusCode != HttpStatusCode.OK || expected is < 0 or > ToolboxDownloadLimit || full.Content.Headers.ContentRange != null)
            throw new InvalidDataException("服务器未返回完整文件或文件超过 16 GiB 限制。");
        TransferMetrics.BeginBatch(1);
        using (var slot = new TransferMetrics.DownloadSlot()) await Copy(full,0,expected,expected,token);
        return 1;
    }
}
