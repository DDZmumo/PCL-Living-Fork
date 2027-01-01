// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckSettings(Window window, Workbench vm, string jdk)
    {
        var data = vm.Data;
        var originalVisibility = data.Visibility;
        var original = (data.Motion, data.HiddenFeatures, vm.RevealHidden, data.Timing, vm.Confirm, vm.Runtimes);
        T? Find<T>(string title) where T : Control => window.GetVisualDescendants().OfType<T>()
            .LastOrDefault(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == PCLCS.LauncherText.Get(title));
        bool Shows(string text) => window.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == PCLCS.LauncherText.Get(text));
        try
        {
            data.Motion = false;
            data.HiddenFeatures = ["UiHiddenSetupLaunch", "UiHiddenPageFavorites", "UiHiddenFunctionInstanceModify"];
            vm.RevealHidden = false;
            vm.Runtimes = [new JavaRuntime(Path.Combine(jdk, "bin", "java.exe"), 21, "x64")
                { Vendor = "Eclipse Adoptium", Version = "21.0.1", Machine = "OpenJDK" }];
            vm.Go(Route.Launch);
            Check(vm.Page == Route.Java && vm.IsRailHidden(2) && vm.IsPageHidden(Route.GameModify), "hide routes and skip hidden settings");
            await Until(() => Shows("JDK") && Find<Button>("启动优先级") != null, "Java cards use Windows compiler name");
            Snapshot(window, "windows-java-settings");
            vm.ToggleHiddenFeatures();
            Check(!vm.IsRailHidden(2) && !vm.IsPageHidden(Route.GameModify), "F12 reveals features");
            vm.Go(Route.Launch);
            await Until(() => Find<Slider>("自定义内存") != null, "global memory settings");
            var visibility = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(c) == "Launch.Visibility");
            int before = visibility.SelectedIndex;
            bool asked = false;
            vm.Confirm = (_, _) => { asked = true; return Task.FromResult(false); };
            visibility.SelectedIndex = 0;
            Check(visibility.ItemCount == 5 && asked && visibility.SelectedIndex == before && data.Visibility == originalVisibility,
                "declining close-on-ready leaves the existing mode untouched");
            vm.Confirm = (_, _) => Task.FromResult(true);
            visibility.SelectedIndex = 0;
            Check(data.Visibility == 0, "explicit close-on-ready choice");
            visibility.SelectedIndex = before;
            vm.Confirm = original.Confirm;
            data.Visibility = originalVisibility;
            Console.WriteLine("PASS game visibility modes and close-on-ready confirmation");
            vm.ToggleHiddenFeatures();
            Check(vm.Page == Route.Java && data.HiddenFeatures.Count == 3, "restoring hidden settings reroutes active page");
            data.Timing = false;
            vm.Go(Route.Experiments);
            await Until(() => Find<ToggleButton>("启动性能分析") != null, "launch experiment control");
            var timing = Find<ToggleButton>("启动性能分析")!;
            bool prompted = false;
            vm.Confirm = (_, _) => { prompted = true; return Task.FromResult(false); };
            timing.IsChecked = true;
            timing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(prompted && !data.Timing && timing.IsChecked == false, "cancel experiment keeps its previous state");
            vm.Confirm = (_, _) => Task.FromResult(true);
            timing.IsChecked = true;
            timing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(data.Timing && timing.IsChecked == true, "confirmed experiment persists");
            vm.ToastVisible = false;
            data.HiddenFeatures = original.HiddenFeatures;
            vm.Go(Route.GameOptions);
            await Until(() => Shows("个人游戏设置") && Shows("版本隔离") && Shows("服务器") &&
                Find<TextBox>("自动进入服务器") != null, "instance launch settings and server field");
            window.UpdateLayout();
            Snapshot(window, "windows-instance-settings");
            await CheckInstanceFields(window, vm);
            vm.Go(Route.GamePersonal);
            await Until(() => Shows("个人游戏设置同步") && Shows("此版本策略") && Shows("本版本设置与全局设置对照"),
                "personal settings comparison and scope");
            window.UpdateLayout();
            Snapshot(window, "windows-instance-sync");
            Console.WriteLine("PASS settings visibility, F12, Java cards and experiment confirmation");
        }
        finally
        {
            (data.Motion, data.HiddenFeatures, vm.RevealHidden, data.Timing, vm.Confirm, vm.Runtimes) = original;
            data.Visibility = originalVisibility;
            vm.Home();
            vm.Save();
        }
    }
}
