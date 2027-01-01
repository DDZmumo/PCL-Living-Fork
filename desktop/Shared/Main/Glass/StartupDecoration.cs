// SPDX-License-Identifier: MPL-2.0
using System;

namespace PCL;

// Geometry in logical pixels. No renderer handles or framework animation clocks.
internal static class StartupDecoration
{
    internal const int Count = 16;
    internal const double RingRadius = 66;
    internal const double HaloRadius = 150;

    internal readonly record struct Mote(double Diameter, double X, double Speed, double Sway, double Phase, double Peak);
    internal static Mote Create(Random random) => new(1.6 + 2.4 * random.NextDouble(), random.NextDouble(),
        7 + 16 * random.NextDouble(), 6 + 14 * random.NextDouble(), random.NextDouble() * Math.PI * 2,
        .18 + .32 * random.NextDouble());

    internal static double Scale(double time, double logo, double wave) =>
        (.85 + .15 * logo) * (1 + .05 * Math.Sin(time * 1.7)) * (1 + .9 * wave);

    internal static (double Left, double Top, double Opacity) Position(
        Mote mote, double width, double height, double time, double wave)
    {
        var travel = height + 40;
        var rise = (time * mote.Speed * (1 + 3 * wave) + mote.Phase / (Math.PI * 2) * travel) % travel;
        var fade = Math.Clamp(rise / 60, 0, 1) * Math.Clamp((travel - rise) / 80, 0, 1);
        return (mote.X * width + mote.Sway * Math.Sin(mote.Phase + time * .9), height + 20 - rise,
            mote.Peak * fade * Math.Clamp((time - .3) / 1.1, 0, 1) * (1 - wave));
    }
}
