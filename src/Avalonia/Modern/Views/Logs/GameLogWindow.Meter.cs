// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PCLLF.Modern;

public sealed partial class GameLogWindow
{
    private sealed class Meter : Control
    {
        private readonly TextBlock value = new() { Text = "—", FontWeight = FontWeight.SemiBold, FontSize = 15 };
        private readonly double[] history = new double[40];
        private int count;
        internal Control Card { get; }

        internal Meter(string label)
        {
            Width = 64;
            Height = 26;
            VerticalAlignment = VerticalAlignment.Center;
            var details = new StackPanel
            {
                Width = 76, VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = Tr(label), FontSize = 11, Opacity = .82 }, value }
            };
            Card = UI.Shared.ControlParts.Surface(new StackPanel
            {
                Margin = new Thickness(9, 2), Orientation = Orientation.Horizontal, Children = { details, this }
            }, "Field", 9);
        }

        internal void Set(string label, double? percent)
        {
            value.Text = label;
            if (percent.HasValue)
            {
                if (count == history.Length)
                {
                    Array.Copy(history, 1, history, 0, count - 1);
                    count--;
                }
                history[count++] = Math.Clamp(percent.Value / 100, 0, 1);
            }
            else count = 0;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (count < 2) return;
            var pen = new Pen(value.Foreground, 1.5);
            Point At(int i) => new(Bounds.Width * i / (history.Length - 1), 1 + (Bounds.Height - 2) * (1 - history[i]));
            for (int i = 1; i < count; i++) context.DrawLine(pen, At(i - 1), At(i));
        }
    }
}
