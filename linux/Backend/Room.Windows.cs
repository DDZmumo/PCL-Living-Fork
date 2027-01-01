// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Network;

namespace PCLLF.Desktop.Backend;

/// <summary>Only a release returned by the shared upstream checker can be passed back for installation.</summary>
public sealed class RoomUpdate
{
    internal TerracottaUpstream Release { get; }
    internal RoomUpdate(TerracottaUpstream release) => Release = release;
    public string Version => Release.Version;
    public string Page => Release.Page;
    public DateTimeOffset? Published => Release.Published;
    public string Notes => Release.Notes;
    public string? Unavailable => Release.Unavailable;
    public bool IsNewerThan(string version) => Release.IsNewerThan(version);
    public bool CanInstall(string version) => Release.Package != null && IsNewerThan(version);
}

public static partial class DesktopTerracotta
{
    private static readonly Lazy<WindowsRoomComponent> Provider = new(() => new(DirectoryPath, new HttpClient(
        new SafeRedirectHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(12) })) { Timeout = Timeout.InfiniteTimeSpan }));
    private static WindowsRoomComponent WindowsComponent => Windows ? Provider.Value : throw new PlatformNotSupportedException();

    public static async Task<RoomUpdate> CheckUpdatesAsync(CancellationToken token)
    {
        if (!Windows) throw new PlatformNotSupportedException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return new(await TerracottaUpdates.CheckAsync(deadline.Token).ConfigureAwait(false));
    }

    public static Task UseBundledAsync(CancellationToken token) => WindowsComponent.UseBundledAsync(token);
    public static Task UninstallAsync(CancellationToken token) => WindowsComponent.UninstallAsync(token);

    public static DesktopJobRequest ComponentJob(MultiplayerSession session, RoomUpdate? update = null, bool enable = false)
    {
        if (update != null) return WindowsComponent.UpdateJob(session, update);
        if (!enable && Windows) return WindowsComponent.EnsureJob(session);
        if (!enable) return InstallJob(session, SelectedVersion, Cached ? TerracottaOperation.Repair : TerracottaOperation.Install,
            (progress, ct) => InstallAsync(ct, progress));

        return new(LauncherText.Get("启用陶瓦联机"), async (progress, token) =>
        {
            progress.Report(Transfer.Phase(LauncherText.Get("正在校验组件文件…")));
            var result = await session.EnableAsync(ct => StartAsync(ct, progress), token).ConfigureAwait(false);
            CheckResult(session, result, token);
        });
    }

    // Retried jobs re-enter Core's admission gate. Never retain the page or a retired cancellation handle.
    internal static DesktopJobRequest InstallJob(MultiplayerSession session, string version, TerracottaOperation operation,
        Func<IProgress<Transfer>, CancellationToken, Task> install, Action? validate = null) =>
        new(LauncherText.Format("安装陶瓦联机 {0}", version), async (progress, token) =>
        {
            token.ThrowIfCancellationRequested();
            validate?.Invoke();
            progress.Report(Transfer.Phase(LauncherText.Get("正在校验组件文件…")));
            bool committed = false;
            var result = await session.ChangeComponentAsync(operation, async ct =>
            {
                await install(progress, ct).ConfigureAwait(false);
                committed = true;
            }, leaveRoom: false, token: token, validate: validate).ConfigureAwait(false);
            if (!committed) CheckResult(session, result, token);
        });

    private static void CheckResult(MultiplayerSession session, TerracottaResult result, CancellationToken token)
    {
        if (result == TerracottaResult.Succeeded) return;
        token.ThrowIfCancellationRequested();
        throw new IOException(result == TerracottaResult.Rejected ? LauncherText.Get("请先退出房间") :
            LauncherText.Get(session.ReadSnapshot().Failure?.Message ?? "操作已取消，可以重试。"));
    }
}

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
                await DownloadAsync(files, release.Sources[i], progress, token).ConfigureAwait(false);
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

    private async Task DownloadAsync(TerracottaComponent.PackageFiles files, string source, IProgress<Transfer>? progress,
        CancellationToken token)
    {
        using var transfer = DesktopTransfer.BeginDownload();
        using var limit = DownloadBandwidth.Shared.BeginTransfer(token, TimeSpan.FromMinutes(4));
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        int expected = checked((int)files.Release.Size);
        if (response.Content.Headers.ContentLength is { } length && length != expected)
            throw new InvalidDataException("陶瓦联机安装包大小不符。");
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output = new FileStream(files.Archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        var stage = LauncherText.Get("下载组件");
        int received = 0, count;
        while ((count = await input.ReadAsync(buffer.AsMemory(0, limit.ReadSize(buffer.Length)), limit.Token).ConfigureAwait(false)) != 0)
        {
            DesktopTransfer.Downloaded(count);
            if ((received += count) > expected) throw new InvalidDataException("陶瓦联机安装包大小不符。");
            await limit.PaceAsync(count).ConfigureAwait(false);
            await output.WriteAsync(buffer.AsMemory(0, count), limit.Token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            DesktopTransfer.Written(count);
            progress?.Report(new(received, expected, files.Release.ArchiveName) { Stage = stage });
        }
        if (received != expected || Convert.ToHexString(hash.GetHashAndReset()) != files.Release.ArchiveHash)
            throw new InvalidDataException("陶瓦联机安装包的 SHA-256 校验失败。");
    }
}
