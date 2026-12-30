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
    private bool Animate => DataContext is Workbench { Data.Motion: true, IsHome: true, Launching: true };

    public LaunchTide()
    {
        IsHitTestVisible = false;
        water = new Motion(this, 0, .9, .98, value => { shown = value; InvalidateVisual(); });
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LevelProperty) water?.To(Motion.Unit(Level), !Animate || Level <= 0);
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
        double baseline = (1 - shown) * height;
        double amplitude = Animate ? Math.Min(5, baseline) : 0;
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
