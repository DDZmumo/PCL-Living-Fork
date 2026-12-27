// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PCL;
using PCLLF.Wpf.Glass;
using Folder = PCL.ModMinecraft.McFolder;
using static PCLLF.Native.Facade.Tests.GlassFeedbackChecks;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceFolderMenuChecks
{
    internal static void Run(FormMain window, GlassLauncherView view, string root, Action<int> preview)
    {
        var folders = ModMinecraft.McFolderList;
        var selection = Native.State(typeof(ModMinecraft), "_McFolderSelected");
        var selected = selection.GetValue(null);
        double left = window.Left, top = window.Top;
        var host = (Grid)view.FindName("BodyContentRoot");
        var sidebar = (StackPanel)view.FindName("SidebarPanel");
        var scroller = (ScrollViewer)view.FindName("SidebarScroller");
        try {
            // Give the real sidebar more rows than fit in the viewport. No folder command is executed.
            ModMinecraft.McFolderList = Enumerable.Range(1, 28).Select(i => new Folder {
                Name = $"菜单测试 {i}", Location = Path.Combine(root, $"folder-{i}"), Type = Folder.Types.Custom
            }).ToList();
            var first = ModMinecraft.McFolderList[0];
            selection.SetValue(null, first.Location);
            Native.Check(Native.Static("PCL.GlassShellIntegration", "ShowFolderMenu", first, new Button(), false, true) is null,
                "A detached folder row opened a menu at the desktop origin.");
            Navigate(FormMain.PageType.InstanceSelect);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassInstanceSelectionPage { IsLoaded: true } &&
                !view.IsTransitioning && sidebar.IsVisible && sidebar.IsHitTestVisible, "folder sidebar on the instance page");
            window.UpdateLayout();
            var buttons = Visuals(sidebar).OfType<Button>().ToArray();
            var gear = buttons.Single(b => AutomationProperties.GetName(b) == first.Name + "：" + PCLCS.LauncherText.Get("文件夹操作"));
            var menu = Open(gear, context: false);
            CheckAnchor(menu, gear, above: false);
            // Keyboard and automation invocations have no intervening PreviewMouseDown.
            var firstMenu = menu;
            menu = Open(gear, context: false);
            Native.Check(firstMenu.Parent == null, "A repeat invocation left the old folder menu attached.");
            Point before = menu.PointToScreen(default);
            window.Left += 173;
            window.Top += 91;
            VisualAssetChecks.Pump(() => (menu.PointToScreen(default) - before).Length > 50, "folder menu follows its window");
            CheckAnchor(menu, gear, above: false);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(menu)!, Environment.TickCount, Key.Escape) {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            menu.RaiseEvent(escape);
            Native.Check(escape.Handled && menu.Parent == null && view.PageContentHost.Content is GlassInstanceSelectionPage,
                "Escape failed to dismiss just the folder menu.");

            // The offscreen window leaves the desktop pointer outside the row. A routed right-click
            // must fall back to that row instead of placing the menu at the real cursor.
            var bottom = buttons.Last(b => ModMinecraft.McFolderList.Any(f => f.Name == AutomationProperties.GetName(b)) &&
                b.TranslatePoint(new Point(0, b.ActualHeight), scroller).Y <= scroller.ViewportHeight);
            menu = Open(bottom, context: true);
            CheckAnchor(menu, bottom, above: true);
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            });
            Native.Check(menu.Parent == null, "Clicking outside left the folder menu open.");

            menu = Open(gear, context: false);
            window.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) {
                RoutedEvent = Mouse.PreviewMouseWheelEvent
            });
            Native.Check(menu.Parent == null, "Scrolling left a folder menu at the old location.");

            menu = Open(gear, context: false);
            Navigate(FormMain.PageType.Launch);
            VisualAssetChecks.Pump(() => menu.Parent == null && view.PageContentHost.Content is GlassHomePage,
                "leaving the instance page dismisses the folder menu");
            Console.WriteLine("PASS instance folder menu: gear, right-click, window movement, upward placement, Escape, outside click and navigation.");
        } finally {
            ModMinecraft.McFolderList = folders;
            selection.SetValue(null, selected);
            window.Left = left;
            window.Top = top;
            if (window.PageCurrent.Page != FormMain.PageType.Launch) Navigate(FormMain.PageType.Launch);
        }

        void Navigate(FormMain.PageType page)
        {
            window.PageChange(page);
            preview((int)page);
            window.RefreshGlassShell();
        }

        GlassSurface Open(Button target, bool context)
        {
            if (context) {
                var right = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right) {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent
                };
                target.RaiseEvent(right);
                Native.Check(right.Handled, "The folder row ignored a right-click.");
            } else target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var surface = host.Children.OfType<GlassSurface>().Single(item => AutomationProperties.GetAutomationId(item) == "Instances.FolderMenu");
            VisualAssetChecks.Pump(() => surface.IsVisible && surface.IsLoaded && surface.ActualWidth > 0, "folder menu layout");
            var panel = (StackPanel)surface.Child;
            var actions = panel.Children.OfType<Button>().ToArray();
            string[] expected = ["打开", "刷新", "重命名", "移出列表", "删除"];
            Native.Check(panel.Children.Count == 6 && panel.Children[3] is Border &&
                actions.Select(AutomationProperties.GetName).SequenceEqual(expected.Select(name => PCLCS.LauncherText.Get(name))) &&
                actions.All(action => Visuals(action).OfType<System.Windows.Shapes.Path>().Any(path => path.Data != null) &&
                    Visuals(action).OfType<TextBlock>().Any(text => text.FontFamily.Equals(GlassControls.BodyFont))),
                "The custom folder menu lost an action, separator, glyph or body font.");
            return surface;
        }

        void CheckAnchor(GlassSurface surface, Button target, bool above)
        {
            Point local = target.PointFromScreen(surface.PointToScreen(default));
            double expectedY = above ? -surface.ActualHeight - 4 : target.ActualHeight + 4;
            var bounds = surface.TransformToAncestor(host).TransformBounds(new Rect(surface.RenderSize));
            Native.Check(Math.Abs(local.X) < 2 && Math.Abs(local.Y - expectedY) < 2 && new Rect(host.RenderSize).Contains(bounds),
                $"Folder menu escaped its anchor: local={local}, expected Y={expectedY}, bounds={bounds}, host={host.RenderSize}.");
        }
    }
}
