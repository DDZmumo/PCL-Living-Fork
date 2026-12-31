// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.Desktop.Backend;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Windows can cap a borderless window below 1360 × 840 DIP at high DPI.
    // Compute the expected size from the monitor, independently of the measured layout.
    private static Size SetTestViewport(Window window, double width, double height)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary
            ?? throw new InvalidOperationException("Missing display for desktop layout test.");
        var available = screen.WorkingArea.Size.ToSize(window.RenderScaling);
        var requested = new Size(Math.Min(width, Math.Floor(available.Width)),
            Math.Min(height, Math.Floor(available.Height)));
        window.Width = requested.Width;
        window.Height = requested.Height;
        return requested;
    }

    // This runs only inside Program.Main's disposable preview profile.
    private static async Task CheckModernPages(Window window, Workbench vm)
    {
        var selected = vm.Selected!;
        var motion = vm.Data.Motion;
        var width = window.Width;
        var height = window.Height;
        var world = Path.Combine(selected.Data, "saves", "Maps-1");
        var archives = LibraryFiles.BackupFolder(selected);
        vm.Data.Motion = false;
        var wide = SetTestViewport(window, 1360, 840);
        Console.WriteLine($"Modern workspace {wide} DIP at {window.RenderScaling:P0}");
        WriteWorld(world, "森林营地", 1_735_689_600_000);
        await File.WriteAllBytesAsync(Path.Combine(world, "icon.png"), TestIcon());
        await LibraryFiles.Backup(world, archives, default);
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        bool Has(string label) => host.GetVisualDescendants().OfType<TextBlock>().Any(t =>
            t.IsEffectivelyVisible && t.Text?.Contains(PCLCS.LauncherText.Get(label), StringComparison.Ordinal) == true);
        async Task Page(Route route, string? label = null, string suffix = "")
        {
            vm.Go(route);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            if (label != null) await Until(() => Has(label), $"render {route} / {label}");
            await Task.Delay(260);
            Check(vm.Page == route && ReferenceEquals(selected, vm.Selected), $"route/selection changed at {route}");
            Snapshot(window, "windows-" + route.ToString().ToLowerInvariant() + suffix);
        }

        try
        {
            await Page(Route.Overview, "快捷方式");
            await Page(Route.GameOptions);
            await Page(Route.GameAccount);
            await CheckAccountDraft(window, vm);
            await Page(Route.GameJava, "这个实例使用哪个 Java");
            await CheckInstanceJavaPage(window, vm);
            await Page(Route.GameModify);
            await Page(Route.GamePersonal);
            await Page(Route.PackUpdate);
            await Page(Route.Clone);
            // The step 2 heading is also shown while the export catalog is loading.
            await Page(Route.Export, "打包设置");
            await CheckExportMotion(window, vm, host);
            await Page(Route.Backups, "还原点设置");
            await Page(Route.Saves, "森林营地");
            var folder = host.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                b.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "备份 1"));
            Check(folder != null, "world backups should be grouped next to the world");
            folder!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => Has("Maps-1-"), "expand the exact world's backup");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            await Task.Delay(200);
            Snapshot(window, "windows-saves-expanded");
            await Page(Route.Packs);
            await Page(Route.Shaders);
            await Page(Route.InstanceSchematics);
            await Page(Route.Screenshots);
            await Page(Route.Keybindings);
            await Page(Route.Tasks, "总进度");
            await Page(Route.Updates, "检查更新");
            await Page(Route.Tools);
            await Page(Route.Links);
            await CheckHelpLayout(window, vm, host, wide);
            await Page(Route.BackupSettings);
            await CheckResourceLayout(window, vm, host, wide);
            await CheckWpfLayout(window, vm, host);
            SetTestViewport(window, 810, 620);
            await Page(Route.Overview, "快捷方式", "-compact");
            await Page(Route.GameJava, "这个实例使用哪个 Java", "-compact");
            await Page(Route.GameAccount, null, "-compact");
            await Page(Route.Clone, null, "-compact");
            await Page(Route.Export, "导出内容列表", "-compact");
            Console.WriteLine("PASS modern pages, wide and compact layouts, exact world backup expansion, stable selection.");
        }
        finally
        {
            vm.Home();
            window.Width = width;
            window.Height = height;
            vm.Data.Motion = motion;
        }
    }

    private static async Task CheckHelpLayout(Window window, Workbench vm, WorkspaceHost host, Size wide)
    {
        const string title = "帮助 JSON 格式";
        vm.Go(Route.Help);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        TextBox? Search() => host.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(box => box.IsEffectivelyVisible && AutomationProperties.GetName(box) == PCLCS.LauncherText.Get("搜索帮助"));
        await Until(() => Search() != null, "open help search");
        Check(host.FindVersion(), "help keyboard shortcut");
        Search()!.Text = "JSON";
        Button? Topic() => host.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == title);
        await Until(() => Topic() != null, "find help reference by its title");
        Topic()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Grid? Table() => host.GetVisualDescendants().OfType<Grid>()
            .FirstOrDefault(grid => grid.IsEffectivelyVisible && grid.Classes.Contains("helpReferenceTable"));
        await Until(() => Table() is { Bounds.Width: > 0 }, "load help reference table");
        var table = Table()!;
        var viewport = table.GetVisualAncestors().OfType<ScrollViewer>().First();
        Check(table.RowDefinitions.Count == 11 && table.ColumnDefinitions.Count == 4 && table.Children.Count == 44,
            "bundled help reference geometry");
        foreach (bool compact in new[] { false, true })
        {
            if (compact) SetTestViewport(window, 810, 620);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var first = table.Children.Where(cell => Grid.GetRow(cell) == 0).OrderBy(Grid.GetColumn).ToArray();
            Check(first.Length == 4 && first.All(cell => cell.Bounds.Width > 0 && cell.Bounds.Right <= table.Bounds.Width + 1),
                "help columns fit the content area");
            for (int column = 1; column < first.Length; column++)
                Check(first[column].Bounds.Left >= first[column - 1].Bounds.Right - 1, "help columns do not overlap");
            Check(table.Children.Where(c => Grid.GetRow(c) == 1).All(c => c.Bounds.Y >= first.Max(cell => cell.Bounds.Bottom) - 1),
                "help reference rows do not overlap");
            first[0].BringIntoView();
            await Task.Delay(220);
            Snapshot(window, compact ? "windows-help-compact" : "windows-help");
            if (compact)
            {
                Check(viewport.Extent.Width > viewport.Viewport.Width, "narrow help table can scroll horizontally");
                first[^1].BringIntoView();
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Check(viewport.Offset.X > 0 && first[^1].Bounds.Right <= viewport.Offset.X + viewport.Viewport.Width + 1,
                    "rightmost help column is reachable");
            }
        }
        window.Width = wide.Width;
        window.Height = wide.Height;
        Check(host.ConsumeBack(false), "help detail handles back");
        await Until(() => Search()?.Text == "JSON" && Topic() != null, "restore help search on back");
        Check(host.FindVersion() && host.ConsumeBack(true) && string.IsNullOrEmpty(Search()!.Text), "escape clears help search");
        Console.WriteLine("PASS help reference grid, compact layout, search, back and keyboard clear");
    }
}
