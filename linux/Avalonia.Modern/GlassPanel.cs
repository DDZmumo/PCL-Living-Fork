// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

public enum GlassBackdrop { Body, Rail, Caption, Heading, Section }

// All panels sample a single prepared frame. Rendering never opens a file,
// decodes a bitmap or applies a live blur to the foreground controls.
public sealed class GlassPanel : Decorator
{
    private WallpaperScene? scene;
    private Window? window;
    private Visual? WallpaperStage => window switch {
        MainWindow launcher => launcher.WallpaperStage,
        GameLogWindow output => output.WallpaperStage,
        _ => window
    };
    private Matrix stageToPanel = Matrix.Identity;
    private readonly List<Visual> anchors = [];
    private Size stageSize;
    private bool tracking;
    public bool Edge { get; init; } = true;
    public CornerRadius CornerRadius { get; init; } = new(12);
    public bool Subtle { get; init; }
    public GlassBackdrop Backdrop { get; init; }
    public bool Untinted { get; set; }
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<GlassPanel, string?>(nameof(SourcePath));
    public string? SourcePath { get => GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    static GlassPanel() => AffectsRender<GlassPanel>(SourcePathProperty);

    public GlassPanel() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as Window;
        // Item templates often have a local DataContext. Bind to the window
        // even if the item, or the entire page, was created before Bind().
        if (window != null) window.DataContextChanged += OwnerChanged;
        Connect();
    }

    private void OwnerChanged(object? sender, EventArgs e) => Connect();

    private void Connect()
    {
        var current = Wallpaper.Scene(window?.DataContext as Workbench);
        if (scene == current) return;
        Disconnect();
        scene = current;
        InvalidateVisual();
        if (scene == null) return;
        scene.Invalidated += InvalidateVisual;
        scene.SettingsChanged += TrackLayout;
        TrackLayout();
    }

    private void TrackLayout()
    {
        bool enable = scene is { Mode: not 2 };
        if (tracking == enable) return;
        tracking = enable;
        if (enable)
        {
            LayoutUpdated += OnLayoutUpdated;
            EffectiveViewportChanged += OnLayoutUpdated;
            // A compositor-only translation or scale does not invalidate layout.
            // Watch the path to the shared backdrop only while glass is active.
            for (Visual? current = this; current != null && current != window; current = current.GetVisualParent())
            {
                if (current == WallpaperStage && Backdrop != GlassBackdrop.Rail) break;
                anchors.Add(current);
                current.PropertyChanged += AnchorChanged;
                if (current.RenderTransform is Transform motion) motion.Changed += TransformChanged;
            }
            SampleBackdrop();
        }
        else StopTracking();
        InvalidateVisual();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => SampleBackdrop();

    private void AnchorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RenderTransformProperty)
        {
            if (e.OldValue is Transform previous) previous.Changed -= TransformChanged;
            if (e.NewValue is Transform current) current.Changed += TransformChanged;
            InvalidateVisual();
        }
        else if (e.Property == RenderTransformOriginProperty || e.Property == IsVisibleProperty)
            InvalidateVisual();
    }

    private void TransformChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (window != null) window.DataContextChanged -= OwnerChanged;
        window = null;
        Disconnect();
        base.OnDetachedFromVisualTree(e);
    }

    private void StopTracking()
    {
        tracking = false;
        LayoutUpdated -= OnLayoutUpdated;
        EffectiveViewportChanged -= OnLayoutUpdated;
        foreach (var anchor in anchors)
        {
            anchor.PropertyChanged -= AnchorChanged;
            if (anchor.RenderTransform is Transform motion) motion.Changed -= TransformChanged;
        }
        anchors.Clear();
        stageSize = default;
        stageToPanel = Matrix.Identity;
    }

    private void Disconnect()
    {
        StopTracking();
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
        if (UpdateMapping()) InvalidateVisual();
    }

    private bool UpdateMapping()
    {
        if (!tracking || window == null || !IsEffectivelyVisible) return false;
        // The navigation rail is outside the body. Both pieces share one
        // window-aligned sample, independent of the body's clip and origin.
        Visual stage = Backdrop == GlassBackdrop.Rail ? window : WallpaperStage ?? window;
        if (stage.TransformToVisual(this) is not { } mapping) return false;
        var size = stage.Bounds.Size;
        if (size == stageSize && mapping == stageToPanel) return false;
        stageSize = size;
        stageToPanel = mapping;
        return true;
    }

    private RoundedRect Shape(Rect bounds) => new(bounds, CornerRadius.TopLeft, CornerRadius.TopRight,
        CornerRadius.BottomRight, CornerRadius.BottomLeft);

    public override void Render(DrawingContext context)
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var rect = new Rect(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var solid = dark ? SolidNight : SolidDay;
        if (scene == null)
        {
            context.DrawRectangle(solid, null, Shape(rect));
        }
        else
        {
            using var clip = context.PushClip(Shape(rect));
            var desktop = Backdrop is GlassBackdrop.Rail or GlassBackdrop.Caption
                ? (window as MainWindow)?.GlassMode ?? DesktopGlassMode.Wallpaper : DesktopGlassMode.Wallpaper;
            if (desktop == DesktopGlassMode.Solid) context.FillRectangle(solid, rect);
            if (scene.Mode != 2 && desktop != DesktopGlassMode.Solid &&
                !(desktop == DesktopGlassMode.Native && Backdrop == GlassBackdrop.Rail))
            {
                // Sample once at paint time, after all axes of the spring are updated.
                // Using just an origin here would stretch the wallpaper with the card.
                UpdateMapping();
                var stage = new Rect(stageSize);
                // The caption straddles the wallpaper and the transparent window
                // margin. Never let a cropped image spill outside the body.
                if (Backdrop == GlassBackdrop.Caption && desktop != DesktopGlassMode.Native ||
                    stageSize.Width <= 0 || stageSize.Height <= 0)
                    context.FillRectangle(solid, rect);
                if (stageSize.Width > 0 && stageSize.Height > 0)
                {
                    using var align = context.PushTransform(stageToPanel);
                    using var limit = context.PushClip(stage);
                    scene.Draw(context, dark, true, stage);
                    if (Backdrop == GlassBackdrop.Caption)
                    {
                        // WPF blurs a rounded slice ending at the body's top
                        // and right edges. Feather that boundary without an
                        // extra render target or a blur on the buttons.
                        var fade = dark ? NightFade : DayFade;
                        context.FillRectangle(fade.Top, new Rect(0, 0, stage.Width, 12));
                        context.FillRectangle(fade.Right, new Rect(stage.Right - 12, 0, 12, stage.Height));
                    }
                }
            }
            if (!Untinted)
            {
                var tint = Backdrop switch
                {
                    GlassBackdrop.Rail => scene.Rail,
                    GlassBackdrop.Caption => scene.Caption,
                    GlassBackdrop.Heading => scene.Heading,
                    GlassBackdrop.Section => scene.Section,
                    _ => Subtle ? scene.SubtlePanel : scene.Panel
                };
                context.FillRectangle(tint, rect);
            }
        }
        if (Untinted || !Edge) return;
        if (rect.Width > 1 && rect.Height > 1)
            context.DrawRectangle(null, dark ? DarkLine : LightLine, Shape(rect.Deflate(.5)));
    }

    private static readonly IBrush SolidDay = Brush.Parse("#F5F6F8");
    private static readonly IBrush SolidNight = Brush.Parse("#181818");
    private static readonly (IBrush Top, IBrush Right) DayFade = Fade(Color.FromRgb(245, 246, 248));
    private static readonly (IBrush Top, IBrush Right) NightFade = Fade(Color.FromRgb(24, 24, 24));
    private static (IBrush, IBrush) Fade(Color basis)
    {
        var clear = Color.FromArgb(0, basis.R, basis.G, basis.B);
        IBrush Gradient(bool top) => new LinearGradientBrush
        {
            StartPoint = new(top ? 0 : 1, 0, RelativeUnit.Relative),
            EndPoint = new(0, top ? 1 : 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(basis, 0), new GradientStop(clear, 1) }
        };
        return (Gradient(true), Gradient(false));
    }
    private static readonly Pen DarkLine = new(Brush.Parse("#28FFFFFF"), .7);
    private static readonly Pen LightLine = new(Brush.Parse("#1E000000"), .7);
}
