// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;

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

    public static readonly DirectProperty<LaunchTide, string> FigureProperty =
        AvaloniaProperty.RegisterDirect<LaunchTide, string>(nameof(Figure), control => control.Figure);
    private string figure = "0.00%";
    public string Figure { get => figure; private set => SetAndRaise(FigureProperty, ref figure, value); }

    private readonly Motion water;
    private DispatcherTimer? steps;
    private TimeSpan? lastFrame;
    private double number = -1;
    private double shown;
    private bool pending;
    private double phase;
    internal bool Startup { get; init; }
    private bool Active => Startup || DataContext is Workbench { IsHome: true, Launching: true };
    private bool Stepped => Active && DataContext is Workbench { Data.VisualMode: 2 } && IsEffectivelyVisible;
    private bool Animate => Active && DataContext is Workbench { Data.Motion: true, Data.VisualMode: not 2 } &&
        TopLevel.GetTopLevel(this) is Window { IsVisible: true, WindowState: not WindowState.Minimized };

    static LaunchTide() => AffectsRender<LaunchTide>(FillProperty);

    public LaunchTide()
    {
        IsHitTestVisible = false;
        water = new Motion(this, 0, .9, 1, value => { shown = value; InvalidateVisual(); });
        DetachedFromVisualTree += (_, _) => steps?.Stop();
    }

    internal void Refresh()
    {
        // A shallow waterline is visible before the first real progress report. The
        // numeric label always shows the actual phase, including 0.00%.
        double target = double.IsFinite(Level) ? Motion.Unit(Level) : 0;
        if (Stepped && target > 0 && number >= 0)
        {
            if (steps == null)
            {
                steps = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                steps.Tick += (_, _) => Step();
            }
            steps.Start();
            return;
        }
        steps?.Stop();
        if (!Animate) lastFrame = null;
        number = Active ? target : -1;
        Figure = LaunchProgress.Format(target);
        water?.To(Active ? Math.Max(.04, target) : target, !Animate || Level <= 0);
        InvalidateVisual();
    }

    private void Step()
    {
        if (!Stepped || TopLevel.GetTopLevel(this) is not Window { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            steps?.Stop();
            return;
        }
        double target = double.IsFinite(Level) ? Motion.Unit(Level) : 0;
        static double Approach(double value, double goal)
        {
            var result = value + (goal - value) * .3;
            return Math.Abs(result - goal) < .002 ? goal : result;
        }
        number = Approach(number, target);
        Figure = LaunchProgress.Format(number);
        phase += .45;
        var next = Math.Max(.04, target);
        water.To(Approach(shown, next), true);
        if (number == target && shown == next) steps?.Stop();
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
        if (lastFrame is { } previous) phase += Math.Clamp((time - previous).TotalSeconds, 0, 1 / 30d) * 2.7;
        lastFrame = time;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Fill == null || shown < .001) return;
        double width = Bounds.Width, height = Bounds.Height;
        if (width <= 0 || height <= 0) return;
        double baseline = (height + 10) * (1 - Motion.Unit(shown)) - 10;
        if (shown >= 1 || !Animate && !Stepped)
        {
            baseline = Math.Max(0, baseline);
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
                double y = baseline + 6 * Math.Sin(phase + u * Math.PI * 2) + 3 * Math.Sin(phase * 1.7 + u * Math.PI * 4);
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
