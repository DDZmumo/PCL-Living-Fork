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
    public static int WallpaperMode(ImageSource? source, int fit, Size viewport, bool video)
    {
        if (video) return fit == 3 ? 3 : 2;
        if (fit != 0) return fit;
        return source != null && source.Width < viewport.Width / 2 && source.Height < viewport.Height / 2 ? 4 : 2;
    }

    // The Image itself is also the frost coordinate host. Let WPF arrange the
    // original pixels on every resize, instead of stretching an old viewport drawing.
    public static ImageSource? PlaceWallpaper(Image image, ImageSource? source, int mode, Size viewport)
    {
        if (image.Parent is FrameworkElement host) host.SizeChanged -= ResizeTiles;
        image.HorizontalAlignment = mode is 4 or 5 or 7 or 9 ? HorizontalAlignment.Left :
            mode is 6 or 8 or 10 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        image.VerticalAlignment = mode is 4 or 5 or 6 or 11 ? VerticalAlignment.Top :
            mode is 7 or 8 or 12 ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        image.Stretch = mode switch { 1 or 4 => Stretch.None, 3 => Stretch.Fill, _ => Stretch.UniformToFill };
        if (mode != 4 || source == null) return source;

        var brush = new ImageBrush(source) {
            Stretch = Stretch.None, TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, Math.Max(1, source.Width), Math.Max(1, source.Height))
        };
        if (brush.CanFreeze) brush.Freeze();
        var tiles = new RectangleGeometry(new Rect(viewport));
        var tiled = new DrawingImage(new GeometryDrawing(brush, null, tiles));
        if (image.Parent is FrameworkElement parent) parent.SizeChanged += ResizeTiles;
        return tiled;
    }

    private static void ResizeTiles(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Panel panel) return;
        foreach (UIElement child in panel.Children)
            if (child is Image { Stretch: Stretch.None, Source: DrawingImage { Drawing: GeometryDrawing {
                Brush: ImageBrush { TileMode: TileMode.Tile }, Geometry: RectangleGeometry { IsFrozen: false } tiles } } })
                tiles.Rect = new Rect(args.NewSize);
    }

    // Scroll clips are normally ancestors. Avoid a general visual-to-visual transform and
    // descendant bounds queries on every layout. Unknown effects retain WPF's mapping.
    public static Rect ViewportBounds(Visual item, Visual viewport, Rect bounds) =>
        GlassSurface.TryToAncestor(item, viewport, out var matrix)
            ? Rect.Transform(bounds, matrix) : item.TransformToVisual(viewport).TransformBounds(bounds);

    public static Rect MapBounds(Visual item, Visual target, Rect bounds) =>
        TryMap(item, target, out var map) ? Rect.Transform(bounds, map) : item.TransformToVisual(target).TransformBounds(bounds);

    // Let a mask project all its regions through a single matrix, without allocating a
    // GeneralTransform per surface. Unknown effects and 3D mappings stay on WPF's path.
    public static bool TryMap(Visual item, Visual target, out Matrix map) {
        if (item.FindCommonVisualAncestor(target) is Visual common &&
            GlassSurface.TryToAncestor(item, common, out var from) &&
            GlassSurface.TryToAncestor(target, common, out var to) && to.HasInverse) {
            to.Invert();
            map = from * to;
            return true;
        }
        map = default;
        return false;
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
