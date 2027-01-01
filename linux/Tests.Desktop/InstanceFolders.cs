// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckInstanceFolders(Window window, Workbench vm)
    {
        var root = vm.Root;
        var motion = vm.Data.Motion;
        var hadName = vm.Data.FolderNames.TryGetValue(root, out var name);
        IEnumerable<Border> Menus() => window.GetVisualDescendants().OfType<Border>()
            .Where(c => AutomationProperties.GetAutomationId(c) == "Instances.FolderMenu");
        try
        {
            vm.Home();
            vm.Data.Motion = false;
            vm.Data.FolderNames[root] = "测试文件夹 · A deliberately long folder label";
            vm.Go(Route.Instances);
            await Until(() => !vm.Scanning && window.GetVisualDescendants().OfType<Button>()
                .Any(b => Equals(ToolTip.GetTip(b), root) && b.IsEffectivelyVisible), "folder tab");
            window.UpdateLayout();
            var tab = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(ToolTip.GetTip(b), root));
            void Context() => tab.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
            Context();
            window.UpdateLayout();
            var first = Menus().Single();
            Check(first.GetVisualDescendants().OfType<Button>().Count() == 5, "renamed folder actions");
            Context();
            window.UpdateLayout();
            var menu = Menus().Single();
            Check(!first.IsAttachedToVisualTree() && !ReferenceEquals(menu, first), "replace an already open folder menu");
            var host = (Grid)menu.Parent!;
            Check(menu.Bounds.Left >= 7 && menu.Bounds.Top >= 7 && menu.Bounds.Right <= host.Bounds.Width - 7 &&
                menu.Bounds.Bottom <= host.Bounds.Height - 7, "folder menu stays inside workspace");
            Snapshot(window, "windows-instance-folder-menu");
            var command = menu.GetVisualDescendants().OfType<Button>().First();
            command.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Escape });
            Check(vm.Page == Route.Instances && !Menus().Any(), "Escape dismisses menu before navigating");
            tab.Focus(NavigationMethod.Tab);
            window.UpdateLayout();
            var gear = ((Grid)tab.Parent!).Children.OfType<Button>().Single(button => button != tab);
            Check(gear.IsVisible, "folder actions reachable by keyboard");
            gear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(Menus().Count() == 1, "open folder menu from gear");
            vm.Home();
            Check(!Menus().Any() && vm.Root == root, "navigation removes folder overlay and preserves current folder");
            Console.WriteLine("PASS in-window folder menu, repeated context request, bounds, Escape, gear and cleanup");
        }
        finally
        {
            if (hadName) vm.Data.FolderNames[root] = name!;
            else vm.Data.FolderNames.Remove(root);
            vm.Home();
            vm.Data.Motion = motion;
        }
    }
}
