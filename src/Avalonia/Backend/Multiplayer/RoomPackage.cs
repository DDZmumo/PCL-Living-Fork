// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Network;

namespace PCLLF.Desktop.Backend;

/// <summary>Windows transport for the shared installer. Only the install directory and HTTP transport are host-specific.</summary>
internal sealed class WindowsRoomComponent(string directory, HttpClient http)
{
    internal async Task<ComponentHealth> VerifyAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return await TerracottaComponent.VerifyAsync(directory, token).ConfigureAwait(false) switch
        {
            TerracottaHealth.Intact => ComponentHealth.Verified,
            TerracottaHealth.Missing => ComponentHealth.Missing,
            _ => ComponentHealth.Invalid
        };
    }

    internal Task EnsureAsync(IProgress<Transfer>? progress, CancellationToken token) =>
        TerracottaComponent.EnsureWithAsync(directory, token, Installer(progress));

    internal DesktopJobRequest EnsureJob(MultiplayerSession session)
    {
        // Selected() reconstructs the list of sources each time, so record equality alone
        // would reject a legitimate retry. A published package can also change under the same tag.
        var target = TerracottaComponent.Selected(directory);
        void Validate(TerracottaRelease current)
        {
            if (current.Version != target.Version || current.Architecture != target.Architecture ||
                current.Size != target.Size || current.ArchiveHash != target.ArchiveHash ||
                current.ExecutableHash != target.ExecutableHash || current.RuntimeHash != target.RuntimeHash ||
                !current.Sources.SequenceEqual(target.Sources))
                throw new IOException(LauncherText.Get("陶瓦联机组件已更改，请重新校验后再试。"));
        }
        return DesktopTerracotta.InstallJob(session, target.Version,
            TerracottaComponent.HasCachedComponent(directory) ? TerracottaOperation.Repair : TerracottaOperation.Install,
            (progress, ct) => TerracottaComponent.EnsureWithAsync(directory, ct, Installer(progress), Validate),
            () => Validate(TerracottaComponent.Selected(directory)));
    }

    internal Task<TerracottaConnection> ConnectAsync(Func<string, string, CancellationToken, Task<TerracottaConnection>> start,
        IProgress<Transfer>? progress, CancellationToken token) =>
        TerracottaComponent.ConnectWithAsync(directory, token, Installer(progress), start);

    internal DesktopJobRequest UpdateJob(MultiplayerSession session, RoomUpdate update) =>
        DesktopTerracotta.InstallJob(session, update.Version, TerracottaOperation.Install,
            (progress, ct) => InstallAsync(update, progress, ct),
            () =>
            {
                if (!update.CanInstall(TerracottaComponent.Selected(directory).Version))
                    throw new IOException(LauncherText.Get("当前版本不低于上游最新版"));
            });

    internal Task InstallAsync(RoomUpdate update, IProgress<Transfer>? progress, CancellationToken token)
    {
        if (!update.CanInstall(TerracottaComponent.Selected(directory).Version))
            throw new InvalidDataException("陶瓦联机更新的安装包信息无效。");
        return TerracottaComponent.InstallReleaseWithAsync(directory, update.Release.Package!, token, Installer(progress));
    }

    internal Task UseBundledAsync(CancellationToken token) => TerracottaComponent.UseBundledAsync(directory, true, token);
    internal Task UninstallAsync(CancellationToken token) => TerracottaComponent.UninstallAsync(directory, token);

    private TerracottaComponent.PackageInstaller Installer(IProgress<Transfer>? progress) => async (files, token) =>
    {
        var release = files.Release;
        for (int i = 0; i < release.Sources.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await RoomDownload.SaveAsync(http, release, files.Archive, release.Sources[i], progress, token).ConfigureAwait(false);
                break;
            }
            catch (Exception e) when (!token.IsCancellationRequested && i + 1 < release.Sources.Count &&
                e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                // The bundled release has a second independently pinned source.
                File.Delete(files.Archive);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException(LauncherText.Get("下载超时，请稍后重试。"));
            }
        }
        progress?.Report(Transfer.Phase(LauncherText.Format("正在安装陶瓦联机 {0}…", release.Version)));
        return await TerracottaComponent.InstallAsync(files, token).ConfigureAwait(false);
    };
}

internal static class RoomDownload
{
    internal static async Task SaveAsync(HttpClient http, TerracottaRelease release, string archive, string source,
        IProgress<Transfer>? progress, CancellationToken token)
    {
        using var transfer = DesktopTransfer.BeginDownload();
        using var limit = DownloadBandwidth.Shared.BeginTransfer(token, TimeSpan.FromMinutes(4));
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        int expected = checked((int)release.Size);
        if (response.Content.Headers.ContentLength is { } length && length != expected)
            throw new InvalidDataException("陶瓦联机安装包大小不符。");
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        var stage = LauncherText.Get("下载组件");
        int received = 0;
        while (true)
        {
            await limit.Checkpoint().ConfigureAwait(false);
            int count = await input.ReadAsync(buffer.AsMemory(0, limit.ReadSize(buffer.Length)), limit.Token).ConfigureAwait(false);
            if (count == 0) break;
            DesktopTransfer.Downloaded(count);
            if ((received += count) > expected) throw new InvalidDataException("陶瓦联机安装包大小不符。");
            await limit.PaceAsync(count).ConfigureAwait(false);
            await limit.Checkpoint().ConfigureAwait(false);
            await output.WriteAsync(buffer.AsMemory(0, count), limit.Token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            DesktopTransfer.Written(count);
            progress?.Report(new(received, expected, release.ArchiveName) { Stage = stage });
        }
        await limit.Checkpoint(complete: true).ConfigureAwait(false);
        if (received != expected || Convert.ToHexString(hash.GetHashAndReset()) != release.ArchiveHash)
            throw new InvalidDataException("陶瓦联机安装包的 SHA-256 校验失败。");
    }
}
