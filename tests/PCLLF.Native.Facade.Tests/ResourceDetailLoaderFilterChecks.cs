// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;
using Application = System.Windows.Application;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceDetailLoaderFilterChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        CheckModern();
        CheckClassic();
        CheckModernDeepScrollWallpaper();
        environment.AssertNoForbiddenIo();
    }

    private static void CheckModernDeepScrollWallpaper()
    {
        object[] arguments = Arguments(new ResourceProject(ProjectMetadata()));
        arguments[2] = "";
        arguments[3] = ModLoaders.None;
        using var page = new GlassResourceDetailPage(null!, arguments);
        const int width = 840, height = 560;
        var colors = new DrawingVisual();
        using (DrawingContext drawing = colors.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Crimson, null, new Rect(0, 0, width / 2, height));
            drawing.DrawRectangle(Brushes.DeepSkyBlue, null, new Rect(width / 2, 0, width / 2, height));
        }
        var wallpaper = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        wallpaper.Render(colors);
        wallpaper.Freeze();
        var image = new Image { Source = wallpaper, Stretch = Stretch.Fill };
        var root = new Grid { Width = width, Height = height, Children = { image, page } };
        if (!GlassMaterial.AllowsTransparency(root)) return;
        GlassMaterial.SetWallpaperSource(root, wallpaper);
        GlassMaterial.SetWallpaperHost(root, image);
        var window = new Window {
            Width = width, Height = height, Left = -26000, Top = -26000, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Content = root
        };
        try {
            page.Open(loadData: false);
            var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
            loader.Output = (from minor in Enumerable.Range(8, 14)
                             from patch in Enumerable.Range(1, 6)
                             let version = $"1.{minor}.{patch}"
                             select File<ResourceVersion>(version, version, ModLoaders.Forge | ModLoaders.Fabric)).ToList();
            object controller = Native.Get(page, "_detail")!;
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var panel = (Panel)Native.Get(page, "_groups")!;
            var cards = panel.Children.OfType<GlassResourceVersionCard>().ToArray();
            Native.Check(cards.Length >= 120, "The deep-scroll fixture did not create a long resource version list.");
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Rect?[] previousSamples = cards.Select(BrushViewport).ToArray();

            foreach (int index in new[] { 0, 16, 42, 85, 120, cards.Length - 5, 42, 0 })
            {
                var surface = (GlassSurface)cards[index].Content;
                double position = surface.TranslatePoint(new Point(), root).Y + page.Scroll.VerticalOffset;
                double offset = Math.Clamp(position - 175, 0, page.Scroll.ScrollableHeight);
                page.Scroll.ScrollToVerticalOffset(offset);
                VisualAssetChecks.Pump(() => Math.Abs(page.Scroll.VerticalOffset - offset) < 1.1, "scroll resource details to " + cards[index].Title);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                double center = surface.TranslatePoint(new Point(0, surface.ActualHeight / 2), root).Y;
                var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                rendered.Render(root);
                Rect?[] currentSamples = cards.Select(BrushViewport).ToArray();
                int updates = currentSamples.Where((sample, i) => sample != previousSamples[i]).Count();
                int visibleCards = cards.Count(card => {
                    double top = card.TranslatePoint(new Point(), root).Y;
                    return top < height && top + card.ActualHeight > 0;
                });
                Native.Check(updates <= visibleCards, $"Scrolling updated {updates} wallpaper samples for {visibleCards} visible version cards.");
                previousSamples = currentSamples;
                var left = new byte[4];
                var right = new byte[4];
                rendered.CopyPixels(new Int32Rect(width * 3 / 8, (int)center, 1, 1), left, 4, 0);
                rendered.CopyPixels(new Int32Rect(width * 5 / 8, (int)center, 1, 1), right, 4, 0);
                Native.Check(left[2] > right[2] + 24 && right[0] > left[0] + 24,
                    $"The resource detail card lost its frost sample at offset {offset:F0} ({cards[index].Title}). " +
                    $"Red {left[2]}/{right[2]}, blue {left[0]}/{right[0]}.");
                var transition = new byte[16];
                rendered.CopyPixels(new Int32Rect(width / 2 - 2, (int)center, 4, 1), transition, 16, 0);
                Native.Check(Math.Abs(transition[2] - transition[14]) < 36,
                    $"The resource detail card showed a sharp wallpaper edge after scrolling to {cards[index].Title}.");
            }
            Console.WriteLine($"PASS wallpaper frost through {cards.Length} download detail cards at eight down/up scroll positions.");
        } finally { window.Content = null; window.Close(); VisualAssetChecks.Drain(); }

        static Rect? BrushViewport(GlassResourceVersionCard card) {
            object material = Native.Get(card.Content, "_material")!;
            object plane = Native.Get(material, "_wallpaper")!;
            return (Native.Get(plane, "_brush") as ImageBrush)?.Viewport;
        }
    }

    private static void CheckModern()
    {
        using var page = new GlassResourceDetailPage(null!, Arguments(new ResourceProject(ProjectMetadata())));
        page.Open(loadData: false);
        var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
        loader.Output = Files<ResourceVersion>();
        object controller = Native.Get(page, "_detail")!;
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        var versions = (Panel)Native.Get(page, "_filtration")!;
        var loaders = (Panel)Native.Get(page, "_loaderFiltration")!;
        var results = (Panel)Native.Get(page, "_groups")!;
        Check(versions, loaders, results,
            panel => panel.Children.OfType<RadioButton>().Single(button => button.IsChecked == true).Content.ToString()!,
            (panel, text) => {
                var button = panel.Children.OfType<RadioButton>().Single(candidate => Equals(candidate.Content, text));
                button.IsChecked = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            },
            panel => panel.Children.OfType<GlassResourceVersionCard>().Select(card => card.Title).ToArray());
        loader.Output.RemoveAll(file => file.Id == "older");
        Native.Call(controller.GetType(), "LoadOnFinish", controller);
        CheckSingleVersion(versions, loaders, (FrameworkElement)Native.Get(page, "_filterCard")!);
    }

    private static void CheckClassic()
    {
        var application = Application.Current;
        var originalResources = application.Resources;
        var originalWindow = classic::PCL.ModMain.FrmMain;
        try {
            application.Resources = new classic::PCL.ClassicApplicationResources();
            var window = (classic::PCL.FormMain)RuntimeHelpers.GetUninitializedObject(typeof(classic::PCL.FormMain));
            window.PageCurrent = new classic::PCL.FormMain.PageStackData {
                Page = classic::PCL.FormMain.PageType.ResourceDetail,
                Additional = Arguments(new classic::PCL.ResourceProject(ProjectMetadata()))
            };
            classic::PCL.ModMain.FrmMain = window;
            var page = new classic::PCL.PageDownloadResourceDetail();
            var loader = (classic::PCL.ModLoader.LoaderTask<int, List<classic::PCL.ResourceVersion>>)Native.Get(page, "ResourceFileLoader")!;
            loader.Output = Files<classic::PCL.ResourceVersion>();
            object controller = Native.Property(page.GetType(), "Service").GetValue(page)!;
            Native.Call(controller.GetType(), "LoadPageArguments", controller);
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            var loaders = (Panel)page.FindName("PanLoaderFilter");
            Check(page.PanFilter, loaders, page.PanResults,
                panel => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Checked).Text,
                (panel, text) => panel.Children.OfType<classic::PCL.MyRadioButton>().Single(button => button.Text == text).PerformClick(),
                panel => panel.Children.OfType<classic::PCL.MyCard>().Select(card => card.Title).ToArray());
            loader.Output.RemoveAll(file => file.Id == "older");
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            CheckSingleVersion(page.PanFilter, loaders, page.CardFilter);
        }
        finally {
            classic::PCL.ModMain.FrmMain = originalWindow;
            application.Resources = originalResources;
        }
    }

    private static void CheckSingleVersion(Panel versions, Panel loaders, FrameworkElement card)
    {
        Native.Check(versions.Visibility == Visibility.Collapsed && loaders.Visibility == Visibility.Visible &&
            card.Visibility == Visibility.Visible && loaders.Children.Count == 4,
            "A mod with one Minecraft version must still offer loader filtering.");
    }

    private static void Check(Panel versions, Panel loaders, Panel results,
        Func<Panel, string> selected, Action<Panel, string> choose, Func<Panel, string[]> titles)
    {
        Native.Check(loaders.Visibility == Visibility.Visible && loaders.Children.Count == 4 &&
            selected(versions) == "1.21.1" && selected(loaders) == "Fabric", "The details page did not preselect the target version and loader.");
        Native.Check(titles(results).SequenceEqual(["Fabric 1.21.1（所选版本）"]), "The loaded version groups did not respect the initial loader.");
        choose(loaders, "Forge");
        Native.Check(selected(versions) == "1.21.1" && selected(loaders) == "Forge" &&
            titles(results).SequenceEqual(["Forge 1.21.1"]), "A multi-loader file appeared under a different loader or lost the selected Minecraft version.");
        choose(versions, "1.20.1");
        Native.Check(selected(loaders) == "Forge" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Changing Minecraft version cleared or bypassed the loader selection.");
        choose(loaders, "NeoForge");
        Native.Check(results.Children.Count == 0, "An unavailable loader/version combination retained unrelated versions.");
        choose(loaders, "全部加载器");
        Native.Check(selected(versions) == "1.20.1" && titles(results).SequenceEqual(["Forge 1.20.1"]),
            "Clearing the loader also cleared the Minecraft version filter.");
    }

    private static object[] Arguments(ResourceProjectModelData project) =>
        [project, new List<string>(), "1.21.1", ModLoaders.Fabric, ResourceTypes.Mod, null!];

    private static JObject ProjectMetadata() => new() {
        ["Id"] = "fixture-loader-detail", ["Platform"] = (int)ResourcePlatforms.Modrinth,
        ["Types"] = (int)ResourceTypes.Mod, ["RawName"] = "Loader filter fixture",
        ["Slug"] = "fixture-loader-detail", ["LastUpdate"] = new DateTime(2026, 11, 20), ["DownloadCount"] = 0,
        ["Description"] = "Offline fixture", ["Website"] = "https://example.invalid/fixture",
        ["ModLoaders"] = (int)(ModLoaders.Fabric | ModLoaders.NeoForge | ModLoaders.Forge),
        ["Tags"] = new JArray()
    };

    private static List<TVersion> Files<TVersion>() where TVersion : ResourceVersionModelData, new() =>
        [File<TVersion>("both", "1.21.1", ModLoaders.Forge | ModLoaders.Fabric), File<TVersion>("older", "1.20.1", ModLoaders.Forge),
            File<TVersion>("neo", "1.21.1", ModLoaders.NeoForge)];

    private static TVersion File<TVersion>(string id, string version, ModLoaders loaders) where TVersion : ResourceVersionModelData, new() =>
        new() { Id = id, FileName = id + ".jar", Display = id, GameVersions = [version], ModLoaders = loaders,
            ResourceType = ResourceTypes.Mod, ReleaseDate = new DateTime(2026, 11, 20) };
}
