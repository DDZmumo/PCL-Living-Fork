// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // GlassPreviewState suppresses PageDownloadInstall.Open. Feed the real card
    // factory locally and keep the installer services disconnected throughout.
    private static void CheckNeuroDownloads(FormMain window, GlassLauncherView view, Action<string> capture, Action<string> log)
    {
        var previousPage = ModMain.FrmDownloadInstall;
        var pending = PageDownloadInstall.VersionWaitingSelect;
        Native.Check(window.GlassPreviewState != null, "Offline downloads require the isolated window preview.");
        try {
            PageDownloadInstall.VersionWaitingSelect = null;
            var page = ModMain.FrmDownloadInstall = new PageDownloadInstall();
            object host = GlassPresentationChecks.InstallHost(page);
            GlassPresentationChecks.FreezeInstallFeeds(host);
            Native.Set(host, "InitializeLoader", (Action)(() => throw new InvalidOperationException("Unexpected live catalog request.")));
            static JObject Entry(string id, string type, DateTime date) => new() {
                ["id"] = id, ["type"] = type, ["releaseTime"] = date, ["url"] = $"https://example.invalid/{id}.json"
            };
            page.MinecraftVersions = new JArray(
                Entry("26.3", "release", new DateTime(2026, 9, 15, 19, 23, 0)),
                Entry("26.4-pre-2", "snapshot", new DateTime(2026, 11, 27, 18, 0, 0)),
                Entry("b1.7.3", "old_beta", new DateTime(2011, 7, 8)),
                Entry("24w14potato", "special", new DateTime(2024, 4, 1)));
            page.ShowMinecraftVersionList();
            Part<FrameworkElement>(page, "PanLoad").Visibility = Visibility.Collapsed;
            Part<FrameworkElement>(page, "PanAllBack").Visibility = Visibility.Visible;
            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadInstall);
            Refresh(window);
            VisualAssetChecks.Pump(() => ReferenceEquals(view.PageContentHost.Content, page), "the offline MC catalog");
            VisualAssetChecks.Observe(900);
            var list = Part<StackPanel>(page, "PanMinecraft");
            var first = Descendants<Expander>(list).First();
            first.IsExpanded = true;
            VisualAssetChecks.Observe(500);
            page.UpdateLayout();
            var cards = Descendants<Button>(list.Children[0]).Where(item => item.IsVisible).ToArray();
            Native.Check(cards.Length == 2, "Expected a release tile and a snapshot tile.");
            string[] blocks = ["Grass", "CommandBlock"];
            for (int i = 0; i < cards.Length; i++) {
                var card = cards[i];
                var icon = GlassInstallRow.MinecraftIcon(ModBase.PathImage + "Blocks/" + blocks[i] + ".png");
                var images = Descendants<Image>(card).Where(item => item.IsVisible && item.ActualWidth > 0).ToArray();
                Native.Check(icon is DrawingImage && images.Any(item => ReferenceEquals(icon, item.Source)),
                    $"The latest {blocks[i]} tile is not using the version icon.");
                var action = Descendants<TextBlock>(card).Single(item => item.Text == "安装 →");
                Native.Check(action.TranslatePoint(new Point(0, action.ActualHeight), card).Y <= card.ActualHeight - 12,
                    "The download artwork crowded the install action.");
                var portrait = images.Single(item => item.Width == 76);
                Native.Check(portrait.Source.Width <= portrait.Source.Height &&
                    portrait.Stretch == Stretch.Uniform && !portrait.IsHitTestVisible,
                    "Compact tile must preserve the whole portrait.");
                log($"Latest tile {i}: width={card.ActualWidth:F1}, visible images={images.Length}.");
            }
            capture("neuro-downloads-pair");

            // A release newer than the last snapshot gets the full-width tile
            // and both portraits. This is the layout of the ordinary catalog.
            page.MinecraftVersions![1]!["releaseTime"] = new DateTime(2026, 8, 28, 18, 0, 0);
            page.MinecraftVersions[1]!["id"] = "26.3-pre-1";
            page.ShowMinecraftVersionList();
            Descendants<Expander>(list).First().IsExpanded = true;
            VisualAssetChecks.Observe(550);
            page.UpdateLayout();
            var single = Descendants<Button>(list.Children[0]).Single(item => item.IsVisible);
            var photo = Descendants<Image>(single).Single(item => item.IsVisible && item.Width == 148);
            var name = Descendants<TextBlock>(single).Single(item => item.Text == "26.3");
            Native.Check(photo.Source != null && !photo.IsHitTestVisible &&
                name.TranslatePoint(new Point(name.ActualWidth, 0), single).X <= photo.TranslatePoint(new Point(), single).X + 1,
                "Full-width release artwork is missing or obscures the title.");
            capture("neuro-downloads");
            log("PASS offline MC catalog, both latest tiles and full-width twin portrait.");
        } finally {
            ModMain.FrmDownloadInstall = previousPage;
            PageDownloadInstall.VersionWaitingSelect = pending;
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
        }
        VisualAssetChecks.Observe(800);
    }

    private static void CheckNeuroVersionIcons(GlassLauncherView view, string? output, Action<string> log)
    {
        // The default (non-scene) launcher intentionally omits this class.
        static object? Resolve(string? address) => Native.Static("PCL.NeuroVersionIcon", "GetForAddress", address);
        (string Block, string Name)[] variants = [
            ("Grass", "正式版"), ("CommandBlock", "快照版"), ("GoldBlock", "愚人节版"),
            ("CobbleStone", "远古版"), ("GrassPath", "OptiFine"), ("Anvil", "Forge"),
            ("NeoForge", "NeoForge"), ("Fabric", "Fabric"), ("Egg", "LiteLoader")
        ];
        string root = ModBase.PathImage + "Blocks/";
        foreach (string? address in new[] { null, "", root + "RedstoneBlock.png", root + "Unknown.png",
            @"PCL\Logo.png", @"D:\Instances\Blocks\Grass.png", "file:///D:/Icons/Blocks/Fabric.png",
            "https://example.invalid/Blocks/Grass.png" })
            Native.Check(Resolve(address) == null, $"Unexpected version icon override for {address}.");

        var icons = new List<DrawingImage>();
        foreach (var (block, _) in variants) {
            string address = root + block + ".png";
            var image = Resolve(address) as DrawingImage
                ?? throw new InvalidOperationException($"Missing version artwork for {block}.");
            Native.Check(image.IsFrozen && image.Width > 0 && image.Height > 0 &&
                ReferenceEquals(image, Resolve(address)), $"The {block} icon is empty, mutable or uncached.");
            icons.Add(image);
        }
        if (!SystemParameters.HighContrast) {
            var folder = Directory.CreateTempSubdirectory("pcl-neuro-icons-");
            try {
                CheckInstance("1.21.4", ModMinecraft.McInstance.McInstanceState.Original, "Grass");
                CheckInstance("26.3-Forge_66.1.9", ModMinecraft.McInstance.McInstanceState.Forge, "Anvil");
            } finally { folder.Delete(true); }
            log("PASS vanilla and 26.3-Forge_66.1.9 use themed default icons and preserve manual choices.");

            void CheckInstance(string name, ModMinecraft.McInstance.McInstanceState state, string block)
            {
                string address = root + block + ".png";
                var themed = Resolve(address);
                foreach (bool manual in new[] { false, true }) {
                    // Separate fake game roots let both instances have the same name
                    // and image URI, without sharing any cached INI entry.
                    string path = Path.Combine(folder.FullName, manual ? "manual" : "auto", "versions", name);
                    string setup = Path.Combine(path, "PCL", "Setup.ini");
                    Directory.CreateDirectory(Path.GetDirectoryName(setup)!);
                    string ini = $"LogoCustom:{manual}\r\nLogo:pack://application:,,,/images/Blocks/{block}.png\r\n";
                    File.WriteAllText(setup, ini);
                    var sample = new ModMinecraft.McInstance(path + Path.DirectorySeparatorChar) {
                        Logo = address, State = state, IsLoaded = true
                    };
                    var resolved = GlassShellRuntime.AutomaticInstanceIcon(sample, sample.Logo);
                    var display = GlassShellRuntime.LoadInstanceDisplayIcon(sample);
                    Native.Check(manual ? resolved == null && display is BitmapSource
                        : ReferenceEquals(resolved, themed) && ReferenceEquals(display, themed),
                        $"Wrong {name} icon for manual={manual}, kind={sample.Config.ContextStamp.Kind}.");
                    Native.Check(File.ReadAllText(setup) == ini, "A preview changed the stored logo.");
                }
            }
        }
        var instance = Part<Image>(view, "InstanceImage");
        Native.Check(instance.IsVisible && (SystemParameters.HighContrast
            ? instance.Source is BitmapSource : ReferenceEquals(instance.Source, icons[0])),
            "Homepage should use the themed Grass fallback outside high contrast.");
        var decoration = (Image)((Grid)instance.Parent).Children[0];
        Native.Check(SystemParameters.HighContrast || (decoration.Source is DrawingImage { Width: 180, Height: 106 } &&
            decoration.IsVisible && !decoration.IsHitTestVisible),
            "Expected the compact, noninteractive window stack behind the homepage icon.");

        // Render the actual vectors at shell and list size. Compare the list-size
        // pixels to catch duplicate variants even when the objects differ.
        const int cell = 108, margin = 18, split = 198, height = 344;
        int width = variants.Length * cell + 2 * margin;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) {
            void Row(int top, int size, string title, Color paper, Color ink, Color accent)
            {
                Brush text = new SolidColorBrush(ink);
                var heading = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                var body = new Typeface("Microsoft YaHei UI");
                FormattedText Label(string value, double pixels, bool bold = false) => new(value, CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, bold ? heading : body, pixels, text, 1);
                dc.DrawRectangle(new SolidColorBrush(paper), null, new Rect(0, top, width, height - top));
                dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(32, top + 29), 5, 5);
                dc.DrawText(Label(title, 16, true), new Point(48, top + 18));
                var note = Label($"{size} px", 13);
                dc.DrawText(note, new Point(width - 28 - note.Width, top + 20));
                for (int i = 0; i < variants.Length; i++) {
                    double x = margin + (i + .5) * cell;
                    dc.DrawImage(icons[i], new Rect(x - size / 2, top + 58, size, size));
                    var label = Label(variants[i].Name, 14);
                    dc.DrawText(label, new Point(x - label.Width / 2, top + 71 + size));
                }
            }
            Row(0, 74, "版本图标", Color.FromRgb(255, 248, 245), Color.FromRgb(50, 40, 60), Color.FromRgb(193, 53, 94));
            Row(split, 32, "版本列表", Color.FromRgb(39, 33, 50), Color.FromRgb(255, 248, 248), Color.FromRgb(255, 162, 185));
        }
        var sheet = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        if (!string.IsNullOrEmpty(output)) VisualAssetChecks.Save(sheet, Path.Combine(output, "neuro-version-icons.png"));
        var rendered = new List<byte[]>();
        for (int i = 0; i < variants.Length; i++) {
            var pixels = new byte[32 * 32 * 4];
            sheet.CopyPixels(new Int32Rect(margin + i * cell + (cell - 32) / 2, split + 58, 32, 32), pixels, 32 * 4, 0);
            Native.Check(pixels.Distinct().Count() > 4 && !rendered.Any(other => other.SequenceEqual(pixels)),
                $"The {variants[i].Block} icon is blank or identical to another icon at list size.");
            rendered.Add(pixels);
        }
        log($"PASS {icons.Count} distinct cached version icons, themed Grass home fallback and user path exclusions.");
    }
}
