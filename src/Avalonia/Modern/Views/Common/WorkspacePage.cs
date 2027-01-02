// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage(WorkspacePages pages)
{
    internal WorkspacePages Pages { get; } = pages;
    internal PageContext Context => Pages.Context;
    private PageSurface SurfaceSlots => Pages.Surface;

    internal Workbench vm => Context.Model;
    internal WorkspaceData Data => vm.Data;
    internal CancellationToken Token => Context.Token;
    internal bool ResourceMotion => Data.Motion && Data.VisualMode != 2;
    internal Grid deck => SurfaceSlots.Deck;
    internal SemaphoreSlim iconSlots => SurfaceSlots.IconSlots;
    internal void Go(Route target) => Context.Go(target);
    internal StackPanel body { get => SurfaceSlots.Body; set => SurfaceSlots.Body = value; }
    internal ScrollViewer viewer { get => SurfaceSlots.Viewer; set => SurfaceSlots.Viewer = value; }
    internal Grid documentHost { get => SurfaceSlots.Document; set => SurfaceSlots.Document = value; }
    internal Grid? columns { get => SurfaceSlots.Columns; set => SurfaceSlots.Columns = value; }
    internal double sidebarWidth { get => SurfaceSlots.SidebarWidth; set => SurfaceSlots.SidebarWidth = value; }
    internal Func<bool>? escapeAction { get => SurfaceSlots.Escape; set => SurfaceSlots.Escape = value; }
    internal Action? cancelSelection { get => SurfaceSlots.CancelSelection; set => SurfaceSlots.CancelSelection = value; }
    internal Action? findVersion { get => SurfaceSlots.Find; set => SurfaceSlots.Find = value; }
    internal Action? scrollHome { get => SurfaceSlots.ScrollHome; set => SurfaceSlots.ScrollHome = value; }
    internal GlassPanel? backToTop { get => SurfaceSlots.BackToTop; set => SurfaceSlots.BackToTop = value; }
}
