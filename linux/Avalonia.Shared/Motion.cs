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
    private bool scheduled;
    private readonly double omega = 2 * Math.PI / response;

    public void To(double target, bool immediate = false)
    {
        goal = target;
        if (immediate || TopLevel.GetTopLevel(owner) is not { } root)
        {
            value = target;
            velocity = 0;
            last = 0;
            paint(value);
        }
        else if (!scheduled)
        {
            scheduled = true;
            last = System.Diagnostics.Stopwatch.GetTimestamp();
            root.RequestAnimationFrame(Tick);
        }
    }

    private void Tick(TimeSpan timestamp)
    {
        scheduled = false;
        if (!owner.IsAttachedToVisualTree() || TopLevel.GetTopLevel(owner) is not { IsVisible: true } root)
        {
            last = 0;
            velocity = 0;
            return;
        }
        // On XWayland with a software renderer, frame intervals can exceed 25 ms.
        // Advance by elapsed wall time so reduced frame rate does not slow the whole UI.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = last == 0 ? 1d / 60 : Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(last, now).TotalSeconds, .001, .12);
        last = now;
        double a = omega * damping, w = omega * Math.Sqrt(1 - damping * damping);
        double delta = value - goal, b = velocity + a * delta;
        // The WPF composer slide and halo use a critically damped spring (w == 0).
        double s = w == 0 ? dt : Math.Sin(dt * w) / w, c = Math.Cos(dt * w), decay = Math.Exp(-a * dt);
        value = goal + decay * (delta * c + b * s);
        velocity = decay * (velocity * c - (a * b + w * w * delta) * s);
        if (Math.Abs(value - goal) < .0025 && Math.Abs(velocity) < .035)
        {
            last = 0;
            value = goal;
            velocity = 0;
        }
        else
        {
            scheduled = true;
            root.RequestAnimationFrame(Tick);
        }
        paint(value);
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
