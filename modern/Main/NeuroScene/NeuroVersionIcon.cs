// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace PCL;

/// <summary>Theme artwork for automatic instance and MC release entries only.
/// Keep addresses, custom icons and the underlying instance data intact.</summary>
internal static class NeuroVersionIcon
{
    // One face is an 11 x 11 pixel grid. The emblem is seven pixels square,
    // with room above it for the overhanging cap of the block.
    sealed record Block(string Top, string Front, string Side, string Stripe, string[] Mark);
    static readonly Dictionary<string, Lazy<DrawingImage>> Icons = new(StringComparer.OrdinalIgnoreCase) {
        ["Grass.png"] = Cube(new("#FFA6C0", "#A16AC3", "#724F96", "#86EDDD",
            [".##.##.", "#######", "#######", ".#####.", "..###..", "...#...", "......."])),
        ["CommandBlock.png"] = Cube(new("#B7ABFF", "#6359AA", "#48407F", "#FFABCF",
            ["...#...", "..###..", "#######", ".#####.", "..###..", ".##.##.", ".#...#."])),
        ["Anvil.png"] = Cube(new("#C1D3EA", "#5E6392", "#424362", "#99EAF2",
            ["#######", ".######", "..####.", "...##..", "..####.", ".######", "......."])),
        ["Fabric.png"] = Cube(new("#FFE4AE", "#BF756A", "#8C4D63", "#FFB7AA",
            ["...###.", ".####..", "##..###", "..####.", "###..##", "..####.", ".###..."])),
        ["NeoForge.png"] = Cube(new("#FFB58E", "#C15566", "#943B54", "#FFC876",
            ["#.....#", "##...##", "#######", "#.###.#", ".#####.", "..#.#..", "...#..."])),
        ["CobbleStone.png"] = Cube(new("#C8CEE4", "#797491", "#514D73", "#D8CCF6",
            ["###.###", "###.###", ".......", "#.###.#", "#.###.#", ".......", "###.###"])),
        ["GrassPath.png"] = Cube(new("#8DEAD4", "#368797", "#31627E", "#FFE5A6",
            ["..###..", ".##.##.", "##...##", "##...##", "##...##", ".##.##.", "..###.."])),
        ["Egg.png"] = Cube(new("#F4BCF5", "#9963A6", "#5B416F", "#D8C4FF",
            ["..###..", ".#####.", ".##.##.", "#######", "##.####", ".#####.", "..###.."])),
        ["GoldBlock.png"] = Cube(new("#FFE681", "#BE724A", "#98525C", "#FFFAB9",
            ["...#...", "..#.#..", ".#...#.", "#..#..#", ".#...#.", "..#.#..", "...#..."]))
    };

    // Channels keep their letter as well as colour, including at 32 DIP.
    static readonly Lazy<DrawingImage> Release = Cube(new("#9BE8F6", "#327697", "#294969", "#89F5DF",
        ["######.", "##...##", "##...##", "######.", "##.##..", "##..##.", "##...##"]));
    static readonly Lazy<DrawingImage> Beta = Cube(new("#C6F090", "#457541", "#315960", "#FFE189",
        ["######.", "##...##", "##...##", "######.", "##...##", "##...##", "######."]));
    static readonly Lazy<DrawingImage> Alpha = Cube(new("#FFAAC4", "#AC466B", "#703970", "#F3C2FA",
        ["..###..", ".##.##.", "##...##", "##...##", "#######", "##...##", "##...##"]));

    internal static DrawingImage? GetForReleaseType(int code) => (PCLCS.ResourceReleaseTypes)code switch {
        PCLCS.ResourceReleaseTypes.Release => Release.Value,
        PCLCS.ResourceReleaseTypes.Beta => Beta.Value,
        PCLCS.ResourceReleaseTypes.Alpha => Alpha.Value,
        _ => null
    };

    internal static ImageSource? GetForAddress(string? address)
    {
        if (string.IsNullOrEmpty(address)) return null;
        string prefix = ModBase.PathImage + "Blocks/";
        const string relative = "/LivingPCL;component/Images/Blocks/";
        int start = address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix.Length
            : address.StartsWith(relative, StringComparison.OrdinalIgnoreCase) ? relative.Length : -1;
        return start >= 0 && Icons.TryGetValue(address[start..], out var image) ? image.Value : null;
    }

    static Lazy<DrawingImage> Cube(Block scheme) => new(() => Draw(scheme));

    static DrawingImage Draw(Block scheme)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) {
            static Brush ColorOf(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            Brush ink = ColorOf("#563954"), white = ColorOf("#FFF9F4"), stripe = ColorOf(scheme.Stripe);
            Brush gleam = ColorOf("#70FFFFFF"), shade = ColorOf("#400F1339");
            var rim = Geometry.Parse("M32,2 L60,16 60,48 32,62 4,48 4,16 Z");
            void Pixel(Brush paint, double x, double y, double w = 1, double h = 1) =>
                dc.DrawRectangle(paint, null, new Rect(x, y, w, h));
            void Face(Matrix matrix, Brush paint)
            {
                dc.PushTransform(new MatrixTransform(matrix));
                Pixel(paint, 0, 0, 11, 11);
            }
            // A light outer keyline keeps the silhouette legible over dark wallpaper.
            dc.DrawGeometry(ink, new Pen(white, 4) { LineJoin = PenLineJoin.Round }, rim);
            const double w = 28d / 11, h = 14d / 11, side = 32d / 11;
            Face(new Matrix(w, -h, w, h, 4, 16), ColorOf(scheme.Top));
            Pixel(gleam, 0, 0, 11, 1);
            Pixel(gleam, 0, 1, 1, 9);
            Pixel(white, 4, 2, 3);
            Pixel(white, 5, 1, 1, 3);
            Pixel(gleam, 2, 6, 2, 2);
            Pixel(gleam, 8, 4, 2, 2);
            Pixel(shade, 6, 8, 2);
            Pixel(shade, 9, 2);
            dc.Pop();
            Face(new Matrix(w, h, 0, side, 4, 16), ColorOf(scheme.Front));
            Pixel(stripe, 0, 0, 11, 2);
            Pixel(stripe, 0, 2, 2);
            Pixel(stripe, 7, 2, 2);
            Pixel(gleam, 0, 0, 1, 10);
            Pixel(shade, 0, 10, 11);
            for (int y = 0; y < scheme.Mark.Length; y++) {
                var row = scheme.Mark[y];
                for (int x = 0; x < row.Length; x++) {
                    if (row[x] != '#') continue;
                    int end = x + 1;
                    while (end < row.Length && row[end] == '#') end++;
                    Pixel(white, 2 + x, 3 + y, end - x, 1.04);
                    x = end - 1;
                }
            }
            dc.Pop();
            Face(new Matrix(w, -h, 0, side, 32, 30), ColorOf(scheme.Side));
            Pixel(stripe, 0, 0, 11, 2);
            Pixel(stripe, 2, 2, 2, 2);
            Pixel(stripe, 7, 2, 3);
            Pixel(shade, 0, 0, 11, 2);
            Pixel(shade, 0, 10, 11);
            Pixel(stripe, 5, 4, 1, 5);
            Pixel(stripe, 3, 6, 5);
            Pixel(white, 5, 6);
            Pixel(gleam, 8, 4);
            Pixel(gleam, 2, 8);
            dc.Pop();
            dc.DrawGeometry(null, new Pen(ink, 1.25), Geometry.Parse("M4,16 L32,30 60,16 M32,30 V62"));
            dc.DrawGeometry(null, new Pen(ink, 1.85) { LineJoin = PenLineJoin.Round }, rim);
        }
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return icon;
    }
}
