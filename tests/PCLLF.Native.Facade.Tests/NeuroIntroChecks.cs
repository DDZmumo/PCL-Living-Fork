// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    // Exercise the real startup gate on an already isolated FormMain, without
    // invoking any startup services, changing user settings or starting a game.
    private static void CheckNeuroIntro(FormMain window, GlassLauncherView view, string? output, Action<string> log)
    {
        if (!MotionPreferences.AllowsAnimation) {
            log("Opening motion is disabled by system preferences.");
            return;
        }

        var surface = (FrameworkElement)window.Content;
        var selection = Native.Property(typeof(FormMain), "GlassInitialSelectionComplete");
        var previousSelection = selection.GetValue(window);
        var background = Part<FrameworkElement>(view, "WorkspaceGrid");
        var rail = Part<FrameworkElement>(view, "NavigationSurface");
        var card = Part<FrameworkElement>(view, "SecondarySurface");
        var workspace = Part<FrameworkElement>(view, "WorkspaceContentLayer");
        var button = Part<Button>(view, "LaunchButton");
        var snapshots = new Dictionary<string, RenderTargetBitmap>();
        var phases = new List<string>();
        int finished = 0;
        bool ready = false, early = false, observing = false;
        bool backgroundFirst = false, railBeforeCard = false, cardFaded = false;
        Rect? portraitBounds = null;
        bool portraitMoved = false;
        int portraitSamples = 0, stillSamples = 0;
        double hairMin = double.PositiveInfinity, hairMax = double.NegativeInfinity;
        bool observingStill = false, stillMoved = false;
        static double Motion(object intro, string property) =>
            (double)Native.Property(intro.GetType(), property).GetValue(intro)!;
        object? Intro() => Native.Get(view, "_neuroIntro");
        string Phase(object intro) => (string)Native.Property(intro.GetType(), "Phase").GetValue(intro)!;
        void Finished(object? sender, EventArgs args) => finished++;

        // Render the real, composited HWND content. Do the PNG encoding after
        // handoff so it cannot consume the short sweep or reveal interval.
        bool NeedFrame(string name) => !snapshots.ContainsKey(name) &&
            (name is "Sweep" or "Loading" or "Launch" || !string.IsNullOrEmpty(output));
        void Snapshot(string name)
        {
            if (!NeedFrame(name)) return;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),
                (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            snapshots.Add(name, bitmap);
        }

        void Frame(object? sender, EventArgs args)
        {
            if ((!observing && !observingStill) || Intro() is not { } intro) return;
            double hair = Motion(intro, "HairSwing");
            if (observingStill) {
                stillSamples++;
                stillMoved |= hair != 0;
                return;
            }
            string phase = Phase(intro);
            if (phases.Count == 0 || phases[^1] != phase) phases.Add(phase);
            if (!ready && phase is not ("Launch" or "Loading")) early = true;
            if (phase is "Launch" or "Loading" && Native.Get(intro, "twins") is Image { ActualWidth: > 0 } portrait) {
                var bounds = portrait.TransformToAncestor(surface).TransformBounds(new Rect(portrait.RenderSize));
                portraitBounds ??= bounds;
                portraitMoved |= bounds != portraitBounds.Value;
                portraitSamples++;
                hairMin = Math.Min(hairMin, hair);
                hairMax = Math.Max(hairMax, hair);
            }
            if (phase == "Reveal") {
                // Observe the relative fades over the entire transition, independent of frame rate.
                backgroundFirst |= background.Opacity > rail.Opacity + .1;
                railBeforeCard |= rail.Opacity > card.Opacity + .1;
                cardFaded |= card.Opacity is > .01 and < .99;
            }
            if (!NeedFrame(phase)) return;
            var progress = (double)Native.Property(intro.GetType(), "PhaseProgress").GetValue(intro)!;
            double target = phase switch { "Launch" => .26, "Sweep" => .38, "Reveal" => .55, _ => 0 };
            if (progress < target) return;
            // Do not re-enter WPF rendering from CompositionTarget.Rendering.
            _ = window.Dispatcher.InvokeAsync(() => {
                if (observing && Intro() == intro && Phase(intro) == phase) Snapshot(phase);
            }, DispatcherPriority.Send);
        }

        void CheckPortrait(Rect portrait)
        {
            log($"Hair angle range: {hairMin:F2} to {hairMax:F2} degrees.");
            Native.Check(hairMax - hairMin > .01 && hairMin > -4 && hairMax < 4, "Unexpected hair motion.");
            // The four irises stay on the original still image as the hair moves.
            foreach (var (x, y) in new[] { (.30, .377), (.404, .377), (.620, .375), (.729, .423) }) {
                var area = new Int32Rect((int)(portrait.X + x * portrait.Width) - 6,
                    (int)(portrait.Y + y * portrait.Height) - 6, 12, 12);
                var first = new byte[12 * 12 * 4];
                var last = new byte[first.Length];
                snapshots["Launch"].CopyPixels(area, first, 48, 0);
                snapshots["Loading"].CopyPixels(area, last, 48, 0);
                int difference = 0;
                for (int i = 0; i < first.Length; i++) difference += Math.Abs(first[i] - last[i]);
                Native.Check(difference < first.Length * 2, $"Unexpected eye change at {x}, {y}.");
            }
        }

        void CheckShadow(RenderTargetBitmap frame)
        {
            // Ignore the clear margins reserved for floating wallpaper. In mid-sweep
            // the shadow has crossed the left side but hasn't reached the right.
            var inset = NeuroSceneOptions.WorkbenchInset;
            int width = frame.PixelWidth - NeuroSceneOptions.ExtraWidth;
            int y = (int)inset.Top + (frame.PixelHeight - NeuroSceneOptions.ExtraHeight) / 2;
            byte[] row = new byte[width * 4];
            frame.CopyPixels(new Int32Rect((int)inset.Left, y, width, 1), row, row.Length, 0);
            bool Dark(int i) => row[i + 3] > 180 && row[i] < 48 && row[i + 1] < 48 && row[i + 2] < 48;
            int left = 0, right = 0;
            for (int i = 1; i <= 12; i++) {
                int x = width * i / 60;
                if (Dark(x * 4)) left++;
                if (Dark((width - 1 - x) * 4)) right++;
            }
            log($"Mid-sweep dark samples: left={left}/12, right={right}/12.");
            Native.Check(left >= 8 && left - right >= 5, "The shadow did not sweep across the launcher from the left.");
        }

        void CheckWorkspace(int expected)
        {
            Native.Check(!view.IsSplashing && Intro() == null && finished == expected &&
                workspace.IsHitTestVisible && button.IsEnabled && button.IsHitTestVisible && button.IsVisible,
                $"Opening did not restore workspace input or finished more than once ({finished}/{expected}).");
        }

        void CheckIntroSizes(FrameworkElement intro)
        {
            var stage = (FrameworkElement)Native.Get(intro, "stage")!;
            var portrait = (FrameworkElement)Native.Get(intro, "twins")!;
            var panel = (FrameworkElement)Native.Get(intro, "loading")!;
            var shadow = (FrameworkElement)Native.Get(intro, "shadow")!;
            Rect Bounds(FrameworkElement item) => item.TransformToAncestor(intro).TransformBounds(new Rect(item.RenderSize));
            var original = new Size(window.Width, window.Height);
            var initial = Bounds(portrait);
            var readout = Bounds(panel);
            void Check(double width, double height)
            {
                window.Width = width + NeuroSceneOptions.ExtraWidth;
                window.Height = height + NeuroSceneOptions.ExtraHeight;
                window.UpdateLayout();
                var art = Bounds(stage);
                var pair = Bounds(portrait);
                var marks = Bounds(panel);
                var wipe = Bounds(shadow);
                static bool Near(double a, double b) => Math.Abs(a - b) < 1.6;
                Native.Check(Near(intro.ActualWidth, width) && Near(intro.ActualHeight, height) &&
                    Near(art.Width, 960) && Near(art.Height, 600) &&
                    Near(art.Left + art.Width / 2, width / 2) && Near(art.Top + art.Height / 2, height / 2) &&
                    Near(pair.Width, initial.Width) && Near(pair.Height, initial.Height) && Near(pair.Height, 540) &&
                    Near(marks.Width, readout.Width) && Near(marks.Height, readout.Height) &&
                    Near(wipe.Width, width) && Near(wipe.Height, height),
                    $"Unexpected intro layout at {width}x{height}: stage={art}, twins={pair}, marks={marks}, shadow={wipe}.");
                log($"Intro {width}x{height}: design={art}, twins={pair.Size}, logos={marks.Size}, shadow={wipe.Size}.");
            }
            // Resize only the isolated offscreen window, between two animation
            // samples. No startup size preference or minimum size is changed.
            observing = false;
            try {
                Check(1152, 720);
                Check(980, 620);
                Check(Math.Min(1600, Math.Floor(SystemParameters.MaximumWindowTrackWidth - NeuroSceneOptions.ExtraWidth - 4)),
                    Math.Min(1000, Math.Floor(SystemParameters.MaximumWindowTrackHeight - NeuroSceneOptions.ExtraHeight - 4)));
                Snapshot("Large");
            } finally {
                window.Width = original.Width;
                window.Height = original.Height;
                window.UpdateLayout();
                observing = true;
            }
        }

        view.SplashFinished += Finished;
        try {
            selection.SetValue(window, false);
            view.BeginSplash();
            Refresh(window);
            Native.Check(view.IsSplashing && Intro() != null && !workspace.IsHitTestVisible && view.SplashProgress < 1,
                "The scene opening did not start or bypassed the selection gate.");
            observing = true;
            CompositionTarget.Rendering += Frame;
            VisualAssetChecks.Pump(() => phases.Contains("Loading") || !view.IsSplashing, "drone liftoff", 6500);
            VisualAssetChecks.Observe(300);
            Native.Check(view.IsSplashLoading && !early && finished == 0 && view.SplashProgress < 1 &&
                phases.SequenceEqual(new[] { "Launch", "Loading" }), "The sweep started before the initial instance was ready.");
            Snapshot("Loading");
            var readout = (FrameworkElement)Native.Get(Intro()!, "loading")!;
            var readoutBounds = readout.TransformToAncestor(surface).TransformBounds(new Rect(readout.RenderSize));
            var art = portraitBounds!.Value;
            var cx = (readoutBounds.Left + readoutBounds.Width / 2 - art.Left) / art.Width;
            var cy = (readoutBounds.Top + readoutBounds.Height / 2 - art.Top) / art.Height;
            log($"Logo placement within portrait: x={cx:F3}, y={cy:F3}, bounds={readoutBounds}.");
            Native.Check(Math.Abs(cx - .5) < .01 && cy is > .73 and < .78,
                "The loading marks were not centered on the twins' cardigans.");
            if (snapshots.TryGetValue("Loading", out var load)) {
                // This point is inside the workbench, well above the left rotor.
                // A desktop-colored brush or wallpaper leaking through is opaque.
                byte[] pixel = new byte[4];
                load.CopyPixels(new Int32Rect((int)NeuroSceneOptions.WorkbenchInset.Left + 5,
                    (int)NeuroSceneOptions.WorkbenchInset.Top + 5, 1, 1), pixel, 4, 0);
                Native.Check(pixel[3] == 0, "Opening obscured the desktop behind the artwork.");
            }

            CheckIntroSizes((FrameworkElement)Intro()!);
            ready = true;
            selection.SetValue(window, true);
            Refresh(window);
            Native.Check(view.SplashProgress == 1, "Ready selection did not advance real loading progress.");
            VisualAssetChecks.Pump(() => !view.IsSplashing, "shadow sweep and layered handoff", 8500);
            observing = false;
            VisualAssetChecks.Observe(250);
            CheckWorkspace(1);
            log($"Portrait: samples={portraitSamples}, bounds={portraitBounds}, moved={portraitMoved}.");
            Native.Check(portraitSamples > 1 && !portraitMoved, "The portrait moved or scaled during the opening.");
            CheckPortrait(portraitBounds!.Value);
            log($"Opening phases: {string.Join(" -> ", phases)}.");
            Native.Check(phases.SequenceEqual(new[] { "Launch", "Loading", "Sweep", "Reveal" }),
                "The startup skipped or reordered an opening phase.");
            Native.Check(snapshots.ContainsKey("Sweep"), "No frame was drawn during the shadow sweep.");
            CheckShadow(snapshots["Sweep"]);
            Native.Check(backgroundFirst && railBeforeCard && cardFaded,
                "The wallpaper, rail and launch card did not fade in separately.");
            Snapshot("Complete");

            selection.SetValue(window, false);
            observingStill = true;
            view.BeginSplash(skipIntro: true);
            Refresh(window);
            VisualAssetChecks.Observe(700);
            observingStill = false;
            Native.Check(stillSamples > 0 && !stillMoved, "Skip intro did not keep the portrait still.");
            Native.Check(view.IsSplashLoading && Intro() is { } still && Phase(still) == "Loading" && finished == 1,
                "Skip intro did not go directly to the static loading view.");
            Snapshot("Skip");
            selection.SetValue(window, true);
            Refresh(window);
            VisualAssetChecks.Pump(() => !view.IsSplashing, "skip intro handoff", 2500);
            VisualAssetChecks.Observe(200);
            CheckWorkspace(2);
            log("PASS opening gate, left-to-right shadow, layered handoff, skip intro and one completion per run.");
        } finally {
            observing = observingStill = false;
            CompositionTarget.Rendering -= Frame;
            view.SplashFinished -= Finished;
            if (view.IsSplashing) Native.Call(typeof(GlassLauncherView), "FinishSplash", view);
            selection.SetValue(window, previousSelection);
            if (!string.IsNullOrEmpty(output))
                foreach (var (name, bitmap) in snapshots)
                    VisualAssetChecks.Save(bitmap, Path.Combine(output, $"neuro-intro-{name.ToLowerInvariant()}.png"));
        }
    }
}
