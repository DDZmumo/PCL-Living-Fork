// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckPackedIsolation(FormMain window, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "Packaged assets must be checked in the isolated automated preview.");
        CheckPackedAssets(log);
    }

    // No browser, video decoder or Workshop installation is required by this check.
    internal static void CheckPackedAssets(Action<string> log)
    {
        string output = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        Program.ValidateRoot(Directory.GetParent(output)!.FullName);
        Native.Check(Path.GetFileName(output) == "output", "Expected the isolated facade output.");
        Native.Check(!Directory.Exists(Path.Combine(output, "NeuroScene")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_NEURO_PACKAGE")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_NEURO_MACHINE_PACKAGE")),
            "An external scene directory or Workshop override would invalidate this check.");
        Native.Check(File.Exists(Path.Combine(output, "PCLLF.NeuroAssets.dll")) && NeuroSceneOptions.Enabled,
            "The packed preview is missing its resource assembly or did not enable the theme.");
        var assets = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "PCLLF.NeuroAssets");
        var files = assets.GetManifestResourceNames().Select(n =>
            (n.EndsWith(".br", StringComparison.Ordinal) ? n[..^3] : n).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Native.Check(!files.Any(n => Path.IsPathRooted(n) || n.EndsWith("-path.txt", StringComparison.OrdinalIgnoreCase)),
            "The packed manifest contains an absolute path or a machine-specific path override.");
        foreach (var (name, workshop) in new[] { ("Package", "3853784226"), ("MachinePackage", "3523482736") }) {
            var id = Native.State(typeof(NeuroSceneOptions), name).GetValue(null) as string;
            var key = $"Presets/{workshop}/scene.pkg";
            Native.Check(!string.IsNullOrWhiteSpace(id) && files.Contains(key) &&
                Path.GetRelativePath(Path.Combine(output, "NeuroScene"), id).Replace('\\', '/') == key &&
                Native.Static("PCL.NeuroSceneOptions", "Embedded", id) is true,
                $"{name} did not resolve to {key} inside the resource assembly.");
            using var stream = (Stream)Native.Static("PCL.NeuroSceneOptions", "OpenRead", id)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            bool machine = name == "MachinePackage";
            var expected = Native.State(Native.Type("PCL.NeuroScenePlayer"), machine ? "PackedMachine" : "PackedComposition");
            Native.Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) == (string?)expected.GetValue(null),
                $"{name} is not the revision accepted by the scene player.");
            // The non-native path decodes the actual layers without creating a video cache.
            var layers = (Array)(machine ? Native.Static("PCL.MachineLoveAssets", "Extract", bytes)
                : Native.Static("PCL.FloatingScreenAssets", "ExtractScene", bytes, true, false, 0, null))!;
            Native.Check(layers.Length > 0, $"{name} did not produce any floating decorations.");
            log($"PASS {key}: verified package and decoded {layers.Length} layers.");
        }
        Native.Check(files.Contains("webwallgl.global.min.js") && files.Count(s => s.EndsWith("/scene.pkg", StringComparison.OrdinalIgnoreCase)) == 2,
            "The packed preview requires both scene payloads and the local WebGL player.");
        using (var renderer = (Stream)Native.Static("PCL.NeuroSceneOptions", "OpenRead",
            Path.Combine(output, "NeuroScene", "webwallgl.global.min.js"))!) {
            Native.Check(renderer.CanSeek && renderer.Position == 0 && renderer.Length == 1409519 &&
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(renderer)) ==
                    "9B963EF6D0BC8E53D6335C9F651CD4194D415BC50DDC64A22B62B320851284BF",
                "The WebGL renderer must be seekable and identical after decompression.");
        }
        var gallery = (Array)Native.State(Native.Type("PCL.NeuroPostcards"), "Gallery").GetValue(null)!;
        Native.Check(gallery.Length >= 8, "Expected all eight sidebar illustrations.");
        foreach (object card in gallery) {
            Native.Check(Native.Call(card.GetType(), "Draw", card, true, true) is DrawingImage { Width: > 0, Height: > 0 },
                "A packaged sidebar postcard could not be decoded.");
            var sources = ((string Name, string Url)[])Native.Property(card.GetType(), "Sources").GetValue(card)!;
            Native.Check(sources.Length > 0 && sources.All(source => !string.IsNullOrWhiteSpace(source.Name) &&
                Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps),
                "A sidebar postcard lost its artist or source link.");
        }
        Native.Check(Native.State(typeof(NeuroSceneOptions), "HasCompanions").GetValue(null) is true,
            "The two packaged companions are required.");
        foreach (bool evil in new[] { false, true })
            Native.Check(Native.Static("PCL.NeuroPostcards", "UpdatePortrait", evil) is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 },
                "A packaged update portrait could not be decoded.");
        log($"PASS packed isolation: {files.Count} resources, {gallery.Length} postcards, no external NeuroScene directory or Workshop overrides.");
    }

    private static void CheckNeuroPacked(FormMain window, GlassLauncherView view, Action<double, double> size,
        Action<string> capture, Action<string> log)
    {
        const string key = "UiBackgroundNeuroPreset";
        var original = Settings.Entries[key];
        Native.Check(Settings.Get<int>(key) == 0 && NeuroSceneOptions.CurrentPreset == 0,
            "The first launch must render the composition preset.");
        var shell = Native.Get(window, "glassShell")!;
        var wallpaper = Part<Image>(view, "WallpaperImage");
        var card = Part<GlassSurface>(view, "SecondarySurface");
        var companions = new CompanionProbe(window, view, log);
        // Preserve the real callbacks while keeping all preset choices in the test process.
        Settings.Entries[key] = new PreviewPresetEntry(original);
        try {
            Native.Cache(key, 0);
            size(1312, 860);
            VisualAssetChecks.Observe(500);
            CheckHome(0, "composition");
            Choose(1);
            CheckHome(1, "machine");
            Choose(0);
            CheckHome(0, "return");
            Native.Check(!Directory.Exists(Path.Combine(AppContext.BaseDirectory, "NeuroScene")),
                "The renderer populated an external NeuroScene folder.");
            log("PASS packed scene round trip: both animated presets, live glass, parallax, companions, thumbnails and postcards.");
        } finally {
            NeuroSceneOptions.PushPointer(.5, .5);
            Settings.Entries[key] = original;
        }

        void Choose(int target)
        {
            Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassPersonalizationPage { IsVisible: true } &&
                !view.IsTransitioning, "packed preset settings", 8000, sampleRendering: true);
            var page = (GlassPersonalizationPage)view.PageContentHost.Content;
            ButtonBase Tile(string suffix) => Descendants<ButtonBase>(page)
                .Single(b => AutomationProperties.GetAutomationId(b) == "Neuro.Preset." + suffix);
            var composition = Tile("Composition");
            var machine = Tile("MachineLove");
            foreach (var tile in new[] { composition, machine }) {
                Native.Check(tile.IsEnabled && tile.IsVisible && Descendants<Border>(tile).Any(b =>
                    b.Background is ImageBrush { ImageSource: BitmapSource { PixelWidth: > 0 } }),
                    "Missing or disabled packed thumbnail: " + AutomationProperties.GetName(tile));
            }
            var postcard = Descendants<Button>(view).Single(b => AutomationProperties.GetAutomationId(b) == "Neuro.Postcard");
            Native.Check(postcard.IsVisible && postcard.Content is Image { Source: DrawingImage } &&
                AutomationProperties.GetName(postcard).Contains('@'), "The sidebar postcard or its artist credit is missing.");
            companions.CheckHidden();
            var selected = target == 1 ? machine : composition;
            var previous = target == 1 ? composition : machine;
            Native.Check(AutomationProperties.GetItemStatus(previous) == "使用中", "Unexpected initial preset marker.");
            capture(target == 1 ? "neuro-packed-presets" : "neuro-packed-presets-machine");
            var priorPicture = wallpaper.Source;
            Native.Call(selected.GetType(), "OnClick", selected);
            VisualAssetChecks.Pump(() => NeuroSceneOptions.Error.Length > 0 ||
                (NeuroSceneOptions.CurrentPreset == target && !NeuroSceneOptions.Switching &&
                 NeuroSceneOptions.Frames >= 4 && !ReferenceEquals(wallpaper.Source, priorPicture) &&
                 AutomationProperties.GetItemStatus(selected) == "使用中"),
                "packed preset switch to " + target, 30000, sampleRendering: true);
            Native.Check(NeuroSceneOptions.Error.Length == 0 && Settings.Get<int>(key) == target,
                $"Could not load packed preset {target}: {NeuroSceneOptions.Error}");
            Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => window.PageCurrent.Page == FormMain.PageType.Launch &&
                Part<Button>(view, "LaunchButton").IsVisible && !view.IsTransitioning,
                "return home with packed preset " + target, 8000, sampleRendering: true);
        }

        void CheckHome(int preset, string name)
        {
            var layer = companions.CheckHome();
            Native.Check(layer.Children.OfType<Image>().Any(i => i.Name == "Neuron" && i.Source != null) &&
                layer.Children.OfType<Image>().Any(i => i.Name == "Eviling" && i.Source != null),
                "Expected two distinct companion sprites.");
            Native.Check(NeuroSceneOptions.CurrentPreset == preset && NeuroSceneOptions.FloatingVisible &&
                NeuroSceneOptions.FloatingContent is Panel { IsVisible: true, IsHitTestVisible: false } &&
                card.IsTransparencyActive && card.WallpaperSource != null && wallpaper.Source is DrawingImage,
                $"Missing visible art or glass for {name}.");
            if (preset == 0) WaitForScreenEntrance(capture, log, "neuro-packed-entrance-" + name);
            else {
                var faces = (Panel)((Panel)NeuroSceneOptions.FloatingContent!).Children[0];
                Native.Check(faces.Children.OfType<Image>().Count(i => i.Source is DrawingImage) == 22,
                    "The Machine Love ribbons are missing.");
            }
            CheckPresetMotion(name, wallpaper, card, log);
            var player = Native.Get(shell, "_scenePlayer")!;
            var screens = Native.Get(player, "screens")!;
            var offset = Native.Property(screens.GetType(), "CameraOffset");
            Vector Camera() => (Vector)offset.GetValue(screens)!;
            void Move(double position) {
                int start = NeuroSceneOptions.Frames;
                NeuroSceneOptions.PushPointer(position, position);
                VisualAssetChecks.Pump(() => Math.Abs(NeuroSceneOptions.PointerX - position) < .01 &&
                    Math.Abs(NeuroSceneOptions.PointerY - position) < .01 && NeuroSceneOptions.Frames >= start + 3,
                    "packed wallpaper pointer " + name, 6000, sampleRendering: true);
                VisualAssetChecks.Observe(320);
            }
            Move(.1);
            var first = Camera();
            Move(.9);
            var last = Camera();
            Native.Check(first.X - last.X > 10 && first.Y - last.Y > 10, "The camera did not respond to the pointer: " + name);
            Move(.5);
            capture("neuro-packed-" + name);
            log(FormattableString.Invariant($"PASS {name}: video={NeuroSceneOptions.VideoWidth}x{NeuroSceneOptions.VideoHeight}, frames={NeuroSceneOptions.Frames}, camera travel=({first.X - last.X:F2},{first.Y - last.Y:F2})."));
        }
    }
}
