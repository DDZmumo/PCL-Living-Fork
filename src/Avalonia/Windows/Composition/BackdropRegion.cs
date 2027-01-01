// SPDX-License-Identifier: MPL-2.0
using Avalonia;

namespace PCLLF.Wpf.Glass;

// Value types at the native compositor boundary. Bounds are DIPs in the
// client area, while the Windows 10 companion uses whole physical pixels.
internal readonly record struct GlassWindowRegion(Rect Bounds, double CornerRadius, double Opacity = 1)
{
    internal static double FloorPixel(double value) => Math.Floor(value + 1e-6);
    internal static double CeilingPixel(double value) => Math.Ceiling(value - 1e-6);
}

internal readonly record struct Int32Rect(int X, int Y, int Width, int Height)
{
    internal static Int32Rect Empty => default;
    internal bool IsEmpty => Width <= 0 || Height <= 0;
}
