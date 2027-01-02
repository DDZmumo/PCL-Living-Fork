// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class FfmpegWallpaperTests
{
    private static byte[] Header()
    {
        var bytes = new byte[54];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
        Put(2, 54 + 2048); Put(10, 54); Put(14, 40); Put(18, 32); Put(22, 16);
        Put(26, 0x00200001); Put(34, 2048);
        return bytes;
    }

    [Fact]
    public void ValidatesDimensionsAndPixelLayoutBeforeAllocating()
    {
        var header = Header();
        Assert.Equal((32, 16, 2048), FfmpegWallpaper.Dimensions(header, 32));
        Assert.Throws<InvalidDataException>(() => FfmpegWallpaper.Dimensions(header, 30));
        Assert.Throws<InvalidDataException>(() => FfmpegWallpaper.Dimensions(header.AsSpan(1), 32));
        foreach (int offset in new[] { 0, 2, 10, 14, 18, 22, 26, 30, 34 })
        {
            var broken = Header();
            BinaryPrimitives.WriteInt32LittleEndian(broken.AsSpan(offset), int.MaxValue);
            Assert.Throws<InvalidDataException>(() => FfmpegWallpaper.Dimensions(broken, 1920));
        }
    }

    [Fact]
    public void NoPathBasedDiscoveryOrAutomaticFallbackToRemoteMedia()
    {
        IVideoWallpaper disabled = new FfmpegWallpaper("ffmpeg", "bin/ffmpeg");
        Assert.False(disabled.Available);
        Assert.Contains("FFmpeg", disabled.UnavailableReason);
        using var shown = new ManualResetEventSlim(true);
        static void Never(nint pixels, int width, int height) => Assert.Fail("Unexpected video frame");
        Assert.Throws<PlatformNotSupportedException>(() => disabled.Run("x.mp4", 1280, 30, shown, Never, default));
        var host = new FfmpegWallpaper(Environment.ProcessPath!);
        Assert.Throws<InvalidDataException>(() => host.Run("https://example.org/a.mp4", 1280, 30, shown, Never, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => host.Run("x.mp4", 4096, 30, shown, Never, default));
        Assert.Throws<OperationCanceledException>(() => host.Run("x.mp4", 1280, 30, shown, Never, new(true)));
    }
}
