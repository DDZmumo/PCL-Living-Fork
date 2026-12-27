using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLLF.Native.Facade.Tests;

internal static class VisualAssetBackgroundChecks
{
    internal static void Run(VisualAssetChecks.Scope scope) {
        using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
        Native.Check(view.FindName("BodyFrame") is Border, "The native workbench is missing its body surface.");
        var entry = PCL.Settings.Entries[PCLCS.ShellScopedSettings.WorkbenchKey("UiBackgroundMode")];
        VisualAssetChecks.Check("background", 17, entry.Source == PCL.Settings.Sources.Normal &&
            Equals(entry.DefaultValue, 0) && entry.OnChanged is not null);
        var image = new Canvas { Background = Brushes.CornflowerBlue };
        var panel = new Grid { Children = { image } };
        var opacity = PCL.Settings.Entries[PCLCS.ShellScopedSettings.WorkbenchKey("UiBackgroundOpacity")].ValueCache;
        var colorful = PCL.Settings.Entries[PCLCS.ShellScopedSettings.WorkbenchKey("UiBackgroundColorful")].ValueCache;
        var savedOpacity = opacity[""];
        try {
            foreach (int mode in new[] { 1, 0, 1, 0 }) {
                entry.ValueCache[""] = mode;
                PCL.ModSecret.ApplyMainBackground(panel, image);
                if (mode == 1) {
                    VisualAssetChecks.Check("background", 34, image.Visibility == Visibility.Collapsed &&
                        panel.Background is SolidColorBrush plain && plain.Color == Colors.White);
                } else {
                    VisualAssetChecks.Check("background", 37, image.Visibility == Visibility.Visible && panel.Background is LinearGradientBrush);
                }
                VisualAssetChecks.Check("background", 40, Equals(opacity[""], savedOpacity) && Equals(colorful[""], true) &&
                    ReferenceEquals(image.Background, Brushes.CornflowerBlue));
                VisualAssetChecks.Render(panel, Path.Combine(scope.Root, $"background-mode-{mode}.png"), 800, 660);
            }
            entry.ValueCache[""] = 1;
            colorful[""] = false;
            PCL.ModSecret.ApplyMainBackground(panel, image);
            VisualAssetChecks.Check("background", 51, panel.Background is SolidColorBrush white && white.Color == Colors.White);
            entry.ValueCache[""] = 0;
            PCL.ModSecret.ApplyMainBackground(panel, image);
            VisualAssetChecks.Check("background", 53, panel.Background is SolidColorBrush gray &&
                gray.Color == Color.FromRgb(245, 245, 245) && image.Visibility == Visibility.Visible);
        } finally {
            panel.Children.Clear();
        }
    }
}
