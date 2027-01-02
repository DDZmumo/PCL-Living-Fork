// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace PCLLF.Modern;

// Mirrors the 24-unit three-peer mark and 136 DIP halo in GlassTerracottaPage.
internal sealed class LobbyHalo : Control
{
    private static readonly Point[] Peers = [new(12, 5.5), new(5, 17.5), new(19, 17.5)];
    private static readonly Geometry Orbit = Geometry.Parse("M68,12 A56,56 0 0 1 123.89,71.52");
    private static readonly Point Centre = new(68, 68);
    private readonly RadialGradientBrush glow = new()
    {
        GradientStops = { new GradientStop(Color.Parse("#78FFFFFF"), 0),
            new GradientStop(Color.Parse("#2CFFFFFF"), .55), new GradientStop(Colors.Transparent, 1) }
    };
    private readonly bool animate;
    private readonly Motion markMotion, badgeMotion, arcMotion;
    private Window? window;
    private int frameGeneration;
    private bool CanTick => animate && IsEffectivelyVisible && window is { IsVisible: true, WindowState: not WindowState.Minimized };
    private bool busy, ticking, alert;
    private bool? result;
    private double speed, rotation, breath, arc, badge, mark = 1, elapsed, arrival = 1;
    private TimeSpan last;

    public LobbyHalo(bool animate)
    {
        this.animate = animate;
        Width = Height = 136;
        IsHitTestVisible = false;
        markMotion = new(this, 1, .6, .62, t => { mark = t; InvalidateVisual(); });
        badgeMotion = new(this, 0, .46, .52, t => { badge = Math.Max(0, t); InvalidateVisual(); });
        arcMotion = new(this, 0, .4, 1, t => { arc = Motion.Unit(t); InvalidateVisual(); });
        AttachedToVisualTree += (_, _) =>
        {
            window = TopLevel.GetTopLevel(this) as Window;
            if (window != null) window.PropertyChanged += WindowChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (window != null) window.PropertyChanged -= WindowChanged;
            window = null;
            Suspend();
        };
        Loaded += (_, _) =>
        {
            if (!animate) return;
            arrival = 0;
            markMotion.To(.6, true);
            markMotion.To(1);
            RequestTick();
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty && e.Property != Window.WindowStateProperty) return;
        if (!CanTick) Suspend();
        else if (busy) RequestTick();
    }

    private void Suspend()
    {
        frameGeneration++;
        ticking = false;
        last = default;
        arrival = 1;
        speed = breath = 0;
    }

    public void SetState(bool working, bool? success = null)
    {
        if (busy != working)
        {
            busy = working;
            arcMotion.To(busy ? 1 : 0, !animate);
            if (busy && animate) RequestTick();
        }
        if (success == result) return;
        result = success;
        if (success.HasValue)
        {
            alert = !success.Value;
            badgeMotion.To(0, true);
            markMotion.To(.9, true);
            markMotion.To(1, !animate);
        }
        badgeMotion.To(success.HasValue ? 1 : 0, !animate);
    }

    private void RequestTick()
    {
        if (ticking || !CanTick || window == null) return;
        last = default;
        ticking = true;
        int generation = frameGeneration;
        void Frame(TimeSpan timestamp)
        {
            if (generation != frameGeneration) return;
            ticking = false;
            if (!CanTick || window == null) return;
            Tick(timestamp);
            if (ticking) window.RequestAnimationFrame(Frame);
        }
        window.RequestAnimationFrame(Frame);
    }

    private void Tick(TimeSpan frame)
    {
        double dt = last == default ? 1d / 60 : Math.Clamp((frame - last).TotalSeconds, .001, .08);
        last = frame;
        elapsed += dt;
        // A single sweep makes entry visible even before the optional service is installed.
        // Only real work keeps the frame loop alive once the sweep settles.
        arrival = Math.Min(1, arrival + dt / 1.15);
        speed += ((busy ? 300 : 0) - speed) * (1 - Math.Exp(-dt / (busy ? .35 : .5)));
        rotation = (rotation + speed * dt) % 360;
        breath += ((busy ? 1 : 0) - breath) * (1 - Math.Exp(-dt / .4));
        if (arrival < 1 || busy || speed > 1 || breath > .002)
        {
            ticking = true;
        }
        else speed = breath = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var ink = dark ? Brushes.WhiteSmoke : Brushes.Black;
        double entry = Math.Sin(Math.PI * arrival);
        double pulse = Math.Sin(elapsed * Math.PI / 1.3) * breath + entry;
        double radius = 68 * (1 + .07 * pulse);
        using (context.PushOpacity(.55 + .125 * (breath + pulse)))
            context.DrawEllipse(glow, null, Centre, radius, radius);
        using (context.PushOpacity(.13))
            context.DrawEllipse(null, new Pen(ink, 3.5), Centre, 54.25, 54.25);
        if (arc > .001 || entry > .001)
        {
            using var opacity = context.PushOpacity(Math.Max(arc, entry * .88));
            double angle = rotation + 360 * Motion.Smooth(arrival);
            using var transform = context.PushTransform(Matrix.CreateRotation(angle * Math.PI / 180, Centre));
            context.DrawGeometry(null, new Pen(ink, 3.5, lineCap: PenLineCap.Round), Orbit);
        }
        if (badge > .001)
        {
            var pivot = new Point(101, 101);
            using var transform = context.PushTransform(ScaleAt(badge, pivot));
            var contrast = dark ? Brushes.Black : Brushes.White;
            context.DrawEllipse(alert ? Brushes.IndianRed : ink, new Pen(contrast, 2), pivot, 15.5, 15.5);
            var indicator = new Pen(alert ? Brushes.White : contrast, 2.6, lineCap: PenLineCap.Round);
            if (alert)
            {
                context.DrawLine(indicator, new(101, 94), new(101, 102));
                context.DrawEllipse(Brushes.White, null, new(101, 108), 1.5, 1.5);
            }
            else
            {
                context.DrawLine(indicator, new(94, 101), new(99, 106));
                context.DrawLine(indicator, new(99, 106), new(108, 96));
            }
        }
        using var scale = context.PushTransform(ScaleAt(mark, Centre));
        var pen = new Pen(ink, 2.2, lineCap: PenLineCap.Round);
        // WPF leaves one stroke width inside the 54 DIP box. Its two zero-length
        // lines have round caps at the corners of the square.
        Point Position(Point p) => new(68 + (p.X - 12) * (51.8 / 24), 68 + (p.Y - 12) * (51.8 / 24));
        context.DrawEllipse(ink, null, Position(default), 1.1, 1.1);
        context.DrawEllipse(ink, null, Position(new(24, 24)), 1.1, 1.1);
        for (int i = 0; i < Peers.Length; i++)
        {
            var start = Position(Peers[i]);
            var end = Position(Peers[(i + 1) % Peers.Length]);
            var d = end - start;
            var gap = d * (4.5 * 51.8 / 24 / Math.Sqrt(d.X * d.X + d.Y * d.Y));
            context.DrawEllipse(null, pen, start, 2.9 * 51.8 / 24, 2.9 * 51.8 / 24);
            context.DrawLine(pen, start + gap, end - gap);
        }
    }

    private static Matrix ScaleAt(double value, Point centre) =>
        new(value, 0, 0, value, (1 - value) * centre.X, (1 - value) * centre.Y);
}
