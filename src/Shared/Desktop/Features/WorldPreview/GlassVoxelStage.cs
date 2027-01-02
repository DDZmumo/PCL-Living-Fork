// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using SchematicKit;
namespace PCL;

/// <summary>One rounded composition tree for projections, worlds and seeds. Only the scene
/// is sampled by the frosted controls, never the controls themselves.</summary>
internal sealed class GlassVoxelStage : Grid, IDisposable
{
    internal readonly Grid Scene = new();
    internal readonly List<(Grid Host, Border Tint, GlassSceneFrost Frost)> Overlays = [];
    readonly double overlayRadius;
    readonly PCLCS.PageMemoryScope memory = new();
    bool disposed;
    VoxelPreviewSurface? active;
    internal PreviewConfiguration Configuration { get; }
    internal bool ForceCpu => Configuration.ForceCpu;
    internal GlassVoxelStage(double radius = 14, double overlayRadius = 12, PreviewConfiguration? configuration = null)
    {
        Configuration = configuration ?? PreviewSettings.Capture();
        memory.Enter(preview: true);
        this.overlayRadius = overlayRadius;
        var clip = new RectangleGeometry { RadiusX = radius, RadiusY = radius };
        Clip = clip;
        ClipToBounds = true;
        SizeChanged += (_, e) => clip.Rect = new(e.NewSize);
        Scene.SetResourceReference(Panel.BackgroundProperty, "GlassPresentationField");
        Children.Add(Scene);
        Loaded += (_, _) =>
        {
            if (disposed) return;
            LayoutUpdated -= LayoutChanged;
            LayoutUpdated += LayoutChanged;
            Refresh();
        };
        Unloaded += (_, _) => Detach();
    }
    internal void Bind(VoxelPreviewSurface surface)
    {
        if (ReferenceEquals(active, surface)) return;
        active?.ReleaseSurface();
        active = surface;
    }
    internal Grid Overlay(UIElement child, Thickness padding)
    {
        var tint = new Border { Child = child, CornerRadius = new(overlayRadius), Padding = padding, BorderThickness = new(.7) };
        tint.SetResourceReference(Border.BackgroundProperty, "GlassPresentationPopup");
        tint.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationDockEdge");
        var frost = new GlassSceneFrost();
        var host = new Grid { Children = { frost, tint } };
        Overlays.Add((host, tint, frost));
        return host;
    }
    void LayoutChanged(object? sender, EventArgs args) => Refresh();
    internal void Refresh()
    {
        if (disposed) return;
        var source = GlassPerformance.Enabled ? null : PresentationSource.FromVisual(Scene);
        foreach (var (host, tint, frost) in Overlays)
        {
            bool before = frost.Visibility == Visibility.Visible;
            if (source != null && host.IsVisible && GlassMaterial.AllowsTransparency(host) &&
                ReferenceEquals(PresentationSource.FromVisual(host), source))
                frost.UpdateBackdrop(host, Scene, Scene, overlayRadius);
            else frost.ClearBackdrop();
            bool enabled = frost.Visibility == Visibility.Visible;
            if (enabled != before) tint.SetResourceReference(Border.BackgroundProperty, enabled ? "GlassPresentationDockFill" : "GlassPresentationPopup");
        }
    }
    void Detach()
    {
        LayoutUpdated -= LayoutChanged;
        foreach (var (_, tint, frost) in Overlays)
        {
            frost.ClearBackdrop();
            tint.SetResourceReference(Border.BackgroundProperty, "GlassPresentationPopup");
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Detach();
        active?.Dispose();
        active = null;
        Overlays.Clear();
        Scene.Children.Clear();
        Children.Clear();
        memory.Leave();
    }
}
