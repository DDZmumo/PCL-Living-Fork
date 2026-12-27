// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Small independent rotations for the loose locks of Twins.png.</summary>
internal sealed class TwinPortrait : Image
{
    readonly DrawingGroup artwork = new();
    readonly (RotateTransform Joint, double Amplitude, double Delay)[] locks;
    static readonly Rect Canvas = new(0, 0, 1586, 992);

    internal double HairSwing { get; private set; }

    internal TwinPortrait(BitmapSource source, bool animate)
    {
        Source = source;
        Stretch = Stretch.Uniform;
        locks = [];
        if (!animate) return;

        var fixedPart = new GeometryGroup { FillRule = FillRule.EvenOdd };
        fixedPart.Children.Add(new RectangleGeometry(Canvas));
        // Cut along the transparent gaps between locks. A few pixels of overlap
        // at the root keep the joint covered when the tip swings past neutral.
        (RotateTransform, double, double) Strand(string outline, Point anchor, Vector overlap, double angle, double lag)
        {
            var moving = Geometry.Parse(outline);
            var opening = moving.Clone();
            opening.Transform = new TranslateTransform(-overlap.X, -overlap.Y);
            fixedPart.Children.Add(opening);
            var joint = new RotateTransform(0, anchor.X, anchor.Y);
            var layer = new DrawingGroup { ClipGeometry = moving, Transform = joint };
            layer.Children.Add(new ImageDrawing(source, Canvas));
            artwork.Children.Add(layer);
            return (joint, angle, lag);
        }
        locks = [
            // The two cowlicks and the wisps curling out behind each shoulder.
            Strand("M430,-4 H604 V56 H430Z", new(484,54), new(0,3), 3.4, .06),
            Strand("M1004,-4 H1198 V41 H1004Z", new(1151,39), new(0,3), -2.8, .19),
            Strand("M95,498 H175 V575 H95Z", new(172,562), new(3,0), 3.2, .13),
            Strand("M1427,480 H1517 V562 H1427Z", new(1430,548), new(-3,0), -3.8, .26),
            // Longer ends lag behind the crown. No face, hand, shoulder or pin moves.
            Strand("M80,764 H172 Q175,809 221,821 L222,850 H80Z", new(150,768), new(0,-4), 3.7, .33),
            Strand("M180,789 H271 Q286,846 319,878 L316,901 H177 L163,810Z", new(232,794), new(0,-4), 2.4, .24),
            Strand("M1433,745 H1495 V820 H1390 L1412,792Z", new(1448,750), new(0,-3), -3.6, .30),
            Strand("M1296,800 H1422 L1382,841 L1310,851 L1265,852Z", new(1333,805), new(0,-4), -2.0, .17)
        ];
        fixedPart.Freeze();
        artwork.Children.Add(new DrawingGroup {
            ClipGeometry = fixedPart, Children = { new ImageDrawing(source, Canvas) }
        });
    }

    internal void Pose(double seconds)
    {
        if (locks.Length == 0) return;
        // A small gust as the aircraft lift, followed by a lighter breeze.
        double wind = NeuroIntroVisual.FadeIn(seconds, .08, .43)
            * (1 - .46 * NeuroIntroVisual.FadeIn(seconds, 1.05, 1.89));
        foreach (var (joint, amplitude, delay) in locks) {
            double t = seconds - delay;
            joint.Angle = amplitude * wind * (.78 * Math.Sin(t * 4.35) + .22 * Math.Sin(t * 7.1 + .8));
        }
        HairSwing = locks[0].Joint.Angle;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (locks.Length == 0) { base.OnRender(dc); return; }
        // Resolve the design coordinates once per layout. The retained drawing
        // only changes the hair joints between layout passes.
        dc.PushTransform(new ScaleTransform(ActualWidth / Canvas.Width, ActualHeight / Canvas.Height));
        dc.DrawDrawing(artwork);
        dc.Pop();
    }
}
