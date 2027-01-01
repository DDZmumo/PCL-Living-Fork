// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;

namespace PCLLF.Modern;

// Geometry and timing follow src/WPF/Modern/Main/Glass/GlassStatusGlyph.cs.
internal sealed class ResourceEmptyGlyph : Viewbox
{
    private readonly ScaleTransform zoom = new(), dot = new();
    private readonly RotateTransform turn = new(), tilt = new();
    private readonly Motion outline, question, bounce, lean;
    private CancellationTokenSource? playing;

    internal ResourceEmptyGlyph()
    {
        Width = Height = 52;
        HorizontalAlignment = HorizontalAlignment.Center;
        IsHitTestVisible = false;
        var canvas = new Canvas { Width = 64, Height = 64, RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = new TransformGroup { Children = { zoom, turn, tilt } } };
        Child = canvas;
        Path Line(string data, double length)
        {
            double units = length / 3.2 + 1;
            var line = new Path { Data = Geometry.Parse(data), Width = 64, Height = 64, Stretch = Stretch.None,
                StrokeThickness = 3.2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
                StrokeDashArray = new() { units, units } };
            line.Bind(Shape.StrokeProperty, new DynamicResourceExtension("Ink"));
            canvas.Children.Add(line);
            return line;
        }
        var hex = Line("M32,6 L54.5167,19 54.5167,45 32,58 9.4833,45 9.4833,19 Z", 156);
        var hook = Line("M25,26 C25,17.5 39,17.5 39,25 C39,30.5 32,30 32,36.5", 38);
        var point = new Ellipse { Width = 5, Height = 5, RenderTransformOrigin = RelativePoint.Center, RenderTransform = dot };
        point.Bind(Shape.FillProperty, new DynamicResourceExtension("Ink"));
        Canvas.SetLeft(point, 29.5);
        Canvas.SetTop(point, 41);
        canvas.Children.Add(point);
        outline = new Motion(this, 0, .55, .72, t =>
        {
            Opacity = Motion.Unit(t * 2.5);
            zoom.ScaleX = zoom.ScaleY = .7 + .3 * t;
            turn.Angle = -30 * (1 - t);
            hex.StrokeDashOffset = (156 / 3.2 + 1) * (1 - Motion.Unit(t * 1.15));
        });
        question = new Motion(this, 0, .32, 1, t => hook.StrokeDashOffset = (38 / 3.2 + 1) * (1 - Motion.Unit(t)));
        bounce = new Motion(this, 0, .34, .5, t => dot.ScaleX = dot.ScaleY = Math.Max(0, t));
        lean = new Motion(this, 0, .6, .45, angle => tilt.Angle = angle);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Show(IsEffectivelyVisible);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        playing?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Show(bool visible)
    {
        playing?.Cancel();
        bool animate = visible && TopLevel.GetTopLevel(this)?.DataContext is
            Workbench { Data.Motion: true, Data.VisualMode: not 2 };
        outline.To(animate ? 0 : 1, true);
        question.To(animate ? 0 : 1, true);
        bounce.To(animate ? 0 : 1, true);
        lean.To(0, true);
        if (animate) _ = Play(new CancellationTokenSource());
    }

    private async Task Play(CancellationTokenSource run)
    {
        playing = run;
        try
        {
            outline.To(1);
            await Task.Delay(340, run.Token);
            question.To(1);
            await Task.Delay(320, run.Token);
            bounce.To(1);
            await Task.Delay(240, run.Token);
            lean.To(-10);
            await Task.Delay(600, run.Token);
            lean.To(0);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            if (playing == run) playing = null;
            run.Dispose();
        }
    }
}
