// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLLF.Modern;
using PCLLF.UI.Shared;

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
            vm.Data.Motion = true;
            Context();
            window.UpdateLayout();
            Check(Menus().Single().Opacity == 1, "in-window menu is immediately actionable with motion enabled");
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
        await CheckInstanceMotion(window, vm);
    }

    private static async Task CheckInstanceMotion(Window window, Workbench vm)
    {
        // Only Program.Main's disposable launcher profile is eligible for test instances.
        var game = vm.Selected!;
        var profile = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME")!;
        Check(game.Root == Path.Combine(profile, "game"), "temporary instance profile");
        var original = (vm.Data.Motion, vm.Data.VisualMode, vm.Data.InstanceGrid, window.Width, window.Height);
        var folders = new List<string>();
        var metadata = File.ReadAllBytes(Path.Combine(game.Folder, game.Id + ".json"));
        var marker = System.Text.Json.JsonSerializer.Serialize(new { schema = 1, sourceVersionFolder = game.Folder });
        var prefix = "motion-" + Guid.NewGuid().ToString("N")[..8];
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        IEnumerable<Control> Parts(string name) => window.GetVisualDescendants().OfType<Control>()
            .Where(c => c.Classes.Contains(name));
        Button View(string name) => window.GetVisualDescendants().OfType<Button>().Single(b =>
            AutomationProperties.GetName(b) == PCLCS.LauncherText.Get(name));
        try
        {
            vm.Data.Motion = vm.Data.InstanceGrid = false;
            vm.Data.VisualMode = 1;
            SetTestViewport(window, 1360, 840);
            for (int i = 0; i < 85; i++)
            {
                var id = $"{prefix}-{i:D3}";
                var path = Path.Combine(game.Root, "versions", id);
                Check(!Directory.Exists(path), "fresh motion fixture");
                Directory.CreateDirectory(path);
                folders.Add(path);
                File.WriteAllBytes(Path.Combine(path, id + ".json"), metadata);
                if (i < 5) continue;
                Directory.CreateDirectory(Path.Combine(path, "PCL"));
                File.WriteAllText(Path.Combine(path, "PCL", "CloneOrigin.json"), marker);
            }
            await vm.RefreshAsync();
            vm.Go(Route.Instances);
            await Until(() => Parts("instanceCopies").Any(), "load virtual clone families");
            window.UpdateLayout();
            var toggle = (Button)Parts("instanceCopies").Single();
            var copies = Parts("instanceCopiesBody").Single();
            Check(!copies.IsVisible && !copies.GetVisualDescendants().Any(), "collapsed copies allocate no rows");
            vm.Data.Motion = true;
            Check(toggle.Focus(NavigationMethod.Tab), "focus copies disclosure");
            Click(toggle);
            await Until(() => copies.Opacity is > 0 and < 1, "copies begin reveal");
            var fraction = copies.Opacity;
            Click(toggle);
            Check(!copies.IsHitTestVisible && copies.Opacity == fraction, "reverse copies without a jump");
            Click(toggle);
            Check(copies.IsHitTestVisible && copies.Opacity == fraction && toggle.IsFocused, "source retains focus on reversal");
            await Until(() => copies.Opacity == 1 && copies.Bounds.Height > 0, "finish opening copies");
            var nested = copies.GetVisualDescendants().OfType<ViewportList<Backend.Instance[]>>().Single();
            Check(nested.ItemCount == 80 && nested.GetRealizedContainers().Count() is > 0 and < 48,
                "bounded nested clone viewport");
            Snapshot(window, "windows-instances-copies");
            vm.Data.Motion = false;
            Click(toggle);
            Check(!copies.IsVisible && copies.Opacity == 0, "reduced motion closes copies synchronously");
            var group = (Button)Parts("instanceGroup").Single();
            var body = Parts("instanceGroupBody").Single();
            Click(group);
            Check(!body.IsVisible && body.Opacity == 0, "reduced motion folds the category synchronously");
            vm.Data.Motion = true;
            Click(group);
            await Until(() => body.Opacity is > 0 and < 1, "category starts opening");
            fraction = body.Opacity;
            Click(group);
            Click(group);
            Check(body.Opacity == fraction && body.IsHitTestVisible, "retarget category without restarting");
            await Until(() => body.Opacity == 1, "category settles");

            Click(View("卡片视图"));
            window.UpdateLayout();
            var lanes = body.GetVisualDescendants().OfType<ViewportList<Backend.Instance[]>>()
                .Where(c => c.IsEffectivelyVisible).OrderBy(Grid.GetColumn).ToArray();
            Check(lanes.Length > 0 && lanes.Sum(c => c.ItemCount) == 6, "family count in card layout");
            Control? Card(int column, int index) =>
                (lanes[column].ContainerFromIndex(index) as Border)?.Child;
            await Until(() => Card(0, 0) is { Opacity: > 0 and < 1, RenderTransform: MatrixTransform } first &&
                Card(lanes.Length - 1, lanes.Length == 1 ? 1 : 0) is { } next && first.Opacity > next.Opacity,
                "visible cards lead by column or by row on narrow displays");
            vm.Data.Motion = false;
            await Until(() => Card(0, 0) is { Opacity: 1, RenderTransform: null }, "finish in-flight entrance when motion is off");
            Click(View("列表视图"));
            window.UpdateLayout();
            Check(Parts("instanceCopies").Single().IsVisible, "view change preserves copy disclosure");
            Console.WriteLine("PASS instance column entrance, retargeted category and clone fold, focus, virtual copies and reduced motion");
        }
        finally
        {
            vm.Data.Motion = false;
            vm.Home();
            foreach (var folder in folders)
            {
                vm.Data.Games.Remove(folder);
                Directory.Delete(folder, true);
            }
            (vm.Data.Motion, vm.Data.VisualMode, vm.Data.InstanceGrid, window.Width, window.Height) = original;
            await vm.RefreshAsync();
        }
    }
}
