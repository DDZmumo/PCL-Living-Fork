// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static bool PopupInWorkArea(Control content)
    {
        if (TopLevel.GetTopLevel(content) is not PopupRoot { IsVisible: true } root ||
            root.Screens?.ScreenFromWindow(root) is not { } screen || content.Bounds.Width <= 0) return false;
        var area = screen.WorkingArea;
        var start = content.PointToScreen(default);
        var end = content.PointToScreen(new Point(content.Bounds.Width, content.Bounds.Height));
        return start.X >= area.X - 2 && start.Y >= area.Y - 2 &&
            end.X <= area.Right + 2 && end.Y <= area.Bottom + 2;
    }

    private static async Task CheckMenuParity(Window window, Workbench vm)
    {
        var savedFocus = window.FocusManager?.GetFocusedElement() as InputElement;
        var copy = new MenuItem
        {
            Header = "复制路径", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control),
            Icon = new Border { Width = 16, Height = 16 }
        };
        var locked = new MenuItem { Header = "锁定更新", IsChecked = true, ToggleType = MenuItemToggleType.CheckBox };
        var unavailable = new MenuItem { Header = "更新", IsEnabled = false };
        var child = new MenuItem { Header = "子菜单" };
        var more = new MenuItem { Header = "更多", Items = { child } };
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Bottom, Classes = { "folderMenu" },
            Items = { copy, locked, unavailable, new Separator(), more }
        };
        for (int i = 0; i < 20; i++) menu.Items.Add(new MenuItem { Header = i + new string('宽', 100) });
        var target = new Button { Content = "更多操作", ContextMenu = menu };
        var combo = new ComboBox { Width = 180, ItemsSource = new[] { "Java 21", new string('宽', 120) } };
        var owner = new ScrollViewer { Content = new StackPanel { Children = { target, combo, new Border { Height = 720 } } } };
        var host = new Window
        {
            Width = 520, Height = 350, Content = owner, Title = "菜单", Classes = { "reducedMotion" },
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = vm.Dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        static T Part<T>(Control c, string name) where T : Control =>
            c.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
        static void Escape(Control c) => c.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        static Color ColorOf(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
        static void CheckInk(MenuItem item, Border pane, bool dark)
        {
            var fill = ColorOf(pane.Background);
            var text = ColorOf(item.Foreground);
            Check(dark ? fill.G < 60 && text.G > 160 : fill.G > 230 && text.G < 110,
                "menu foreground contrasts against the current popup theme");
        }
        try
        {
            host.Show(window);
            await Until(() => target.IsLoaded, "load menu owner");
            target.Focus(NavigationMethod.Tab);
            menu.Open(target);
            await Until(() => copy.IsLoaded && menu.Bounds.Width > 0, "show command popup");
            var pane = Part<Border>(menu, "MenuPane");
            var surface = pane.GetVisualAncestors().OfType<GlassMenuSurface>().First();
            var scroll = Part<ScrollViewer>(menu, "PART_ScrollViewer");
            CheckInk(copy, pane, vm.Dark);
            CheckInk(unavailable, pane, vm.Dark);
            Check(surface.Opacity == 1 && pane.CornerRadius.TopLeft == 14 && pane.Padding.Left == 7 &&
                menu.Bounds.Width <= 421 && scroll.ScrollBarMaximum.Y > 0 && !scroll.AllowAutoHide &&
                !scroll.IsScrollChainingEnabled, "bounded command menu with distinct scrollbar gutter");
            Check(Part<Grid>(locked, "MenuCheck").IsVisible && !Part<Grid>(copy, "MenuCheck").IsVisible &&
                Part<ContentPresenter>(copy, "MenuGesture").Content is KeyGesture &&
                Part<ContentPresenter>(copy, "MenuIcon").Content == copy.Icon, "check, shortcut and icon");
            Check(!unavailable.Focus() && ColorOf(unavailable.Foreground) != ColorOf(copy.Foreground) &&
                ColorOf(Part<ContentPresenter>(unavailable, "PART_HeaderPresenter").Foreground) == ColorOf(unavailable.Foreground),
                "disabled command has its own readable ink");
            Check(copy.Focus(NavigationMethod.Tab) && Part<Border>(copy, "MenuFocus").IsVisible, "keyboard focus ring");
            // Move focus to the actual submenu owner. A delayed focus/hover
            // update for the preceding command can otherwise close it immediately.
            Check(more.Focus(NavigationMethod.Directional), "focus submenu owner");
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            more.IsSubMenuOpen = true;
            await Until(() => child.IsLoaded && child.Bounds.Width > 0, "open real submenu");
            Check(child.GetVisualAncestors().OfType<Border>().Any(b => b.Name == "SubMenuPane" && b.CornerRadius.TopLeft == 12),
                "submenu follows command styling");
            more.IsSubMenuOpen = false;
            scroll.Offset = new Vector(0, 60);
            await Until(() => scroll.Offset.Y > 0, "scroll command list");
            Check(owner.Offset.Y == 0 && menu.IsOpen, "menu scroll does not move the page");
            Escape(menu);
            await Until(() => !menu.IsOpen, "Escape closes command popup");

            var selected = new MenuItem { Header = "按文件名排序", IsChecked = true };
            var choices = new ContextMenu { Classes = { "choiceMenu" }, Placement = PlacementMode.Bottom, Items = { selected } };
            target.ContextMenu = choices;
            host.RequestedThemeVariant = vm.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
            choices.Open(target);
            await Until(() => selected.IsLoaded, "show choice menu");
            CheckInk(selected, Part<Border>(choices, "MenuPane"), !vm.Dark);
            Check(Part<Border>(selected, "ChoicePill").IsVisible && !Part<Grid>(selected, "MenuCheck").IsVisible &&
                Part<Border>(choices, "MenuPane").CornerRadius.TopLeft == 10 && selected.MinHeight == 34,
                "persistent compact choice indicator");

            // Exercise a real native move even on a single display. Prefer a second
            // monitor with a different DPI when the desktop actually has one.
            var origin = host.Position;
            var initial = host.RenderScaling;
            var screen = host.Screens.ScreenFromWindow(host)!;
            var other = host.Screens.All.Where(s => s.Bounds != screen.Bounds)
                .OrderByDescending(s => Math.Abs(s.Scaling - initial)).FirstOrDefault();
            var destination = other ?? screen;
            var work = destination.WorkingArea;
            var size = PixelSize.FromSize(host.ClientSize, destination.Scaling);
            host.Position = new PixelPoint(work.X + Math.Max(0, work.Width - size.Width - 30),
                work.Y + Math.Max(0, work.Height - size.Height - 80));
            await Until(() => host.Screens.ScreenFromWindow(host)?.Bounds == destination.Bounds &&
                PopupInWorkArea(choices) && TopLevel.GetTopLevel(choices) is PopupRoot popup &&
                host.Screens.ScreenFromWindow(popup)?.Bounds == destination.Bounds, "move menu and owner onto the same work area");
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            var moved = host.RenderScaling;
            Check(Part<Border>(selected, "ChoicePill").IsVisible, "moving the menu keeps its selection");
            target.IsVisible = false;
            await Until(() => !choices.IsOpen, "hide menu when its placement target disappears");
            target.IsVisible = true;
            host.UpdateLayout();
            combo.IsDropDownOpen = true;
            var drop = Part<Popup>(combo, "PART_Popup");
            var shadow = (GlassComboPopup)drop.Child!;
            var plate = (Border)shadow.Child!;
            await Until(() => drop.IsOpen && PopupInWorkArea(plate), "open bounded combo near a monitor edge");
            host.Position = origin;
            await Until(() => host.Screens.ScreenFromWindow(host)?.Bounds == screen.Bounds && PopupInWorkArea(plate) &&
                TopLevel.GetTopLevel(plate) is PopupRoot popup && host.Screens.ScreenFromWindow(popup)?.Bounds == screen.Bounds,
                "return combo popup to original screen");
            // WM_MOVE can arrive before either root has applied WM_DPICHANGED.
            // Wait for both native scales and the resulting measure, not only the positions.
            await Until(() =>
            {
                var scale = TopLevel.GetTopLevel(plate)?.RenderScaling ?? 0;
                return Math.Abs(host.RenderScaling - initial) < .001 && Math.Abs(scale - initial) < .001 &&
                    shadow.Bounds.Width * scale <= host.ClientSize.Width * host.RenderScaling + 2 &&
                    plate.Bounds.Width * scale + 2 >= combo.Bounds.Width * host.RenderScaling && PopupInWorkArea(plate);
            }, "combo uses owner dimensions in pixels after the DPI transition");
            combo.IsDropDownOpen = false;
            Console.WriteLine($"PASS popup movement {initial:P0} -> {moved:P0} -> {host.RenderScaling:P0}, displays {host.Screens.ScreenCount}");

            var edit = new MenuItem { Header = "粘贴" };
            var editMenu = new MenuFlyout { Items = { edit } };
            editMenu.ShowAt(target);
            await Until(() => edit.IsLoaded, "show editor menu");
            Check(edit.GetVisualAncestors().OfType<GlassMenuSurface>().Any(), "menu flyout shares glass surface");
            editMenu.Hide();
            host.Classes.Remove("reducedMotion");
            var list = new ScrollViewer { Content = new Button { Content = "导入 Java" }, MaxHeight = 300 };
            var flyout = new Flyout { Content = list, FlyoutPresenterClasses = { "priority" } };
            flyout.ShowAt(target);
            await Until(() => list.IsLoaded, "show custom flyout");
            var animation = list.GetVisualAncestors().OfType<GlassMenuSurface>().First();
            await Until(() => animation.Opacity == 1, "complete flyout entrance");
            Check(list.GetVisualAncestors().OfType<Border>().Any(b => b.Name == "FlyoutPane"), "custom flyout content");
            flyout.Hide();
            await Until(() => !animation.IsAttachedToVisualTree(), "detach flyout");
            Check(animation.Opacity == 1, "closing resets the reusable surface");
            Console.WriteLine("PASS command, choice, submenu, menu flyout, custom flyout, keyboard and scrolling");
        }
        finally
        {
            host.Close();
            if (window.IsActive && savedFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                savedFocus.Focus();
        }
    }
}
