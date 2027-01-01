// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal sealed class WindowsMedia : IVideoWallpaper
{
    public bool Available => OperatingSystem.IsWindows();

    public void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        MediaVideoWorker.Run(path, edge, fps, visible, present, token);
    }
}
