// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static void CheckDisplayGeometry()
    {
        Check(MainWindow.NormalLauncherSize(new Size(1214, 740), 104) == (1110, 740) &&
            MainWindow.NormalLauncherSize(new Size(1140, 740), 30) == (1110, 740) &&
            MainWindow.NormalLauncherSize(new Size(720, 524), 0) == (760, 540),
            "restored window size is independent of DPI and transient rail expansion");
        var minimum = new Size(760, 540);
        var left = new PixelRect(-1600, -160, 1600, 1000);
        var moved = MainWindow.FitWorkArea(left, new PixelRect(-1800, -220, 1350, 825), 1.25, minimum, 0, false);
        Check(moved.Bounds == new PixelRect(-1600, -160, 1350, 825) && moved.Minimum == minimum,
            "same-DPI move to a negative origin only clamps the position");
        var compact = MainWindow.FitWorkArea(new PixelRect(1920, 60, 1451, 971),
            new PixelRect(1960, 25, 2368, 1320), 2, minimum, 104, true);
        Check(compact.Bounds == new PixelRect(1920, 60, 1451, 971) && compact.Minimum == new Size(725, 485) &&
            compact.RailPixels == 0, "small monitor drops the external allowance and lowers both minima");
        var partial = MainWindow.FitWorkArea(left, new PixelRect(-1563, -100, 1225, 775), 1.25, minimum, 0, true);
        Check(partial.RailPixels == 37 && partial.Bounds == new PixelRect(-1600, -100, 1262, 775),
            "partially available left rail");
        // The platform moves and scales the current window before the destination callback.
        var next = MainWindow.FitWorkArea(new PixelRect(0, -1760, 2560, 1680),
            new PixelRect(400, -1480, 1514, 930), 1.5, minimum, partial.RailPixels / 1.25, true);
        Check(next.RailPixels == 156 && next.Bounds == new PixelRect(288, -1480, 1626, 930),
            "replace a 37px allowance with a 150% rail without changing the body");

        int count = 0;
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.25, 2.5 })
        foreach (int width in new[] { 760, 810, 900, 930, 960, 980, 1080, 1360 })
        foreach (int gap in new[] { 0, 1, 37, 64, 103, 104, 175, 480 })
        {
            var work = new PixelRect(-5120, 30, 5120, 2120);
            var original = new PixelRect(work.X + gap, 88, (int)Math.Round(width * scale), (int)(620 * scale));
            var open = MainWindow.FitWorkArea(work, original, scale, minimum, 0, true);
            var allowance = open.RailPixels / scale;
            var again = MainWindow.FitWorkArea(work, open.Bounds, scale, minimum, allowance, true);
            var closed = MainWindow.FitWorkArea(work, open.Bounds, scale, minimum, allowance, false);
            Check(open.RailPixels == Math.Min(gap, (int)Math.Round(104 * scale)) &&
                open.Bounds.Right == original.Right && open.Bounds.X >= work.X &&
                open == again && closed.Bounds == original && closed.RailPixels == 0 && closed.Minimum == minimum,
                $"display geometry drift at {scale:P0} width {width}, left gap {gap}px");
            count++;
        }
        Console.WriteLine($"PASS {count} simulated DPI/rail layouts, negative origins and changes of monitor");
    }

    private static async Task CheckMonitorTransfer(Window window, Workbench vm)
    {
        CheckDisplayGeometry();
        var source = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary!;
        var target = window.Screens.All.Where(s => s.Bounds != source.Bounds && s.WorkingArea.Width > 0 &&
            s.WorkingArea.Height > 0).OrderByDescending(s => Math.Abs(s.Scaling - source.Scaling)).FirstOrDefault();
        if (target == null)
        {
            Console.WriteLine("SKIP physical monitor transfer: one distinct display");
            return;
        }
        var saved = (window.Position, window.Width, window.Height, vm.Data.Motion, vm.Expanded);
        async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        try
        {
            vm.Data.Motion = false;
            vm.Expanded = false;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await Layout();
            vm.Expanded = true;
            await Layout();
            var work = target.WorkingArea;
            var pixels = PixelSize.FromSize(window.ClientSize, target.Scaling);
            window.Position = new PixelPoint(work.X + Math.Max(0, (work.Width - pixels.Width) / 2),
                work.Y + Math.Max(0, (work.Height - pixels.Height) / 2));
            await Until(() => window.Screens.ScreenFromWindow(window)?.Bounds == target.Bounds &&
                Math.Abs(window.RenderScaling - target.Scaling) < .01, "transfer expanded shell to another monitor");
            await Layout();
            var dpi = window.RenderScaling;
            var actual = PixelSize.FromSize(window.ClientSize, dpi);
            Check(window.Position.X >= work.X - 1 && window.Position.Y >= work.Y - 1 &&
                window.Position.X + actual.Width <= work.Right + 1 && window.Position.Y + actual.Height <= work.Bottom + 1 &&
                window.MinWidth == Math.Min(760, Math.Floor(work.Width / dpi)) &&
                window.MinHeight == Math.Min(540, Math.Floor(work.Height / dpi)), "fit destination work area");
            var size = vm.LauncherSize();
            vm.Expanded = false;
            await Layout();
            var folded = PixelSize.FromSize(window.ClientSize, dpi);
            Check(Math.Abs(folded.Width - size.Width) <= 1 && folded.Height == size.Height,
                "destination game resolution excludes the rail");
            Console.WriteLine($"PASS physical transfer from {source.Scaling:P0} to {dpi:P0}");
        }
        finally
        {
            vm.Expanded = false;
            window.Position = saved.Position;
            await Until(() => window.Screens.ScreenFromWindow(window)?.Bounds == source.Bounds, "return to source monitor");
            await Layout();
            window.Width = saved.Width;
            window.Height = saved.Height;
            window.Position = saved.Position;
            vm.Expanded = saved.Expanded;
            vm.Data.Motion = saved.Motion;
            await Layout();
        }
    }
}
