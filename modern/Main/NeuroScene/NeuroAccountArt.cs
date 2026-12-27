// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCL;

internal static class NeuroAccountArt
{
    static readonly Lazy<DrawingImage> Portrait = new(() => Draw(false));
    static readonly Lazy<DrawingImage> Viewer = new(() => Draw(true));
    static readonly DependencyProperty HighContrastProperty = DependencyProperty.RegisterAttached(
        "HighContrast", typeof(bool), typeof(NeuroAccountArt), new PropertyMetadata(false,
            (item, args) => ((Image)item).Visibility = (bool)args.NewValue ? Visibility.Hidden : Visibility.Visible));

    // The first child is the 84-DIP portrait. Its vertical origin moves when
    // the title, login method or action below it changes the profile height.
    internal static void AttachPortrait(Grid face, FrameworkElement profile)
    {
        var layer = Layer(face, Portrait.Value, "NeuroPortraitSparkles");
        void Position(object sender, SizeChangedEventArgs args)
        {
            double top = (face.ActualHeight - profile.ActualHeight) / 2;
            layer.Visibility = top >= 25 && face.ActualWidth >= 138 ? Visibility.Visible : Visibility.Hidden;
            Canvas.SetTop(layer.Children[0], -profile.ActualHeight / 2);
        }
        face.SizeChanged += Position;
        profile.SizeChanged += Position;
    }

    internal static void AttachViewer(Grid viewer)
    {
        var layer = Layer(viewer, Viewer.Value, "NeuroSkinSparkles");
        Panel.SetZIndex(layer, -1); // the model, cape and hands always render in front
        Canvas.SetTop(layer.Children[0], -Viewer.Value.Height / 2);
        viewer.SizeChanged += (_, _) => layer.Visibility = viewer.ActualWidth >= Viewer.Value.Width
            ? Visibility.Visible : Visibility.Hidden;
    }

    static Canvas Layer(Grid parent, DrawingImage art, string name)
    {
        var image = new Image { Source = art, Name = name, Width = art.Width, Height = art.Height, IsHitTestVisible = false };
        image.SetResourceReference(HighContrastProperty, SystemParameters.HighContrastKey);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(image, -art.Width / 2);
        var layer = new Canvas { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Children = { image } };
        parent.Children.Add(layer);
        return layer;
    }

    static DrawingImage Draw(bool viewer)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) {
            var rose = new SolidColorBrush(Color.FromRgb(246, 115, 163));
            var sky = new SolidColorBrush(Color.FromRgb(93, 194, 225));
            var star = Geometry.Parse("M0,-7 Q1,-1 6,0 Q1,1 0,7 Q-1,1 -6,0 Q-1,-1 0,-7Z");
            var rim = new Pen(Brushes.White, 1.2) { LineJoin = PenLineJoin.Round };
            void Spark(double x, double y, double scale, Brush ink)
            {
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
                dc.DrawGeometry(ink, rim, star);
                dc.Pop();
            }
            void Arc(Brush ink, string shape)
            {
                var pen = new Pen(ink, 1.5) { DashStyle = new DashStyle(new[] { 1.5, 3.2 }, 0), DashCap = PenLineCap.Round };
                dc.PushOpacity(.75);
                dc.DrawGeometry(null, pen, Geometry.Parse(shape));
                dc.Pop();
            }
            if (viewer) {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 204, 180));
                Arc(rose, "M34,37 C1,71 3,111 27,133");
                Arc(sky, "M169,149 C207,105 189,60 176,48");
                Spark(36, 29, 1.35, rose);
                Spark(19, 39, .64, sky);
                Spark(167, 154, 1.12, sky);
                Spark(180, 159, .58, rose);
            } else {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 174, 84));
                Arc(rose, "M30,19 Q2,40 19,58");
                Arc(sky, "M161,33 Q171,54 146,65");
                Spark(29, 16, .88, rose);
                Spark(23, 63, 1.22, sky);
                Spark(9, 56, .55, rose);
                Spark(143, 67, .87, sky);
                dc.PushTransform(new RotateTransform(-12, 153, 22));
                dc.DrawImage(NeuroMotifs.Drone.Value, new Rect(136, 10, 35, 23));
                dc.Pop();
            }
        }
        var art = new DrawingImage(group);
        art.Freeze();
        return art;
    }
}
