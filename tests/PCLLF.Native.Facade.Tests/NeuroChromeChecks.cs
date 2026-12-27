// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // Step the same presentation callback as the rail spring. The width can look
    // settled for half a second while the toggle still has its full render offset.
    private static void CheckRailPhotoTravel(GlassLauncherView view, FrameworkElement surface, bool shortRail,
        Action<string> capture, Action<string> log)
    {
        var apply = Native.Method(typeof(GlassLauncherView), "ApplyRailExpansion").CreateDelegate<Action<double>>(view);
        var photo = (Image)Native.Get(view, "_railPhoto")!;
        var toggle = Part<Button>(view, "RailToggleButton");
        var viewport = Part<FrameworkElement>(view, "NavigationViewport");
        var shift = Part<System.Windows.Media.TranslateTransform>(view, "RailToggleShift");
        Rect Bounds(FrameworkElement item) => item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
        bool expanded = view.IsRailExpanded;
        double minGap = double.PositiveInfinity;
        try {
            foreach (bool opening in new[] { false, true }) {
                Native.Set(view, "_railExpanded", opening);
                bool sawLift = false;
                for (int step = 1; step < 20; step++) {
                    double width = (opening ? step : 20 - step) / 20d;
                    apply(width);
                    surface.UpdateLayout();
                    // Only the left part of the full-width button is exposed while sliding.
                    var point = new Point(23, toggle.ActualHeight / 2);
                    var hit = surface.InputHitTest(toggle.TranslatePoint(point, surface)) as DependencyObject;
                    Native.Check(toggle.IsVisible && (hit == toggle || hit != null && toggle.IsAncestorOf(hit)) &&
                        SceneHit(toggle, point) == 1, $"Rail toggle lost hit at {width:P0} (opening={opening}).");
                    sawLift |= shift.Y < -30;
                    if (shortRail) {
                        Native.Check(!photo.IsVisible, $"Short rail flashed its photo at {width:P0} (opening={opening}).");
                        continue;
                    }
                    if (width >= .8)
                        Native.Check(photo.IsVisible && photo.Opacity > .9, "Rail photo disappeared during travel.");
                    if (!photo.IsVisible) continue;
                    var bounds = Bounds(photo);
                    double gap = Bounds(toggle).Top - bounds.Bottom;
                    minGap = Math.Min(minGap, gap);
                    Native.Check(bounds.Top >= Bounds(viewport).Bottom && gap >= 7,
                        $"Rail photo {bounds} overlapped the menu or toggle {Bounds(toggle)} at {width:P0} (opening={opening}).");
                    if (opening && step == 18) capture("neuro-rail-opening");
                }
                Native.Check(sawLift, "Rail test missed the sliding account-card layout.");
            }
        } finally {
            view.SetRailExpanded(expanded, immediate: true);
            surface.UpdateLayout();
        }
        log(shortRail ? "PASS short rail hid artwork throughout collapse and expansion, toggle remained clickable."
            : $"PASS rail opening and closing, minimum artwork gap {minGap:F2} DIP, WPF and native hits.");
    }

    [ThreadStatic] static bool _sceneRecent;
    private static void CheckRecentLaunchCard(PCL.FormMain window, GlassLauncherView view, FrameworkElement surface,
        Action<string> capture, Action<string> log)
    {
        try {
            _sceneRecent = true;
            Refresh(window);
            VisualAssetChecks.Observe(450);
            surface.UpdateLayout();
            Rect Bounds(string id) {
                var item = Part<FrameworkElement>(view, id);
                return item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
            }
            var recent = Bounds("RecentWorldButton");
            log($"Recent world {recent}, visible={Part<Button>(view, "RecentWorldButton").IsVisible}, launch {Bounds("LaunchButton")}, footer {Bounds("SelectInstanceButton")}.");
            capture("neuro-recent");
            Native.Check(recent.Top > Bounds("LaunchButton").Bottom && recent.Height >= 60 &&
                recent.Bottom + 5 < Bounds("SelectInstanceButton").Top, "Recent world overlaps the launch footer.");
            log($"PASS recent world card, title and actions: {recent}.");
        } finally {
            _sceneRecent = false;
            Refresh(window);
            VisualAssetChecks.Observe(300);
        }
    }

    // The preview has detached the launch/account/instance commands. Inspect the
    // real hit tree without invoking them; only the local options toggle is used.
    private static void CheckSceneChrome(GlassLauncherView view, FrameworkElement surface, bool home,
        Action<string> log, Action<string>? capture = null)
    {
        var card = Part<GlassSurface>(view, "SecondarySurface");
        Rect Bounds(FrameworkElement item) => item.TransformToAncestor(surface).TransformBounds(new Rect(item.RenderSize));
        foreach (var id in new[] { "NavSelection", "SidebarSelection", "ContextStrip" }) {
            var border = Part<Border>(view, id);
            Native.Check(border.BorderThickness == new Thickness(0), $"Unexpected stroke on {id}.");
        }

        var readingTint = Part<Grid>(view, "WallpaperViewport").Children.OfType<Border>()
            .Single(item => item.Name != "ModalVideoFrost");
        var outsideTint = ((Panel)PCL.NeuroSceneOptions.FloatingContent!).Children.OfType<Border>()
            .Single(item => item.OpacityMask != null);
        Native.Check(Math.Abs(readingTint.Opacity - (home ? 0 : 1)) < .01 &&
            Math.Abs(outsideTint.Opacity - readingTint.Opacity) < .001 && readingTint.Background != null &&
            ReferenceEquals(outsideTint.Background, readingTint.Background), "Different reading tint across the body edge.");
        var body = Bounds(Part<FrameworkElement>(view, "BodyFrame"));
        var panel = Bounds(card);
        var select = Part<Button>(view, "SelectInstanceButton");
        var settings = Part<Button>(view, "InstanceSettingsButton");
        var launch = Part<Button>(view, "LaunchButton");
        if (!home) {
            Native.Check(panel.Right < body.Left + body.Width / 2 && panel.Height >= body.Height - 65 &&
                !select.IsVisible && !settings.IsVisible && !launch.IsVisible,
                $"The settings sidebar did not restore its full height on the left: {panel}, body={body}.");
            log($"PASS full-height settings sidebar, no header divider or selection stroke: {panel}.");
            return;
        }

        Native.Check(double.IsFinite(card.MaxHeight) && card.ActualHeight is > 0 and <= 540 &&
            panel.Left > body.Left + body.Width / 2 && card.IsTransparencyActive,
            $"Expected a compact glass launch card on the right, got {panel}.");
        void CheckAction(Button button)
        {
            var point = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
            var hit = surface.InputHitTest(button.TranslatePoint(point, surface)) as DependencyObject;
            Native.Check(button.IsVisible && button.IsEnabled && button.IsHitTestVisible &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) &&
                (hit == button || hit != null && button.IsAncestorOf(hit)) && SceneHit(button, point) == 1,
                $"Missing or obscured action on the launch card: {button.Name}.");
        }

        foreach (var button in new[] { select, settings }) {
            CheckAction(button);
            Native.Check(Descendants<TextBlock>(button).Any(text => text.IsVisible && text.ActualWidth > 0 &&
                !string.IsNullOrWhiteSpace(text.Text)), $"The footer label on {button.Name} is missing.");
        }
        CheckAction(launch);
        Native.Check(Bounds(select).Right <= Bounds(settings).Left &&
            Bounds(select).Top >= Bounds(launch).Bottom && Bounds(settings).Top >= Bounds(launch).Bottom,
            "The launch card footer overlaps another action.");
        log($"PASS compact launch chrome, footer labels, accessibility names and hit targets: {panel}.");
        if (capture is null) return;

        var toggle = Part<Button>(view, "ExpandButton");
        var options = Part<FrameworkElement>(view, "AuxiliaryCards");
        CheckAction(toggle);
        Native.Check(!options.IsVisible, "Launch options unexpectedly open at rest.");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try {
            VisualAssetChecks.Pump(() => options.IsVisible && options.IsHitTestVisible && options.Opacity > .99,
                "launch options opened");
            VisualAssetChecks.Observe(350);
            surface.UpdateLayout();
            var expanded = Bounds(options);
            Native.Check(expanded.Bottom <= Bounds(launch).Top && !expanded.IsEmpty &&
                expanded.Height > 0 && expanded.Width > 0, $"Options overlap launch: {expanded}, launch={Bounds(launch)}.");
            CheckAction(launch);
            CheckAction(toggle);
            Native.Check(Bounds(select).Top - Bounds(launch).Bottom >= 9, "Launch options crowded the footer.");
            capture("neuro-options");
        } finally {
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        VisualAssetChecks.Pump(() => !options.IsVisible && !options.IsHitTestVisible, "launch options closed");
        VisualAssetChecks.Observe(280);
        CheckAction(launch);
        Native.Check(Math.Abs(Bounds(card).Height - panel.Height) < 1, "Launch options left the panel expanded.");
        log("PASS opening and closing launch options without obscuring the launch action.");
    }
}
