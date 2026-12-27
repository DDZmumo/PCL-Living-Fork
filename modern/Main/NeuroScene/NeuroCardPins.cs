// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;

namespace PCL;

// Pin the artwork to the card's own visual tree. It inherits scroll, clipping,
// navigation and opacity, and never takes a mouse hit or a layout slot.
internal static class NeuroCardPins
{
    internal enum Kind { Heart, Drone, Rose, Sky }

    static readonly Lazy<DrawingImage> Heart = new(() => Draw(Kind.Heart));
    static readonly Lazy<DrawingImage> Drone = new(() => Draw(Kind.Drone));
    static readonly Lazy<DrawingImage> Rose = new(() => Draw(Kind.Rose));
    static readonly Lazy<DrawingImage> Sky = new(() => Draw(Kind.Sky));

    internal static void ApplyPalette(ResourceDictionary resources, bool highContrast)
    {
        resources["NeuroHeartPin"] = highContrast ? null : Heart.Value;
        resources["NeuroDronePin"] = highContrast ? null : Drone.Value;
        resources["NeuroRosePin"] = highContrast ? null : Rose.Value;
        resources["NeuroSkyPin"] = highContrast ? null : Sky.Value;
    }

    static DrawingImage Draw(Kind kind)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) {
            var pink = new SolidColorBrush(Color.FromRgb(255, 129, 174));
            var sky = new SolidColorBrush(Color.FromRgb(119, 210, 238));
            var shadow = new SolidColorBrush(Color.FromArgb(68, 66, 34, 78));
            var rim = new Pen(Brushes.White, 1.6);
            void Star(double x, double y, double scale, Brush fill) {
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
                dc.DrawGeometry(fill, null, Geometry.Parse("M0,-7 Q1,-1 6,0 Q1,1 0,7 Q-1,1 -6,0 Q-1,-1 0,-7Z"));
                dc.Pop();
            }
            if (kind == Kind.Heart) {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 40, 32));
                dc.DrawEllipse(shadow, null, new Point(15, 16), 13, 13);
                dc.DrawImage(NeuroMotifs.Gear.Value, new Rect(0, 0, 34, 31.2));
                Star(34, 7, .72, Brushes.White);
            } else if (kind == Kind.Drone) {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 84, 46));
                dc.PushTransform(new RotateTransform(-9, 48, 24));
                dc.DrawImage(NeuroMotifs.Drone.Value, new Rect(12, 0, 69, 46));
                dc.Pop();
                Star(9, 24, .85, pink);
                Star(19, 12, .48, Brushes.White);
                Star(76, 30, .68, sky);
            } else {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 42, 21));
                bool blue = kind == Kind.Sky;
                if (blue) dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, 42, 0));
                var accent = blue ? sky : pink;
                dc.DrawEllipse(shadow, null, new Point(11, 12), 9, 9);
                dc.DrawEllipse(accent, rim, new Point(11, 10), 8, 8);
                dc.DrawEllipse(null, new Pen(Brushes.White, 1), new Point(11, 10), 5.5, 5.5);
                Star(11, 10, .55, Brushes.White);
                dc.DrawEllipse(blue ? pink : sky, new Pen(Brushes.White, 1), new Point(25, 8), 3.1, 3.1);
                Star(35, 9, .65, accent);
                if (blue) dc.Pop();
            }
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    internal static void OnCard(GlassSurface card, Kind leftOrRight, bool both = false)
    {
        var content = card.Child;
        card.Child = null;
        var host = new Grid { Children = { content } };
        card.Child = host;
        var pad = card.Padding;
        if (both) Attach(host, Kind.Rose, -pad.Left - 4, -pad.Top - 6);
        Attach(host, leftOrRight, -pad.Right - (both ? 4 : 12), -pad.Top - (both ? 6 : 19), right: true);
    }

    internal static void Attach(Grid host, Kind kind, double x, double y, bool right = false, int row = 0)
    {
        var (width, height) = kind switch {
            Kind.Heart => (37, 30),
            Kind.Drone => (76, 42),
            _ => (38, 19)
        };
        var image = new Image { Name = "Neuro" + kind + "Pin", Width = width, Height = height,
            IsHitTestVisible = false, Stretch = Stretch.Uniform };
        image.SetResourceReference(Image.SourceProperty, image.Name);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (right) Canvas.SetRight(image, x); else Canvas.SetLeft(image, x);
        Canvas.SetTop(image, y);
        var overlay = new Canvas { IsHitTestVisible = false, Children = { image } };
        Grid.SetRow(overlay, row);
        Grid.SetColumnSpan(overlay, Math.Max(1, host.ColumnDefinitions.Count));
        Panel.SetZIndex(overlay, 3);
        host.Children.Add(overlay);
    }
}
