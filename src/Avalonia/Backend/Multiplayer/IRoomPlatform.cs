// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

/// <summary>The host chooses a supported package and owns the native connection.</summary>
public interface IRoomPlatform
{
    string Version { get; }
    bool Cached { get; }
    Task<ComponentHealth> VerifyAsync(CancellationToken token);
    Task InstallAsync(CancellationToken token, IProgress<Transfer>? progress);
    Task<TerracottaConnection> StartAsync(CancellationToken token, IProgress<Transfer>? progress);
}

public interface IRoomUpdates : IRoomPlatform
{
    string SelectedVersion { get; }
    Task<RoomUpdate> CheckUpdatesAsync(CancellationToken token);
    Task UseBundledAsync(CancellationToken token);
    Task UninstallAsync(CancellationToken token);
    DesktopJobRequest EnsureJob(MultiplayerSession session);
    DesktopJobRequest UpdateJob(MultiplayerSession session, RoomUpdate update);
}
