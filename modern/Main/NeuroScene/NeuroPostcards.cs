// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCL;

/// <summary>Load art from the packaged or local theme, never over the network.</summary>
internal static class NeuroPostcards
{
    static readonly Lazy<BitmapSource?> Neuro = Load("neuro-full-code.jpg");
    static readonly Lazy<BitmapSource?> Evil = Load("evil-do-not-reboot.jpg");
    static readonly Lazy<BitmapSource?> HappyNeuro = Load("neuro-happy-look-left.png", 680);
    static readonly Lazy<BitmapSource?> HappyEvil = Load("evil-happy-look-right.png", 680);
    static readonly Lazy<BitmapSource?> SmugNeuro = Load("neuro-smug-look-left.png", 680);
    static readonly Lazy<BitmapSource?> SmugEvil = Load("evil-smug-look-right.png", 680);
    internal static readonly Lazy<BitmapSource?> Reading = Load("anime_girl_sitting.webp");

    // The same entry travels with the picture, its tooltip and the credits.
    internal sealed class Postcard(string title, string? file, params (string Name, string Url)[] sources)
    {
        readonly Lazy<BitmapSource?>? photo = file == null ? null : Load(file, 384);
        internal string Title { get; } = title;
        internal (string Name, string Url)[] Sources { get; } = sources;
        internal string Byline => string.Join("  /  ", Sources.Select(s => s.Name));
        internal void CopySource() => ModBase.ClipboardSet(
            string.Join(Environment.NewLine, Sources.Select(s => $"{s.Name}  {s.Url}")));

        internal DrawingImage? Draw(bool light, bool thumbnail = false)
        {
            if (photo == null) return Pair(light);
            // Opening the credits must not populate the full gallery cache.
            var image = thumbnail && !photo.IsValueCreated ? Load(file!, 144).Value : photo.Value;
            return image == null ? null : Frame(image, this == Lamp, light);
        }
    }

    internal static readonly Postcard Lamp = new("下载页 · 猫耳小窗", "neuro_bg3.png",
        ("Swarm Sync", "https://swarmsync.app/"));
    internal static readonly Postcard Albums = new("收藏页 · 双子封面", null,
        ("Neuro-sama · full_code", "https://music.apple.com/us/album/full-code-ep/6833649644"),
        ("Evil Neuro · do_not_reboot", "https://music.apple.com/us/album/do-not-reboot-ep/6833649710"));
    internal static readonly Postcard[] Gallery = [
        FromX("双子的房间", "HINa5hnXIAAlcpQ.jpg", "applisaur", "2054585945609887805"),
        FromX("The Light of the Past", "HW730eFaQAAFs_U.jpg", "herenjun666", "2120906028900610426"),
        FromX("Reality with you 365", "HZ0xAZzXUAAymEF.jpg", "ayame113392", "2133915739337670711"),
        FromX("双子舞台", "HZ7azo7bIAADpRB.jpg", "nonejustnothing", "2134383860972687689"),
        FromX("Merry Christmas", "HaYlYjrWIAIUiZp.jpg", "Baurz1", "2136436217160020315"),
        FromX("猫猫双子", "HWhXMa9b0AA7-4S.jpg", "Ahchive_Be", "2119039520025031037"),
        FromX("Rain of Summer", "HZ0iRdabMAAMVmT.jpg", "ey_whi", "2133899545608372363"),
        FromX("I know somewhere we can hide", "GwnCFk1bYAAFUkx.jpg", "liquain_", "1948301718367928810"),
    ];

    static Postcard FromX(string title, string file, string author, string post) =>
        new(title, file, ($"X · @{author}", $"https://x.com/{author}/status/{post}"));

    internal static BitmapSource? UpdatePortrait(bool evil) => (evil ? SmugEvil : HappyNeuro).Value;

    internal static BitmapSource? MachineCredit() =>
        Load("machine-love.jpg", 224, folder: "Presets").Value;

    internal static BitmapSource? CompanionCredit() =>
        Load("eviling/hug08.png", folder: "Companions").Value;

    internal static BitmapSource? GuideCompanion(bool evil) =>
        Load(evil ? "eviling/shime1.png" : "neuron/shime1.png", folder: "Companions").Value
        ?? NeuroUpdateArt.GuidePortrait(evil);

    static Lazy<BitmapSource?> Load(string name, int width = 0, string folder = "Postcards") => new(() => {
        string path = Path.Combine(NeuroSceneOptions.Assets, folder, name);
        try {
            if (!NeuroSceneOptions.Exists(path)) return null;
            using var stream = NeuroSceneOptions.OpenRead(path);
            if (name.EndsWith(".webp", StringComparison.Ordinal)) {
                if (stream.Length is <= 0 or > 8388608) return null;
                var bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                var image = LauncherMarkupImages.DecodeWebP(bytes);
                image.Freeze();
                return image;
            }
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = width;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
            or InvalidOperationException or ArgumentException or DllNotFoundException or FormatException
            or System.Runtime.InteropServices.ExternalException or BadImageFormatException) {
            return null;
        }
    });

    static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static readonly Geometry Glint = Geometry.Parse("M0,-7 Q1,-1 6,0 Q1,1 0,7 Q-1,1 -6,0 Q-1,-1 0,-7Z");
    static void Spark(DrawingContext dc, double x, double y, double scale, Brush brush)
    {
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        dc.DrawGeometry(brush, null, Glint);
        dc.Pop();
    }

    static DrawingImage Art(double w, double h, Action<DrawingContext> paint)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            paint(dc);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    // A small retro title bar, a paper mat and a hard offset shadow. All
    // geometry and transforms are retained in a single frozen drawing.
    static void Window(DrawingContext dc, Rect area, double tilt, bool rose, bool dark,
        Action<Rect> content)
    {
        var border = Paint(rose ? dark ? "#F28DAA" : "#CC527C" : dark ? "#83D6F1" : "#4B9AB9");
        var title = Paint(rose ? dark ? "#6D3857" : "#FFC6D9" : dark ? "#374F6A" : "#BDEFFC");
        var paper = Paint(dark ? "#292338" : "#FFFBF5");
        double w = area.Width, h = area.Height;
        dc.PushTransform(new TranslateTransform(area.X, area.Y));
        dc.PushTransform(new RotateTransform(tilt, w / 2, h / 2));
        dc.DrawRoundedRectangle(Paint("#28503061"), null, new Rect(2, 3, w, h), 5, 5);
        dc.DrawRoundedRectangle(paper, new Pen(border, 1.15), new Rect(0, 0, w, h), 5, 5);
        dc.DrawRoundedRectangle(title, null, new Rect(.6, .6, w - 1.2, 10), 4, 4);
        dc.DrawRectangle(title, null, new Rect(.6, 6, w - 1.2, 5));
        for (int i = 0; i < 3; i++) dc.DrawEllipse(border, null, new Point(7 + i * 5, 6), 1.35, 1.35);
        var pen = new Pen(border, 1.1);
        dc.DrawLine(pen, new Point(w - 18, 8), new Point(w - 13, 8));
        dc.DrawLine(pen, new Point(w - 9, 4), new Point(w - 5, 8));
        dc.DrawLine(pen, new Point(w - 9, 8), new Point(w - 5, 4));
        var photo = new Rect(3, 13, w - 6, h - 16);
        dc.PushClip(new RectangleGeometry(photo, 2, 2));
        content(photo);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    static readonly Lazy<DrawingImage> Day = new(() => Covers(false));
    static readonly Lazy<DrawingImage> Night = new(() => Covers(true));
    internal static DrawingImage Pair(bool light) => light ? Day.Value : Night.Value;
    static DrawingImage Covers(bool dark) => Art(242, 144, dc => {
        var rose = Paint(dark ? "#FFAAC3" : "#D54076");
        var sky = Paint(dark ? "#A2EFFC" : "#4093B7");
        void Cover(Rect bounds, double tilt, bool pink, BitmapSource? photograph)
        {
            Window(dc, bounds, tilt, pink, dark, box => {
                dc.DrawRectangle(pink ? rose : sky, null, box);
                if (photograph != null) dc.DrawImage(photograph, box);
                else Spark(dc, box.X + box.Width / 2, box.Y + box.Height / 2, 2, Brushes.White);
            });
        }
        Cover(new Rect(13, 10, 100, 110), -5, false, Neuro.Value);
        Cover(new Rect(129, 10, 100, 110), 5, true, Evil.Value);
        Spark(dc, 121, 32, 1, rose);
        Spark(dc, 121, 46, .45, sky);
        Spark(dc, 10, 25, .85, Brushes.White);
        Spark(dc, 231, 102, 1.2, Brushes.White);
        Spark(dc, 184, 128, .7, rose);
        Spark(dc, 60, 128, .7, sky);
    });

    internal static (Postcard? Card, DrawingImage? Image) Sidebar(FormMain.PageType page, int musicVisit, bool light)
    {
        if (page == FormMain.PageType.Download) return (Lamp, Lamp.Draw(light));
        if (page == FormMain.PageType.Favorites) return (Albums, Albums.Draw(light));
        int first = page switch {
            FormMain.PageType.Setup => 0,
            FormMain.PageType.Other => 1,
            FormMain.PageType.InstanceSetup => 2,
            FormMain.PageType.Music => 3 + musicVisit,
            _ => 0
        };
        var selected = Gallery[first % Gallery.Length];
        if (selected.Draw(light) is { } picture) return (selected, picture);

        // Older packs have only the first two illustrations. Alternate those
        // first and always return the credit of the image actually displayed.
        for (int i = 0; i < Gallery.Length; i++) {
            var fallback = Gallery[i < 2 ? (first + i) % 2 : i];
            if (fallback != selected && fallback.Draw(light) is { } image) return (fallback, image);
        }
        return default;
    }

    static DrawingImage Frame(BitmapSource photo, bool lamp, bool light)
    {
        // Fit the frame to the artwork. Only the tall Swarm Sync background
        // has an intentional crop, centred on the original cat-ear detail.
        double aspect = lamp ? 154d / 87 : (double)photo.PixelWidth / photo.PixelHeight;
        double width = Math.Min(154, 87 * aspect) + 6;
        double height = Math.Min(87, 154 / aspect) + 16;
        var bounds = new Rect(94 - width / 2, 57.5 - height / 2, width, height);
        return Art(188, 116, dc => {
            Window(dc, bounds, -2, !lamp, !light, r => {
                if (!lamp) dc.DrawImage(photo, r);
                else dc.DrawRectangle(new ImageBrush(photo) { Viewbox = new Rect(0, .275, 1, .318),
                    Stretch = Stretch.UniformToFill }, null, r);
            });
            Spark(dc, bounds.Right, bounds.Top + bounds.Height * .78, 1.15, Paint("#FF9AB6"));
            Spark(dc, bounds.Left - 3, bounds.Top + bounds.Height * .33, .94, Paint("#7ACDE7"));
        });
    }

    // Official character standees have extensive transparent space. Show both
    // faces in a wide window, or a single portrait in the smaller release tile.
    internal static DrawingImage Models(bool happy, bool? evilOnly) => Art(evilOnly is null ? 160 : 84, 86, dc => {
        void Portrait(double x, bool evil)
        {
            var source = (evil ? happy ? HappyEvil : SmugEvil : happy ? HappyNeuro : SmugNeuro).Value;
            if (source == null) return;
            dc.DrawImage(source, new Rect(x - 110, -1, 220, 118.5));
        }
        if (evilOnly is null) {
            Window(dc, new Rect(9, 1, 142, 80), 0, !happy, false, box => {
                dc.DrawRectangle(Paint("#FFE3EC"), null, box);
                dc.DrawEllipse(Paint("#C6F1F8"), null, new Point(120, 57), 53, 60);
                Portrait(46, true);
                Portrait(96, false);
            });
        } else {
            Window(dc, new Rect(4, 1, 75, 80), 0, evilOnly.Value, false, box => {
                dc.DrawRectangle(Paint(evilOnly.Value ? "#FFE3EC" : "#C6F1F8"), null, box);
                Portrait(42, evilOnly.Value);
            });
        }
        Spark(dc, 12, 58, .96, Paint("#E4628C"));
        Spark(dc, evilOnly is null ? 149 : 76, 20, .92, Paint("#55BCDE"));
    });

    internal static void DecorateRelease(DockPanel host, bool snapshot)
    {
        var image = new Image { Visibility = Visibility.Collapsed, Height = 78, IsHitTestVisible = false,
            Margin = new Thickness(10, 0, 0, 0), Stretch = Stretch.Uniform };
        image.SetResourceReference(UIElement.RenderTransformProperty, "NeuroPhotoDrift");
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(image, Dock.Right);
        host.Children.Insert(1, image);
        var trail = new Image { Width = 132, Height = 66, Visibility = Visibility.Collapsed,
            IsHitTestVisible = false, Margin = new Thickness(16, 0, 8, 0), Stretch = Stretch.Uniform };
        trail.SetResourceReference(Image.SourceProperty, "NeuroBeatDrawing");
        trail.SetResourceReference(UIElement.RenderTransformProperty, "NeuroPhotoDrift");
        RenderOptions.SetBitmapScalingMode(trail, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(trail, Dock.Right);
        host.Children.Insert(2, trail);
        host.SizeChanged += (_, _) => {
            trail.Visibility = host.ActualWidth >= 624 && !SystemParameters.HighContrast
                ? Visibility.Visible : Visibility.Collapsed;
            bool wide = host.ActualWidth >= 415;
            bool show = host.ActualWidth >= 320 && !SystemParameters.HighContrast;
            image.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show || image.Width == (wide ? 148 : 76)) return;
            image.Width = wide ? 148 : 76;
            image.Source = Models(!snapshot, wide ? null : snapshot);
        };
    }

    internal static void DecorateHeader(Grid host)
    {
        var photo = new Image { Width = 124, Height = 68, Margin = new Thickness(14, 0, 0, 0),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        photo.SetResourceReference(UIElement.RenderTransformProperty, "NeuroPhotoDrift");
        RenderOptions.SetBitmapScalingMode(photo, BitmapScalingMode.HighQuality);
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(photo, 2);
        host.Children.Add(photo);
        host.SizeChanged += (_, _) => {
            bool show = host.ActualWidth > 500 && !SystemParameters.HighContrast;
            photo.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) photo.Source ??= Models(false, null);
        };
    }
}
