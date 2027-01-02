// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal sealed class WindowsMedia : IVideoWallpaper
{
    public bool Available => OperatingSystem.IsWindows() &&
        File.Exists(Path.Combine(Environment.SystemDirectory, "mfplat.dll")) &&
        File.Exists(Path.Combine(Environment.SystemDirectory, "mfreadwrite.dll"));
    public string UnavailableReason => "未找到 Windows Media Foundation，已使用静态背景。";

    public void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !Available) throw new PlatformNotSupportedException(UnavailableReason);
        MediaVideoWorker.Run(path, edge, fps, visible, present, token);
    }
}
