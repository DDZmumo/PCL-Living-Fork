// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using PCLCS;
using PCLCS.Network;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// Saving an archive never registers a runtime or executes a downloaded file.
public static partial class JavaSettingsDownloads
{
    private static readonly HttpClient Client = new(new SafeRedirectHandler(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    })) { Timeout = TimeSpan.FromSeconds(40) };
    public static JavaRuntimeCatalog Catalog { get; } = new(Client);

    public static string Extension => DesktopTarget.Current.Archive;
    private static string SystemName => DesktopTarget.Current.Linux ? "linux" : "macos";

    public static Task<IReadOnlyList<JavaRuntimePackage>> SearchAsync(int major, string architecture,
        string? distribution, string? packageType, CancellationToken token) =>
        DesktopTarget.Current.Windows ? Catalog.SearchAsync(major, architecture, distribution, packageType, token) :
            Catalog.SearchUnixArchivesAsync(SystemName, major, architecture, distribution, packageType, token);

    public static async Task Save(JavaRuntimePackage package, string path, IProgress<Transfer> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || !path.EndsWith("." + Extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"请选择 .{Extension} 文件。");
        if (Path.Exists(path)) throw new IOException("目标文件已存在，请选择其他名称。");
        var archive = DesktopTarget.Current.Windows
            ? await Catalog.ResolveAsync(package, token).ConfigureAwait(false)
            : await Catalog.ResolveUnixArchiveAsync(SystemName, package, token).ConfigureAwait(false);
        await DownloadArchiveAsync(package, archive, path, progress, token).ConfigureAwait(false);
    }

    private static async Task DownloadArchiveAsync(JavaRuntimePackage package, JavaRuntimeArchive archive,
        string path, IProgress<Transfer> progress, CancellationToken token)
    {
        var uri = archive.DownloadUri;
        if (uri is not { Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true })
            throw new InvalidDataException("Java 安装包地址无效。");
        progress.Report(Transfer.Phase("正在下载 Java…"));
        using var request = DesktopTransfer.BeginDownload();
        using var limit = DownloadBandwidth.Shared.BeginTransfer(token, TimeSpan.FromMinutes(6));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != "https") throw new IOException("Java 安装包地址无效。");
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        long expected = response.Content.Headers.ContentLength ?? package.Size;
        if (package.Size > 0 && expected != package.Size) throw new InvalidDataException("安装包大小与目录不符。");
        await SaveVerified(input, path, expected, archive.Sha512 ?? archive.Sha256, progress, limit.Token, limit).ConfigureAwait(false);
    }

    internal static async Task SaveVerified(Stream input, string path, long expected, string digest,
        IProgress<Transfer> progress, CancellationToken token, DownloadBandwidth.TransferBudget? budget = null)
    {
        const int limit = 768 * 1024 * 1024;
        if (expected is < 0 or > limit || digest.Length is not (64 or 128)) throw new InvalidDataException("安装包信息无效。");
        using var hash = IncrementalHash.CreateHash(digest.Length == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA512);
        string partial = Path.Combine(Path.GetDirectoryName(path)!, ".java-" + Guid.NewGuid().ToString("N") + ".partial");
        bool owns = false;
        try
        {
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                owns = true;
                byte[] buffer = new byte[65536];
                int total = 0;
                while (true)
                {
                    if (budget != null) await budget.Checkpoint().ConfigureAwait(false);
                    int count = await input.ReadAsync(buffer.AsMemory(0, budget?.ReadSize(buffer.Length) ?? buffer.Length), token).AsTask().WaitAsync(TimeSpan.FromSeconds(45), token).ConfigureAwait(false);
                    if (count == 0) break;
                    DesktopTransfer.Downloaded(count);
                    total += count;
                    if (total > limit || expected > 0 && total > expected) throw new InvalidDataException("安装包超出大小限制。");
                    if (budget != null)
                    {
                        await budget.PaceAsync(count).ConfigureAwait(false);
                        await budget.Checkpoint().ConfigureAwait(false);
                    }
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    DesktopTransfer.Written(count);
                    progress.Report(new(total, (int)expected, "正在下载 Java…") { Stage = "正在下载 Java…" });
                }
                if (budget != null) await budget.Checkpoint(complete: true).ConfigureAwait(false);
                if (total == 0 || expected > 0 && total != expected ||
                    !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包校验失败。");
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, path);
            owns = false;
        }
        finally { if (owns) File.Delete(partial); }
    }
}
