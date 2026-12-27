// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // Sample both ends of the existing synthetic pointer sweep. Never actuate the
    // window buttons or rely on the desktop cursor being outside a particular card.
    static Action ObserveNeuroParallax(GlassLauncherView view, FrameworkElement surface, bool home, Action<string> log)
    {
        FrameworkElement Element(string id) => Part<FrameworkElement>(view, id);
        var chrome = Element("WindowControlsSurface");
        var sidebar = Element("SecondarySurface");
        var buttons = new[] { "ThemeToggleButton", "MinimizeButton", "CloseButton" }
            .Select(id => Part<Button>(view, id)).ToArray();
        Rect Bounds(FrameworkElement item) => item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
        var caption = Bounds(chrome);
        var boxes = buttons.Select(Bounds).ToArray();
        var tracked = new List<(FrameworkElement Visual, FrameworkElement Hover)> {
            (sidebar, sidebar), (Element("ThemeToggleGlyph"), chrome)
        };
        if (home) {
            tracked.Add((Element("InstanceImage"), sidebar));
            if (view.PageContentHost.Content is PCL.GlassHomePage page)
                tracked.Add((page.ModeSwitcherBar, page.ModeSwitcherBar));
        } else {
            tracked.Add((Element("PageHeading"), Element("PageHeading")));
            tracked.Add((Element("PageScene"), Element("PageScene")));
        }
        var before = tracked.Select(t => (X: Bounds(t.Visual).X, Hover: t.Hover.IsMouseOver)).ToArray();
        return () => {
            Native.Check(Bounds(chrome) == caption, "Parallax moved the frosted window controls.");
            for (int i = 0; i < buttons.Length; i++) {
                var button = buttons[i];
                var point = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
                var hit = surface.InputHitTest(button.TranslatePoint(point, surface)) as DependencyObject;
                Native.Check(Bounds(button) == boxes[i] && SceneHit(button, point) == 1 &&
                    (hit == button || hit != null && button.IsAncestorOf(hit)), $"Parallax displaced {button.Name}.");
            }
            var travel = tracked.Select((t, i) => before[i].X - Bounds(t.Visual).X).ToArray();
            for (int i = 0; i < travel.Length; i++) {
                if (before[i].Hover || tracked[i].Hover.IsMouseOver) continue;
                bool animate = MotionPreferences.AllowsAnimation && !SystemParameters.HighContrast;
                Native.Check(animate ? travel[i] is > .25 and <= 12 : Math.Abs(travel[i]) < .05,
                    $"Unexpected travel for {tracked[i].Visual.Name}: {travel[i]:F2} DIP.");
            }
            log($"PASS {(home ? "home" : "settings")} UI parallax travel in DIP: {string.Join(", ", travel.Select(d => d.ToString("F2")))}. Caption hit targets fixed.");
        };
    }

    private static void CheckNeuroParallaxToggle(FormMain window, GlassLauncherView view, FrameworkElement surface,
        Action<string> capture, Action<string> log)
    {
        const string key = "UiNeuroParallax";
        Native.Check(window.GlassPreviewState != null && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2",
            "Parallax controls require the isolated preview.");
        var previous = Settings.Entries[key];
        var shell = Native.Get(window, "glassShell")!;
        var player = Native.Get(shell, "_scenePlayer")!;
        var screens = Native.Get(player, "screens")!;
        var enabled = Native.Property(player.GetType(), "ParallaxEnabled");
        var wallpaper = Part<Image>(view, "WallpaperImage");
        var sharp = wallpaper.Source;
        var card = Part<GlassSurface>(view, "SecondarySurface");
        var frost = card.WallpaperSource;
        var floating = (Panel)NeuroSceneOptions.FloatingContent!;
        var tiles = ((Panel)floating.Children[0]).Children.OfType<Image>().ToArray();
        var transforms = new[] { "_photoDrift", "_panelDrift", "_headingDrift", "_listDrift",
            "_switcherDrift", "_captionDrift", "_artDrift", "_iconDrift" }
            .Select(name => (MatrixTransform)Native.Get(view, name)!).ToArray();
        var original = (X: NeuroSceneOptions.PointerX, Y: NeuroSceneOptions.PointerY);
        Native.Check(previous.DefaultValue is true && Settings.Get<bool>(key) && enabled.GetValue(player) is true,
            "Parallax is not enabled by default.");
        Settings.Entries[key] = new PreviewPresetEntry(previous);
        try {
            Native.Cache(key, true);
            var toggle = OpenSettings();
            Move(.12, .22);
            Click(toggle, false);
            VisualAssetChecks.Pump(Centered, "camera and all UI layers return to neutral", 5000);
            capture("neuro-parallax-off");
            Home();

            // A disabled camera must ignore both extremes while the video and
            // the independent wave on the very same floating tiles keep moving.
            var before = tiles.Select(item => item.TranslatePoint(default, surface)).ToArray();
            foreach (double x in new[] { .92, .08 }) {
                int frame = NeuroSceneOptions.Frames;
                NeuroSceneOptions.PushPointer(x, 1 - x);
                VisualAssetChecks.Pump(() => NeuroSceneOptions.Frames >= frame + 5, "live video with parallax disabled");
                Native.Check(Centered(), "A disabled pointer moved the video, floating camera or UI.");
            }
            var travel = tiles.Select((item, index) => (item.TranslatePoint(default, surface) - before[index]).Length).Max();
            Native.Check(travel > .05, "Disabling parallax froze the independent floating windows.");
            CheckPresetMotion("Parallax off", wallpaper, card, log);
            capture("neuro-parallax-home-off");

            toggle = OpenSettings();
            Native.Check(Centered(), "Navigation reset the disabled preference.");
            Click(toggle, true);
            Move(.88, .78);
            capture("neuro-parallax-on");
            Home();
            Move(.12, .22);
            Native.Check(ReferenceEquals(player, Native.Get(shell, "_scenePlayer")) &&
                ReferenceEquals(floating, NeuroSceneOptions.FloatingContent) &&
                ReferenceEquals(sharp, wallpaper.Source) && ReferenceEquals(frost, card.WallpaperSource),
                "Toggling parallax replaced the scene, the live image pair or the floating windows.");
            log($"PASS real parallax switch: both cameras centered, eight UI transforms reset, autonomous travel={travel:F2} DIP, scene retained.");
        } finally {
            try {
                if (!Settings.Get<bool>(key)) Settings.Set(key, true);
                NeuroSceneOptions.PushPointer(original.X, original.Y);
            } finally { Settings.Entries[key] = previous; }
        }

        bool At(double x, double y) => Math.Abs(NeuroSceneOptions.PointerX - x) < .01 &&
            Math.Abs(NeuroSceneOptions.PointerY - y) < .01;
        bool Centered() => At(.5, .5) && Math.Abs((double)Native.Get(screens, "pointerX")!) < .02 &&
            Math.Abs((double)Native.Get(screens, "pointerY")!) < .02 && transforms.All(t => t.Matrix.IsIdentity);

        void Move(double x, double y)
        {
            int frame = NeuroSceneOptions.Frames;
            NeuroSceneOptions.PushPointer(x, y);
            // Decorative photo drift is independent of which control is hovered.
            VisualAssetChecks.Pump(() => At(x, y) && NeuroSceneOptions.Frames >= frame + 4 &&
                (double)Native.Get(screens, "pointerX")! * (x - .5) > 1 &&
                (!MotionPreferences.AllowsAnimation || SystemParameters.HighContrast ||
                 transforms[0].Matrix.OffsetX * (.5 - x) > .1), "enabled WebWallGL and UI camera movement", 6500);
        }

        CheckBox OpenSettings()
        {
            Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => view.PageContentHost.Content is GlassPersonalizationPage, "personalization page");
            VisualAssetChecks.Observe(800);
            var page = (GlassPersonalizationPage)view.PageContentHost.Content;
            var option = Descendants<CheckBox>(page).Single(item => AutomationProperties.GetAutomationId(item) == "Neuro.Parallax");
            double y = option.TranslatePoint(default, page.Scroll).Y + page.Scroll.VerticalOffset;
            page.Scroll.ScrollToVerticalOffset(Math.Max(0, y - page.Scroll.ViewportHeight * .55));
            VisualAssetChecks.Observe(400);
            return option;
        }

        void Click(CheckBox option, bool turnOn)
        {
            Native.Check(option.IsVisible && option.IsEnabled && option.IsChecked == !turnOn, "Unexpected parallax switch state.");
            Native.Call(option.GetType(), "OnClick", option);
            VisualAssetChecks.Pump(() => option.IsChecked == turnOn && Settings.Get<bool>(key) == turnOn &&
                Equals(enabled.GetValue(player), turnOn), "parallax applied to the current player");
            VisualAssetChecks.Observe(280);
        }

        void Home()
        {
            Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => window.PageCurrent.Page == FormMain.PageType.Launch && card.IsVisible, "parallax home page");
            VisualAssetChecks.Observe(800);
        }
    }
}
