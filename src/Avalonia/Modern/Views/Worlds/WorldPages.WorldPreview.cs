// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorldPages : WorkspacePage
{
    private WorldViewer? worldPreview;
    private int releasingWorldPreviews;
    private Control[] previewList = [];
    private Control? previewFocus;
    private Vector previewOffset;
    private Action? previewScrollHome, previewFind;

    internal bool InWorldPreview => worldPreview != null;
    internal bool ReleasingWorldPreview => releasingWorldPreviews != 0;

    private Task ShowWorldAsync(string folder) =>
        ShowPreview("Save", "世界地图", token => WorldPreviewSession.OpenSave(folder, token));

    internal Task ShowSchematicAsync(string file)
    {
        var game = vm.Selected;
        return ShowPreview("Schematic", "投影预览", token => SchematicResources.Open(file, game, token));
    }

    internal void SeedExplorerPage() => _ = ShowPreview("Seed", "种子探索器", null);

    internal Task ShowPreview(string kind, string title, Func<CancellationToken, WorldPreviewSession>? open,
        long seed = 0, string? version = null)
    {
        Token.ThrowIfCancellationRequested();
        bool standalone = vm.Page == Route.Worlds;
        var next = new WorldViewer(this, kind, title, Token, standalone);
        var previous = worldPreview;
        if (standalone)
        {
            // More -> Seed Explorer is itself a document, even without a selected game.
            viewer.IsVisible = false;
            scrollHome = null;
        }
        else if (previous == null)
        {
            // Keep the original scroll tree and its selection dock alive. Detaching
            // recycled rows would release their thumbnails and selection bindings.
            previewList = documentHost.Children.Where(c => c.IsVisible).ToArray();
            previewFocus = viewer.IsKeyboardFocusWithin
                ? TopLevel.GetTopLevel(deck)?.FocusManager?.GetFocusedElement() as Control : null;
            previewOffset = viewer.Offset;
            previewScrollHome = scrollHome;
            previewFind = findVersion;
            scrollHome = findVersion = null;
            if (backToTop != null) backToTop.IsVisible = false;
            foreach (var control in previewList) control.IsVisible = false;
        }
        worldPreview = next;
        documentHost.Children.Add(next.Root);
        try
        {
            next.Start(open, seed, version ?? vm.Selected?.Version);
            if (!standalone) Pages.Resources.ResourceEnter(next.Root);
        }
        catch
        {
            if (standalone) { ResetWorldPreview(); viewer.IsVisible = true; }
            else if (previous == null) BackFromWorldPreview();
            else { worldPreview = previous; ReleasePreview(next); }
            throw;
        }
        // A successful save -> explorer handoff replaces the save, as in
        // PreviewSelection.TryExplore. Back still restores the original list.
        if (previous != null) ReleasePreview(previous);
        return Task.CompletedTask;
    }

    private void ReleasePreview(WorldViewer preview)
    {
        // A save-to-seed handoff can leave multiple viewers draining at once.
        ++releasingWorldPreviews;
        _ = Guard(async () =>
        {
            try
            {
                documentHost.Children.Remove(preview.Root);
                await preview.CloseAsync();
            }
            finally { --releasingWorldPreviews; }
        });
    }

    internal void ResetWorldPreview(WorldViewer? expected = null)
    {
        // A cancellation posted by a retiring viewer must not close its successor.
        if (worldPreview is not { } current || expected != null && expected != current) return;
        worldPreview = null;
        ReleasePreview(current);
        previewList = [];
        previewFocus = null;
        previewScrollHome = previewFind = null;
    }

    internal bool BackFromWorldPreview()
    {
        if (worldPreview == null) return false;
        if (worldPreview.DismissPanel()) return true;
        if (previewList.Length == 0) return false;
        foreach (var control in previewList)
            if (control == viewer || control.IsEnabled) control.IsVisible = true;
        scrollHome = previewScrollHome;
        findVersion = previewFind;
        var focus = previewFocus;
        ResetWorldPreview();
        if (focus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && focus.IsAttachedToVisualTree() &&
            TopLevel.GetTopLevel(deck) is MainWindow { IsActive: true }) focus.Focus();
        viewer.Offset = previewOffset;
        if (backToTop != null) backToTop.IsVisible = viewer.Offset.Y > 160;
        Pages.Resources.ResourceEnter(viewer, returning: true);
        return true;
    }
}
