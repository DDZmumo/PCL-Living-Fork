// SPDX-License-Identifier: MPL-2.0
#nullable enable
using PCLCS.Applications;
using System.IO;

namespace PCL;

// Keep the WPF taskbar, ModNet file checker and loader cancellation contract out of the shared installer.
internal static partial class TerracottaComponent
{
    internal static Task<TerracottaConnection> ConnectAsync(string directory, CancellationToken token,
        Func<ModLoader.LoaderCombo<int>, CancellationToken, Task>? queueDownload = null) =>
        ConnectWithAsync(directory, token, Loader(queueDownload), (executable, version, ct) =>
            TerracottaConnection.StartAsync(directory, executable, version, ct, LauncherApplicationServices.Session.Platform));

    internal static Task<string> EnsureAsync(string directory, CancellationToken token,
        Func<ModLoader.LoaderCombo<int>, CancellationToken, Task>? queueDownload = null) =>
        EnsureWithAsync(directory, token, Loader(queueDownload));

    internal static Task<TerracottaRelease> InstallReleaseAsync(string directory, TerracottaRelease release, CancellationToken token,
        Func<ModLoader.LoaderCombo<int>, CancellationToken, Task>? queueDownload = null) =>
        InstallReleaseWithAsync(directory, release, token, Loader(queueDownload));

    private static PackageInstaller Loader(Func<ModLoader.LoaderCombo<int>, CancellationToken, Task>? queueDownload) => async (files, token) =>
    {
        var release = files.Release;
        var payload = new ModNet.NetFile(release.Sources.ToArray(), files.Archive,
            new MeloongCore.FileChecker { ActualSize = release.Size, Hash = release.ArchiveHash.ToLowerInvariant() }) {
            MaximumSizeBytes = release.Size, AllowCredentialHeaders = false
        };
        var download = new ModNet.LoaderDownload($"下载陶瓦联机 {release.Version} 安装包", [payload]) { ProgressWeight = 9, Block = true };
        ModLoader.LoaderCombo<int> task = null!;
        TerracottaRelease verified = release;
        var install = new ModLoader.LoaderTask<int, int>("校验并安装陶瓦联机组件", work =>
            verified = InstallAsync(files, work.CreateCancellationToken(), task.LockState, () => task.State == ModBase.LoadState.Loading)
                .GetAwaiter().GetResult()) { ProgressWeight = 1, Block = true, InterruptOnCancel = false };
        task = new ModLoader.LoaderCombo<int>($"下载并安装陶瓦联机 {release.Version}", [download, install]) {
            OnStateChanged = ModDownloadLib.LoaderStateChangedHintOnly
        };
        try
        {
            if (queueDownload is null) task.Start(1);
            else await queueDownload(task, token).ConfigureAwait(false);
            using CancellationTokenRegistration registration = token.Register(task.Cancel);
            await Task.Run(() => task.WaitForExit(StartIfNeeded: false)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (verified.ExecutableHash is null || verified.RuntimeHash is null)
                throw new IOException("陶瓦联机组件没有安装完成。");
            return verified;
        }
        finally
        {
            if (task.State is ModBase.LoadState.Waiting or ModBase.LoadState.Loading) task.Cancel();
            // Combo cancellation is immediate, while its children receive cancellation on a worker.
            while (download.State is ModBase.LoadState.Waiting or ModBase.LoadState.Loading)
                await Task.Delay(25).ConfigureAwait(false);
            await MmcDownloads.DrainAsync(download).ConfigureAwait(false);
            while (install.HasActiveWorkload == true) await Task.Delay(25).ConfigureAwait(false);
        }
    };
}
