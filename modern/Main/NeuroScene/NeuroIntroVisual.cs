// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Transparent opening with a sprite flock behind the twins and a left-to-right shadow wipe.</summary>
internal sealed class NeuroIntroVisual : Grid
{
    readonly TwinPortrait twins;
    internal double HairSwing => twins.HairSwing;
    readonly NeuroLoadingPanel loading;
    readonly Border shadow = new();
    readonly IntroStage stage;

    internal static BitmapImage Load(string asset, int decodeWidth = 0)
    {
        using var stream = typeof(NeuroIntroVisual).Assembly.GetManifestResourceStream($"NeuroScene.{asset}.png")
            ?? throw new InvalidOperationException($"Missing startup artwork: {asset}");
        var image = new BitmapImage();
        image.BeginInit();
        image.DecodePixelWidth = decodeWidth;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
    // A single flat illustration is shared across all flights.
    readonly BitmapImage? drone;
    const double Liftoff = 1.45, Wipe = .315, Fade = .80, TrailEnd = .40;
    readonly LinearGradientBrush leading = Shadow(Colors.Black, Color.FromArgb(0, 0, 0, 0));
    readonly LinearGradientBrush trailing = Shadow(Color.FromArgb(0, 0, 0, 0), Colors.Black);
    readonly LinearGradientBrush exposed = Shadow(Colors.White, Color.FromArgb(0, 255, 255, 255));
    static LinearGradientBrush Shadow(Color a, Color b)
    {
        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
        // Feather both edges, including the matching mask over the outside artwork.
        for (int i = 0; i <= 8; i++) {
            double u = i / 8d;
            var color = a;
            color.A = (byte)Math.Round(a.A + (b.A - a.A) * FadeIn(u, 0, 1));
            brush.GradientStops.Add(new GradientStop(color, u));
        }
        return brush;
    }

    internal static double FadeIn(double time, double from, double to)
    {
        double u = Math.Clamp((time - from) / (to - from), 0, 1);
        return u * u * (3 - 2 * u);
    }
    readonly bool still;
    double time, passed, handoff = -1;
    double filledAt = double.PositiveInfinity;
    internal string Phase { get; private set; }
    internal double PhaseProgress { get; private set; }
    internal double Progress { get; private set; }
    internal bool ReadyForSweep => Phase == "Loading" && (still || (time >= Liftoff + .22 && time >= filledAt + .09));
    internal bool Finished => Phase == "Reveal" && PhaseProgress >= 1;

    internal NeuroIntroVisual(bool skip)
    {
        still = skip;
        twins = new TwinPortrait(Load("Twins"), !skip);
        loading = new NeuroLoadingPanel(Load("NeuroLogo", 384), Load("PCLLogo", 288));
        // Only the illustration scales. The outgoing shadow and artwork mask
        // still use the full workbench, including on ultrawide displays.
        stage = new IntroStage(this);
        Children.Add(new Viewbox {
            Child = stage, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Children.Add(shadow);
        if (!skip) drone = Load("Drone", 384);
        Phase = skip ? "Loading" : "Launch";
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    internal void Sweep()
    {
        handoff = time;
        Phase = "Sweep";
        PhaseProgress = 0;
    }

    // The held page frees the continuous intro clock. Move just the feathered
    // shadow through the remaining distance and drop it once the page is clear.
    internal void UncoverGuide()
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) { Visibility = Visibility.Collapsed; return; }
        PositionEdge(trailing, 0, width, height, default);
        var slide = new TranslateTransform();
        trailing.Transform = slide;
        shadow.Background = trailing;
        var wipe = new DoubleAnimation(0, width * 1.28 + height * .14,
            TimeSpan.FromSeconds(Fade * TrailEnd)) { DecelerationRatio = .24 };
        wipe.Completed += (_, _) => {
            Visibility = Visibility.Collapsed;
            shadow.Background = null;
            trailing.Transform = Transform.Identity;
        };
        slide.BeginAnimation(TranslateTransform.XProperty, wipe);
    }

    internal void Advance(double now, double actual, string caption)
    {
        // Allow slow displays to make progress but never skip the shadow transition
        // after a blocking startup task or a stay on the first-run guide.
        double stepLimit = handoff >= 0 && time - handoff < Wipe + Fade * TrailEnd ? .036 : .05;
        double dt = Math.Clamp(now - passed, 0, stepLimit);
        passed = now;
        time += dt;
        double target = Math.Clamp(actual, 0, 1);
        // Ease into each reported value without running ahead of real progress.
        double step = Math.Min(dt * 1.85, (target - Progress) * (1 - Math.Exp(-13 * dt)));
        Progress = still || target - Progress < .005 ? target : Progress + step;
        if (Progress < 1) filledAt = double.PositiveInfinity;
        else if (double.IsPositiveInfinity(filledAt)) filledAt = time;
        bool wasRevealing = Phase == "Reveal";
        if (handoff < 0) {
            Phase = still || time >= Liftoff ? "Loading" : "Launch";
            PhaseProgress = Phase == "Launch" ? time / Liftoff : Progress;
        } else {
            double t = time - handoff;
            Phase = t < Wipe ? "Sweep" : "Reveal";
            PhaseProgress = t < Wipe ? t / Wipe : Math.Min(1, (t - Wipe) / Fade);
        }
        // Fade the cutout in place; the readout follows slightly behind it.
        if (!still && handoff < 0 && (time == 0 || loading.Opacity < 1)) {
            twins.Opacity = FadeIn(time, 0, .21);
            loading.Opacity = FadeIn(time, .08, .34);
        }
        if (!still && Phase != "Reveal") twins.Pose(time);
        loading.Update(Progress, string.IsNullOrWhiteSpace(caption) ? "正在加载" : caption);
        if (handoff >= 0) UpdateShadow();
        if (!still && !wasRevealing) stage.InvalidateVisual();
    }

    // The flock, hair and loading marks share a single design coordinate system.
    sealed class IntroStage : Panel
    {
        static readonly Size Design = new(960, 600), Readout = new(382, 92);
        readonly NeuroIntroVisual owner;
        Rect actors;

        internal IntroStage(NeuroIntroVisual owner)
        {
            this.owner = owner;
            Children.Add(owner.twins);
            Children.Add(owner.loading);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            owner.twins.Measure(new Size(Design.Width * .90, Design.Height * .90));
            owner.loading.Measure(Readout);
            return Design;
        }

        protected override Size ArrangeOverride(Size size)
        {
            var portrait = owner.twins.DesiredSize;
            actors = new Rect((size.Width - portrait.Width) * .5, (size.Height - portrait.Height) * .65,
                portrait.Width, portrait.Height);
            owner.twins.Arrange(actors);
            double centerY = actors.Top + actors.Height * .755;
            owner.loading.Arrange(new Rect((size.Width - Readout.Width) / 2, centerY - Readout.Height / 2,
                Readout.Width, Readout.Height));
            return size;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (owner.drone != null && owner.Phase != "Reveal" && !actors.IsEmpty)
                DrawFlock(dc, owner.drone, actors, ActualWidth, ActualHeight, owner.time);
        }
    }

    void UpdateShadow()
    {
        bool reveal = Phase == "Reveal";
        if (reveal && twins.Visibility == Visibility.Visible)
            twins.Visibility = loading.Visibility = Visibility.Hidden;
        if (reveal && PhaseProgress >= TrailEnd) {
            shadow.Background = null;
            return;
        }
        var brush = reveal ? trailing : leading;
        PositionEdge(brush, reveal ? PhaseProgress / TrailEnd : PhaseProgress, ActualWidth, ActualHeight, default);
        if (shadow.Background != brush) shadow.Background = brush;
    }

    // Continue the same edge over the wallpaper beyond the workbench. Only
    // reveal the artwork here, without painting black onto the desktop.
    internal Brush? ArtworkMask()
    {
        double progress = PhaseProgress / TrailEnd;
        var inset = NeuroSceneOptions.WorkbenchInset;
        if (ActualWidth <= 0 || progress >= 1 + inset.Right / ActualWidth) return null;
        PositionEdge(exposed, progress, ActualWidth, ActualHeight, new Vector(inset.Left, inset.Top));
        return exposed;
    }

    static void PositionEdge(LinearGradientBrush brush, double progress, double w, double h, Vector offset)
    {
        double band = .28 * w;
        // The leading and trailing edges travel at the same pace at the cut.
        double travel = progress - .16 * Math.Sin(Math.Tau * progress) / Math.Tau;
        double x = (w + band + .14 * h) * travel - band - .07 * h;
        brush.StartPoint = new Point(x, h * .5) + offset;
        brush.EndPoint = new Point(x + band, h * .5 + band * .11) + offset;
    }

    // Horizontal offset from centre, height, width and release time.
    // Small silhouettes clear the crown first. The nearer groups fan out
    // around the shoulders, keeping each face and the loading plate clear.
    static readonly (double X, double Y, double Width, double Delay)[] Flights = [
        (-.32, .074, .060, .00), ( .27, .060, .053, .04),
        ( .15, .068, .065, .11), (-.12, .066, .055, .16),
        (-.416, .106, .076, .06), ( .41, .123, .088, .18),
        ( .04, .053, .047, .25), (-.03, .113, .079, .31),
        ( .34, .195, .081, .25), (-.295, .190, .099, .23),
        (-.38, .322, .083, .34), ( .444, .271, .087, .33),
        ( .36, .354, .114, .42), (-.444, .488, .089, .40),
        (-.432, .710, .079, .50), ( .416, .680, .121, .46),
        (-.184, .126, .082, .52), ( .222, .138, .068, .56),
        (-.419, .225, .135, .59), ( .409, .491, .156, .61)
    ];

    static void DrawFlock(DrawingContext dc, BitmapSource sprite, Rect actors, double w, double h, double t)
    {
        double span = Math.Min(w, 1.8 * h);
        for (int i = 0; i < Flights.Length; i++) {
            var (x, y, size, delay) = Flights[i];
            double age = t - delay;
            if (age <= 0) continue;
            double side = Math.Sign(x);
            double u = Math.Min(1, age / (.80 + (i % 4) * .073));
            // Match the hover velocity as each drone levels out: the lift and bank
            // both have zero slope where the approach ends, leaving only drift.
            double lift = u * u * (6 - 8 * u + 3 * u * u);
            double bend = 4 * u * (1 - u);
            double arc = bend * bend;
            double phase = i * 2.39996;
            double sway = Math.Sin((1.85 + .085 * (i % 7)) * t + phase);
            double startX = (.14 + .045 * Math.Cos(phase)) * actors.Width * side;
            double startY = actors.Top + actors.Height * (.58 + .1 * Math.Sin(phase));
            double endX = x * w + span * .009 * sway;
            double endY = y * h + h * .012 * Math.Sin((2.42 + .13 * (i % 5)) * t + phase);
            double cx = w / 2 + startX + (endX - startX) * lift + side * arc * .032 * span;
            double cy = startY + (endY - startY) * lift - arc * Math.Min(.051, y * .32) * h;
            double width = size * span * (.56 + .44 * lift);
            double bank = side * (.23 * arc + .055 * sway) + .09 * Math.Cos(phase);
            var (sn, cs) = Math.SinCos(bank);
            // Mirror each side's heading toward the centre of the shot.
            var pose = new MatrixTransform(side * cs, side * sn, -sn, cs, cx, cy);
            pose.Freeze();
            dc.PushTransform(pose);
            double height = width * sprite.PixelHeight / sprite.PixelWidth;
            dc.DrawImage(sprite, new Rect(-width / 2, -height / 2, width, height));
            dc.Pop();
        }
    }
}
