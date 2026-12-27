// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroGuide(FormMain window, GlassLauncherView view, Action<double, double> size,
        Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && NeuroSceneOptions.Enabled &&
            Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2", "Expected an isolated scene preview.");
        if (!MotionPreferences.AllowsAnimation || !MotionPreferences.AllowsStartupAnimation) {
            log("Guide animation is disabled by the system.");
            return;
        }

        // Inject only this flow's ports. All progress is kept in memory and no
        // application-wide onboarding, network or sign-in service is started.
        var backend = new OnboardingSearchChecks { Progress = new(OnboardingStep.NotOffered) };
        var initialSelection = Native.Property(typeof(FormMain), "GlassInitialSelectionComplete");
        object? original = initialSelection.GetValue(window);
        var priorHold = view.SplashHold;
        var shell = Native.Get(window, "glassShell")!;
        var priorGuide = Native.Get(shell, "_onboarding");
        using var flow = (GlassOnboardingFlow)Activator.CreateInstance(typeof(GlassOnboardingFlow), Native.Flags,
            null, [window, view, backend, backend.ReadProgress()], null)!;
        var workspace = Part<FrameworkElement>(view, "WorkspaceContentLayer");
        var layers = Part<FrameworkElement>(view, "SplashLayer");
        var phases = new List<string>();
        int completions = 0;
        bool releasing = false, replay = false, early = false;
        FrameworkElement? Page() => Native.Get(view, "_splashPage") as FrameworkElement;
        FrameworkElement? Intro() => Native.Get(view, "_neuroIntro") as FrameworkElement;
        string Phase() => Intro() is { } intro ? (string)Native.Property(intro.GetType(), "Phase").GetValue(intro)! : "";
        void Frame(object? sender, EventArgs args)
        {
            var phase = Phase();
            if (phase.Length > 0 && (phases.Count == 0 || phases[^1] != phase)) phases.Add(phase);
            if (Page() is { IsVisible: true } && !phases.Contains("Sweep")) early = true;
            if (releasing && phase is "Launch" or "Loading" or "Sweep") replay = true;
        }
        void Finish(object? sender, EventArgs args) => completions++;
        Button Action(string title) => Descendants<Button>(Page()!).First(b =>
            AutomationProperties.GetName(b) == title || Equals(b.Content, title));
        void Click(string title, OnboardingStep expected)
        {
            var button = Action(title);
            Native.Check(button.IsVisible && button.IsEnabled && button.IsHitTestVisible, $"Inactive guide command {title}.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(backend.Progress.Step == expected, $"Guide did not reach {expected}.");
        }
        void CheckOffer()
        {
            window.UpdateLayout();
            foreach (string id in new[] { "Welcome", "PCL", "Wordmark", "Neuro", "Evil" }) {
                var item = Descendants<FrameworkElement>(layers).FirstOrDefault(x =>
                    AutomationProperties.GetAutomationId(x) == "Neuro.Guide." + id);
                Native.Check(item is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 },
                    $"Missing Neuro guide artwork or mark: {id}.");
            }
            foreach (string title in new[] { "开始引导", "跳过" }) {
                var button = Action(title);
                Rect rect = button.TransformToAncestor(layers).TransformBounds(new Rect(button.RenderSize));
                Native.Check(new Rect(layers.RenderSize).Contains(rect) && button.IsVisible && button.IsHitTestVisible,
                    $"Guide command outside splash: {title}, bounds={rect}.");
            }
        }
        // Reuse the launcher's actual two-logo view for both GitHub palettes.
        void CaptureMarks()
        {
            if (Environment.GetEnvironmentVariable("PCLLF_NEURO_EVIDENCE") is not { Length: > 0 } output) return;
            var mark = Descendants<Border>(layers).First(item =>
                AutomationProperties.GetAutomationId(item) == "Neuro.Guide.PCL");
            var pair = (FrameworkElement)mark.Parent;
            const int scale = 4;
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
                dc.DrawRectangle(new VisualBrush(pair), null, new Rect(pair.RenderSize));
            var frame = new RenderTargetBitmap((int)Math.Ceiling(pair.ActualWidth * scale),
                (int)Math.Ceiling(pair.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            frame.Render(drawing);
            VisualAssetChecks.Save(frame, Path.Combine(output, ModTheme.IsDarkTheme ? "neuro-brand-dark.png" : "neuro-brand-light.png"));
        }
        view.SplashFinished += Finish;
        CompositionTarget.Rendering += Frame;
        try {
            initialSelection.SetValue(window, false);
            view.BeginSplash();
            Refresh(window);
            VisualAssetChecks.Pump(() => Phase() == "Loading", "guide loading gate", 7000, sampleRendering: true);
            Native.Check(view.IsSplashLoading && !view.IsSplashHeld && Page() is null, "Welcome appeared before loading finished.");
            capture("neuro-guide-loading");
            initialSelection.SetValue(window, true);
            Refresh(window);
            VisualAssetChecks.Pump(() => Phase() == "Sweep" && Intro() is { } intro &&
                (double)Native.Property(intro.GetType(), "PhaseProgress").GetValue(intro)! > .35,
                "guide shadow before reveal", 6000, sampleRendering: true);
            capture("neuro-guide-sweep");
            VisualAssetChecks.Pump(() => view.IsSplashHeld && Page() is { IsVisible: true, Opacity: > .03 and < .97 },
                "welcome page fades in", 4500, sampleRendering: true);
            log($"Welcome mid-fade opacity={Page()!.Opacity:F3}, phases={string.Join(" -> ", phases)}.");
            VisualAssetChecks.Observe(140);
            capture("neuro-guide-reveal");
            VisualAssetChecks.Pump(() => Page() is { Opacity: >= .999 } && Intro() is not { IsVisible: true },
                "welcome page settled", 5000, sampleRendering: true);
            // The command row starts last, after the page's own fade.
            VisualAssetChecks.Observe(420);
            Native.Check(!early && completions == 0 && view.IsSplashHeld && !workspace.IsHitTestVisible &&
                phases.SequenceEqual(new[] { "Launch", "Loading", "Sweep", "Reveal" }),
                "Welcome skipped the startup transition or exposed the workspace too soon.");
            CheckOffer();
            capture("neuro-guide-welcome");
            CaptureMarks();
            var theme = Part<Button>(view, "ThemeToggleButton");
            theme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Observe(850);
            CheckOffer();
            capture("neuro-guide-dark");
            CaptureMarks();
            theme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Observe(700);
            size(980, 620);
            VisualAssetChecks.Observe(400);
            CheckOffer();
            capture("neuro-guide-small");
            size(1152, 720);
            VisualAssetChecks.Observe(350);
            Click("开始引导", OnboardingStep.Introduction);
            VisualAssetChecks.Observe(820);
            capture("neuro-guide-introduction");
            Click("下一步", OnboardingStep.SignIn);
            VisualAssetChecks.Observe(820);
            capture("neuro-guide-account");
            Click("跳过登录", OnboardingStep.Install);
            VisualAssetChecks.Observe(820);
            capture("neuro-guide-install");
            releasing = true;
            Click("跳过引导", OnboardingStep.Skipped);
            VisualAssetChecks.Pump(() => !view.IsSplashing, "single guide exit to home", 6000, sampleRendering: true);
            VisualAssetChecks.Observe(450);
            Native.Check(completions == 1 && !replay && Intro() == null && !layers.IsVisible &&
                workspace.IsHitTestVisible && Part<Button>(view, "LaunchButton").IsVisible,
                "Guide release replayed the opening or failed to restore the workspace.");
            capture("neuro-guide-home");
            log("PASS isolated guide: loading, one sweep, welcome fade, compact layout, introduction, account and one release to home.");
            // The real shell must recognize the guide while navigating. Use its
            // read-only music view, never a live catalogue or a wallpaper command.
            Native.Set(shell, "_onboarding", flow);
            int preset = Settings.Get<int>("UiBackgroundNeuroPreset");
            int scene = NeuroSceneOptions.CurrentPreset;
            Native.Call(flow.GetType(), "StartTour", flow, 9);
            var tour = (Grid)Native.Get(flow, "_tourLayer")!;
            var card = (FrameworkElement)Native.Get(flow, "_card")!;
            Rect Bounds(FrameworkElement element) => element.TransformToVisual(tour).TransformBounds(new Rect(element.RenderSize));
            void Press(string field)
            {
                var button = (Button)Native.Get(flow, field)!;
                Native.Check(button.IsVisible && button.IsEnabled && button.IsHitTestVisible, "Inactive guide button " + field);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void CheckStop(int id, string? shot = null)
            {
                bool music = id == 9;
                string targetId = music ? "Neuro.Music.GuideHeader" : "Neuro.Preset.Choices";
                Refresh(window);
                Native.Check(backend.Progress.Step == OnboardingStep.Tour && backend.Progress.TourIndex == id &&
                    window.PageCurrent.Page == (music ? FormMain.PageType.Music : FormMain.PageType.Setup) &&
                    window.PageCurrentSub == (music ? FormMain.PageSubType.Default : FormMain.PageSubType.SetupUI),
                    $"Guide {id} did not navigate to its actual page.");
                VisualAssetChecks.Pump(() => !view.IsTransitioning && view.PageContentHost.Opacity > .99 &&
                    card.IsVisible && card.Opacity > .99 && view.PageContentHost.Content is FrameworkElement { IsVisible: true },
                    $"guide {id} settled", 6000, sampleRendering: true);
                VisualAssetChecks.Observe(450);
                var page = (FrameworkElement)view.PageContentHost.Content;
                FrameworkElement Find(string key) => Descendants<FrameworkElement>(page)
                    .FirstOrDefault(i => i.IsVisible && i.ActualWidth > 0 && i.ActualHeight > 0 &&
                        AutomationProperties.GetAutomationId(i) == key) ?? throw new InvalidOperationException("Invisible guide target " + key);
                Rect focus = Bounds(Find(targetId));
                var hole = (Rect)Native.Get(flow, "_hole")!;
                var tip = Bounds(card);
                var viewport = new Rect(tour.RenderSize);
                viewport.Inflate(1, 1);
                Native.Check(!hole.IsEmpty && hole.Contains(focus) && viewport.Contains(focus) &&
                    viewport.Contains(tip) && !tip.IntersectsWith(hole),
                    $"Guide {id} misplaced: target={focus}, spotlight={hole}, tip={tip}, viewport={viewport}.");
                var connector = (System.Windows.Shapes.Path)Native.Get(flow, "_connector")!;
                var reach = Rect.Inflate(hole, 16, 16);
                Native.Check(connector.IsVisible && connector.Data is GeometryGroup group &&
                    group.Children.OfType<LineGeometry>().Any(line => reach.Contains(line.EndPoint) &&
                        Rect.Inflate(tip, 4, 4).Contains(line.StartPoint)), $"Guide {id} connector missed its spotlight or card.");
                if (music) {
                    Native.Check(AutomationProperties.GetAutomationId(page) == "Neuro.Music.Page" &&
                        Find("Neuro.Music.Library") is ListBox && Descendants<TextBlock>(tour).Any(t => t.Text == "Neuro Music") &&
                        Descendants<FrameworkElement>(tour).Any(t => t.IsVisible && AutomationProperties.GetAutomationId(t) == "Neuro.Onboarding.TourClips"),
                        "The actual music library and its guide must appear together.");
                } else {
                    foreach (var key in new[] { "Neuro.Preset.Composition", "Neuro.Preset.MachineLove" }) {
                        var tile = Find(key);
                        Native.Check(tile is ButtonBase && hole.Contains(Bounds(tile)), "Missing preset inside spotlight: " + key);
                    }
                    foreach (var field in new[] { "_guideTrail", "_guideTrailBrackets" }) {
                        var path = (System.Windows.Shapes.Path)Native.Get(flow, field)!;
                        Native.Check(path.IsVisible && path.Data != null && !path.Data.Bounds.IsEmpty,
                            "Missing personalization guide trail: " + field);
                    }
                    var mask = (GeometryGroup)Native.Get(flow, "_trailMask")!;
                    var frames = mask.Children.OfType<RectangleGeometry>().ToArray();
                    Native.Check(frames.Length == 3 &&
                        frames[0].Rect.Contains(Bounds(Part<Button>(view, "NavSettings"))) &&
                        frames[1].Rect.Contains(Bounds(Part<Border>(view, "SidebarSelection"))) &&
                        frames[2].Rect == hole, "Expected Settings, Personalization and the paired wallpaper previews in order.");
                }
                Native.Check(Settings.Get<int>("UiBackgroundNeuroPreset") == preset && NeuroSceneOptions.CurrentPreset == scene,
                    "The guide changed the wallpaper.");
                log($"PASS guide stop {id}, target={targetId}, spotlight={hole}, tip={tip}.");
                if (shot != null) capture(shot);
            }
            CheckStop(9, "neuro-guide-music");
            Press("_cardNext");
            CheckStop(6, "neuro-guide-presets");
            Press("_cardBack");
            CheckStop(9);
            size(980, 620);
            CheckStop(9, "neuro-guide-music-small");
            Native.Call(flow.GetType(), "StartTour", flow, 6);
            CheckStop(6, "neuro-guide-presets-small");
            // Exercise positional navigation from the previous stop without
            // starting the network-dependent session on the Link page.
            Native.Call(flow.GetType(), "ShowStop", flow, 7);
            CheckStop(9);
            size(1152, 720);
            VisualAssetChecks.Observe(400);
            var finish = Descendants<Button>(tour).First(b => Equals(b.Content, "结束引导"));
            backend.Account = new OnboardingAccount(true, "Steve", "离线登录", Part<Image>(view, "AccountAvatarImage").Source);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Observe(860);
            Native.Check(backend.Progress.Step == OnboardingStep.Farewell && Descendants<FrameworkElement>(tour)
                .Any(t => t.IsVisible && AutomationProperties.GetAutomationId(t) == "Neuro.Onboarding.FarewellPortraits"),
                "No twin portraits on the farewell page.");
            Native.Check(Descendants<TextBlock>(tour).Any(t => t.IsVisible &&
                t.Text.ReplaceLineEndings("").Contains("一切准备就绪，欢迎加入蜂群计划", StringComparison.Ordinal)),
                "Missing Neuro farewell greeting.");
            capture("neuro-guide-farewell");
            var left = Descendants<Image>(tour).Single(i => AutomationProperties.GetAutomationId(i) == "Neuro.Onboarding.Farewell.Neuro");
            var right = Descendants<Image>(tour).Single(i => AutomationProperties.GetAutomationId(i) == "Neuro.Onboarding.Farewell.Evil");
            var center = Descendants<Button>(tour).First(b => Equals(b.Content, "进入主界面"));
            Native.Check(left.Source != null && right.Source != null && Bounds(left).Right < Bounds(center).Left &&
                Bounds(right).Left > Bounds(center).Right, "Farewell companions are missing or cover the action.");
            Descendants<Button>(tour).First(b => Equals(b.Content, "进入主界面")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Pump(() => !flow.IsRunning && backend.Progress.Step == OnboardingStep.Completed, "finish guide");
            log("PASS theme switch, install preview, Neuro Music tour, twin farewell and completion.");
        } finally {
            Native.Set(shell, "_onboarding", priorGuide);
            CompositionTarget.Rendering -= Frame;
            view.SplashFinished -= Finish;
            view.SplashHold = priorHold;
            if (view.IsSplashing) Native.Call(typeof(GlassLauncherView), "FinishSplash", view);
            initialSelection.SetValue(window, original);
        }
    }
}
