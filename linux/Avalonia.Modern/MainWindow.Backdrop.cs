// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;

namespace PCLLF.Modern;

internal enum DesktopGlassMode { Wallpaper, Native, Solid }

public sealed partial class MainWindow
{
    // Windows supplies the clipped compositor. Other hosts only need the
    // wallpaper path and never load a native Windows dependency.
    internal static Func<MainWindow, IDisposable?>? CreateDesktopGlass { get; set; }
    internal static Action<MainWindow>? RestoreNativeWindow { get; set; }
    internal IDisposable? DesktopGlass { get; private set; }
    internal DesktopGlassMode GlassMode { get; private set; }
    internal event Action? GlassTransformChanged;

    private void ConfigureDesktopGlass()
    {
        if (CreateDesktopGlass == null) return;
        Opened += (_, _) => DesktopGlass ??= CreateDesktopGlass?.Invoke(this);
        Closed += (_, _) =>
        {
            DesktopGlass?.Dispose();
            DesktopGlass = null;
        };
    }

    internal void SetGlassMode(DesktopGlassMode mode)
    {
        if (GlassMode == mode) return;
        GlassMode = mode;
        NavigationFrost.InvalidateVisual();
        AccountFrost.InvalidateVisual();
        CaptionFrost.InvalidateVisual();
    }

    internal (Rect Bounds, double Radius, double Opacity) GlassRegion(int index)
    {
        Control surface = index switch { 0 => NavigationFrost, 1 => AccountFrost, 2 => CaptionFrost,
            _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        if (!surface.IsEffectivelyVisible || surface.Bounds.Width <= 0 || surface.Bounds.Height <= 0 ||
            surface.TransformToVisual(this) is not { } transform) return default;
        Rect bounds = new Rect(surface.Bounds.Size).TransformToAABB(transform);
        var opacity = index == 2 ? WindowTools.Opacity : WindowBody.Opacity;
        return (bounds, Math.Min(12, Math.Min(bounds.Height, bounds.Width) * .5), opacity);
    }
}
