// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PCLLF.UI.Shared;

// The Glass shell expresses springs as response time and damping ratio. Integrate the
// damped oscillator analytically, retaining velocity when a gesture reverses in flight.
internal sealed class Motion(Control owner, double initial, double response, double damping, Action<double> paint)
{
    private double value = initial;
    private double velocity;
    private double goal = initial;
    private long last;
    private TopLevel? root;
    private Frame? frame;
    private readonly double omega = 2 * Math.PI / response;

    // A hidden compositor may defer its queued frame until the next Show(). Break
    // the callback's reference to the animation (and its outgoing page) on cancel.
    private sealed class Frame(Motion motion)
    {
        public Motion? Pending = motion;
        public void Invoke(TimeSpan _) => Pending?.Tick();
    }

    public void To(double target, bool immediate = false)
    {
        // A press and its release may both arrive before the first frame.
        // Integrate the old target through the instant of reversal. Only Tick
        // publishes intermediate values so retargeting from paint is safe.
        if (!immediate && frame != null && target != goal) Advance();
        goal = target;
        if (immediate || TopLevel.GetTopLevel(owner) is not { IsVisible: true } top)
        {
            Finish(true);
        }
        else if (frame == null)
        {
            root = top;
            frame = new Frame(this);
            top.PropertyChanged += RootChanged;
            owner.DetachedFromVisualTree += Detached;
            last = System.Diagnostics.Stopwatch.GetTimestamp();
            top.RequestAnimationFrame(frame.Invoke);
        }
    }

    private void Detached(object? sender, VisualTreeAttachmentEventArgs e) => Finish(false);

    private void RootChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && root is { IsVisible: false })
            Finish(owner.IsAttachedToVisualTree() && TopLevel.GetTopLevel(owner) == root);
    }

    private void Finish(bool apply)
    {
        if (root != null)
        {
            root.PropertyChanged -= RootChanged;
            owner.DetachedFromVisualTree -= Detached;
            root = null;
            frame!.Pending = null;
            frame = null;
        }
        last = 0;
        velocity = 0;
        if (!apply) return;
        value = goal;
        paint(value);
    }

    private void Tick()
    {
        if (root == null || frame == null) return;
        if (!owner.IsAttachedToVisualTree() || TopLevel.GetTopLevel(owner) != root) { Finish(false); return; }
        if (!root.IsVisible) { Finish(true); return; }
        Advance();
        if (Math.Abs(value - goal) < .0025 && Math.Abs(velocity) < .035)
        {
            Finish(true);
            return;
        }
        root.RequestAnimationFrame(frame.Invoke);
        paint(value);
    }

    private void Advance()
    {
        // On XWayland with a software renderer, frame intervals can exceed 25 ms.
        // Advance by elapsed wall time so reduced frame rate does not slow the whole UI.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(last, now).TotalSeconds, .12);
        last = now;
        double a = omega * damping, w = omega * Math.Sqrt(1 - damping * damping);
        double delta = value - goal, b = velocity + a * delta;
        // The WPF composer slide and halo use a critically damped spring (w == 0).
        double s = w == 0 ? dt : Math.Sin(dt * w) / w, c = Math.Cos(dt * w), decay = Math.Exp(-a * dt);
        value = goal + decay * (delta * c + b * s);
        velocity = decay * (velocity * c - (a * b + w * w * delta) * s);
    }

    public static double Unit(double t) => Math.Clamp(t, 0, 1);
    public static double Smooth(double t) => Unit(t) * Unit(t) * (3 - 2 * Unit(t));
}

internal sealed class Pose
{
    public Control Element { get; }
    public TranslateTransform Offset { get; } = new();
    public ScaleTransform Scale { get; } = new();

    public Pose(Control element)
    {
        Element = element;
        element.RenderTransform = new TransformGroup { Children = { Scale, Offset } };
    }

    public void Apply(double opacity, double y, double scale = 1)
    {
        Element.Opacity = Motion.Unit(opacity);
        Offset.Y = y;
        Scale.ScaleX = Scale.ScaleY = scale;
    }
}
