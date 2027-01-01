// SPDX-License-Identifier: MPL-2.0
// GlassAccountWorkspace.LayoutDeck in logical pixels. Renderers own the visuals and pointer capture.
using System;

namespace PCLLF;

internal readonly record struct AccountCarousel(double Width, double Height, double First, double Spread)
{
    internal const int Depth = 4;
    internal const int AvatarSize = 84, UuidInset = 16, MaxHeight = 540, Inset = 12;
    private const double StripRatio = .4;
    internal static AccountCarousel Fit(double available, double height, double uuidWidth = 0)
    {
        available = Math.Max(0, available);
        double width = Math.Min(available, Math.Clamp((available - Inset) / 2.5, 192, 380));
        double spread = Math.Clamp((available - width) * .5 - 6, 0, width * 1.2);
        double portrait = Scale(1) * (width + AvatarSize) / 2 + 8;
        double footer = Scale(1) * (UuidInset + uuidWidth) + 4;
        double first = Math.Min(spread, Math.Max(spread * (1 - StripRatio) / (1 - Math.Pow(StripRatio, Depth)),
            Math.Max(portrait, footer)));
        return new(width, Math.Min(Math.Max(0, height), Math.Clamp(width * 1.45, 388, MaxHeight)), first, spread);
    }

    internal static double Scale(double depth) => .6 + .4 * Math.Pow(.65, depth);

    internal double Shift(double depth)
    {
        double edge = depth <= 1 ? First * (1 - Math.Pow(StripRatio, depth)) / (1 - StripRatio)
            : First + (Spread - First) * (1 - Math.Pow(StripRatio, depth - 1)) / (1 - Math.Pow(StripRatio, Depth - 1));
        return Width * (1 - Scale(depth)) / 2 + edge;
    }

    internal double DragStep => Math.Clamp(Shift(1), 92, 266);
    internal static int Front(double position, int last) =>
        Math.Clamp((int)Math.Round(position, MidpointRounding.AwayFromZero), 0, last);

    // Reveal the foreground card first, then alternate left and right. Count
    // only neighbours that actually exist on each side of the current card.
    internal static int EnterOrder(int index, int current, int last)
    {
        var distance = Math.Abs(index - current);
        if (distance == 0) return 0;
        return 1 + Math.Min(current, distance - (index > current ? 0 : 1)) + Math.Min(last - current, distance - 1);
    }
    internal double Preview(double distance) => Math.Clamp(3 - 2 * distance, 0, 1) *
        (1 - Math.Min(1, distance) * (1 - Math.Clamp((Shift(1) - Width / 2) / (AvatarSize / 2d), 0, 1)));
}
