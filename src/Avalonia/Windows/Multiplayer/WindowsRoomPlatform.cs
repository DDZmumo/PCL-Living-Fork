// SPDX-License-Identifier: MPL-2.0
using PCL;
using PCLCS.Applications;
using PCLCS.Network;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal sealed class WindowsRoomPlatform(PCLCS.Platform.ILauncherPlatform platform) : IRoomUpdates
{
    private static string DirectoryPath => Path.Combine(DesktopPaths.Data, "Terracotta");
    public string Version => TerracottaComponent.Version;
    public bool Cached => TerracottaComponent.HasCachedComponent(DirectoryPath);
    public string SelectedVersion => TerracottaComponent.Selected(DirectoryPath).Version;
    public Task<ComponentHealth> VerifyAsync(CancellationToken token) => WindowsComponent.VerifyAsync(token);
    public Task InstallAsync(CancellationToken token, IProgress<Transfer>? progress) =>
        WindowsComponent.EnsureAsync(progress, token);
    public DesktopJobRequest EnsureJob(MultiplayerSession session) => WindowsComponent.EnsureJob(session);
    public DesktopJobRequest UpdateJob(MultiplayerSession session, RoomUpdate update) => WindowsComponent.UpdateJob(session, update);

    public Task<TerracottaConnection> StartAsync(CancellationToken token, IProgress<Transfer>? progress) =>
        WindowsComponent.ConnectAsync((executable, version, ct) =>
            TerracottaConnection.StartAsync(Path.Combine(DesktopPaths.Runtime, "Terracotta"), executable, version, ct, platform),
            progress, token);

    private static readonly Lazy<WindowsRoomComponent> Provider = new(() => new(DirectoryPath, new HttpClient(
        new SafeRedirectHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(12) })) { Timeout = Timeout.InfiniteTimeSpan }));
    private static WindowsRoomComponent WindowsComponent => Provider.Value;

    public async Task<RoomUpdate> CheckUpdatesAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return new(await TerracottaUpdates.CheckAsync(deadline.Token).ConfigureAwait(false));
    }

    public Task UseBundledAsync(CancellationToken token) => WindowsComponent.UseBundledAsync(token);
    public Task UninstallAsync(CancellationToken token) => WindowsComponent.UninstallAsync(token);
}
