// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroCredits(FormMain window, GlassLauncherView view, Action<string> capture, Action<string> log, Action<double, double> setSize)
    {
        window.PageChange(FormMain.PageType.Other, FormMain.PageSubType.OtherAbout);
        Refresh(window);
        try {
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassAboutPage about &&
                Descendants<StackPanel>(about).Any(p => AutomationProperties.GetAutomationId(p) == "Neuro.Credits"),
                "theme author and source credits");
            var page = (GlassAboutPage)view.PageContentHost.Content;
            var credits = Descendants<StackPanel>(page).Single(p => AutomationProperties.GetAutomationId(p) == "Neuro.Credits");
            var expander = Descendants<Expander>(page).Single(e => ReferenceEquals(e.Content, credits));
            var text = string.Join(" ", Descendants<TextBlock>(credits).Select(t => t.Text));
            foreach (var name in new[] { "意念艾特感叹号", "逆时针系", "Paccha", "@applisaur", "@herenjun666", "WebWallGL", "osu!" })
                Native.Check(text.Contains(name, StringComparison.Ordinal), "Missing theme credit for " + name);
            var links = Descendants<TextBlock>(credits).SelectMany(t => t.Inlines.OfType<Hyperlink>()).ToArray();
            foreach (var id in new[] { "applisaur", "herenjun666", "ayame113392", "Baurz1", "Ahchive_Be", "ey_whi", "nonejustnothing", "liquain_" })
                Native.Check(links.Any(l => l.ToolTip is string link &&
                    link.StartsWith($"https://x.com/{id}/status/", StringComparison.Ordinal) &&
                    AutomationProperties.GetName(l).Contains("@" + id, StringComparison.Ordinal)),
                    "Missing illustration author or original post for @" + id);
            Native.Check(links.Length >= 21 && links.All(l => l.ToolTip is string url &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https"),
                "Missing or invalid source links on the theme credits page.");
            var labels = Descendants<TextBlock>(page).Select(t => t.Text).ToList();
            Native.Check(labels.Contains("龙腾猫跃") && labels.IndexOf("龙腾猫跃") < labels.IndexOf("PCL Living Fork") &&
                labels.Contains("HerobrineXia") && labels.Contains("DDZmumo") && labels.Contains(ModBase.NeuroVersionDisplay) &&
                labels.Contains("PCLLF 内核版本 " + ModBase.ReleaseBaselineVersion) &&
                Descendants<Expander>(page).Any(e => e.Header is TextBlock { Text: "原项目鸣谢" }),
                "The original About credits, author order or special edition version are missing.");
            VisualAssetChecks.Observe(800);
            window.UpdateLayout();
            var suffix = ModTheme.IsDarkTheme ? "-dark" : "";
            capture("neuro-about" + suffix);
            CheckAboutBrandAndLinks(window, page, capture, log, setSize, suffix);
            double top = expander.TranslatePoint(new Point(), page.Scroll).Y + page.Scroll.VerticalOffset;
            page.Scroll.ScrollToVerticalOffset(Math.Max(0, top - 16));
            VisualAssetChecks.Observe(450);
            capture("neuro-credits" + suffix);
            var gallery = Descendants<TextBlock>(credits).First(t => t.Text.StartsWith("侧栏小窗 · ", StringComparison.Ordinal));
            page.Scroll.ScrollToVerticalOffset(gallery.TranslatePoint(new Point(), page.Scroll).Y + page.Scroll.VerticalOffset - 20);
            VisualAssetChecks.Observe(450);
            capture("neuro-gallery" + suffix);
            var last = Descendants<TextBlock>(credits).First(t => t.Text.Contains("@liquain_", StringComparison.Ordinal));
            page.Scroll.ScrollToVerticalOffset(last.TranslatePoint(new Point(), page.Scroll).Y +
                page.Scroll.VerticalOffset - page.Scroll.ViewportHeight + 95);
            VisualAssetChecks.Observe(450);
            capture("neuro-gallery-end" + suffix);
            page.Scroll.ScrollToVerticalOffset(top + Math.Max(0, expander.ActualHeight - page.Scroll.ViewportHeight + 36));
            VisualAssetChecks.Observe(450);
            capture("neuro-credits-projects" + suffix);
            log($"PASS theme credits, {links.Length} HTTPS sources and original credits preserved.");
        } finally {
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
        }
        VisualAssetChecks.Observe(850);
    }

    private static void CheckAboutBrandAndLinks(FormMain window, GlassAboutPage page, Action<string> capture,
        Action<string> log, Action<double, double> setSize, string suffix)
    {
        FrameworkElement Find(string name) => Descendants<FrameworkElement>(page)
            .Single(item => AutomationProperties.GetAutomationId(item) == "Neuro.About." + name);
        var mark = Find("PCL");
        var wordmark = Find("Wordmark");
        var diagram = Find("Diagram");
        var strip = Find("Links");
        var more = (Button)Find("More");
        var buttons = Descendants<Button>(strip).Where(b => b != more).ToArray();
        var urls = buttons.Select(AutomationProperties.GetHelpText).ToArray();
        Native.Check(urls.Distinct().Count() == 17 && urls.All(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme == "https") && urls.Contains("https://vedal.ai/") && urls.Contains("https://x.com/NeurosamaAI") &&
            urls.Contains("https://x.com/EvilNeuroAI") && buttons.Count(b => b.IsVisible) == 5,
            "About platform destinations or initial disclosure state are incorrect.");
        // Exercise the same button callbacks using an isolated opener. Never open a browser during capture.
        var opened = new List<string>();
        var probe = (FrameworkElement)Native.Static("PCL.NeuroAboutLinks", "Build", Native.Get(page, "_resources"),
            (Action<string>)opened.Add)!;
        foreach (var button in Descendants<Button>(probe).Where(b => !string.IsNullOrEmpty(AutomationProperties.GetHelpText(b))))
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(opened.SequenceEqual(urls), "A platform link did not open its advertised destination.");

        var inset = NeuroSceneOptions.WorkbenchInset;
        double width = window.Width - inset.Left - inset.Right, height = window.Height - inset.Top - inset.Bottom;
        void CheckLayout()
        {
            Rect Bounds(FrameworkElement e) => e.TransformToAncestor(page).TransformBounds(new Rect(e.RenderSize));
            Native.Check(mark.OpacityMask is ImageBrush { ImageSource: not null } &&
                wordmark.OpacityMask is ImageBrush { ImageSource: not null } && Bounds(mark).Right <= Bounds(wordmark).Left &&
                Bounds(mark).Width > 34 && Bounds(wordmark).Width > 65 && !diagram.IsHitTestVisible &&
                (diagram.IsVisible ? !Bounds(diagram).IntersectsWith(Bounds(wordmark)) : strip.ActualWidth < 420),
                "About marks or diagram are missing or overlap.");
            var shown = buttons.Append(more).Where(b => b.IsVisible).Select(Bounds).ToArray();
            Native.Check(shown.Length == 18 && shown.All(rect => rect.Height >= 30 && rect.Width >= 86 &&
                rect.Left >= Bounds(strip).Left - 1 && rect.Right <= Bounds(strip).Right + 1),
                "The platform strip clipped a hit target.");
        }
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        VisualAssetChecks.Observe(250);
        window.UpdateLayout();
        CheckLayout();
        capture("neuro-about-links" + suffix);
        setSize(980, 720);
        VisualAssetChecks.Observe(400);
        CheckLayout();
        capture("neuro-about-small" + suffix);
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        setSize(width, height);
        VisualAssetChecks.Observe(300);
        Native.Check(buttons.Count(b => b.IsVisible) == 5, "Could not collapse platform links.");
        log("PASS About marks, diagram, responsive layout and all 17 platform link callbacks.");
    }

    // Use the same offline route as CheckDirectResources. A distinct fixture ID
    // prevents either the project cache or personal notes matching a real mod.
    private static void CheckNeuroDetail(FormMain window, GlassLauncherView view,
        Action<double, double> size, Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null, "Detail preview requires an isolated shell.");
        var project = new ResourceProject(new JObject {
            ["Id"] = "fixture-neuro-fabric-api", ["RawName"] = "Fabric API", ["Slug"] = "fixture-neuro-fabric-api",
            ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)ResourceTypes.Mod,
            ["Website"] = "https://example.invalid/fixture-neuro-fabric-api",
            ["Description"] = "Lightweight and modular API providing common hooks and intercompatibility measures utilized by mods using the Fabric toolchain.",
            ["DownloadCount"] = 239186427, ["LastUpdate"] = new DateTime(2026, 12, 25),
            ["KnownGameVersions"] = new JArray("1.14", "1.20.1", "1.21.1", "1.21.4", "26.3"),
            ["ModLoaders"] = (int)ModLoaders.Fabric, ["Tags"] = new JArray("前置", "实用", "客户端", "服务端")
        });
        try {
            size(1280, 830);
            window.PageChange(FormMain.PageType.Download, FormMain.PageSubType.DownloadMod);
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassResourceBrowserPage, "offline mod browser");
            window.PageChange(new FormMain.PageStackData {
                Page = FormMain.PageType.ResourceDetail,
                Additional = new object[] { project, new List<string>(), "1.21.4", ModLoaders.Fabric, ResourceTypes.Mod, null! }
            });
            Refresh(window);
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassResourceDetailPage, "offline Fabric API detail");
            var page = (GlassResourceDetailPage)view.PageContentHost.Content;
            Native.Check(Native.Get(page, "_loadData") is false, "Live detail requests enabled during offline preview.");
            var loader = (ModLoader.LoaderTask<int, List<ResourceVersion>>)Native.Get(page, "_loader")!;
            loader.Output = new[] { "26.3", "1.21.1", "1.20.1" }.Select(version => new ResourceVersion {
                Id = "fixture-" + version, FileName = $"fabric-api-{version}.jar", Display = $"Fabric API · Minecraft {version}",
                GameVersions = [version], ModLoaders = ModLoaders.Fabric, ResourceType = ResourceTypes.Mod,
                ReleaseTypeCode = (int)ResourceReleaseTypes.Release, ReleaseDate = new DateTime(2026, 12, 25)
            }).ToList();
            foreach (var (kind, suffix) in new[] {
                (ResourceReleaseTypes.Release, ""), (ResourceReleaseTypes.Beta, "-beta.2"), (ResourceReleaseTypes.Alpha, "-alpha.1")
            }) {
                string version = "0.119.4" + suffix + "+1.21.4";
                loader.Output.Add(new ResourceVersion {
                    Id = "fixture-" + kind, FileName = $"fabric-api-{version}.jar", Display = $"Fabric API {version}",
                    GameVersions = ["1.21.4"], ModLoaders = ModLoaders.Fabric, ResourceType = ResourceTypes.Mod,
                    ReleaseTypeCode = (int)kind, ReleaseDate = new DateTime(2026, 12, 26).AddDays(-(int)kind)
                });
            }
            var controller = Native.Get(page, "_detail")!;
            Native.Call(controller.GetType(), "LoadOnFinish", controller);
            VisualAssetChecks.Observe(900);
            var info = Descendants<GlassResourceInfo>(page).Single();
            // Reuse the built-in Fabric logo in place of a remote thumbnail.
            var header = Descendants<GlassResourceProjectRow>(page).First(row => ReferenceEquals(row.Project, project));
            ((Image)Native.Get(header, "_image")!).Source = GlassShellRuntime.LoadInstanceIcon(ModBase.PathImage + "Blocks/Fabric.png");
            Native.Check(window.GlassContextOrigin == FormMain.PageType.Download &&
                Part<FrameworkElement>(view, "SideRail").IsVisible && Part<TextBlock>(view, "PageTitleText").IsVisible &&
                GlassMaterial.GetWallpaperSource(info) != null, "The detail page lost its title, download rail or wallpaper.");
            Inspect(ModTheme.IsDarkTheme ? "neuro-detail-dark" : "neuro-detail-light", wide: true);
            if (ModTheme.IsDarkTheme) {
                size(980, 620);
                VisualAssetChecks.Observe(550);
                Inspect("neuro-detail-narrow", wide: false);
                var compact = Descendants<Image>(info).Single(i => i.Name == "NeuroDetailArt");
                Native.Check(compact.IsVisible && compact.ActualWidth is > 0 and <= 120,
                    "The narrow card did not switch to compact artwork.");
                // An unusually long list of tags must win the entire row, even
                // if the portrait previously fit in the same card.
                var tags = info.Children.OfType<WrapPanel>().Single();
                for (int i = 0; i < 4; i++)
                    tags.Children.Add(new TextBlock { Text = "服务器兼容性与客户端辅助", Margin = new Thickness(0, 0, 8, 0) });
                window.UpdateLayout();
                Native.Check(!compact.IsVisible, "Resource tags failed to displace the artwork.");
                tags.Children.RemoveRange(tags.Children.Count - 4, 4);
                size(1280, 830);
                VisualAssetChecks.Observe(300);
                Native.Check(compact.IsVisible && compact.ActualWidth > 180, "Artwork failed to return after widening.");
                log("PASS long tags, compact artwork and restored wide layout.");
            }

            CheckNeuroReleaseChannels(page, capture, log);

            void Inspect(string name, bool wide)
            {
                window.UpdateLayout();
                capture(name);
                var pins = Descendants<Image>(page).Where(item => item.Name is "NeuroDronePin" or "NeuroRosePin" or "NeuroSkyPin").ToArray();
                Native.Check(pins.Length == 3 && pins.All(pin => pin.IsVisible && !pin.IsHitTestVisible && pin.Source != null),
                    "Missing or interactive corner artwork on the detail or filter card.");
                var art = Descendants<Image>(info).Single(item => item.Name == "NeuroDetailArt");
                Native.Check(AutomationProperties.GetAutomationId(art) == "Neuro.DetailArt" && !art.IsHitTestVisible,
                    "Detail artwork has no automation ID or intercepts pointer input.");
                Native.Check(!wide || art.IsVisible && art.Source != null && art.ActualWidth > 0 && art.ActualHeight > 0,
                    "Missing artwork in the wide detail view.");
                var texts = Descendants<TextBlock>(info).Where(item => item.IsVisible && !string.IsNullOrWhiteSpace(item.Text)).ToArray();
                foreach (string required in new[] { "Fabric", "Modrinth", "前置", "更新时间" })
                    Native.Check(texts.Any(item => item.Text == required), $"Missing resource fact: {required}.");
                if (art.IsVisible) {
                    Native.Check(art.Parent is Decorator && Grid.GetColumn((UIElement)art.Parent) == 1,
                        "The decoration must stay in the metadata value column.");
                    var host = (Decorator)art.Parent;
                    var bounds = art.TransformToAncestor(info).TransformBounds(new Rect(art.RenderSize));
                    foreach (var text in texts) {
                        // A stretched TextBlock often fills the whole row; only
                        // its rendered glyphs must stay outside the decoration.
                        var glyphs = VisualTreeHelper.GetContentBounds(text);
                        if (glyphs.IsEmpty) continue;
                        var box = text.TransformToAncestor(info).TransformBounds(glyphs);
                        var overlap = Rect.Intersect(bounds, box);
                        Native.Check(overlap.IsEmpty || overlap.Width < 1 || overlap.Height < 1,
                            $"Detail image {bounds} obstructs {text.Text} at {box}.");
                    }
                    // Synchronously measure the same controls with the decoration
                    // excluded. A sparse data row must not grow to fit artwork.
                    var baseline = texts.Select(t => t.RenderSize).ToArray();
                    var sizeWithArt = info.RenderSize;
                    try {
                        host.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
                        window.UpdateLayout();
                        Native.Check(info.RenderSize == sizeWithArt && texts.Select(t => t.RenderSize).SequenceEqual(baseline),
                            "Detail art changed the size of a metadata row or text field.");
                    } finally {
                        host.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Visible);
                        window.UpdateLayout();
                    }
                }
                log($"PASS {name}: information={info.RenderSize}, art={art.RenderSize}, visible={art.IsVisible}, labels={texts.Length}.");
            }
        } finally {
            window.PageChange(FormMain.PageType.Launch);
            Refresh(window);
        }
        VisualAssetChecks.Observe(750);
    }

    private static void CheckNeuroReleaseChannels(GlassResourceDetailPage page, Action<string> capture, Action<string> log)
    {
        // Invoke by name because a regular launcher build omits scene artwork.
        static object? Resolve(int code) => Native.Static("PCL.NeuroVersionIcon", "GetForReleaseType", code);
        foreach (int code in new[] { 0, 4, -1 })
            Native.Check(Resolve(code) == null, $"Unexpected themed release channel for {code}.");

        var target = Descendants<GlassResourceVersionCard>(page).Single(card => card.Title.Contains("1.21.4", StringComparison.Ordinal));
        target.SetExpanded(true);
        VisualAssetChecks.Observe(350);
        page.UpdateLayout();
        double offset = target.TranslatePoint(default, page.Scroll).Y + page.Scroll.VerticalOffset;
        page.Scroll.ScrollToVerticalOffset(Math.Max(0, offset - 52));
        VisualAssetChecks.Observe(500);
        page.UpdateLayout();
        capture(ModTheme.IsDarkTheme ? "neuro-channels-dark" : "neuro-channels-light");

        var rows = Descendants<GlassResourceVersionRow>(target).ToArray();
        Native.Check(rows.Length == 3, $"Expected three channel rows, found {rows.Length}.");
        var artwork = new HashSet<ImageSource>(ReferenceEqualityComparer.Instance);
        foreach (int code in new[] { 1, 2, 3 }) {
            var row = rows.Single(item => item.Tag is ResourceVersion file && file.ReleaseTypeCode == code);
            var icon = (Image)Native.Get(row, "_logo")!;
            var open = (Button)Native.Get(row, "_open")!;
            var top = row.TranslatePoint(default, page.Scroll).Y;
            Native.Check(row.IsVisible && open.IsEnabled && icon.IsVisible && icon.ActualWidth > 0 &&
                top >= 0 && top + row.ActualHeight <= page.Scroll.ViewportHeight + 1,
                $"Channel {code} clipped in viewport {page.Scroll.ViewportHeight} at {top}.");
            Native.Check(Resolve(code) is DrawingImage { IsFrozen: true, Width: > 0, Height: > 0 } expected &&
                ReferenceEquals(icon.Source, expected) && artwork.Add(expected),
                $"Wrong or duplicated release-channel artwork for {row.Title}.");

            // Route through the real row button, replacing only the network
            // action. No download or installation can run in this preview.
            var original = row.Handle;
            Native.Check(original != null, $"Missing file action for {row.Title}.");
            FrameworkElement? clicked = null;
            try {
                row.Handle = (sender, _) => clicked = sender;
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            } finally { row.Handle = original; }
            Native.Check(ReferenceEquals(clicked, row), $"Channel {code} no longer opens its file row.");
        }
        log("PASS visible R/B/A channel artwork, frozen icon mapping and isolated file clicks.");
    }
}
