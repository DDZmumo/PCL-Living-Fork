// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckInstanceFolderMenu(GlassLauncherView view, Action<string> capture, Action<string> log)
    {
        var row = Descendants<Button>(Part<StackPanel>(view, "SidebarPanel"))
            .First(b => AutomationProperties.GetName(b) == "音乐实例测试");
        var folder = new ModMinecraft.McFolder { Name = "音乐实例测试", Location = AppContext.BaseDirectory,
            Type = ModMinecraft.McFolder.Types.Custom };
        object? Open(FrameworkElement target, bool pointer) =>
            Native.Static("PCL.GlassShellIntegration", "ShowFolderMenu", folder, target, false, pointer);
        Native.Check(Open(new Button(), true) == null, "A detached folder row opened a popup at desktop origin.");
        foreach (bool pointer in new[] { true, false }) {
            var toggle = Part<Button>(view, "ThemeToggleButton");
            if (!pointer) {
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Observe(750);
            }
            var first = (GlassSurface)Open(row, pointer)!;
            var menu = (GlassSurface)Open(row, pointer)!;
            try {
                Native.Check(first.Parent == null && menu.Parent != null,
                    "Keyboard or automation activation left two instance folder menus.");
                VisualAssetChecks.Pump(() => menu.IsVisible && menu.IsLoaded && menu.ActualWidth > 0, "folder menu layout");
                VisualAssetChecks.Observe(180);
                var panel = (StackPanel)menu.Child;
                var items = panel.Children.OfType<Button>().ToArray();
                Native.Check(menu.IsDescendantOf(view) && panel.Children.OfType<Border>().Count() == 1 &&
                    items.Length == 5 && items.All(i => Descendants<System.Windows.Shapes.Path>(i).Any() &&
                        Descendants<TextBlock>(i).Any(t => t.FontFamily.Equals(GlassControls.BodyFont))),
                    "Folder shortcuts, command icons, font or separator missing.");
                var origin = menu.PointToScreen(new Point());
                Point local = row.PointFromScreen(origin);
                capture("neuro-instance-menu-" + (ModTheme.IsDarkTheme ? "dark" : "light"));
                Native.Check(Math.Abs(local.X) < row.ActualWidth + 12 && Math.Abs(local.Y) < menu.ActualHeight + row.ActualHeight + 12,
                    $"Folder popup escaped its row: {local}, screen {origin}.");
                if (Environment.GetEnvironmentVariable("PCLLF_NEURO_EVIDENCE") is { Length: > 0 } output) {
                    var frame = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * 1.5),
                        (int)Math.Ceiling(menu.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                    var drawing = new DrawingVisual();
                    using (var dc = drawing.RenderOpen())
                        dc.DrawRectangle(new VisualBrush(menu), null, new Rect(menu.RenderSize));
                    frame.Render(drawing);
                    VisualAssetChecks.Save(frame, Path.Combine(output, $"neuro-folder-menu-{(ModTheme.IsDarkTheme ? "dark" : "light")}.png"));
                }
                log($"PASS folder menu pointer={pointer}, row-relative position={local}, icons={items.Length}.");
            } finally {
                var window = Window.GetWindow(view);
                window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!,
                    Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                VisualAssetChecks.Observe(100);
                Native.Check(menu.Parent == null, "Escape did not close the folder menu.");
                if (!pointer) {
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Observe(750);
                }
            }
        }
    }
}
