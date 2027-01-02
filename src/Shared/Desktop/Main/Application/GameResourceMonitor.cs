// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// One gauge in the log window: its value as text and a small trend of the last readings. The shells lay it out and
/// colour it; this keeps the numbers and draws the line.
/// </summary>
internal sealed class UsageMeter
{
    private const int HistoryLength = 40;
    private readonly double[] _history = new double[HistoryLength];
    private int _count;

    internal UsageMeter(string label)
    {
        Label = new System.Windows.Controls.TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold };
        Value = new System.Windows.Controls.TextBlock { Text = "—", FontSize = 16, FontWeight = FontWeights.SemiBold };
        Trend = new Path { Width = 64, Height = 26, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = false };
        Area = new Path { Width = 64, Height = 26, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center, Opacity = .18 };
    }

    internal System.Windows.Controls.TextBlock Label { get; }
    internal System.Windows.Controls.TextBlock Value { get; }
    /// <summary>The line of recent readings.</summary>
    internal Path Trend { get; }
    /// <summary>The soft fill under the line; give it the same brush as the line.</summary>
    internal Path Area { get; }

    /// <summary>Adds a reading (<paramref name="percent"/> scales the trend; <paramref name="text"/> is shown).</summary>
    internal void Push(double? percent, string text)
    {
        Value.Text = text;
        if (percent is not { } value) return;
        if (_count == HistoryLength) Array.Copy(_history, 1, _history, 0, HistoryLength - 1);
        else _count++;
        _history[_count - 1] = Math.Clamp(value, 0, 100);
        Redraw();
    }

    /// <summary>Clears the value and the trend (the game is not running).</summary>
    internal void Reset()
    {
        Value.Text = "—";
        _count = 0;
        Trend.Data = Area.Data = null;
    }

    private void Redraw()
    {
        if (_count < 2) return;
        double width = Trend.Width, height = Trend.Height, step = width / (HistoryLength - 1);
        // The trend keeps its own scale (at least 10 %) so a quiet game still shows its rhythm.
        double top = 10;
        for (int index = 0; index < _count; index++) top = Math.Max(top, _history[index]);
        top = Math.Min(100, top * 1.15);
        Point At(int index) => new(width - (_count - 1 - index) * step, height - 1 - (height - 2) * _history[index] / top);
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (StreamGeometryContext context = line.Open()) {
            context.BeginFigure(At(0), false, false);
            for (int index = 1; index < _count; index++) context.LineTo(At(index), true, true);
        }
        using (StreamGeometryContext context = area.Open()) {
            Point first = At(0);
            context.BeginFigure(new Point(first.X, height), true, true);
            for (int index = 0; index < _count; index++) context.LineTo(At(index), false, true);
            context.LineTo(new Point(width, height), false, false);
        }
        line.Freeze();
        area.Freeze();
        Trend.Data = line;
        Area.Data = area;
    }

    internal static string Percent(double? value) => value is { } number ? (number >= 9.95 ? number.ToString("0") : number.ToString("0.0")) + "%" : "—";

    internal static string Bytes(long? value) => value switch {
        null => "—",
        >= 1L << 30 => (value.Value / (double)(1L << 30)).ToString("0.00") + " GB",
        _ => (value.Value / (double)(1L << 20)).ToString("0") + " MB"
    };
}
