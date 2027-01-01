// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Only used in the temporary desktop fixture. WPF reference captures use
    // identical logical window sizes and the same built-in day/night images.
    private static async Task CaptureModernWindows(Window window, Workbench vm)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCLLF_AVA_EVIDENCE"))) throw new InvalidOperationException("Missing evidence directory");
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        await Until(() => !vm.JavaScanning && vm.Selected != null, "finish discovery before comparison");
        vm.Data.Motion = false;
        vm.Expanded = false;
        vm.Data.RecentWorlds = false;
        vm.PickGame(vm.Versions.Single(g => g.Id == "1.21.1"), false);
        vm.UpdateRecent();
        vm.Data.For(vm.Selected!).Memory = 4096;
        vm.Data.For(vm.Selected!).AutomaticMemory = false;
        vm.Data.BackgroundOpacity = 748;
        vm.Data.SidebarStrength = 75;
        vm.Data.SidebarColor = "wallpaper";
        vm.PanelOpacity = vm.Data.Opacity = .85;
        vm.Data.VisualMode = 1;
        vm.Data.Wallpaper = "";
        vm.ApplyGamePreferences();
        ((MainWindow)window).OutputWindow?.Retire();
        var pages = new (string Key, Route Page)[]
        {
            ("home",Route.Home), ("instance",Route.GameOptions), ("overview",Route.Overview),
            ("login",Route.GameAccount), ("instance-java",Route.GameJava), ("modify",Route.GameModify),
            ("packs",Route.Packs), ("mods",Route.Mods), ("clone",Route.Clone), ("export",Route.Export),
            ("global",Route.Launch), ("global-java",Route.Java), ("global-language",Route.Language),
            ("global-system",Route.System), ("global-experiments",Route.Experiments),
            ("appearance",Route.Appearance), ("help",Route.Help), ("links",Route.Links),
            ("about",Route.About), ("tasks",Route.Tasks), ("instances",Route.Instances)
        };
        foreach (var theme in new[] { "night", "light" })
        {
            vm.Home();
            if (vm.Dark != (theme == "night")) vm.ThemeCommand.Execute(null);
            await Until(() => Wallpaper.Scene(vm) is { ResidentWallpapers: 1 } s &&
                s.ShowNight == vm.Dark && s.Palette.Colors.Length > 0, "settle active day/night wallpaper");
            await Task.Delay(410);
            foreach (int width in new[] { 1110, 1360 })
            {
                var size = SetTestViewport(window, width, width == 1110 ? 740 : 840);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                foreach (var (key, route) in pages)
                {
                    if (route == Route.Home) vm.Home();
                    else vm.Go(route);
                    if (route == Route.Export) await WaitForExportCatalog(window, host);
                    if (route == Route.GameModify)
                        await Until(() => window.GetVisualDescendants().OfType<Button>().Any(b =>
                            Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "Install.Choose.Minecraft"),
                            "install page published");
                    await Task.Delay(265);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    Check(vm.Page == route, $"wrong reference route {vm.Page} for {route}");
                    var name = $"match-{theme}-{key}-{size.Width:0}";
                    Snapshot(window, name);
                }
            }
        }
        Console.WriteLine($"PASS {pages.Length} reference pages at two sizes in both themes");
    }
}
