// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>The About page's small, single-ink technical illustration.</summary>
internal static class NeuroAboutDiagram
{
    internal static FrameworkElement Build()
    {
        var canvas = new Canvas { Width = 216, Height = 128, IsHitTestVisible = false };
        void Layer(Geometry geometry, double opacity, double width = 0)
        {
            geometry.Freeze();
            var shape = new Path {
                Data = geometry, Opacity = opacity, StrokeThickness = width,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            shape.SetResourceReference(width > 0 ? Path.StrokeProperty : Path.FillProperty, "GlassPresentationText");
            canvas.Children.Add(shape);
        }
        void Draw(string data, double opacity, double width = 0) => Layer(Geometry.Parse(data), opacity, width);

        // The circuit traces share the chip's two-to-one projection.
        Draw("M9,83 L84,120 M16,94 L83,60 M132,120 L207,83 M133,60 L200,94", .10, .9);
        Draw("M15,66 L36,76 L51,69 M26,59 L44,68 M61,99 L40,109 L29,104 " +
             "M201,66 L180,76 L165,69 M190,59 L172,68 M155,99 L176,109 L187,104", .39, 1);
        var pads = new GeometryGroup();
        foreach (var point in new[] { new Point(13, 65), new Point(24, 58), new Point(27, 103) }) {
            pads.Children.Add(new EllipseGeometry(point, 2.1, 1.6));
            pads.Children.Add(new EllipseGeometry(new Point(216 - point.X, point.Y), 2.1, 1.6));
        }
        Layer(pads, .56, 1);

        // Chamfered package, stacked edge and contact fingers.
        const string top = "M42,79 L104,48 H112 L174,79 V83 L112,114 H104 L42,83 Z";
        Draw(top, .11);
        Draw("M42,83 L104,114 H112 V123 H104 L42,92 Z", .26);
        Draw("M112,114 L174,83 V92 L112,123 Z", .15);
        Draw(top + " M42,83 V92 L104,123 H112 L174,92 V83 M104,114 V123 M112,114 V123", .57, 1.15);
        Draw("M42,86 L104,117 H112 L174,86 M55,80 L104,55 H112 L161,80 V82 L112,107 H104 L55,82 Z", .34, .95);
        var pins = new GeometryGroup();
        for (int i = 0; i < 7; i++) {
            double x = 51 + i * 7.5, y = 91 + i * 3.75;
            pins.Children.Add(new LineGeometry(new Point(x, y), new Point(x, y + 3)));
            pins.Children.Add(new LineGeometry(new Point(216 - x, y), new Point(216 - x, y + 3)));
        }
        Layer(pins, .45, 2.4);
        Draw("M56,81 H68 M148,81 H160 M70,73 H76 M140,73 H146 M70,89 H76 M140,89 H146", .43, 1);

        // Build the teeth and their visible side walls from the same vertices.
        // The heart is a cutout, so it reveals the material on both themes.
        var contour = new PathFigure { IsClosed = true };
        Point Tooth(double angle, double radius) =>
            new(108 + Math.Cos(angle) * radius, 78.5 + Math.Sin(angle) * radius * .55);
        const int count = 10;
        const double pitch = Math.PI * 2 / count;
        var points = new Point[count * 4];
        for (int i = 0; i < count; ++i) {
            points[4 * i] = Tooth((i - .28) * pitch, 28);
            points[4 * i + 1] = Tooth((i - .18) * pitch, 35);
            points[4 * i + 2] = Tooth((i + .18) * pitch, 35);
            points[4 * i + 3] = Tooth((i + .28) * pitch, 28);
        }
        var walls = new PathGeometry();
        var rise = new Vector(0, 4);
        contour.StartPoint = points[0];
        for (int i = 0; i < points.Length; i++) {
            var a = points[i];
            var b = points[(i + 1) % points.Length];
            contour.Segments.Add(new LineSegment(b, true));
            if (b.X >= a.X) continue;
            walls.Figures.Add(new PathFigure(a, new PathSegment[] {
                new LineSegment(b, true), new LineSegment(b + rise, true), new LineSegment(a + rise, true)
            }, true));
        }
        var cog = new GeometryGroup { FillRule = FillRule.EvenOdd };
        cog.Children.Add(new PathGeometry(new[] { contour }));
        cog.Children.Add(Geometry.Parse("M108,88 C103,85 91,80 91,74 C91,68 102,66 108,72 C114,66 125,68 125,74 C125,80 113,85 108,88 Z"));
        Layer(walls, .43);
        Layer(walls, .44, .85);
        Layer(cog, .29);
        Layer(cog, .76, 1.15);
        Draw("M92,76 C94,71 102,71 108,76 C114,71 122,71 124,76", .37, 1);

        // Quadcopter: four separate projected propeller discs, opposing
        // blades, motor housings, forked landing skids and a camera gimbal.
        Draw("M75,17 L96,25 L99,29 L74,20 Z M141,17 L120,25 L117,29 L142,20 Z " +
             "M58,41 L92,31 L98,34 L59,45 Z M158,41 L124,31 L118,34 L157,45 Z", .40);
        Draw("M76,17 L98,25 M140,17 L118,25 M61,44 L97,34 M155,44 L119,34", .69, 1.2);
        void Rotors(string path, double opacity, double width = 0)
        {
            var part = Geometry.Parse(path);
            var group = new GeometryGroup();
            foreach (var (x, y, scale) in new[] { (74, 12, .85), (142, 12, -.85), (58, 36, -1d), (158, 36, 1d) })
                group.Children.Add(new GeometryGroup {
                    Transform = new MatrixTransform(scale, 0, 0, Math.Abs(scale), x, y), Children = { part }
                });
            Layer(group, opacity, width);
        }
        Rotors("M-19,0 A19,5 0 1 0 19,0 A19,5 0 1 0 -19,0 Z", .35, .95);
        Rotors("M0,0 Q-8,-3 -16,-2 Q-15,1 0,0 Q8,3 16,2 Q15,-1 0,0 Z " +
               "M-4,3 Q0,1 4,3 V8 Q0,11 -4,8 Z", .60);
        Rotors("M0,-1 V4 M-4,3 V8 Q0,11 4,8 V3 M-4,4 Q0,6 4,4", .73, 1.15);
        Draw("M98,37 L92,49 H87 M118,37 L124,49 H129", .66, 1.9);
        const string shell = "M88,30 L96,23 L108,20 L120,23 L128,30 L124,36 L116,39 H100 L92,36 Z";
        Draw(shell, .21);
        Draw("M88,30 L100,33 H116 L128,30 L124,36 L116,39 H100 L92,36 Z", .39);
        Draw(shell + " M88,30 L100,33 H116 L128,30 M99,25 L104,27 H112 L117,25", .75, 1.15);
        Draw("M102,37 H114 V44 L112,46 H104 L102,44 Z M111,41.5 A3,3 0 1 0 105,41.5 A3,3 0 1 0 111,41.5 Z", .84, 1.25);

        Draw("M61,53 V59 M155,53 V59 M69,50 V55 M147,50 V55", .32, 1);
        Draw("M30,13 V23 M25,18 H35 M187,28 V36 M183,32 H191 M173,12 V17 M170.5,14.5 H175.5", .63, 1.35);
        return new Viewbox { Child = canvas, MaxHeight = 124, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    }
}
