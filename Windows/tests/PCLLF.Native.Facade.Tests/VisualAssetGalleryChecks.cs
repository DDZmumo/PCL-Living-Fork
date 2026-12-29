extern alias classic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Classic = classic::PCL;
using PCL;
using Controller = PCLCS.ResourcePageController<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using View = PCLCS.ResourcePageView<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;

namespace PCLLF.Native.Facade.Tests;

internal static class VisualAssetGalleryChecks
{
    internal static void Run(VisualAssetChecks.Scope scope)
    {
        string shots = Path.Combine(scope.Root, "screenshots");
        foreach (string name in new[] { "one.png", "two.png", "three.png" })
            VisualAssetChecks.WritePng(Path.Combine(shots, name));
        const Classic.InstanceResourceKind kind = Classic.InstanceResourceKind.Screenshots;
        var items = Classic.InstanceResourceStore.Scan(shots, shots, kind, CancellationToken.None);
        Native.Check(items.Count == 3, "Screenshot scan lost fixture PNGs.");
        var page = new Classic.PageInstanceResources(kind);
        var panel = new Grid { Background = Brushes.AliceBlue, Children = { page } };
        try {
            page.ShowResources(shots, shots, items);
            var grid = page.PanScreenshots;
            VisualAssetChecks.Check("gallery", 61, grid.Columns == 2 && grid.Children.Count == 3 &&
                grid.Visibility == Visibility.Visible && page.FindName("CardPreview") is null);
            var tiles = grid.Children.Cast<Classic.MyScreenshotItem>().ToArray();
            var entries = tiles.Select(tile => tile.Entry).ToArray();
            Native.Check(entries.ToHashSet().SetEquals(items), "Gallery sorting changed the scanned screenshot set.");
            var opened = new List<ProcessStartInfo>();
            void Click(int index, int count) => page.ScreenshotClick(entries[index], count, opened.Add);
            Click(0, 1);
            VisualAssetChecks.Check("gallery", 66, opened.Count == 0 && tiles[0].Checked);
            Click(0, 2);
            VisualAssetChecks.Check("gallery", 68, opened.Count == 1 && opened[0].UseShellExecute &&
                opened[0].FileName == entries[0].FullPath && opened[0].Arguments == "");
            Click(1, 1);
            VisualAssetChecks.Check("gallery", 70, !tiles[0].Checked && tiles[1].Checked && opened.Count == 1);
            page.ChangeAllSelected(true);
            VisualAssetChecks.Check("gallery", 72, tiles.All(tile => tile.Checked) &&
                page.CardSelect.Visibility == Visibility.Visible && page.BtnExport.IsEnabled);
            page.ChangeAllSelected(false);
            VisualAssetChecks.Check("gallery", 74, page.CardSelect.Visibility == Visibility.Collapsed);
            page.SearchBox.Text = "two";
            VisualAssetChecks.Check("gallery", 76, grid.Children.Count == 1 &&
                ((Classic.MyScreenshotItem)grid.Children[0]).Entry.Name == "two.png");
            page.SearchBox.Text = "";
            page.PanLoad.Visibility = Visibility.Collapsed;
            page.PanAllBack.Visibility = Visibility.Visible;
            page.PanAllBack.Opacity = 1;
            foreach (Classic.MyScreenshotItem tile in grid.Children) {
                string path = tile.Entry.FullPath!;
                var bitmap = Classic.InstanceResourceStore.LoadImage(path, 640);
                Native.Check(bitmap.IsFrozen && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "Thumbnail decode failed.");
                tile.Thumbnail.Source = bitmap;
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            VisualAssetChecks.Render(panel, Path.Combine(scope.Root, "screenshot-gallery.png"), 780, 720);
            Click(0, 1);
            VisualAssetChecks.Check("gallery", 83, opened.Count == 1);
        } finally {
            var loader = Native.Get(page, "ResourceLoader")!;
            var producer = Native.Get(loader, "LastRunningThread") as Thread;
            Native.Call(page.GetType(), "PageUnloaded", page);
            page.PageOnForceExit();
            panel.Children.Clear();
            VisualAssetChecks.Pump(() => producer is null || !producer.IsAlive, "gallery loader stopped");
            VisualAssetChecks.Drain();
            Native.Check(producer is null, "Unloaded gallery unexpectedly started a worker.");
        }
        RealCard(scope, items[0]);
    }

    internal static void CheckWorkbench(VisualAssetChecks.Scope scope)
    {
        string shots = Path.Combine(scope.Root, "screenshots");
        var items = InstanceResourceStore.Scan(shots, shots, InstanceResourceKind.Screenshots, CancellationToken.None);
        try {
            using var page = new GlassLocalResourcesPage(FileTaskShell.Install(), InstanceResourceKind.Screenshots);
            var controller = (Controller)Native.Get(page, "_controller")!;
            var view = (View)Native.Get(controller, "View")!;
            try {
                controller.ShowResources(shots, shots, items);
                var grid = view.PanScreenshots;
                var rows = grid.Children.Cast<GlassResourceScreenshot>().ToArray();
                Native.Check(grid.Columns == 1 && rows.Length == 3 && rows.Select(row => row.Entry).ToHashSet().SetEquals(items),
                    "Modern screenshot list lost its compact layout or entries.");
                var opened = new List<ProcessStartInfo>();
                controller.ScreenshotClick(rows[0].Entry, 1, opened.Add);
                Native.Check(rows[0].Checked && opened.Count == 0, "Single click opened a viewer.");
                controller.ScreenshotClick(rows[1].Entry, 2, opened.Add);
                Native.Check(!rows[0].Checked && rows[1].Checked && opened.Count == 1 && opened[0].UseShellExecute &&
                    opened[0].FileName == rows[1].Entry.FullPath, "Screenshot activation lost its file association.");
                controller.ChangeAllSelected(true);
                Native.Check(rows.All(row => row.Checked) && view.BtnExport.IsEnabled, "Screenshot export unavailable.");
                controller.ChangeAllSelected(false);
                Native.Check(!view.BtnExport.IsEnabled && !rows.Any(row => row.Checked), "Screenshot selection was not cleared.");
                view.SetSearch("two");
                Native.Check(grid.Children.Count == 1 && ((GlassResourceScreenshot)grid.Children[0]).Entry.Name == "two.png",
                    "Modern screenshot search did not filter the gallery.");
            } finally { controller.PageUnloaded(); }
        } finally { FileTaskShell.CloseUnshownHosts(); }
    }

    private static void RealCard(VisualAssetChecks.Scope scope, Classic.InstanceResourceEntry entry)
    {
        Classic.MyScreenshotItem card = new() { Width = 320, Height = 220 };
        card.Bind(entry);
        Grid viewport = new(); viewport.Children.Add(card);
        Window window = new() { Content = viewport, Width = 400, Height = 300, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        object controller = Native.Get(card, "Controller")!;
        bool submitted = false, terminalSeen = false;
        try
        {
            window.Show(); window.UpdateLayout(); VisualAssetChecks.Pump(() => card.IsLoaded && viewport.ActualHeight > 0, "genuine Main screenshot card Loaded");
            card.UpdateViewport(viewport); submitted = true;
            Image image = VisualAssetChecks.Find<Image>(card, "Thumbnail");
            VisualAssetChecks.Pump(() => image.Source is not null && (bool)Native.Get(controller, "ready")! && !(bool)Native.Get(controller, "loading")!, "genuine Main async thumbnail completion");
            terminalSeen = true;
            Native.Check(image.Source is BitmapSource bitmap && bitmap.IsFrozen && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "Actual Main async PNG dimensions/freeze changed.");
            BitmapSource decoded = (BitmapSource)image.Source;
            FormatConvertedBitmap bgra = new(decoded, PixelFormats.Bgra32, null, 0); byte[] pixel = new byte[4]; bgra.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            Native.Check(pixel.SequenceEqual(new byte[] { 237, 149, 100, 255 }), "Actual Main async thumbnail did not decode the fixture CornflowerBlue pixels.");
            string path = entry.FullPath!;
            using (FileStream unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            viewport.Children.Remove(card); VisualAssetChecks.Pump(() => !card.IsLoaded && image.Source is null, "genuine Main card unload release");
        }
        finally
        {
            try
            {
                // Do not Release/revise the pending valid request before its completion:
                // waiting for ready proves its actual UI terminal callback ran.
                if (submitted && !terminalSeen) VisualAssetChecks.Pump(() => (bool)Native.Get(controller, "ready")! && !(bool)Native.Get(controller, "loading")!, "Main image operation terminal callback", 8000);
                card.ReleaseThumbnail(); window.Content = null; window.Close(); VisualAssetChecks.Drain();
            }
            catch (Exception error) { VisualAssetChecks.FailClosed(scope.Environment, "Actual Main image task did not quiesce", error); }
        }
    }
}
