// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PCLLF.Desktop.Platform;
using SkiaSharp;

namespace PCLLF.Modern;

internal sealed class MediaWallpaper : IDisposable
{
    private readonly MainWindow window;
    private readonly Workbench vm;
    private readonly Action<WriteableBitmap?, WriteableBitmap?> onFrame;
    private WriteableBitmap? sharp, frost;
    private Session? current;
    private readonly SemaphoreSlim decoder = new(1, 1);
    private bool closed, sleeping, resume;

    private sealed class Session
    {
        public readonly CancellationTokenSource Stop = new();
        public readonly ManualResetEventSlim Visible = new(false);
    }

    public static bool IsVideo(string? path) => MediaVideo.IsVideo(path);

    public MediaWallpaper(MainWindow window, Workbench vm, Action<WriteableBitmap?, WriteableBitmap?> onFrame)
    {
        this.window = window;
        this.vm = vm;
        this.onFrame = onFrame;
        window.PropertyChanged += StateChanged;
    }

    public void Dispose()
    {
        closed = true;
        window.PropertyChanged -= StateChanged;
        Stop();
    }

    private void StateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        if (!sleeping && window.IsVisible && window.WindowState != WindowState.Minimized) current?.Visible.Set();
        else current?.Visible.Reset();
    }

    internal void SetSleeping(bool value)
    {
        sleeping = value;
        UpdateVisibility();
        if (!value && resume)
        {
            resume = false;
            if (vm.BackgroundPath is { } path && IsVideo(path) && !closed) Start(path);
        }
    }

    internal void ReleasePausedResources(bool hidden)
    {
        if (!sleeping || closed) return;
        resume |= current != null;
        current?.Stop.Cancel();
        current = null;
        // A still frame remains visible behind the game until focus returns.
        if (hidden) Stop();
    }

    private void Stop()
    {
        resume = false;
        current?.Stop.Cancel();
        current = null;
        sharp?.Dispose();
        frost?.Dispose();
        sharp = frost = null;
    }

    public bool Refresh()
    {
        Stop();
        if (closed || vm.BackgroundPath is not { } path || !IsVideo(path)) return false;
        if (!vm.Services.Video.Available)
        {
            vm.Notify(vm.Services.Video.UnavailableReason);
            return false;
        }
        Start(path);
        return true;
    }

    private void Start(string path)
    {
        current = new Session();
        UpdateVisibility();
        _ = PlayAsync(current, path, vm.Data.VisualMode);
    }

    private async Task PlayAsync(Session session, string path, int mode)
    {
        var token = session.Stop.Token;
        bool entered = false;
        try
        {
            // Cancellation is only a request. Wait for the previous decoder's
            // worker and borrowed frame to retire, skipping superseded sources.
            await decoder.WaitAsync(token);
            entered = true;
            await Task.Run(() =>
            {
                var (edge, fps, preview) = mode switch { 0 => (1920, 60, 320), 2 => (960, 1, 0), _ => (1280, 30, 224) };
                using var blur = preview == 0 ? null : SKImageFilter.CreateBlur(preview / 85f, preview / 85f, SKShaderTileMode.Clamp);
                using var paint = blur == null ? null : new SKPaint { ImageFilter = blur };
                using var scratch = new FrostBuffers();
                vm.Services.Video.Run(path, edge, fps, session.Visible, (address, w, h) =>
                {
                    using var source = new SKPixmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), address, w * 4);
                    using var sample = paint == null ? null : scratch.Blur(source, preview, paint);
                    // A borrowed map is valid until the worker receives its next request.
                    // Synchronous handoff bounds pending frames to one, even under sustained input.
                    Dispatcher.UIThread.Invoke(() =>
                    {
                        if (current != session || token.IsCancellationRequested || sleeping || !session.Visible.IsSet) return;
                        Upload(source, ref sharp);
                        if (sample != null) Upload(sample, ref frost);
                        onFrame(sharp, frost);
                        if (mode == 2) session.Stop.Cancel(); // keep just the poster frame in performance mode
                    }, DispatcherPriority.Background, token);
                }, token);
            }, token);
        }
        catch (Exception error)
        {
            if (current != session || token.IsCancellationRequested) return;
            Stop();
            onFrame(null, null);
            var reason = error is TimeoutException ? "视频解码超时" : "无法解码这段视频";
            vm.Notify(reason + "，已恢复默认背景。请尝试 H.264 编码的 MP4 或静态图片。");
        }
        finally
        {
            if (current == session) current = null;
            session.Stop.Dispose();
            session.Visible.Dispose();
            if (entered) decoder.Release();
        }
    }

    // One pair of low-resolution worker buffers per decoder. The synchronous
    // UI upload finishes before the next frame is allowed to overwrite them.
    private sealed class FrostBuffers : IDisposable
    {
        private SKBitmap? reduced, result;
        public SKPixmap Blur(SKPixmap source, int edge, SKPaint paint)
        {
            double scale = Math.Min(1, (double)edge / Math.Max(source.Width, source.Height));
            var info = new SKImageInfo(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)),
                SKColorType.Bgra8888, SKAlphaType.Opaque);
            if (reduced == null || result == null || reduced.Width != info.Width || reduced.Height != info.Height)
            {
                Dispose();
                reduced = new SKBitmap(info);
                result = new SKBitmap(info);
            }
            using var pixels = reduced.PeekPixels();
            if (!source.ScalePixels(pixels, new SKSamplingOptions(SKFilterMode.Linear))) throw new IOException("无法缩放视频帧。");
            reduced.NotifyPixelsChanged();
            using var canvas = new SKCanvas(result);
            canvas.DrawBitmap(reduced, 0, 0, paint);
            return result.PeekPixels();
        }

        public void Dispose()
        {
            reduced?.Dispose();
            result?.Dispose();
            reduced = result = null;
        }
    }

    private static void Upload(SKPixmap image, ref WriteableBitmap? target)
    {
        var size = new PixelSize(image.Width, image.Height);
        if (target == null || target.PixelSize != size)
        {
            target?.Dispose();
            target = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }
        using var output = target.Lock();
        if (!image.ReadPixels(image.Info, output.Address, output.RowBytes)) throw new IOException("无法绘制视频帧。");
    }
}
