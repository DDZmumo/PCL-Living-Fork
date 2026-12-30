// SPDX-License-Identifier: MPL-2.0
// Projection used by GlassAccountWorkspace.LayoutDeck. Dimensions are logical pixels.
namespace PCLLF.Modern;

internal readonly record struct AccountCarousel(double Width, double Height, double First, double Spread)
{
    internal const int Depth = 4;
    private const double StripRatio = .4;
    internal static AccountCarousel Fit(double available, double height)
    {
        available = Math.Max(0, available);
        double width = Math.Min(available, Math.Clamp((available - 12) / 2.5, 192, 380));
        double spread = Math.Clamp((available - width) * .5 - 6, 0, width * 1.2);
        double first = Math.Min(spread, Math.Max(spread * (1 - StripRatio) / (1 - Math.Pow(StripRatio, Depth)),
            Scale(1) * (width + 84) / 2 + 8));
        return new(width, Math.Min(Math.Max(0, height), Math.Clamp(width * 1.45, 388, 540)), first, spread);
    }

    internal static double Scale(double depth) => .6 + .4 * Math.Pow(.65, depth);

    internal double Shift(double depth)
    {
        double edge = depth <= 1 ? First * (1 - Math.Pow(StripRatio, depth)) / (1 - StripRatio)
            : First + (Spread - First) * (1 - Math.Pow(StripRatio, depth - 1)) / (1 - Math.Pow(StripRatio, Depth - 1));
        return Width * (1 - Scale(depth)) / 2 + edge;
    }

    internal double DragStep => Math.Clamp(Shift(1), 92, 266);
    internal double Preview(double distance) => Math.Clamp(3 - 2 * distance, 0, 1) *
        (1 - Math.Min(1, distance) * (1 - Math.Clamp((Shift(1) - Width / 2) / 42, 0, 1)));
}
