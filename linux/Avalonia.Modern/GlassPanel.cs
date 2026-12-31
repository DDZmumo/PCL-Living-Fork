// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// All panels sample a single prepared frame. Rendering never opens a file,
// decodes a bitmap or applies a live blur to the foreground controls.
public sealed class GlassPanel : Decorator
{
    private WallpaperScene? scene;
    private Point origin;
    private Size stageSize;
    private bool tracking;
    public bool Edge { get; init; } = true;
    public CornerRadius CornerRadius { get; init; } = new(12);
    public bool Subtle { get; init; }
    public bool Untinted { get; set; }
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<GlassPanel, string?>(nameof(SourcePath));
    public string? SourcePath { get => GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    static GlassPanel() => AffectsRender<GlassPanel>(SourcePathProperty);

    public GlassPanel()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        DataContextChanged += (_, _) => Connect();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Connect();
    }

    private void Connect()
    {
        var current = Wallpaper.Scene(TopLevel.GetTopLevel(this)?.DataContext as Workbench);
        if (scene == current) return;
        Disconnect();
        scene = current;
        if (scene == null) return;
        scene.Invalidated += InvalidateVisual;
        scene.SettingsChanged += TrackLayout;
        TrackLayout();
    }

    private void TrackLayout()
    {
        bool enable = scene?.Mode != 2;
        if (tracking == enable) return;
        tracking = enable;
        if (enable)
        {
            LayoutUpdated += OnLayoutUpdated;
            SampleBackdrop();
        }
        else LayoutUpdated -= OnLayoutUpdated;
        InvalidateVisual();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => SampleBackdrop();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Disconnect();
        base.OnDetachedFromVisualTree(e);
    }

    private void Disconnect()
    {
        tracking = false;
        LayoutUpdated -= OnLayoutUpdated;
        if (scene != null)
        {
            scene.Invalidated -= InvalidateVisual;
            scene.SettingsChanged -= TrackLayout;
            scene = null;
        }
    }

    // A RenderTransform can move a composer without triggering LayoutUpdated.
    internal void SampleBackdrop()
    {
        if (scene is null or { Mode: 2 } || !IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is not MainWindow window ||
            this.TranslatePoint(default, window.WallpaperStage) is not { } point) return;
        var size = window.WallpaperStage.Bounds.Size;
        if (size == stageSize && point == origin) return;
        stageSize = size;
        origin = point;
        InvalidateVisual();
    }

    private RoundedRect Shape(Rect bounds) => new(bounds, CornerRadius.TopLeft, CornerRadius.TopRight,
        CornerRadius.BottomRight, CornerRadius.BottomLeft);

    public override void Render(DrawingContext context)
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var rect = new Rect(Bounds.Size);
        var tint = Subtle ? scene?.SubtlePanel : scene?.Panel;
        if (scene is null or { Mode: 2 } || stageSize.Width <= 0 || stageSize.Height <= 0)
        {
            context.DrawRectangle(tint ?? (dark ? SolidNight : SolidDay), null, Shape(rect));
        }
        else
        {
            using var clip = context.PushClip(Shape(rect));
            scene.Draw(context, dark, true, new Rect(new Point(-origin.X, -origin.Y), stageSize));
            if (!Untinted) context.FillRectangle(tint!, rect);
        }
        if (Untinted || !Edge) return;
        if (rect.Width > 1 && rect.Height > 1)
            context.DrawRectangle(null, dark ? DarkLine : LightLine, Shape(rect.Deflate(.5)));
    }

    private static readonly IBrush SolidDay = Brush.Parse("#F1F4F8");
    private static readonly IBrush SolidNight = Brush.Parse("#1E2532");
    private static readonly Pen DarkLine = new(Brush.Parse("#23FFFFFF"));
    private static readonly Pen LightLine = new(Brush.Parse("#300F2949"));
}
