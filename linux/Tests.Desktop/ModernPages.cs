// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.Desktop.Backend;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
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
        window.Width = 1360;
        window.Height = 840;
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
            await Page(Route.Export, "导出内容列表");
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
            await Page(Route.BackupSettings);
            await CheckResourceLayout(window, vm, host);
            await CheckWpfLayout(window, vm, host);
            window.Width = 810;
            window.Height = 620;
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
}
