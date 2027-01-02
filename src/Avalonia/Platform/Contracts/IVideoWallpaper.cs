// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public interface IVideoWallpaper
{
    bool Available { get; }
    string UnavailableReason => "此平台暂不支持视频壁纸，已显示默认背景。请选择静态图片。";
    // BGRX pixels are borrowed only for this synchronous callback. Never retain the address.
    void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token);
}

public sealed class UnavailableVideo : IVideoWallpaper
{
    public bool Available => false;
    public void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token) =>
        throw new PlatformNotSupportedException("此平台暂不支持视频壁纸，请选择静态图片。");
}
