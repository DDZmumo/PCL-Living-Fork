// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCLLF.Desktop.Platform;

/// <summary>A host-selected system decoder. No PATH lookup, shell, player window or audio track.</summary>
public sealed class FfmpegWallpaper(params string[] candidates) : IVideoWallpaper
{
    private readonly SemaphoreSlim session = new(1, 1);
    private string? Executable => candidates.FirstOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path));
    public bool Available => Executable != null;
    public string UnavailableReason => "未找到系统 FFmpeg，已显示默认背景。可安装 FFmpeg 或选择静态图片。";

    private static ProcessStartInfo Command(string executable, string path, int edge, int fps)
    {
        if (edge is < 2 or > 1920 || fps is < 1 or > 60) throw new ArgumentOutOfRangeException();
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || new FileInfo(path).Length <= 0)
            throw new InvalidDataException("请选择本机视频。");
        // Pin the demuxer. In particular an HLS/concat playlist disguised as
        // an MP4 must never instruct the decoder to load additional resources.
        string demuxer = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" or ".mov" or ".m4v" => "mov",
            ".mkv" or ".webm" => "matroska",
            ".avi" => "avi", ".wmv" => "asf",
            _ => throw new InvalidDataException("此视频容器不受支持。")
        };
        // FFmpeg's BMP rows run bottom-up. Flip once in the pipeline to
        // deliver top-down BGRX with a self-describing, bounded frame header.
        string filters = FormattableString.Invariant(
            $"fps={fps},scale='min({edge},iw)':'min({edge},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,vflip");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList =
            {
                "-nostdin", "-v", "error", "-stream_loop", "-1", "-threads", "2", "-max_pixels", "16777216",
                "-protocol_whitelist", "file", "-f", demuxer, "-i", path,
                "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", filters, "-threads", "1",
                "-pix_fmt", "bgra", "-c:v", "bmp", "-f", "image2pipe", "pipe:1"
            }
        };
        start.Environment.Remove("FFREPORT");
        return start;
    }

    public void Run(string path, int edge, int fps, ManualResetEventSlim visible,
        Action<nint, int, int> present, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = Command(Executable ?? throw new PlatformNotSupportedException(UnavailableReason), path, edge, fps);
        session.Wait(token);
        try
        {
            visible.Wait(token);
            using var child = Process.Start(start) ?? throw new IOException("无法启动视频解码器。");
            void Stop()
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            using var stop = token.Register(Stop);
            using var timeout = new CancellationTokenSource();
            using var abort = timeout.Token.Register(Stop);
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var pipe = child.StandardOutput.BaseStream;
            TimeSpan period = TimeSpan.FromSeconds(1d / fps);
            Span<byte> header = stackalloc byte[54];
            byte[]? pixels = null;
            try
            {
                while (true)
                {
                    // Let the pipe back up while hidden. The timeout only
                    // covers actual reads, never a paused or busy UI.
                    visible.Wait(token);
                    long frame = Stopwatch.GetTimestamp();
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    pipe.ReadExactly(header);
                    var (width, height, size) = Dimensions(header, edge);
                    if (pixels == null || pixels.Length < size)
                        pixels = GC.AllocateUninitializedArray<byte>(size, pinned: true);
                    pipe.ReadExactly(pixels.AsSpan(0, size));
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    timeout.Token.ThrowIfCancellationRequested();
                    visible.Wait(token);
                    present(Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), width, height);
                    GC.KeepAlive(pixels);
                    var delay = period - Stopwatch.GetElapsedTime(frame);
                    if (delay > TimeSpan.Zero) token.WaitHandle.WaitOne(delay);
                    token.ThrowIfCancellationRequested();
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            catch (Exception error) when (timeout.IsCancellationRequested) { throw new TimeoutException("视频解码超时。", error); }
            finally
            {
                Stop();
                if (child.WaitForExit(2000))
                {
                    try { errors.GetAwaiter().GetResult(); }
                    catch (IOException) { }
                }
            }
        }
        finally { session.Release(); }
    }

    internal static (int Width, int Height, int Bytes) Dimensions(ReadOnlySpan<byte> header, int edge)
    {
        static int Number(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32LittleEndian(data);
        if (header.Length != 54 || header[0] != 'B' || header[1] != 'M' || Number(header[10..]) != 54 ||
            Number(header[14..]) != 40 || Number(header[26..]) != 0x00200001 || Number(header[30..]) != 0)
            throw new InvalidDataException("无效的视频帧格式。");
        int width = Number(header[18..]), height = Number(header[22..]);
        if (width <= 0 || height <= 0 || width > edge || height > edge || edge > 1920 ||
            Number(header[2..]) != 54 + width * height * 4 || Number(header[34..]) != width * height * 4)
            throw new InvalidDataException("视频帧尺寸无效。");
        return (width, height, width * height * 4);
    }
}
