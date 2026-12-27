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
    // Keep the real preference callbacks, but never persist the preview choice.
    private sealed class PreviewPresetEntry(Settings.Setting original)
        : Settings.Setting(original.Key, original.DefaultValue!, original.Source, original.Encrypted, original.OnChanged)
    {
        public override void Save(ModMinecraft.McInstance? instance = null) { }
    }

    private static void CheckNeuroPresets(FormMain window, GlassLauncherView view, FrameworkElement surface,
        Action<double, double> setSize, Action<string> capture, Action<string> log)
    {
        if (string.IsNullOrEmpty(NeuroSceneOptions.MachinePackage)) {
            log("SKIP Machine Love: no second local package configured.");
            return;
        }
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "Preset switching requires the isolated automated preview.");
        const string key = "UiBackgroundNeuroPreset";
        var previous = Settings.Entries[key];
        int saved = Settings.Get<int>(key);
        var wallpaper = Part<Image>(view, "WallpaperImage");
        var body = Part<FrameworkElement>(view, "BodyFrame");
        var card = Part<GlassSurface>(view, "SecondarySurface");
        var launch = Part<Button>(view, "LaunchButton");
        var initial = NeuroSceneOptions.FloatingContent ?? throw new InvalidOperationException("Missing composition artwork.");
        var artwork = (Panel)VisualTreeHelper.GetParent(initial);
        var composition = (NeuroSceneOptions.VideoWidth, NeuroSceneOptions.VideoHeight);
        Native.Check(saved == 0 && NeuroSceneOptions.CurrentPreset == 0 && artwork.Children.Count == 1,
            "Preset check must start from the default composition with one overlay.");
        Settings.Entries[key] = new PreviewPresetEntry(previous);
        try {
            Native.Cache(key, saved);
            Select("MachineLove", 1, (1920, 1080));
            CheckHome(machine: true, "neuro-machine");
            LaunchLogChecks.CheckNeuroLaunchLog(window, Environment.GetEnvironmentVariable("PCLLF_NEURO_EVIDENCE"), log);
            CheckNeuroDrag(view, log);
            CheckPresetMotion("Machine Love", wallpaper, card, log);
            // The WebGL preset must shed the hidden WebView after a sustained
            // minimize, but retain the last complete frame until it can resume.
            var shell = Native.Get(window, "glassShell")!;
            var last = wallpaper.Source;
            window.WindowState = WindowState.Minimized;
            // Keep a minimized dispatcher quiet, as in the game-idle check.
            // The ordinary 5 ms UI probe keeps the background queue busy.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (Native.Get(shell, "_scenePlayer") != null && elapsed.ElapsedMilliseconds < 14000)
                VideoSoakChecks.Wait(TimeSpan.FromMilliseconds(350));
            var retained = Native.Get(shell, "_scenePlayer");
            log($"WebGL retirement: elapsed={elapsed.ElapsedMilliseconds}, state={window.WindowState}, sleeping={window.IsBackgroundSleeping}, retained={retained != null}.");
            Native.Check(retained == null && window.WindowState == WindowState.Minimized,
                "The minimized player did not release its WebView.");
            Native.Check(ReferenceEquals(wallpaper.Source, last) && card.WallpaperSource != null,
                "Retirement discarded the retained frame pair.");
            window.WindowState = WindowState.Normal;
            VisualAssetChecks.Pump(() => NeuroSceneOptions.CurrentPreset == 1 && NeuroSceneOptions.Frames >= 3 &&
                NeuroSceneOptions.FloatingVisible && !ReferenceEquals(wallpaper.Source, last),
                "WebGL resume after extended minimize", 30000);
            Native.Check(artwork.Children.Count == 1, "Resume left a duplicate ribbon overlay.");
            CheckPresetMotion("Machine Love resumed", wallpaper, card, log);
            foreach (var (x, y, shot) in new[] {
                (.02, .02, "neuro-machine-top-left"), (.98, .02, "neuro-machine-top-right"),
                (.98, .98, "neuro-machine-bottom-right"), (.02, .98, "neuro-machine-bottom-left") }) {
                NeuroSceneOptions.PushPointer(x, y);
                VisualAssetChecks.Pump(() => Math.Abs(NeuroSceneOptions.PointerX - x) < .01 &&
                    Math.Abs(NeuroSceneOptions.PointerY - y) < .01, "Machine Love camera pointer");
                VisualAssetChecks.Observe(410);
                capture(shot);
            }
            NeuroSceneOptions.PushPointer(.5, .5);
            setSize(980, 620);
            VisualAssetChecks.Observe(600);
            CheckHome(machine: true, "neuro-machine-small");
            setSize(1152, 720);
            VisualAssetChecks.Observe(400);
            Select("Composition", 0, composition);
            CheckHome(machine: false, "neuro-presets-return");
            CheckSceneChrome(view, surface, true, log);
            CheckPresetMotion("Composition", wallpaper, card, log);
            log("PASS real personalization preset buttons, live scene and frost, left/right launch, resize and single overlay.");
        } finally {
            Settings.Entries[key] = previous;
        }

        void Select(string suffix, int target, (int Width, int Height) video)
        {
            Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassPersonalizationPage, "preset settings");
            VisualAssetChecks.Observe(850);
            var page = (FrameworkElement)view.PageContentHost.Content;
            ButtonBase Choice(string id) => Descendants<ButtonBase>(page).Single(item =>
                AutomationProperties.GetAutomationId(item) == "Neuro.Preset." + id);
            var option = Choice(suffix);
            var other = Choice(target == 1 ? "Composition" : "MachineLove");
            Native.Check(AutomationProperties.GetItemStatus(other) == "使用中" &&
                string.IsNullOrEmpty(AutomationProperties.GetItemStatus(option)), "Incorrect initial preset selection.");
            option.BringIntoView();
            VisualAssetChecks.Observe(400);
            Native.Check(option.IsVisible && option.IsEnabled, $"Preset {suffix} is unavailable.");
            if (target == 1) capture("neuro-presets");
            // The fixture disables page pointer input. Invoke the actual WPF
            // OnClick path so toggle state and routed handlers run together.
            var priorPicture = wallpaper.Source;
            Native.Call(option.GetType(), "OnClick", option);
            if (target == 1) {
                // Reverse a switch while the WebView is still starting, then
                // choose the new scene again. No blank frame or extra overlay.
                VisualAssetChecks.Pump(() => NeuroSceneOptions.FloatingContent == null,
                    "first scene retired before starting the other preset");
                Native.Check(ReferenceEquals(wallpaper.Source, priorPicture) && card.WallpaperSource != null,
                    "Switching cleared the previous frame before its successor was ready.");
                Native.Call(other.GetType(), "OnClick", other);
                VisualAssetChecks.Observe(75);
                Native.Call(option.GetType(), "OnClick", option);
                log("Exercised rapid Machine Love → 你的构成 → Machine Love changes.");
            }
            VisualAssetChecks.Pump(() => !string.IsNullOrEmpty(NeuroSceneOptions.Error) ||
                (Settings.Get<int>(key) == target && NeuroSceneOptions.CurrentPreset == target &&
                 (NeuroSceneOptions.VideoWidth, NeuroSceneOptions.VideoHeight) == video &&
                 NeuroSceneOptions.Frames >= 3 &&
                 NeuroSceneOptions.FloatingVisible && !NeuroSceneOptions.Switching),
                $"active local scene {suffix}", 30000);
            Native.Check(string.IsNullOrEmpty(NeuroSceneOptions.Error), $"Scene {suffix}: {NeuroSceneOptions.Error}");
            if (target == 0) WaitForScreenEntrance(capture, log, "neuro-screens-switch");
            VisualAssetChecks.Observe(450);
            Native.Check(AutomationProperties.GetItemStatus(option) == "使用中" &&
                string.IsNullOrEmpty(AutomationProperties.GetItemStatus(other)), "The active preset marker did not move.");
            if (target == 1) capture("neuro-presets-machine");
            Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => window.PageCurrent.Page == FormMain.PageType.Launch && launch.IsVisible,
                $"home with preset {suffix}");
            VisualAssetChecks.Observe(850);
        }

        void CheckHome(bool machine, string name)
        {
            window.UpdateLayout();
            capture(name);
            Rect Bounds(FrameworkElement item) => item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
            Rect viewport = Bounds(body), panel = Bounds(card);
            var center = launch.TranslatePoint(new Point(launch.ActualWidth / 2, launch.ActualHeight / 2), surface);
            var hit = surface.InputHitTest(center) as DependencyObject;
            Native.Check(viewport.Contains(panel) && panel.Contains(center) && launch.IsEnabled &&
                (hit == launch || hit != null && launch.IsAncestorOf(hit)) &&
                (machine ? panel.Right < viewport.Left + viewport.Width * .5 : panel.Left > viewport.Left + viewport.Width * .5),
                $"Unexpected launch layout or hit target for {name}: body={viewport}, card={panel}.");
            Native.Check(wallpaper.IsVisible && wallpaper.Source != null && card.IsTransparencyActive &&
                card.WallpaperSource != null && !ReferenceEquals(wallpaper.Source, card.WallpaperSource) && card.BlurRadius > 0,
                $"Missing scene or frosted card for {name}.");
            var current = NeuroSceneOptions.FloatingContent;
            Native.Check(current is { IsVisible: true, IsHitTestVisible: false } &&
                NeuroSceneOptions.FloatingVisible && artwork.Children.Count == 1 &&
                ReferenceEquals(artwork.Children[0], current) && VisualTreeHelper.GetParent(initial) == null,
                $"Unexpected floating overlays for {name}: {artwork.Children.Count}.");
            var tiles = (Panel)((Panel)current!).Children[0];
            if (machine) {
                var confetti = tiles.Children.OfType<Image>().ToArray();
                const int interior = 10, extra = 12;
                Native.Check(tiles.Children.Count == interior + extra && confetti.Length == interior + extra &&
                    confetti.All(item => item.Source is DrawingImage && item.ActualWidth is > 0 and < 100),
                    "Machine Love retained the old windows or lost foreground ribbons.");

                // A translated Image can be outside the body yet completely hidden by
                // the canvas clip. Check the actual painted centres beyond both edges.
                var rail = Bounds(Part<FrameworkElement>(view, "NavigationSurface"));
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),
                    (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var sample = new byte[3 * 3 * 4];
                int left = 0, right = 0;
                foreach (var image in confetti.Skip(interior)) {
                    Rect tile = Bounds(image);
                    double x = tile.Left + tile.Width / 2, y = tile.Top + tile.Height / 2;
                    var group = (DrawingGroup)((DrawingImage)image.Source).Drawing;
                    var face = group.Children.OfType<ImageDrawing>().Single().Rect;
                    double width = tile.Width * face.Width / group.Bounds.Width;
                    double height = tile.Height * face.Height / group.Bounds.Height;
                    var painted = new Rect(x - width / 2, y - height / 2, width, height);
                    Native.Check(new Rect(surface.RenderSize).Contains(painted) && Bounds(tiles).Contains(painted),
                        $"Ribbon crossed the drawing area: {painted}.");
                    if (width < tile.Width * .45 || x >= rail.Left - 3 && x <= viewport.Right + 3) continue;
                    bitmap.CopyPixels(new Int32Rect((int)x - 1, (int)y - 1, 3, 3), sample, 12, 0);
                    if (!sample.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 32)) continue;
                    if (x < rail.Left) left++;
                    else right++;
                }
                log($"{name}: painted outer ribbons left={left}, right={right}.");
                Native.Check(left >= 2 && right >= 2, "Machine Love must show ribbons past both the rail and the right edge.");
            } else {
                Native.Check(tiles.Children.OfType<Border>().Count() == 2,
                    "Original floating screens did not return.");
            }
            log($"{name}: video={NeuroSceneOptions.VideoWidth}x{NeuroSceneOptions.VideoHeight}, card={panel}, overlays={artwork.Children.Count}.");
        }
    }

    // Read both live sources, independent of the lifetime of the WebView or
    // player. A frame counter alone cannot detect a frozen background or blur.
    private static void CheckPresetMotion(string label, Image wallpaper, GlassSurface card, Action<string> log)
    {
        static byte[] Sample(ImageSource image)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(image, new Rect(0, 0, 192, 108));
            var bitmap = new RenderTargetBitmap(192, 108, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[192 * 108 * 4];
            bitmap.CopyPixels(pixels, 192 * 4, 0);
            return pixels;
        }

        int first = NeuroSceneOptions.Frames, changes = 0, frosted = 0;
        byte[] sharp = Sample(wallpaper.Source), blurred = Sample(card.WallpaperSource!);
        for (int i = 0; i < 12 && (changes < 3 || frosted < 3); i++) {
            VisualAssetChecks.Observe(120);
            var next = Sample(wallpaper.Source);
            var nextBlur = Sample(card.WallpaperSource!);
            if (!sharp.AsSpan().SequenceEqual(next)) changes++;
            if (!blurred.AsSpan().SequenceEqual(nextBlur)) frosted++;
            sharp = next;
            blurred = nextBlur;
        }
        int frames = NeuroSceneOptions.Frames - first;
        log($"{label}: video frames={frames}, sharp changes={changes}, frosted changes={frosted}.");
        Native.Check(frames >= 2 && changes >= 2 && frosted >= 2 && !sharp.AsSpan().SequenceEqual(blurred),
            $"{label} did not refresh both its sharp and frosted frames.");
    }
}
