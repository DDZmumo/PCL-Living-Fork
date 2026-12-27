using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using Controller = PCLCS.ResourcePageController<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using View = PCLCS.ResourcePageView<PCL.ModMinecraft.McInstance, PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;

namespace PCLLF.Native.Facade.Tests;

internal static class VisualAssetGalleryChecks
{
    internal static void CheckWorkbench(VisualAssetChecks.Scope scope)
    {
        string shots = Path.Combine(scope.Root, "screenshots");
        foreach (string name in new[] { "one.png", "two.png", "three.png" })
            VisualAssetChecks.WritePng(Path.Combine(shots, name));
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

}
