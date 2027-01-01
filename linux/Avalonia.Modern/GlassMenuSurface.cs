// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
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
    private Popup? popup;
    private MainWindow? window;
    private WallpaperScene? scene;
    private Rect stage;
    private bool animate;

    protected GlassPopupSurface() => fade = new Motion(this, 1, .16, 1, p => Opacity = Motion.Unit(p));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        popup = this.GetLogicalAncestors().OfType<Popup>().FirstOrDefault();
        var root = TopLevel.GetTopLevel(this);
        while (root is PopupRoot native) root = native.ParentTopLevel;
        window = root as MainWindow;
        scene = Wallpaper.Scene(window?.DataContext as Workbench);
        if (scene != null)
        {
            scene.Invalidated += InvalidateVisual;
            LayoutUpdated += UpdateStage;
        }
        if (this is GlassMenuSurface && popup?.PlacementTarget is { } target)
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

    private void UpdateStage(object? sender, EventArgs args)
    {
        if (window is null || scene is null or { Mode: 2 } || !IsEffectivelyVisible) return;
        var wallpaper = window.WallpaperStage;
        var next = new Rect(this.PointToClient(wallpaper.PointToScreen(default)), wallpaper.Bounds.Size);
        if (next == stage) return;
        stage = next;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Child is not Border plate) return;
        var shape = new RoundedRect(new Rect(Bounds.Size), plate.CornerRadius.TopLeft);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        using var clip = context.PushClip(shape);
        var fallback = this is GlassTipSurface ? this.FindResource("TipBase") as IBrush : null;
        context.FillRectangle(fallback ?? (dark ? Brushes.Black : Brushes.White), new Rect(Bounds.Size));
        if (scene != null && scene.Mode != 2 && stage.Width > 0 && stage.Height > 0)
            scene.Draw(context, dark, true, stage);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var host in hosts) host.ScrollChanged -= OwnerScrolled;
        hosts.Clear();
        if (scene != null) scene.Invalidated -= InvalidateVisual;
        LayoutUpdated -= UpdateStage;
        popup = null;
        window = null;
        scene = null;
        stage = default;
        animate = false;
        fade.To(1, true);
        base.OnDetachedFromVisualTree(e);
    }
}
