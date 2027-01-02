// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PCLLF.Wpf.Glass;

/// <summary>One private, frozen CPU background per visible report. Never cache the report in the wallpaper pool.</summary>
internal sealed class SceneSnapshot {
    private static readonly DependencyProperty PendingProperty = DependencyProperty.RegisterAttached(
        "Pending", typeof(SceneSnapshot), typeof(SceneSnapshot));
    private readonly CancellationTokenSource _stop = new();
    private readonly BitmapSource _raw;
    private BitmapSource? _blurred;

    private SceneSnapshot(BitmapSource raw) => _raw = raw;

    internal static void Update(Image image, bool cpu, double radius) {
        if (image.GetValue(PendingProperty) is SceneSnapshot previous) {
            bool current = ReferenceEquals(image.Source, previous._raw) || ReferenceEquals(image.Source, previous._blurred);
            if (cpu && current) return;
            Release(image);
            if (current) image.Source = previous._raw;
        }
        if (!cpu || image.Source is not BitmapSource { IsFrozen: true } bitmap ||
            bitmap.Format != PixelFormats.Pbgra32 || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 ||
            (long)bitmap.PixelWidth * bitmap.PixelHeight > GlassBackdropSampling.MaxPixels) return;
        var next = new SceneSnapshot(bitmap);
        image.SetValue(PendingProperty, next);
        image.Unloaded += OnUnloaded;
        _ = next.PrepareAsync(image, radius);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs args) => Release((Image)sender);
    internal static void Release(Image image) {
        if (image.GetValue(PendingProperty) is not SceneSnapshot pending) return;
        image.Unloaded -= OnUnloaded;
        image.ClearValue(PendingProperty);
        pending._stop.Cancel();
        pending._stop.Dispose();
    }

    private async Task PrepareAsync(Image image, double radius) {
        var token = _stop.Token;
        try {
            var result = await PCLCS.UiComputation.RunAsync(ct => Blur(_raw, radius, ct), token).ConfigureAwait(false);
            if (token.IsCancellationRequested || image.Dispatcher.HasShutdownStarted) return;
            await image.Dispatcher.InvokeAsync(() => {
                if (ReferenceEquals(image.GetValue(PendingProperty), this) && ReferenceEquals(image.Source, _raw)) {
                    _blurred = result;
                    image.Source = result;
                }
            }, DispatcherPriority.Render, token).Task.ConfigureAwait(false);
        } catch (OperationCanceledException) {
            // Closing or replacing a message invalidates this work, including a queued publish.
        } catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException or
            OutOfMemoryException or System.Runtime.InteropServices.ExternalException) {
            UiEffectDiagnostics.Report(UiEffectFailure.Snapshot, error);
            // Keep the unchanged background and the readable scrim. Do not retry every animation tick.
        }
    }

    private static BitmapSource Blur(BitmapSource source, double radius, CancellationToken token) =>
        WallpaperBlurCache.FilterPrivate(source, radius, token);
}
