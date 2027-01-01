// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace PCLLF.Modern;

// Avalonia rendering of the keybinding page's src/WPF/Shared/ModernCore/Glass/BlockCurveLoader.
internal sealed class KeybindingLoader : Control
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private readonly Point[] corners = new Point[6];

    internal KeybindingLoader()
    {
        Width = Height = 36;
        HorizontalAlignment = HorizontalAlignment.Center;
        IsHitTestVisible = false;
        clock.Tick += (_, _) => InvalidateVisual();
        DetachedFromVisualTree += (_, _) => Stop();
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    internal void Start(bool animate)
    {
        if (!animate) return;
        elapsed.Restart();
        clock.Start();
    }

    internal void Stop()
    {
        clock.Stop();
        elapsed.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var ink = this.FindResource("Action") as IBrush ??
            (ActualThemeVariant == ThemeVariant.Dark ? Brushes.White : Brushes.Black);
        double time = elapsed.Elapsed.TotalSeconds;
        double head = clock.IsEnabled ? time / 2.6 % 1 : .1;
        double radius = (18 - 1.26) * (.98 + .02 * Math.Sin(time / 3.2 * Math.Tau));
        var center = new Point(18, 18);
        for (int i = 0; i < corners.Length; i++)
        {
            double angle = (i * 60 - 90) * Math.PI / 180;
            corners[i] = new(18 + radius * Math.Cos(angle), 18 + radius * Math.Sin(angle));
        }
        using (context.PushOpacity(.22))
        {
            var pen = new Pen(ink, 1.2, lineCap: PenLineCap.Round);
            for (int i = 0; i < corners.Length; i++)
            {
                context.DrawLine(pen, corners[i], corners[(i + 1) % 6]);
                if (i % 2 == 1) context.DrawLine(pen, center, corners[i]);
            }
        }
        for (int i = 43; i >= 0; i--)
        {
            double offset = i / 43d, fade = Math.Pow(1 - offset, .56);
            double position = ((head - offset * .32 + 1) % 1) * 6;
            int side = (int)position;
            var a = corners[side];
            var b = corners[(side + 1) % 6];
            double t = position - side;
            double dot = 1.26 * (.25 + .75 * fade);
            using var opacity = context.PushOpacity(.04 + .96 * fade);
            context.DrawEllipse(ink, null, new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), dot, dot);
        }
    }
}
