// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCLLF.Wpf.Glass;

/// <summary>Only the background is downsampled. Foreground text, input and clipping stay in DIPs.</summary>
public static class GlassBackdropSampling
{
    // Scroll clips are normally ancestors. Avoid a general visual-to-visual transform and
    // descendant bounds queries on every layout. Unknown effects retain WPF's mapping.
    public static Rect ViewportBounds(Visual item, Visual viewport, Rect bounds) =>
        GlassSurface.TryToAncestor(item, viewport, out var matrix)
            ? Rect.Transform(bounds, matrix) : item.TransformToVisual(viewport).TransformBounds(bounds);

    public static Rect MapBounds(Visual item, Visual target, Rect bounds) {
        if (item.FindCommonVisualAncestor(target) is Visual common &&
            GlassSurface.TryToAncestor(item, common, out var from) &&
            GlassSurface.TryToAncestor(target, common, out var to) && to.HasInverse) {
            to.Invert();
            return Rect.Transform(bounds, from * to);
        }
        return item.TransformToVisual(target).TransformBounds(bounds);
    }

    public static Rect VisibleContentBounds(Visual content, FrameworkElement viewport) {
        var bounds = new Rect(viewport.RenderSize);
        if (!GlassSurface.TryToAncestor(content, viewport, out var matrix) || !matrix.HasInverse)
            return viewport.TransformToVisual(content).TransformBounds(bounds);
        matrix.Invert();
        return Rect.Transform(bounds, matrix);
    }

    internal const int MaxPixels = 2_000_000;

    private static bool Enabled(string key) => AppContext.TryGetSwitch(key, out bool enabled) && enabled;
    private static readonly bool FullSize = Enabled("PCLLF.Rendering.FullSizeSnapshot");
    private static readonly bool Reduced = Enabled("PCLLF.Rendering.SmallSnapshot");
    private static readonly bool LegacyCards = Enabled("PCLLF.Rendering.LegacyCardFrost");
    private static readonly bool FailShared = Enabled("PCLLF.Rendering.FailSharedFrost");

    public static BitmapSource Capture(FrameworkElement target)
    {
        var size = target.RenderSize;
        var (width, height) = CaptureSize(size, VisualTreeHelper.GetDpi(target), FullSize ? 1 : Reduced ? .35 : .5);
        var image = new RenderTargetBitmap(width, height, 96 * width / size.Width, 96 * height / size.Height, PixelFormats.Pbgra32);
        return CaptureVisual(target, size, image);
    }

    internal static (int Width, int Height) CaptureSize(Size size, DpiScale dpi, double factor) {
        if (size.Width <= 0 || size.Height <= 0 || !double.IsFinite(size.Width + size.Height))
            throw new ArgumentOutOfRangeException(nameof(size));
        double w = size.Width * dpi.DpiScaleX, h = size.Height * dpi.DpiScaleY;
        // Keep small dialogs at native resolution. Bound the temporary render target on large displays.
        double scale = size.Width * size.Height <= 180_000 ? 1 : factor;
        scale = Math.Min(scale, Math.Min(4096 / Math.Max(w, h), Math.Sqrt(MaxPixels / (w * h))));
        int width = Math.Clamp((int)Math.Ceiling(w * scale), 1, 4096);
        int height = Math.Clamp((int)Math.Ceiling(h * scale), 1, Math.Min(4096, MaxPixels / width));
        return (width, height);
    }

    private static BitmapSource CaptureVisual(FrameworkElement target, Size size, RenderTargetBitmap image) {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
        var bounds = new Rect(size);
        Rect viewbox = VisualTreeHelper.GetParent(target) is Visual parent
            ? target.TransformToVisual(parent).TransformBounds(bounds) : bounds;
        using (DrawingContext drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(target) {
                Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = viewbox
            }, null, bounds);
        image.Render(visual);
        image.Freeze();
        WallpaperBlurCache.MarkPrivate(image);
        return image;
    }

    // Only use the shared raster for an exact match to the classic ImageBrush layout.
    // Video, tiles, effects, custom placement and other visual content stay on the live path.
    public static bool TryWallpaper(Panel host, double radius, bool build, out ImageSource? image,
        out double padding, out bool pending)
    {
        image = null;
        padding = 0;
        pending = false;
        if (EligibleBrush(host) is not { } brush) return false;
        var source = brush.ImageSource;
        if (!WallpaperBlurCache.TryGet(host, source, brush.Stretch, radius, out var frame)) {
            if (FailShared) return false;
            if (!build) { pending = true; return false; }
            frame = WallpaperBlurCache.GetOrCreate(host, source, brush.Stretch, radius);
        }
        if (frame.Padding <= 0) return false;
        image = frame.Source;
        padding = frame.Padding;
        return true;
    }

    private static ImageBrush? EligibleBrush(Panel host) {
        if (LegacyCards || host.Effect != null || host.OpacityMask != null || host.Clip != null ||
            host.Children.Count != 0 || host.Background is not ImageBrush {
                ImageSource: BitmapSource { IsFrozen: true }, TileMode: TileMode.None,
                Stretch: Stretch.Fill or Stretch.UniformToFill, AlignmentX: AlignmentX.Center, AlignmentY: AlignmentY.Center,
                ViewboxUnits: BrushMappingMode.RelativeToBoundingBox, ViewportUnits: BrushMappingMode.RelativeToBoundingBox
            } brush || brush.Viewbox != new Rect(0, 0, 1, 1) || brush.Viewport != new Rect(0, 0, 1, 1) ||
            !brush.Transform.Value.IsIdentity || !brush.RelativeTransform.Value.IsIdentity) return null;
        return brush;
    }

    /// <summary>Opacity changes can reuse an outstanding blur while its sampling inputs are unchanged.</summary>
    public static bool IsCurrentResize(Panel host, double radius, IDisposable lease) =>
        EligibleBrush(host) is { } brush &&
        WallpaperBlurCache.IsCurrentResize(lease, host, brush.ImageSource, brush.Stretch, radius);

    /// <summary>Call only after TryWallpaper reported a cache miss for the same eligible brush.</summary>
    public static IDisposable? PrepareResize(Panel host, double radius, Action<bool> ready) =>
        host.Background is ImageBrush { ImageSource: BitmapSource source } brush
            ? WallpaperBlurCache.PrepareResize(host, source, brush.Stretch, radius, frame => ready(frame.Padding > 0)) : null;

    public static void Release(FrameworkElement host, ImageSource source) => WallpaperBlurCache.RemoveSource(host, source);
}
