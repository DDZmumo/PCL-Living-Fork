// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLLF.Modern;
using SkiaSharp;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckAppearance(Window window, Workbench vm)
    {
        var data = vm.Data;
        var original = (data.Wallpaper, data.BackgroundSuit, data.BackgroundOpacity, data.BackgroundBlur,
            data.SidebarColor, data.SidebarStrength, data.Motion, data.VisualMode);
        var dark = vm.Dark;
        var path = Path.Combine(vm.Root, "壁纸-test.png");
        using (var bitmap = new SKBitmap(48, 32))
        {
            bitmap.Erase(new SKColor(190, 42, 84));
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        T? Find<T>(string title) where T : Control => window.GetVisualDescendants().OfType<T>()
            .LastOrDefault(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == PCLCS.LauncherText.Get(title));
        var layers = window.GetVisualDescendants().OfType<Wallpaper>().ToArray();
        async Task SwitchProfile(string name, int mode)
        {
            var before = Find<Button>(name);
            Check(before != null, "profile selector visible");
            before!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => data.VisualMode == mode && Find<Button>(name) is { } b && b != before, name);
        }
        try
        {
            data.Motion = false;
            await Until(() => Wallpaper.Scene(vm) is { ResidentWallpapers: > 0, Palette.Colors.Length: > 0 },
                "built-in wallpaper supplies the same adaptive tint as a custom image");
            vm.Go(Route.Appearance);
            await Until(() => Find<ComboBox>("导航栏配色") != null &&
                Find<Slider>("背景图片不透明度") != null, "built-in wallpaper controls");
            data.Wallpaper = path;
            data.SidebarColor = "wallpaper";
            data.SidebarStrength = 75;
            vm.ApplyGamePreferences();
            vm.Go(Route.Appearance);
            await Until(() => window.Resources.ContainsKey("Rail") && Find<ComboBox>("自适应方式") != null, "wallpaper palette and fit controls");
            var fit = Find<ComboBox>("自适应方式")!;
            Check(fit.ItemCount == 13 && layers.Length == 2, "all wallpaper placements and theme layers");
            fit.SelectedIndex = 1;
            Check(data.BackgroundSuit == 4, "tile mode stored with WPF id");
            fit.SelectedIndex = 8;
            Check(data.BackgroundSuit == 2, "center crop mode stored with WPF id");
            Find<Slider>("背景图片不透明度")!.Value = 612;
            Find<Slider>("背景模糊")!.Value = 13;
            Check(data.BackgroundOpacity == 612 && data.BackgroundBlur == 13 &&
                layers.All(c => c.Effect is BlurEffect { Radius: 13 }), "background opacity and blur apply immediately");
            var rail = ((ISolidColorBrush)window.Resources["Rail"]!).Color;
            vm.ThemeCommand.Execute(null);
            Check(rail != ((ISolidColorBrush)window.Resources["Rail"]!).Color, "theme changes the sampled rail tone");
            Find<ComboBox>("导航栏配色")!.SelectedIndex = 1;
            Check(!window.Resources.ContainsKey("Rail"), "neutral palette restores theme resource");
            Find<ComboBox>("导航栏配色")!.SelectedIndex = 2;
            Check(data.SidebarColor.StartsWith('#') && window.Resources.ContainsKey("Rail"), "explicit rail colour");
            await SwitchProfile("性能模式", 2);
            Check(!data.Motion && layers.All(c => c.Effect == null) && data.BackgroundBlur == 13, "performance keeps the blur preference dormant");
            await SwitchProfile("极致视觉", 0);
            await Until(() => layers.All(c => c.Effect is BlurEffect { Radius: 13 }), "quality restores blur");
            await SwitchProfile("均衡模式", 1);
            Check(data.Motion, "balanced mode restores motion");
            Snapshot(window, "windows-appearance");
            Console.WriteLine("PASS wallpaper layers, placements, tint, theme, blur and profile switches");
        }
        finally
        {
            vm.Home();
            (data.Wallpaper, data.BackgroundSuit, data.BackgroundOpacity, data.BackgroundBlur,
                data.SidebarColor, data.SidebarStrength, data.Motion, data.VisualMode) = original;
            if (vm.Dark != dark) vm.ThemeCommand.Execute(null);
            vm.ApplyGamePreferences();
            vm.Save();
            File.Delete(path);
        }
    }
}
