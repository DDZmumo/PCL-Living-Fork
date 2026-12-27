// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using PCLLF.Wpf.Glass;

namespace PCL;

/// <summary>The workbench and overhanging artwork share one layered HWND and one WPF render pass.</summary>
internal sealed class NeuroSceneHost : Grid, IDisposable
{
    readonly Window owner;
    readonly Grid workbench;
    readonly Canvas decoration = new() { IsHitTestVisible = false, Focusable = false };
    IReadOnlyList<GlassWindowRegion>? hitRegions;
    HwndSource? source;

    internal Border ModalScrim { get; }

    internal NeuroSceneHost(Window owner, Grid workbench, Border modalScrim)
    {
        this.owner = owner;
        ModalScrim = modalScrim;
        this.workbench = workbench;
        workbench.Margin = NeuroSceneOptions.WorkbenchInset;
        // Borrow the existing artwork gutter for the expanding rail. The
        // workspace and resize grips keep the same local origin and width.
        foreach (FrameworkElement child in workbench.Children)
            child.Margin = new Thickness(-GlassShellIntegration.LeftOverhangAllowance, 0, 0, 0);
        Children.Add(workbench);
        Children.Add(decoration);
        NeuroSceneOptions.Workbench = workbench;
        owner.SourceInitialized += Attach;
        if (PresentationSource.FromVisual(owner) != null) Attach(null, EventArgs.Empty);
    }

    void Attach(object? sender, EventArgs args)
    {
        if (source != null) return;
        source = PresentationSource.FromVisual(owner) as HwndSource;
        source?.AddHook(HitTest);
    }

    internal void SetHitRegions(IReadOnlyList<GlassWindowRegion> regions) => hitRegions = regions;

    // A native SetWindowRgn clip would also cut away the artwork. Retain the existing
    // workbench hit regions (including resize grips) without making the extra margin interactive.
    nint HitTest(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != 0x84 || !workbench.IsLoaded || hitRegions is null) return 0;
        var cursor = workbench.PointFromScreen(new Point(unchecked((short)(long)lParam), unchecked((short)((long)lParam >> 16))));
        cursor.X += GlassShellIntegration.LeftOverhangAllowance;
        for (int i = 0; i < hitRegions.Count; i++)
            if (hitRegions[i].Bounds.Contains(cursor)) return 0;
        handled = true;
        return -1; // HTTRANSPARENT
    }

    internal void SetArtworkReveal(double opacity, System.Windows.Media.Brush? mask)
    {
        decoration.Opacity = opacity;
        decoration.OpacityMask = mask;
    }

    internal void AddArtwork(FrameworkElement element) => decoration.Children.Add(element);
    internal void RemoveArtwork(FrameworkElement element) => decoration.Children.Remove(element);

    internal Rect Place(FrameworkElement artwork, FrameworkElement viewport)
    {
        var center = viewport.TranslatePoint(new Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2), decoration);
        var rect = new Rect(center.X - artwork.Width / 2, center.Y - artwork.Height / 2, artwork.Width, artwork.Height);
        if (Canvas.GetLeft(artwork) != rect.X) Canvas.SetLeft(artwork, rect.X);
        if (Canvas.GetTop(artwork) != rect.Y) Canvas.SetTop(artwork, rect.Y);
        return rect;
    }

    public void Dispose()
    {
        owner.SourceInitialized -= Attach;
        if (source is { IsDisposed: false }) source.RemoveHook(HitTest);
        source = null;
        if (ReferenceEquals(NeuroSceneOptions.Workbench, workbench)) NeuroSceneOptions.Workbench = null;
    }
}
