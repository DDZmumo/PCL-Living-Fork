// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroDrag(GlassLauncherView view, Action<string> log)
    {
        var body = Part<Grid>(view, "BodyContentRoot");
        var header = Part<Border>(view, "Header");
        var workspace = Part<Grid>(view, "WorkspaceSurface");
        var sidebar = Part<GlassSurface>(view, "SecondarySurface");
        // The preview normally blocks the workspace and uses the real DragMove
        // handler. Check routing with normal hits but never enter the native move loop.
        bool enabled = workspace.IsHitTestVisible;
        object? handler = Native.Get(view, nameof(view.DragRequested));
        int drags = 0;
        Native.Set(view, nameof(view.DragRequested), (EventHandler)((_, _) => drags++));
        try {
            workspace.IsHitTestVisible = true;
            view.UpdateLayout();
            foreach (double fraction in new[] { .06, .22, .5, .72 }) {
                var p = new Point(body.ActualWidth * fraction, header.ActualHeight / 2);
                var hit = view.InputHitTest(body.TranslatePoint(p, view)) as UIElement;
                Native.Check(hit != null && IsDescendant(hit, header) && SceneHit(body, p) == 1,
                    $"Home caption misses the wallpaper at {fraction:P0}.");
                int before = drags;
                hit!.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
                    RoutedEvent = Mouse.MouseDownEvent
                });
                Native.Check(drags == before + 1, $"Expected one drag at {fraction:P0} of the caption.");
            }

            void CheckHit(FrameworkElement element)
            {
                var point = new Point(element.ActualWidth / 2, element.ActualHeight / 2);
                var hit = view.InputHitTest(element.TranslatePoint(point, view)) as DependencyObject;
                Native.Check(hit != null && IsDescendant(hit, element) && !IsDescendant(hit, header) && SceneHit(element, point) == 1,
                    $"Home caption intercepted {element.Name}.");
            }
            CheckHit(sidebar);
            foreach (string name in new[] { "LaunchButton", "ExpandButton", "ThemeToggleButton", "MinimizeButton", "CloseButton" })
                CheckHit(Part<Button>(view, name));
            if (view.PageContentHost.Content is PCL.GlassHomePage home && home.ModeSwitcherBar.IsVisible) {
                var tabs = Descendants<Button>(home.ModeSwitcherBar).ToArray();
                Native.Check(tabs.Length == 2, "Missing home mode buttons.");
                foreach (var tab in tabs) CheckHit(tab);
            }
            log("PASS home caption drags across the wallpaper and leaves the launcher controls clickable.");
        } finally {
            Native.Set(view, nameof(view.DragRequested), handler);
            workspace.IsHitTestVisible = enabled;
        }
    }
}
