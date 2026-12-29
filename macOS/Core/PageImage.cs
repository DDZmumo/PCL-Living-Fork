// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Mac;

internal static partial class Host {
    // A remote card can't cause a request just by appearing. The explicit
    // action has a separate, headerless transport with no redirects.
    private static async Task<byte[]> PageImage(string source,HttpClient publicClient,CancellationToken token) {
        const int maximum=6*1024*1024;
        var url=PageURL(source);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Accept.ParseAdd("image/png, image/jpeg, image/gif, image/webp");
        using var result=await publicClient.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        result.EnsureSuccessStatusCode();
        if (result.Content.Headers.ContentLength>maximum || result.Content.Headers.ContentType?.MediaType?.ToLowerInvariant()
            is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp"))
            throw new IOException("请选择小于 6 MiB 的 PNG、JPEG、WebP 或 GIF 图片。");
        using var bytes=new MemoryStream();
        await using var stream=await result.Content.ReadAsStreamAsync(timeout.Token);
        byte[] buffer=new byte[32768];
        while (true) {
            int read=await stream.ReadAsync(buffer,timeout.Token);
            if (read==0) break;
            if (bytes.Length+read>maximum) throw new IOException("图片过大。");
            bytes.Write(buffer,0,read);
        }
        var data=bytes.ToArray();
        if (data.Length==0) throw new IOException("图片数据为空。");
        return data;
    }
}
