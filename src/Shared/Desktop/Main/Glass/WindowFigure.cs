// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace PCL;

/// <summary>Reuse the digit outlines for the lifetime of the loading poster or rail only.
/// Changing DPI starts a new cache, and arbitrary label text is never retained.</summary>
internal sealed class WindowFigure {
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Display, Bahnschrift, Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.SemiCondensed);
    private static readonly ConditionalWeakTable<Visual, WindowFigure> Owners = new();
    private readonly record struct Glyph(Geometry Ink, Rect Bounds, double Width, double Baseline);
    private readonly Dictionary<(char Digit, int Size), Glyph> _digits = new();
    private double _dpi;

    private Glyph Read(char digit, int size) {
        if (_digits.TryGetValue((digit, size), out var glyph)) return glyph;
        var text = new FormattedText(digit.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face,
            size, Brushes.Black, _dpi);
        var ink = text.BuildGeometry(new Point());
        ink.Freeze();
        glyph = new Glyph(ink, ink.Bounds, text.WidthIncludingTrailingWhitespace, text.Baseline);
        if (digit is >= '0' and <= '9' or '.' or '%' or '/') _digits[(digit, size)] = glyph;
        return glyph;
    }

    internal static Geometry Create(Visual owner, string whole, string fraction, string unit, bool classic = false) {
        var cache = Owners.GetValue(owner, static _ => new WindowFigure());
        double dpi = VisualTreeHelper.GetDpi(owner).PixelsPerDip;
        if (dpi != cache._dpi) {
            cache._dpi = dpi;
            cache._digits.Clear();
        }
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        double x = 0;
        var bounds = Rect.Empty;
        int major = classic ? 150 : 40;
        double baseline = cache.Read('0', major).Baseline;
        void Append(string value, int size, double rise = 0) {
            foreach (char c in value) {
                var glyph = cache.Read(c, size);
                double y = baseline - glyph.Baseline - rise;
                group.Children.Add(new GeometryGroup {
                    Transform = new TranslateTransform(x, y), Children = { glyph.Ink }
                });
                if (!glyph.Bounds.IsEmpty) {
                    var box = glyph.Bounds;
                    box.Offset(x, y);
                    bounds.Union(box);
                }
                x += glyph.Width;
            }
        }
        Append(whole, major);
        x += classic ? 3 : 1;
        Append(fraction, classic ? 96 : 26);
        x += classic ? 6 : 2;
        Append(unit, classic ? 58 : 16, classic ? baseline * .46 : 1);
        if (bounds.IsEmpty) return Geometry.Empty;
        group.Transform = new TranslateTransform(-bounds.X, -bounds.Y);
        group.Freeze();
        return group;
    }
}
