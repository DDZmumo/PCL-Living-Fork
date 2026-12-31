// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PCLLF.Modern;

// Render the launch card's waterline only while the card is visible. The level
// follows completed startup phases, independent of how long a VM takes to load.
public sealed class LaunchTide : Control
{
    public static readonly StyledProperty<double> LevelProperty =
        AvaloniaProperty.Register<LaunchTide, double>(nameof(Level));
    public double Level { get => GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<LaunchTide, IBrush?>(nameof(Fill));
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    private readonly Motion water;
    private double shown;
    private bool pending;
    private double phase;
    private bool Active => DataContext is Workbench { IsHome: true, Launching: true };
    private bool Animate => Active && DataContext is Workbench { Data.Motion: true } &&
        TopLevel.GetTopLevel(this) is Window { IsVisible: true, WindowState: not WindowState.Minimized };

    static LaunchTide() => AffectsRender<LaunchTide>(FillProperty);

    public LaunchTide()
    {
        IsHitTestVisible = false;
        water = new Motion(this, 0, .9, 1, value => { shown = value; InvalidateVisual(); });
    }

    internal void Refresh()
    {
        // A shallow waterline is visible before the first real progress report. The
        // numeric label always shows the actual phase, including 0.00%.
        double target = double.IsFinite(Level) ? Motion.Unit(Level) : 0;
        water?.To(Active ? Math.Max(.04, target) : target, !Animate || Level <= 0);
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LevelProperty) Refresh();
    }

    private void Frame(TimeSpan time)
    {
        pending = false;
        if (!Animate || !IsEffectivelyVisible) return;
        phase = time.TotalSeconds * 2.45;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Fill == null || shown < .001) return;
        double width = Bounds.Width, height = Bounds.Height;
        if (width <= 0 || height <= 0) return;
        double baseline = (1 - shown) * height;
        double amplitude = Animate ? Math.Min(5, baseline) : 0;
        if (amplitude <= .01)
        {
            context.FillRectangle(Fill, new Rect(0, baseline, width, height - baseline));
            return;
        }
        var wave = new StreamGeometry();
        using (var path = wave.Open())
        {
            path.BeginFigure(new Point(0, height), true);
            for (int i = 0; i <= 32; i++)
            {
                double u = i / 32d;
                double y = baseline + amplitude * (Math.Sin(phase + u * 6) + .42 * Math.Sin(u * 10 - phase * .75));
                path.LineTo(new Point(width * u, y));
            }
            path.LineTo(new Point(width, height));
            path.EndFigure(true);
        }
        context.DrawGeometry(Fill, null, wave);
        if (!Animate || pending || TopLevel.GetTopLevel(this) is not { } top) return;
        pending = true;
        top.RequestAnimationFrame(Frame);
    }
}
