// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLCS;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroCustomWallpaper(FormMain window, GlassLauncherView view, FrameworkElement surface,
        Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "Custom wallpaper checks require the isolated preview.");
        const string pathKey = "UiGlassWallpaperPath", modeKey = "UiBackgroundMode";
        const string sideKey = "UiBackgroundNeuroCardSide", presetKey = "UiBackgroundNeuroPreset";
        string picture = Path.Combine(AppContext.BaseDirectory, "assets", "DefaultBackgroundNight.png");
        string video = Path.Combine(AppContext.BaseDirectory, "NeuroScene", "3853784226-3C2B96E8-900p.mp4");
        Native.Check(File.Exists(picture) && File.Exists(video), "Missing local wallpaper fixtures.");
        var shell = Native.Get(window, "glassShell")!;
        var wallpaper = Part<Image>(view, "WallpaperImage");
        var card = Part<GlassSurface>(view, "SecondarySurface");
        var launch = Part<Button>(view, "LaunchButton");
        var body = Part<FrameworkElement>(view, "BodyFrame");
        var originals = new Dictionary<string, Settings.Setting>();
        try {
            // Keep the real change callbacks but replace persistence for every
            // key touched by the picker and the placement / preset controls.
            foreach (string key in new[] { pathKey, modeKey, sideKey, presetKey }) {
                string storage = ShellScopedSettings.IsScoped(key) ? ShellScopedSettings.WorkbenchKey(key) : key;
                var original = originals[storage] = Settings.Entries[storage];
                Settings.Entries[storage] = new PreviewPresetEntry(original);
                Native.Cache(key, key == pathKey ? "" : 0);
            }

            OpenSettings();
            CheckSideButtons(custom: false);
            SelectFile(picture, left: false, watchGears: true);
            ChooseSide(left: true);
            var scroll = ((GlassPersonalizationPage)view.PageContentHost.Content).Scroll;
            double y = Find("Neuro.Card.Left").TranslatePoint(new Point(), scroll).Y + scroll.VerticalOffset;
            scroll.ScrollToVerticalOffset(Math.Max(0, y - scroll.ViewportHeight * .45));
            VisualAssetChecks.Observe(390);
            capture("neuro-custom-side");
            Home(left: true, "neuro-custom-left");

            OpenSettings();
            SelectFile(video, left: true);
            Home(left: true, "neuro-custom-video");
            CheckVideo();
            OpenSettings();
            var player = GlassVideoWallpaper.Source;
            ChooseSide(left: false);
            Home(left: false, "neuro-custom-video-right");
            Native.Check(ReferenceEquals(player, GlassVideoWallpaper.Source), "Changing sides restarted video playback.");
            CheckVideo();

            // Force both directions of the independence check. A right-side
            // video switches to left-hand Machine Love; the next custom image
            // must still open on the right even after that preset has run.
            if (File.Exists(NeuroSceneOptions.MachinePackage)) {
                OpenSettings();
                SelectPreset("MachineLove", 1, savedSide: 0);
                Home(left: true, "neuro-custom-to-machine");
            }
            OpenSettings();
            SelectFile(picture, left: false);
            Home(left: false, "neuro-custom-right");
            OpenSettings();
            ChooseSide(left: true);
            SelectPreset("Composition", 0, savedSide: 1);
            Home(left: false, "neuro-custom-return");
            CheckSceneChrome(view, surface, true, log);
            log("PASS custom image and video placement, live frost, launch input, independent preset positions.");
        } finally {
            foreach (var pair in originals) Settings.Entries[pair.Key] = pair.Value;
            if (GlassVideoWallpaper.Source != null) GlassVideoWallpaper.Stop();
        }

        void Wait(Func<bool> expected, string state) =>
            VisualAssetChecks.Pump(() => !NeuroSceneOptions.Switching && expected(), state, 20000);

        void OpenSettings()
        {
            Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => view.PageContentHost.Content is GlassPersonalizationPage, "wallpaper personalization");
            VisualAssetChecks.Observe(720);
        }

        Button Find(string id) => Descendants<Button>((FrameworkElement)view.PageContentHost.Content)
            .Single(button => AutomationProperties.GetAutomationId(button) == id);

        void CheckSideButtons(bool custom, bool left = false)
        {
            window.UpdateLayout();
            if (!custom) {
                Native.Check(!Descendants<Button>((FrameworkElement)view.PageContentHost.Content).Any(button =>
                    button.IsVisible && AutomationProperties.GetAutomationId(button) is "Neuro.Card.Left" or "Neuro.Card.Right"),
                    "A built-in preset exposed the custom positioning controls.");
                return;
            }
            var l = Find("Neuro.Card.Left");
            var r = Find("Neuro.Card.Right");
            Native.Check(l.IsVisible && r.IsVisible, "The custom positioning controls are missing.");
            Native.Check(AutomationProperties.GetItemStatus(left ? l : r) == "使用中" &&
                string.IsNullOrEmpty(AutomationProperties.GetItemStatus(left ? r : l)), "Incorrect custom-side selection.");
        }

        void Click(string id)
        {
            var option = Find(id);
            option.BringIntoView();
            VisualAssetChecks.Observe(350);
            Native.Check(option.IsVisible && option.IsEnabled, $"Unavailable wallpaper control {id}.");
            Native.Call(option.GetType(), "OnClick", option);
        }

        void CheckLoadingGears()
        {
            FrameworkElement? panel = null;
            VisualAssetChecks.Pump(() => NeuroSceneOptions.Switching && NeuroSceneOptions.WallpaperPhase == "Loading" &&
                (panel = Descendants<FrameworkElement>(surface).FirstOrDefault(item =>
                    AutomationProperties.GetAutomationId(item) == "Neuro.WallpaperLoading")) is
                    { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0, Opacity: > .25 },
                "visible loading gears", 20000, sampleRendering: true);
            Native.Check(!panel!.IsHitTestVisible && ReferenceEquals(panel.Parent, Part<Grid>(view, "WallpaperViewport")) &&
                wallpaper.Opacity < .01 && view.PageContentHost.Content is GlassPersonalizationPage { IsVisible: true, IsEnabled: true },
                "Loading must fade the wallpaper behind the interactive settings page.");
            var gears = Descendants<FrameworkElement>(panel!).Where(item => item.Name is "NeuroGear" or "EvilGear").ToArray();
            Native.Check(gears.Length == 2 && gears.Select(item => item.Name).Distinct().Count() == 2 &&
                gears.All(item => item.IsVisible && item.RenderTransform is RotateTransform),
                "Expected both visible gear visuals in the transition.");
            var angles = gears.Select(item => ((RotateTransform)item.RenderTransform).Angle).ToArray();
            VisualAssetChecks.Pump(() => NeuroSceneOptions.WallpaperPhase != "Loading" ||
                gears.Select((gear, i) => Math.Abs(((RotateTransform)gear.RenderTransform).Angle - angles[i])).All(delta => delta > .1),
                "moving loading gears", 20000, sampleRendering: true);
            Native.Check(NeuroSceneOptions.WallpaperPhase == "Loading", "Loading ended before both gears moved.");
            capture("neuro-gears-dark");
            log("PASS both gears rotate during custom wallpaper loading.");
        }

        void SelectFile(string path, bool left, bool watchGears = false)
        {
            // Drive the same selection commit as the native picker. No dialog
            // is opened and both fixtures are part of the isolated test host.
            Native.Call(shell.GetType(), "SetWallpaperSelection", shell, path);
            if (watchGears) CheckLoadingGears();
            ((GlassPersonalizationPage)view.PageContentHost.Content).Refresh();
            Wait(() => Settings.Get<string>(pathKey) == path && NeuroSceneOptions.CardOnLeft == left &&
                NeuroSceneOptions.FloatingContent == null && wallpaper.Source is { Width: > 0 } &&
                (path == video ? GlassVideoWallpaper.Source is { Width: > 0 } && GlassVideoWallpaper.FrostedSource is { Width: > 0 }
                               : GlassVideoWallpaper.Source == null && wallpaper.Source is BitmapSource),
                "custom wallpaper " + Path.GetFileName(path));
            VisualAssetChecks.Observe(350);
            CheckSideButtons(custom: true, left);
        }

        void ChooseSide(bool left)
        {
            Click(left ? "Neuro.Card.Left" : "Neuro.Card.Right");
            Wait(() => Settings.Get<int>(sideKey) == (left ? 1 : 0) && NeuroSceneOptions.CardOnLeft == left, "card-side selection");
            VisualAssetChecks.Observe(300);
            CheckSideButtons(custom: true, left);
        }

        void SelectPreset(string id, int preset, int savedSide)
        {
            Click("Neuro.Preset." + id);
            Wait(() => Settings.Get<string>(pathKey) == "" && Settings.Get<int>(presetKey) == preset &&
                NeuroSceneOptions.CurrentPreset == preset && NeuroSceneOptions.CardOnLeft == (preset == 1) &&
                NeuroSceneOptions.FloatingVisible && NeuroSceneOptions.Frames >= 3 && GlassVideoWallpaper.Source == null,
                "preset after custom wallpaper " + id);
            VisualAssetChecks.Observe(350);
            Native.Check(AutomationProperties.GetItemStatus(Find("Neuro.Preset." + id)) == "使用中" &&
                Settings.Get<int>(sideKey) == savedSide, "Preset replaced the saved custom-wallpaper side.");
            CheckSideButtons(custom: false);
        }

        void Home(bool left, string name)
        {
            Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.PageCurrent.Page == FormMain.PageType.Launch && launch.IsVisible &&
                NeuroSceneOptions.CardOnLeft == left && card.WallpaperSource != null, name);
            VisualAssetChecks.Observe(800);
            window.UpdateLayout();
            capture(name);
            Rect Bounds(FrameworkElement item) => item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
            Rect viewport = Bounds(body), panel = Bounds(card);
            double middle = viewport.Left + viewport.Width / 2;
            Point center = launch.TranslatePoint(new Point(launch.ActualWidth / 2, launch.ActualHeight / 2), surface);
            var hit = surface.InputHitTest(center) as DependencyObject;
            Native.Check(wallpaper.IsVisible && card.IsTransparencyActive && card.BlurRadius > 0 &&
                viewport.Contains(panel) && (left ? panel.Right < middle : panel.Left > middle) &&
                panel.Contains(center) && launch.IsEnabled && (hit == launch || hit != null && launch.IsAncestorOf(hit)),
                $"Unusable launch control or misplaced card for {name}: {panel}.");
            log($"{name}: card={panel}, left={left}, live video={GlassVideoWallpaper.Source != null}.");
        }

        void CheckVideo()
        {
            static byte[] Sample(ImageSource source) {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) dc.DrawImage(source, new Rect(0, 0, 160, 90));
                var frame = new RenderTargetBitmap(160, 90, 96, 96, PixelFormats.Pbgra32);
                frame.Render(visual);
                var pixels = new byte[160 * 90 * 4];
                frame.CopyPixels(pixels, 160 * 4, 0);
                return pixels;
            }
            Native.Check(GlassVideoWallpaper.Source != null && ReferenceEquals(card.WallpaperSource, GlassVideoWallpaper.FrostedSource),
                "The custom video did not supply the frosted launch card.");
            // A software RenderTargetBitmap cannot always read a shared GPU
            // surface. Use the playback's completed paired submissions there.
            if (Native.Field(typeof(GlassVideoWallpaper), "_synchronized").GetValue(null) is VideoWallpaperPlayback playback &&
                playback.GpuPresented > 0) {
                int first = playback.GpuPresented;
                Wait(() => playback.GpuPresented >= first + 3, "custom video and frost GPU submissions");
                log($"PASS moving custom video: {playback.GpuPresented - first} paired GPU presentations.");
                return;
            }
            byte[] previous = Sample(card.WallpaperSource!);
            int changes = 0;
            for (int i = 0; i < 15 && changes < 3; i++) {
                VisualAssetChecks.Observe(130);
                byte[] next = Sample(card.WallpaperSource!);
                if (!next.AsSpan().SequenceEqual(previous)) changes++;
                previous = next;
            }
            Native.Check(changes >= 2, "Custom video and its frosted layer stopped updating.");
            log($"PASS moving custom video: {changes} distinct frosted frame changes.");
        }
    }
}
