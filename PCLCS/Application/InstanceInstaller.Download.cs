// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Security.Cryptography;

namespace PCLCS.Applications;

public sealed partial class InstanceInstaller {
    public static bool CanRetryDownload(Exception error, int attempt, CancellationToken token) =>
        attempt is 1 or 2 && !token.IsCancellationRequested && (error is EndOfStreamException ||
            error is HttpRequestException { StatusCode: null or >= System.Net.HttpStatusCode.InternalServerError } ||
            error is HttpIOException or OperationCanceledException);

    public async Task<string> DownloadAsync(HttpClient client, Uri url, string sha256, string name, CancellationToken token) {
        static bool Allowed(Uri address) => address.IsAbsoluteUri && address.UserInfo == "" &&
            (address.Scheme == Uri.UriSchemeHttps || address.IsLoopback && address.Scheme == Uri.UriSchemeHttp);
        if (!Allowed(url) || !Regex.IsMatch(sha256, @"\A[a-fA-F0-9]{64}\z"))
            throw new ArgumentException("下载需要 HTTPS 地址和 SHA-256 校验值。");
        token.ThrowIfCancellationRequested();
        string final = workspace.Resolve("downloads", name);
        using var lease = session.Instances.TryReserve(InstanceOperation.Install, final)
            ?? throw new IOException("下载目标正在使用。");
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        workspace.Check(final);
        var owner = DirectoryBinding.Capture(directory.FullName);
        if (File.Exists(final)) {
            using var already = File.OpenRead(final);
            if (!Digest(already, token).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("已存在内容不同的同名文件。");
            owner.Validate();
            workspace.Check(final);
            return final;
        }
        for (int attempt = 1; ; attempt++) {
            token.ThrowIfCancellationRequested();
            owner.Validate();
            var partial = workspace.Resolve("downloads", ".partial-" + Guid.NewGuid().ToString("N"));
            bool owned = false;
            try {
                using var transfer = CancellationTokenSource.CreateLinkedTokenSource(token);
                transfer.CancelAfter(TimeSpan.FromMinutes(3));
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, transfer.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri is { } redirected && !Allowed(redirected))
                    throw new InvalidDataException("下载重定向到了不安全的地址。");
                const long limit = 8L * 1024 * 1024 * 1024;
                if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载超出限制。");
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var source = await response.Content.ReadAsStreamAsync(transfer.Token).ConfigureAwait(false);
                owner.Validate();
                workspace.Check(partial);
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true)) {
                    owned = true;
                    byte[] buffer = new byte[81920];
                    int count;
                    while ((count = await source.ReadAsync(buffer, transfer.Token).ConfigureAwait(false)) != 0) {
                        if (output.Position > limit - count) throw new InvalidDataException("下载超出限制。");
                        transfer.CancelAfter(TimeSpan.FromMinutes(3));
                        digest.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), transfer.Token).ConfigureAwait(false);
                    }
                    if (response.Content.Headers.ContentLength is long size && size != output.Position)
                        throw new EndOfStreamException("下载中断。");
                }
                if (!Convert.ToHexString(digest.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载校验失败。");
                token.ThrowIfCancellationRequested();
                workspace.Validate();
                owner.Validate();
                workspace.Check(partial);
                using (var written = File.OpenRead(partial)) {
                    byte[] actual = await SHA256.HashDataAsync(written, token).ConfigureAwait(false);
                    if (!Convert.ToHexString(actual).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("下载暂存文件校验失败。");
                }
                owner.Validate();
                token.ThrowIfCancellationRequested();
                File.Move(partial, final);
                owned = false;
                return final;
            } catch (Exception ex) when (CanRetryDownload(ex, attempt, token)) {
                await Task.Delay(100 * attempt, token).ConfigureAwait(false);
            } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                throw new TimeoutException("下载超时。");
            } finally {
                if (owned) {
                    try { owner.Validate(); workspace.Check(partial); File.Delete(partial); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                        System.Diagnostics.Trace.TraceWarning("清理下载暂存文件失败 {0}: {1}", partial, error.Message);
                    }
                }
            }
        }
    }
}
