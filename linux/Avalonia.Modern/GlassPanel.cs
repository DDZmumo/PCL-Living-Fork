// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;

namespace PCLLF.Modern;

// Only the wallpaper contributes to the material. Blur one reduced copy per source,
// then sample the correct region for each visible panel without a live GPU blur per row.
public sealed class GlassPanel : Decorator
{
    private static readonly Lazy<Bitmap> night = new(() => Blur(null, true));
    private static readonly Lazy<Bitmap> fineNight = new(() => Blur(null, true, 1080d));
    private static readonly Lazy<Bitmap> fineDay = new(() => Blur(null, false, 1080d));
    private static readonly Lazy<Bitmap> day = new(() => Blur(null, false));
    private static string? lastPath;
    private static Bitmap? custom;
    private Point origin;
    private Size stageSize;
    public bool Edge { get; init; } = true;
    public CornerRadius CornerRadius { get; init; }
    public bool Subtle { get; init; }
    public bool Untinted { get; set; }
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<GlassPanel, string?>(nameof(SourcePath));
    public string? SourcePath { get => GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    static GlassPanel() => AffectsRender<GlassPanel>(SourcePathProperty);

    public GlassPanel()
    {
        CornerRadius = new(12);
        LayoutUpdated += (_, _) => SampleBackdrop();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    // A RenderTransform can move a composer without triggering LayoutUpdated.
    internal void SampleBackdrop()
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window ||
            this.TranslatePoint(default, window.WallpaperStage) is not { } point) return;
        var size = window.WallpaperStage.Bounds.Size;
        if (size == stageSize && point == origin) return;
        stageSize = size;
        origin = point;
        InvalidateVisual();
    }

    private RoundedRect Shape(Rect bounds) => new(bounds, CornerRadius.TopLeft, CornerRadius.TopRight,
        CornerRadius.BottomRight, CornerRadius.BottomLeft);

    private static Bitmap Blur(string? path, bool dark, double edge = 540d)
    {
        var name = dark ? "DefaultBackgroundNight" : "DefaultBackground";
        using var input = path != null ? File.OpenRead(path) : AssetLoader.Open(new Uri($"avares://PCLLF.Avalonia.Modern/Assets/{name}.png"));
        using var original = SKBitmap.Decode(input) ?? throw new IOException("无法读取壁纸。");
        double ratio = edge / Math.Max(original.Width, original.Height);
        var info = new SKImageInfo(Math.Max(1, (int)(original.Width * ratio)), Math.Max(1, (int)(original.Height * ratio)));
        using var resized = original.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var target = SKSurface.Create(info);
        float sigma = (float)(edge / 100);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        target.Canvas.Clear(SKColors.Transparent);
        target.Canvas.DrawBitmap(resized, 0, 0, paint);
        using var image = target.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = data.AsStream();
        return new Bitmap(stream);
    }

    public override void Render(DrawingContext context)
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var path = SourcePath ?? (DataContext as Workbench)?.BackgroundPath;
        if (path != lastPath)
        {
            lastPath = path;
            custom?.Dispose();
            custom = null;
            if (path != null)
                try { custom = Blur(path, dark); }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }
        var rect = new Rect(Bounds.Size);
        if (DataContext is Workbench { Data.VisualMode: 2 })
        {
            context.DrawRectangle(dark ? SolidNight : SolidDay, null, Shape(rect));
        }
        else if (stageSize.Width > 0 && stageSize.Height > 0)
        {
            using var clip = context.PushClip(Shape(rect));
            var high = DataContext is Workbench { Data.VisualMode: 0 };
            var image = custom ?? (dark ? (high ? fineNight : night) : (high ? fineDay : day)).Value;
            var size = image.Size * Math.Max(stageSize.Width / image.Size.Width, stageSize.Height / image.Size.Height);
            double x = (stageSize.Width - size.Width) / 2;
            context.DrawImage(image, new Rect(new Point(x - origin.X, (stageSize.Height - size.Height) / 2 - origin.Y), size));
            if (!Untinted) context.FillRectangle(dark ? (Subtle ? DarkThin : Dark) : (Subtle ? LightThin : Light), rect);
        }
        if (Untinted || !Edge) return;
        var edge = dark ? DarkLine : LightLine;
        if (rect.Width > 1 && rect.Height > 1) context.DrawRectangle(null, edge, Shape(rect.Deflate(.5)));
    }

    private static readonly IBrush SolidDay = Brush.Parse("#F1F4F8");
    private static readonly IBrush SolidNight = Brush.Parse("#1E2532");
    private static readonly Pen DarkLine = new(Brush.Parse("#23FFFFFF"));
    private static readonly Pen LightLine = new(Brush.Parse("#300F2949"));
    private static readonly IBrush Dark = Brush.Parse("#B434353A");
    private static readonly IBrush DarkThin = Brush.Parse("#B81E2333");
    private static readonly IBrush Light = Brush.Parse("#CBF7FAFF");
    private static readonly IBrush LightThin = Brush.Parse("#AAF6FAFF");
}
