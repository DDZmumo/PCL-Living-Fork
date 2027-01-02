// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Headers;
using PCLCS;

namespace PCLLF.Desktop.Backend;

// User-initiated "下载自定义文件" is separate from the launcher's trusted, hash-checked install pipeline.
public sealed class ToolboxDownload(HttpClient client)
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15), MaxAutomaticRedirections = 5, UseCookies = false
    }) { Timeout = TimeSpan.FromMinutes(2) };
    public static readonly ToolboxDownload Shared = new(Http);
    public static string Target(string folder, string filename)
    {
        if (!Path.IsPathFullyQualified(folder) || File.Exists(folder) || folder.Any(char.IsControl))
            throw new IOException("请选择有效的保存文件夹。");
        var error = LegacyToolboxDownloadSession.ValidateName(filename);
        if (!string.IsNullOrEmpty(error)) throw new IOException(error);
        return LibraryFiles.Child(folder, LibraryFiles.Leaf(filename));
    }

    // Only the exact file shown to the user can be replaced. Ordinary downloads
    // and retries without a confirmation still use a non-overwriting move.
    public sealed record Replacement(string Path, long Size, DateTime Modified, DateTime Created)
    {
        public static Replacement? Inspect(string path)
        {
            var file = new FileInfo(path);
            if (file.LinkTarget != null || Directory.Exists(path))
                throw new IOException("保存位置存在同名文件夹或链接。");
            if (!file.Exists) return null;
            CloneService.NoLinks(path);
            return new(file.FullName, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
    }

    public async Task Save(string url, string folder, string name, int workers, IProgress<Transfer> progress,
        CancellationToken token, Replacement? replace = null)
    {
        var address = LegacyToolboxDownloadSession.ParseUrl(url);
        var path = Target(folder, name);
        if (Replacement.Inspect(path) != replace) throw new IOException("目标文件已存在或发生变化，请重新确认。");
        Directory.CreateDirectory(folder);
        var stage = Path.Combine(folder, ".livingpcl-download-" + Guid.NewGuid().ToString("N"));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = linked.Token;
        bool created = false;
        try
        {
            await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, true))
            {
                created = true;
                progress.Report(new(0, 0, name) { Stage = "下载文件", RemainingFiles = 1 });
                using var reader = new DesktopTransfer.Reader();
                using var request = DesktopTransfer.BeginDownload();
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.StatusCode == HttpStatusCode.PartialContent) throw new IOException("服务器仅返回了部分文件。");
                long? length = response.Content.Headers.ContentLength;
                long total = 0;
                int last = -1;
                var gate = new object();
                async Task Write(HttpContent content, long offset, long? expected)
                {
                    await using var input = await content.ReadAsStreamAsync(ct);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var buffer = new byte[65536];
                    long received = 0;
                    while (true)
                    {
                        await reader.Checkpoint(ct).ConfigureAwait(false);
                        timeout.CancelAfter(TimeSpan.FromMinutes(1));
                        int n = await input.ReadAsync(buffer, timeout.Token);
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        await reader.Checkpoint(ct).ConfigureAwait(false);
                        if (n == 0) break;
                        DesktopTransfer.Downloaded(n);
                        if (received + n > expected) throw new IOException("下载内容超过声明长度。");
                        await RandomAccess.WriteAsync(output.SafeFileHandle, buffer.AsMemory(0, n), offset + received, ct);
                        DesktopTransfer.Written(n);
                        received += n;
                        lock (gate)
                        {
                            total += n;
                            int percent = length > 0 ? (int)(100d * total / length.Value) : 0;
                            if (percent == last) continue;
                            last = percent;
                            progress.Report(new(percent, length > 0 ? 100 : 0, name) { RemainingFiles = 1, Stage = "下载文件" });
                        }
                    }
                    if (expected.HasValue && received != expected) throw new IOException("文件未完整下载。");
                }

                int count = Math.Clamp(workers, 1, 4);
                // Split only when every range can be bound to the same strong entity tag.
                if (length is >= 8 * 1024 * 1024 && count > 1 && response.Headers.AcceptRanges.Contains("bytes") &&
                    response.Headers.ETag is { IsWeak: false } tag && response.Content.Headers.ContentEncoding.Count == 0)
                {
                    response.Dispose();
                    request?.Dispose();
                    var pool = new DesktopTransfer.DownloadPool(count);
                    async Task Range(int i)
                    {
                        try
                        {
                            long size = length.Value / count;
                            long start = size * i, end = i == count - 1 ? length.Value - 1 : start + size - 1;
                            using var part = new HttpRequestMessage(HttpMethod.Get, address);
                            part.Headers.Range = new RangeHeaderValue(start, end);
                            part.Headers.IfMatch.Add(tag);
                            using var slot = pool.Begin();
                            using var reply = await client.SendAsync(part, HttpCompletionOption.ResponseHeadersRead, ct);
                            var range = reply.Content.Headers.ContentRange;
                            if (reply.StatusCode != HttpStatusCode.PartialContent || range?.From != start || range.To != end ||
                                range.Length != length || reply.Headers.ETag != null && !reply.Headers.ETag.Equals(tag) ||
                                reply.Content.Headers.ContentEncoding.Count != 0)
                                throw new IOException("服务器返回的分段与原文件不匹配。");
                            await Write(reply.Content, start, end - start + 1);
                        }
                        catch { linked.Cancel(); throw; }
                    }
                    await Task.WhenAll(Enumerable.Range(0, count).Select(Range));
                }
                else
                {
                    await Write(response.Content, 0, length);
                    request?.Dispose();
                }
                await reader.CompleteAsync(ct).ConfigureAwait(false);
                await output.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            if (replace == null) File.Move(stage, path, false);
            else
            {
                if (Replacement.Inspect(path) != replace)
                    throw new IOException("下载期间目标文件已发生变化，未替换原文件。");
                ct.ThrowIfCancellationRequested();
                File.Replace(stage, path, null);
            }
            created = false;
        }
        finally { if (created) File.Delete(stage); }
    }
}
