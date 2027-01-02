// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// Native popups have their own visual root. Sample the owner's prepared frost
// in screen coordinates and keep presentation separate from native menu input.
public sealed class GlassMenuSurface : GlassPopupSurface { }
public sealed class GlassTipSurface : GlassPopupSurface { }

public abstract class GlassPopupSurface : Decorator
{
    private readonly Motion fade;
    private readonly List<ScrollViewer> hosts = [];
    private readonly List<TopLevel> roots = [];
    private Popup? popup;
    private Control? anchor;
    private Screens? screens;
    private MainWindow? window;
    private WallpaperScene? scene;
    private Rect stage;
    private Size wallpaperSize;
    private Size workArea = Size.Infinity;
    private bool animate, queued;

    protected GlassPopupSurface() => fade = new Motion(this, 1, .16, 1, p => Opacity = Motion.Unit(p));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        popup = this.GetLogicalAncestors().OfType<Popup>().FirstOrDefault();
        anchor = popup?.PlacementTarget;
        if (anchor != null)
        {
            anchor.PropertyChanged += AnchorChanged;
            anchor.DetachedFromVisualTree += QueueRefresh;
        }
        var root = TopLevel.GetTopLevel(this);
        // A submenu, its parent popup, and the launcher may each be on a different
        // monitor. Moving a native popup need not produce an Avalonia layout pass.
        while (root != null)
        {
            roots.Add(root);
            root.ScalingChanged += QueueRefresh;
            if (root is WindowBase frame) frame.PositionChanged += QueueRefresh;
            if (root is not PopupRoot native) break;
            root = native.ParentTopLevel;
        }
        screens = root?.Screens;
        if (screens != null) screens.Changed += QueueRefresh;
        window = root as MainWindow;
        scene = Wallpaper.Scene(window?.DataContext as Workbench);
        if (scene != null)
        {
            scene.Invalidated += InvalidateVisual;
            LayoutUpdated += QueueRefresh;
            window!.WallpaperStage.LayoutUpdated += QueueRefresh;
        }
        if (this is GlassMenuSurface && anchor is { } target)
        {
            foreach (var host in target.GetVisualAncestors().OfType<ScrollViewer>())
            {
                hosts.Add(host);
                host.ScrollChanged += OwnerScrolled;
            }
        }
        animate = this is GlassMenuSurface && root?.Classes.Contains("reducedMotion") != true &&
            root?.DataContext is not (Workbench { Data.Motion: false } or Workbench { Data.VisualMode: 2 });
        fade.To(animate ? 0 : 1, true);
        QueueRefresh(this, EventArgs.Empty);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (animate) fade.To(1);
    }

    private void OwnerScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source) && e.OffsetDelta != default && popup is { IsOpen: true })
            popup.Close();
    }

    private void AnchorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) QueueRefresh(sender, EventArgs.Empty);
    }

    protected void QueueRefresh(object? sender, EventArgs e)
    {
        if (queued) return;
        queued = true;
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Loaded);
    }

    private void Refresh()
    {
        queued = false;
        if (roots.Count == 0) return;
        var native = roots[0];
        if (anchor != null && (!anchor.IsEffectivelyVisible || !anchor.IsAttachedToVisualTree()))
        {
            if (this is GlassTipSurface) anchor.SetCurrentValue(ToolTip.IsOpenProperty, false);
            else if (this is GlassComboPopup && anchor is ComboBox combo)
                combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            else if (popup is { IsOpen: true }) popup.Close();
            return;
        }
        if (!IsEffectivelyVisible) return;
        if (screens != null && native is WindowBase frame)
        {
            var display = screens.ScreenFromWindow(frame) ?? screens.ScreenFromTopLevel(roots[^1]);
            if (display?.WorkingArea is { Width: > 0, Height: > 0 } area)
            {
                var available = area.Size.ToSize(native.RenderScaling).Deflate(Margin);
                if (available != workArea)
                {
                    workArea = available;
                    InvalidateMeasure();
                }
            }
        }
        OnPopupMetricsChanged(native.RenderScaling, workArea);
        if (scene is null or { Mode: 2 } || window?.WallpaperStage is not { } wallpaper ||
            !wallpaper.IsAttachedToVisualTree()) return;
        // GlassPopupBackdrop.ToPopupBounds maps both corners. In particular, the
        // wallpaper's size in owner DIPs is not its size in popup DIPs.
        var source = wallpaper.Bounds.Size;
        var next = new Rect(this.PointToClient(wallpaper.PointToScreen(default)),
            this.PointToClient(wallpaper.PointToScreen(new Point(source.Width, source.Height))));
        if (next == stage && source == wallpaperSize) return;
        wallpaperSize = source;
        stage = next;
        InvalidateVisual();
    }

    protected virtual void OnPopupMetricsChanged(double scale, Size available) { }

    protected override Size MeasureOverride(Size availableSize) =>
        base.MeasureOverride(availableSize.Constrain(workArea)).Constrain(workArea);

    public override void Render(DrawingContext context)
    {
        // The combo's shadow padding and entrance transform belong to the plate.
        // Do not draw a stationary rectangle behind the moving list.
        if (Child is not Border plate || plate.RenderTransform != null) return;
        var shape = new RoundedRect(plate.Bounds, plate.CornerRadius.TopLeft);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        using var clip = context.PushClip(shape);
        var fallback = this is GlassTipSurface ? this.FindResource("TipBase") as IBrush : null;
        context.FillRectangle(fallback ?? (dark ? Brushes.Black : Brushes.White), new Rect(Bounds.Size));
        if (scene != null && scene.Mode != 2 && stage.Width > 0 && stage.Height > 0 &&
            wallpaperSize.Width > 0 && wallpaperSize.Height > 0)
        {
            // Lay out tiles and unscaled images once in the source coordinate space.
            using var transform = context.PushTransform(new Matrix(stage.Width / wallpaperSize.Width, 0,
                0, stage.Height / wallpaperSize.Height, stage.X, stage.Y));
            scene.Draw(context, dark, true, new Rect(wallpaperSize));
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var host in hosts) host.ScrollChanged -= OwnerScrolled;
        hosts.Clear();
        if (anchor != null)
        {
            anchor.PropertyChanged -= AnchorChanged;
            anchor.DetachedFromVisualTree -= QueueRefresh;
            anchor = null;
        }
        foreach (var root in roots)
        {
            root.ScalingChanged -= QueueRefresh;
            if (root is WindowBase frame) frame.PositionChanged -= QueueRefresh;
        }
        roots.Clear();
        if (screens != null) screens.Changed -= QueueRefresh;
        screens = null;
        if (scene != null)
        {
            scene.Invalidated -= InvalidateVisual;
            LayoutUpdated -= QueueRefresh;
            window!.WallpaperStage.LayoutUpdated -= QueueRefresh;
        }
        popup = null;
        window = null;
        scene = null;
        stage = default;
        wallpaperSize = default;
        workArea = Size.Infinity;
        animate = false;
        fade.To(1, true);
        base.OnDetachedFromVisualTree(e);
    }
}
