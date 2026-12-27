// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCL;

/// <summary>Two progress-filled marks flank a percentage on a feathered, frameless backdrop.</summary>
internal sealed class NeuroLoadingPanel : Grid
{
    readonly ProgressBar progress = new() {
        Maximum = 1, Height = 2, Width = 344, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 8), Background = new SolidColorBrush(Color.FromArgb(69, 255, 255, 255)),
        Foreground = Brushes.White
    };
    readonly TextBlock number = new() {
        FontSize = 53, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        FontFamily = new FontFamily("Bahnschrift, Segoe UI")
    };
    readonly DrawingGroup marks = new();
    readonly RectangleGeometry leftFill = new(), rightFill = new();
    readonly Rect left, right;
    int lastValue = -1;

    internal NeuroLoadingPanel(ImageSource wordmark, ImageSource launcher)
    {
        progress.SetResourceReference(StyleProperty, "GlassProgress");
        Children.Add(progress);
        System.Windows.Documents.Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
        var readout = new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8)
        };
        readout.Children.Add(number);
        readout.Children.Add(new TextBlock {
            Text = "%", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White,
            FontSize = 19, Margin = new Thickness(4, 9, 0, 0)
        });
        Children.Add(readout);

        left = new Rect(-179.5, -42.5, 73, 73);
        double height = 117 * wordmark.Height / wordmark.Width;
        right = new Rect(61.5, -6 - height / 2, 117, height);
        using var dc = marks.Open();
        // Focus the local contrast on the lettering, keeping the edges transparent.
        Shade(dc, new Point(0, 4), 216, 106, Color.FromArgb(245, 28, 23, 39));
        Shade(dc, new Point(-155, -4), 94, 80, Color.FromArgb(217, 41, 28, 48));
        Shade(dc, new Point(151, -4), 106, 80, Color.FromArgb(217, 41, 28, 48));
        DrawMark(dc, launcher, left, leftFill, Color.FromRgb(200, 195, 208));
        DrawMark(dc, wordmark, right, rightFill, Color.FromRgb(198, 189, 207));
    }

    static void Shade(DrawingContext dc, Point center, double w, double h, Color color)
    {
        var brush = new RadialGradientBrush { GradientStops = new GradientStopCollection {
            new(color, 0), new(color, .47), new(Color.FromArgb(0, color.R, color.G, color.B), 1)
        }};
        brush.Freeze();
        dc.DrawEllipse(brush, null, center, w, h);
    }

    static void DrawMark(DrawingContext dc, ImageSource image, Rect rect, RectangleGeometry fill, Color baseColor)
    {
        var mask = new ImageBrush(image);
        mask.Freeze();
        dc.PushOpacityMask(mask);
        dc.DrawRectangle(new SolidColorBrush(baseColor), null, rect);
        dc.Pop();
        dc.PushClip(fill);
        dc.PushOpacityMask(mask);
        dc.DrawRectangle(Brushes.White, null, rect);
        dc.Pop();
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new TranslateTransform(ActualWidth * .5, ActualHeight * .5));
        dc.DrawDrawing(marks);
        dc.Pop();
    }

    internal void Update(double value, string caption)
    {
        if (AutomationProperties.GetName(progress) != caption) AutomationProperties.SetName(progress, caption);
        int percent = (int)Math.Round(value * 100);
        if (percent != lastValue) {
            number.Text = percent.ToString(CultureInfo.InvariantCulture);
            AutomationProperties.SetItemStatus(progress, number.Text + "%");
            lastValue = percent;
        }
        if (progress.Value == value) return;
        progress.Value = value;
        Rect Filled(Rect rect) => new(rect.Left, rect.Bottom - rect.Height * value, rect.Width, rect.Height * value);
        leftFill.Rect = Filled(left);
        rightFill.Rect = Filled(right);
    }
}
