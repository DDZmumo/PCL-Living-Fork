extern alias classic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Classic = classic::PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class VisualAssetBackgroundChecks
{
    internal static void Run(VisualAssetChecks.Scope scope) {
        using var view = new PCLLF.Wpf.Glass.GlassLauncherView();
        Native.Check(view.FindName("BodyFrame") is Border, "The native workbench is missing its body surface.");
        var entry = Classic.Settings.Entries["UiBackgroundMode"];
        VisualAssetChecks.Check("background", 17, entry.Source == Classic.Settings.Sources.Normal &&
            Equals(entry.DefaultValue, 0) && entry.OnChanged is not null);
        var page = new Classic.PageSetupUI();
        var combo = page.ComboBackgroundMode;
        VisualAssetChecks.Check("background", 21, Classic.SettingService.GetKey(combo) == "UiBackgroundMode" && combo.Items.Count == 2);
        var image = new Canvas { Background = Brushes.CornflowerBlue };
        var panel = new Grid { Children = { image, page } };
        var opacity = Classic.Settings.Entries["UiBackgroundOpacity"].ValueCache;
        var colorful = Classic.Settings.Entries["UiBackgroundColorful"].ValueCache;
        var savedOpacity = opacity[""];
        // Measure the actual page without loading the user's wallpaper or music folders.
        try {
            foreach (int mode in new[] { 1, 0, 1, 0 }) {
                entry.ValueCache[""] = mode;
                Classic.SettingService.RefreshSettings(combo);
                Classic.ModSecret.ApplyMainBackground(panel, image);
                page.BackgroundRefreshUI(mode == 0, 0);
                if (mode == 1) {
                    VisualAssetChecks.Check("background", 34, image.Visibility == Visibility.Collapsed &&
                        panel.Background is SolidColorBrush plain && plain.Color == Colors.White);
                    VisualAssetChecks.Check("background", 35, page.PanBackgroundOpacity.Visibility == Visibility.Collapsed &&
                        page.CheckBackgroundColorful.Visibility == Visibility.Collapsed);
                } else {
                    VisualAssetChecks.Check("background", 37, image.Visibility == Visibility.Visible && panel.Background is LinearGradientBrush);
                    VisualAssetChecks.Check("background", 38, page.PanBackgroundOpacity.Visibility == Visibility.Visible);
                }
                VisualAssetChecks.Check("background", 40, Equals(opacity[""], savedOpacity) && Equals(colorful[""], true) &&
                    ReferenceEquals(image.Background, Brushes.CornflowerBlue));
                VisualAssetChecks.Render(panel, Path.Combine(scope.Root, $"background-mode-{mode}.png"), 800, 660);
            }
            entry.ValueCache[""] = 1;
            colorful[""] = false;
            Classic.ModSecret.ApplyMainBackground(panel, image);
            VisualAssetChecks.Check("background", 51, panel.Background is SolidColorBrush white && white.Color == Colors.White);
            entry.ValueCache[""] = 0;
            Classic.ModSecret.ApplyMainBackground(panel, image);
            VisualAssetChecks.Check("background", 53, panel.Background is SolidColorBrush gray &&
                gray.Color == Color.FromRgb(245, 245, 245) && image.Visibility == Visibility.Visible);
        } finally {
            page.PageOnForceExit();
            panel.Children.Clear();
        }
    }
}
