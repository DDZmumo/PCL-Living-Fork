// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS.Applications;

namespace PCLLF.Modern;

// Orthographic skin viewer. Each visible box face is an affine projection of its UV rectangle.
// Drawing a few dozen quads also works with Avalonia's software renderer on X11 and Wayland.
internal sealed class SkinView : Control
{
    private static readonly RadialGradientBrush Floor = new()
    {
        GradientStops = { new(Color.FromArgb(70, 0, 0, 0), 0), new(Colors.Transparent, 1) }
    };
    private static readonly Lazy<Bitmap> standard = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/Steve.png"));
        return new Bitmap(stream);
    });
    private Bitmap? texture, cloak;
    private bool slim, thumbnail, backView;
    private bool initialized;
    private double phase;
    private Window? window;
    private readonly System.Diagnostics.Stopwatch clock = new();
    private bool requested;
    private double yaw = -24;
    private double pitch = 9;
    private Point? pressed;
    private double startYaw, startPitch;
    private readonly Motion turn;
    private readonly record struct Face(double Depth, Matrix Position, Rect UV, double Shade, Bitmap Texture);
    private readonly record struct Vertex(Point Screen, double Depth);

    internal SkinView()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
        turn = new Motion(this, yaw, .6, .86, value => { yaw = value; InvalidateVisual(); });
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            startYaw = yaw;
            startPitch = pitch;
            turn.To(yaw, true);
            pressed = e.GetPosition(this);
            e.Pointer.Capture(this);
            Focus();
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (pressed is not { } origin) return;
            var diff = e.GetPosition(this) - origin;
            pitch = Math.Clamp(startPitch - diff.Y * .32, -35, 35);
            turn.To(startYaw + diff.X * .9, true);
        };
        PointerReleased += (_, e) =>
        {
            if (pressed == null) return;
            e.Pointer.Capture(null);
            pressed = null;
            e.Handled = true;
        };
        PointerCaptureLost += (_, _) => pressed = null;
        DoubleTapped += (_, _) => Reset();
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Home)) return;
            if (e.Key == Key.Home) Reset();
            else turn.To(yaw + (e.Key == Key.Left ? -45 : 45), (DataContext as Workbench)?.Data.Motion == false);
            e.Handled = true;
        };
        Loaded += (_, _) => {
            if (thumbnail) return;
            window = TopLevel.GetTopLevel(this) as Window;
            if (window != null) { window.Activated += Activity; window.Deactivated += Activity; }
            Activity(null, EventArgs.Empty);
        };
        DetachedFromVisualTree += (_, _) => {
            clock.Stop();
            if (window != null) { window.Activated -= Activity; window.Deactivated -= Activity; }
            window = null;
            texture?.Dispose(); texture = null;
            cloak?.Dispose(); cloak = null;
            Cursor?.Dispose();
        };
    }

    private void Activity(object? sender, EventArgs e)
    {
        if (thumbnail || texture == null && !backView || window is not { IsActive: true, IsVisible: true } || !IsEffectivelyVisible ||
            (DataContext as Workbench)?.Data.Motion == false) { clock.Stop(); return; }
        clock.Start();
        if (requested) return;
        requested = true;
        window.RequestAnimationFrame(Frame);
    }

    private void Frame(TimeSpan frame)
    {
        requested = false;
        Activity(null, EventArgs.Empty);
        if (!clock.IsRunning) return;
        phase = clock.Elapsed.TotalSeconds * 3.2 % (2 * Math.PI);
        InvalidateVisual();
    }

    internal void TurnToBack(bool back)
    {
        backView = back;
        initialized = true;
        Reset();
    }

    internal void Show(SkinLibraryTexture? skin, byte[]? cape = null, bool back = false, bool tile = false)
    {
        bool rotate = !initialized || back != backView;
        initialized = true;
        thumbnail = tile;
        backView = back;
        slim = skin?.Model == SkinModel.Slim;
        texture?.Dispose(); texture = null;
        cloak?.Dispose(); cloak = null;
        if (skin != null) texture = new Bitmap(new MemoryStream(skin.Png, false));
        if (cape != null) cloak = new Bitmap(new MemoryStream(cape, false));
        if (tile)
        {
            Focusable = IsHitTestVisible = false;
            pitch = 0;
            turn.To(0, true);
        }
        else if (rotate) Reset();
        Activity(null, EventArgs.Empty);
        InvalidateVisual();
    }

    private void Reset()
    {
        pitch = 7;
        double target = backView ? 156 : -24;
        turn.To(target + 360 * Math.Round((yaw - target) / 360), (DataContext as Workbench)?.Data.Motion == false);
    }

    public override void Render(DrawingContext dc)
    {
        if (texture == null && !backView) return;
        var image = texture ?? standard.Value;
        var faces = new List<Face>(44);
        var scale = Math.Min(Bounds.Width / (thumbnail ? 16.5 : 22), Bounds.Height / (thumbnail ? 33 : 36));
        if (scale <= 0) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var (sy, cy) = Math.SinCos(yaw * Math.PI / 180);
        var (sp, cp) = Math.SinCos(pitch * Math.PI / 180);
        bool modern = image.PixelSize.Height == image.PixelSize.Width;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (!thumbnail)
            dc.DrawEllipse(Floor, null, new Point(center.X, center.Y + 16 * scale), 8 * scale, 1.2 * scale);

        // Work in skin pixels, pivot each limb around its joint, then rotate
        // the whole model. Back-face culling uses the projected winding order.
        void Box(int u, int v, int x, int y, int w, int h, int d, double pad = 0, bool mirror = false,
            double swing = 0, int pivot = 0, bool cape = false)
        {
            var source = cape ? cloak! : image;
            double unitX = source.Size.Width / 64d, unitY = source.Size.Height / (cape || !modern ? 32 : 64);
            var (s, c) = Math.SinCos(swing * Math.PI / 180);
            var midZ = cape ? -2.6 : 0;
            Vertex PointAt(double px, double py, double pz)
            {
                var height = pivot + (py - pivot) * c - pz * s - 16;
                var z = midZ + pz * c + (py - pivot) * s;
                var depth = cy * z - sy * px;
                return new(new Point(center.X + scale * (cy * px + sy * z),
                    center.Y + scale * (sp * depth - cp * height)), cp * depth + sp * height);
            }
            void Add(Vertex a, Vertex b, Vertex bottom, int tx, int ty, int width, int height, double shade)
            {
                Vector across = b.Screen - a.Screen, down = bottom.Screen - a.Screen;
                if (across.X * down.Y - across.Y * down.X < .0001) return;
                double depth = (b.Depth + bottom.Depth) / 2;
                if (mirror) { a = b; across = -across; }
                faces.Add(new(depth, new Matrix(across.X, across.Y, down.X, down.Y, a.Screen.X, a.Screen.Y),
                    new Rect((tx + .02) * unitX, (ty + .02) * unitY, (width - .04) * unitX, (height - .04) * unitY),
                    pad > 0 || cape ? 0 : shade, source));
            }
            double x0 = x - pad, x1 = x + w + pad, y0 = y - pad, y1 = y + h + pad, z = d * .5 + pad;
            var tl = PointAt(x0, y1, z); var tr = PointAt(x1, y1, z);
            var bl = PointAt(x0, y0, z); var br = PointAt(x1, y0, z);
            var tlBack = PointAt(x0, y1, -z); var trBack = PointAt(x1, y1, -z);
            var blBack = PointAt(x0, y0, -z); var brBack = PointAt(x1, y0, -z);
            Add(tl, tr, bl, u + d + (cape ? w + d : 0), v + d, w, h, .03);
            Add(trBack, tlBack, brBack, u + d + (cape ? 0 : w + d), v + d, w, h, .07);
            Add(tlBack, tl, blBack, u + (mirror ? d + w : 0), v + d, d, h, .20);
            Add(tr, trBack, br, u + (mirror ? 0 : d + w), v + d, d, h, .20);
            Add(tlBack, trBack, tl, u + d, v, w, d, 0);
            Add(bl, br, blBack, u + d + w, v, w, d, .28);
        }
        double swing = Math.Sin(phase) * 22;
        int arm = slim ? 3 : 4;
        Box(0, 0, -4, 24, 8, 8, 8);
        Box(16, 16, -4, 12, 8, 12, 4);
        Box(40, 16, -4 - arm, 12, arm, 12, 4, swing: swing, pivot: 22);
        Box(modern ? 32 : 40, modern ? 48 : 16, 4, 12, arm, 12, 4, mirror: !modern, swing: -swing, pivot: 22);
        Box(0, 16, -4, 0, 4, 12, 4, swing: -.9 * swing, pivot: 12);
        Box(modern ? 16 : 0, modern ? 48 : 16, 0, 0, 4, 12, 4, mirror: !modern, swing: .9 * swing, pivot: 12);
        Box(32, 0, -4, 24, 8, 8, 8, .5);
        if (modern)
        {
            Box(16, 32, -4, 12, 8, 12, 4, .25);
            Box(40, 32, -4 - arm, 12, arm, 12, 4, .25, swing: swing, pivot: 22);
            Box(48, 48, 4, 12, arm, 12, 4, .25, swing: -swing, pivot: 22);
            Box(0, 32, -4, 0, 4, 12, 4, .25, swing: -.9 * swing, pivot: 12);
            Box(0, 48, 0, 0, 4, 12, 4, .25, swing: .9 * swing, pivot: 12);
        }
        if (cloak != null) Box(0, 0, -5, 8, 10, 16, 1, swing: 9 + Math.Abs(Math.Sin(phase)) * 5, pivot: 24, cape: true);
        foreach (var face in faces.OrderBy(f => f.Depth))
        {
            using var transform = dc.PushTransform(face.Position);
            dc.DrawImage(face.Texture, face.UV, new Rect(0, 0, 1, 1));
            if (face.Shade > 0) dc.FillRectangle(new SolidColorBrush(Colors.Black, face.Shade), new Rect(0, 0, 1, 1));
        }
    }
}
