// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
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
        var owner = new ScrollViewer { Content = new StackPanel { Children = { target, new Border { Height = 720 } } } };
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
            choices.Close();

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
