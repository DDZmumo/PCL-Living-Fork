// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Noninteractive details for the Neuro workspace. Shared frozen drawings
/// move with the scene camera, without a separate clock or per-frame rendering.</summary>
internal static class NeuroMotifs
{
    // The pink cog and mint pointer are the last letter of the embedded wordmark.
    internal static readonly Lazy<BitmapSource> Gear = new(() => {
        // The largest gear is a small card accent. Scale before cropping so
        // the cached glyph never roots the full 1421 x 569 source.
        var logo = NeuroIntroVisual.Load("NeuroLogo", 568);
        var glyph = new CroppedBitmap(logo, new Int32Rect(413, 0, logo.PixelWidth - 413, 142));
        glyph.Freeze();
        return glyph;
    });
    internal static readonly Lazy<BitmapSource> Drone = new(() => NeuroIntroVisual.Load("Drone", 384));
    static readonly Lazy<DrawingImage> Day = new(() => Flight(false));
    static readonly Lazy<DrawingImage> Night = new(() => Flight(true));
    static readonly Lazy<DrawingImage> DayRhythm = new(() => Rhythm(false));
    static readonly Lazy<DrawingImage> NightRhythm = new(() => Rhythm(true));

    internal static readonly Lazy<DrawingImage> Compact = new(() => Draw(120, 102, dc => {
        dc.DrawEllipse(null, Stroke(Paint("#B8FF87AE"), 1.3), new Point(39, 68), 27, 27);
        dc.DrawEllipse(Paint("#A95B496D"), Stroke(Brushes.White, 1.6), new Point(39, 68), 20, 20);
        dc.DrawImage(Gear.Value, new Rect(22, 52, 39, 35.7));
        dc.DrawImage(Drone.Value, new Rect(30, 0, 88, 58.67));
        Shine(dc, 19, 30, .8, Paint("#FC8FB3"));
        Shine(dc, 86, 69, 1.1, Paint("#62C0DE"));
    }));

    internal static ImageSource Detail(bool light) => (light ? Day : Night).Value;
    internal static ImageSource Beats(bool light) => (light ? DayRhythm : NightRhythm).Value;

    static SolidColorBrush Paint(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    static Pen Stroke(Brush brush, double thickness) => new(brush, thickness) {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    static DrawingImage Draw(double width, double height, Action<DrawingContext> paint)
    {
        var content = new DrawingGroup();
        using (var dc = content.Open()) {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
            paint(dc);
        }
        var image = new DrawingImage(content);
        image.Freeze();
        return image;
    }

    static void Shine(DrawingContext dc, double x, double y, double size, Brush color)
    {
        dc.PushTransform(new MatrixTransform(size, 0, 0, size, x, y));
        dc.DrawGeometry(color, null, Geometry.Parse("M0,-7 Q1,-1 6,0 Q1,1 0,7 Q-1,1 -6,0 Q-1,-1 0,-7Z"));
        dc.Pop();
    }

    static void Beat(DrawingContext dc, Point center, double radius, Brush fill, string number, bool night)
    {
        var ink = Paint(night ? "#6B25182F" : "#66433361");
        dc.DrawEllipse(ink, null, center + new Vector(0, 1.7), radius + 1, radius + 1);
        dc.DrawEllipse(fill, Stroke(Brushes.White, 2), center, radius, radius);
        dc.DrawEllipse(null, Stroke(Paint("#65FFFFFF"), 1), center, radius - 3.5, radius - 3.5);
        var label = new FormattedText(number, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            radius * 1.05, Brushes.White, 1);
        dc.DrawText(label, new Point(center.X - label.Width / 2, center.Y - label.Height / 2 - .7));
    }

    // Two hit circles, a curved slider and a heart-shaped finish. The drone
    // floats above the slider, leaving the three targets individually readable.
    static DrawingImage Flight(bool night) => Draw(280, 144, dc => {
        var pink = Paint(night ? "#E96098" : "#D74F86");
        var cyan = Paint(night ? "#328EB8" : "#307FA9");
        var rose = Paint(night ? "#FF9BC1" : "#DD6395");
        var blue = Paint(night ? "#96E5FA" : "#52AECE");
        var pale = Paint(night ? "#9CE4D1FD" : "#918863AC");
        var track = Geometry.Parse("M92,42 C128,42 120,105 162,105 H220");
        dc.DrawGeometry(null, Stroke(Paint(night ? "#86F0DEFF" : "#BDA07BBA"), 31), track);
        dc.DrawGeometry(null, Stroke(Paint(night ? "#80544877" : "#B6FCF6FF"), 27), track);
        dc.DrawGeometry(null, Stroke(Paint(night ? "#B4E1D6F9" : "#8E9073AC"), 1.3), track);
        foreach (var q in new[] { new Point(49, 77), new Point(55, 65), new Point(64, 55) })
            dc.DrawEllipse(blue, null, q, 2.25, 2.25);
        var start = new Point(39, 102);
        dc.DrawEllipse(null, Stroke(rose, 1.3), start, 28, 28);
        Beat(dc, start, 19, pink, "1", night);
        Beat(dc, new Point(92, 42), 19, cyan, "2", night);
        dc.DrawGeometry(null, Stroke(Brushes.White, 2), Geometry.Parse("M148,89 L154,95 147,98 M163,101 L168,105 163,109"));
        var target = new Point(220, 105);
        dc.DrawEllipse(null, Stroke(rose, 1.35), target, 35, 35);
        dc.DrawEllipse(Paint(night ? "#44334F" : "#695070"), Stroke(Brushes.White, 2), target, 26, 26);
        dc.DrawImage(Gear.Value, new Rect(198, 85, 51, 46.9));
        dc.DrawImage(Drone.Value, new Rect(134, 0, 125, 83.33));
        Shine(dc, 30, 38, .95, rose);
        Shine(dc, 43, 27, .55, pale);
        Shine(dc, 89, 111, 1.15, rose);
        Shine(dc, 103, 103, .55, blue);
        Shine(dc, 257, 46, 1.1, blue);
        Shine(dc, 265, 92, .64, rose);
    });

    // A shorter rhythm phrase for wide download cards.
    static DrawingImage Rhythm(bool night) => Draw(148, 74, dc => {
        var color = Paint(night ? "#A7E7F7" : "#55A8C7");
        var ring = Paint(night ? "#FF97BE" : "#E06593");
        var first = new Point(24, 47);
        var second = new Point(74, 23);
        dc.DrawEllipse(null, Stroke(ring, 1.1), first, 21, 21);
        foreach (var q in new[] { new Point(44, 38), new Point(54, 32), new Point(95, 29), new Point(105, 34) })
            dc.DrawEllipse(color, null, q, 2, 2);
        Beat(dc, first, 14, Paint("#DB578A"), "1", night);
        Beat(dc, second, 14, Paint("#3389AF"), "2", night);
        dc.DrawImage(Gear.Value, new Rect(110, 30, 36, 33));
        Shine(dc, 80, 57, .75, ring);
    });

    internal static void AddDetail(Grid facts, int firstRow)
    {
        var slot = new FactMargin(facts, firstRow);
        Grid.SetColumn(slot, 1);
        Grid.SetRow(slot, firstRow);
        Grid.SetRowSpan(slot, facts.RowDefinitions.Count - firstRow);
        facts.Children.Add(slot);
    }

    // Never contribute to row height or text measurement. The space left by
    // the widest *measured* value (including the tag wrap panel) is all we get.
    sealed class FactMargin : Decorator
    {
        readonly Grid facts;
        readonly int firstRow;
        bool compact;
        readonly Image art = new() { Name = "NeuroDetailArt", Stretch = Stretch.Uniform, IsHitTestVisible = false };

        internal FactMargin(Grid facts, int firstRow)
        {
            this.facts = facts;
            this.firstRow = firstRow;
            IsHitTestVisible = false;
            Child = art;
            AutomationProperties.SetAutomationId(art, "Neuro.DetailArt");
            art.SetResourceReference(Image.SourceProperty, "NeuroDetailDrawing");
            art.SetResourceReference(RenderTransformProperty, "NeuroPhotoDrift");
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        }

        protected override Size MeasureOverride(Size constraint) => default;

        protected override Size ArrangeOverride(Size finalSize)
        {
            double used = 0;
            foreach (UIElement child in facts.Children) {
                if (ReferenceEquals(child, this) || Grid.GetColumn(child) != 1 || Grid.GetRow(child) < firstRow) continue;
                used = Math.Max(used, child.DesiredSize.Width);
            }
            double space = finalSize.Width - used - 40;
            double full = Math.Min(280, Math.Min(space, (finalSize.Height - 8) * 280 / 144));
            bool small = full < 180;
            double width = small ? Math.Min(120, Math.Min(space, (finalSize.Height - 8) * 120 / 102)) : full;
            if (width < 82) {
                art.Visibility = Visibility.Collapsed;
                return finalSize;
            }
            if (small != compact) {
                compact = small;
                art.SetResourceReference(Image.SourceProperty, small ? "NeuroCompactDrawing" : "NeuroDetailDrawing");
            }
            art.Visibility = Visibility.Visible;
            double height = width * (small ? 102d / 120 : 144d / 280);
            art.Measure(new Size(width, height));
            art.Arrange(new Rect(finalSize.Width - width - 8, (finalSize.Height - height) / 2, width, height));
            return finalSize;
        }
    }
}
