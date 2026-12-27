// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendSceneHitTest(nint hwnd, int message, nint wParam, nint lParam);

    private static nint SceneHit(FrameworkElement element, Point position)
    {
        var source = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(element);
        var point = element.PointToScreen(position);
        int x = checked((short)Math.Round(point.X)), y = checked((short)Math.Round(point.Y));
        return SendSceneHitTest(source.Handle, 0x84, 0, (y << 16) | (x & 0xffff));
    }

    // The real window and materials run inside the existing single-use, profile-guarded facade.
    [ThreadStatic] private static ImageSource? _sceneForge;
    private static Func<GlassLauncherViewState> SceneState(FormMain window)
    {
        var skin = new BitmapImage(new Uri("pack://application:,,,/LivingPCL;component/Images/Skins/Steve.png"));
        var avatar = GlassShellRuntime.ComposeAccountAvatar(
            new CroppedBitmap(skin, new Int32Rect(8, 8, 8, 8)),
            new CroppedBitmap(skin, new Int32Rect(40, 8, 8, 8)));
        return () => new GlassLauncherViewState {
            IsHome = window.PageCurrent.Page == FormMain.PageType.Launch,
            SelectedNavigationId = (int)(window.GlassContextOrigin ?? window.PageCurrent.Page),
            CanGoBack = window.PageCurrent.Page == FormMain.PageType.ResourceDetail,
            PageTitle = window.PageCurrent.Page switch {
                FormMain.PageType.Setup when window.GlassSettingsSubPage == FormMain.PageSubType.SetupUpdate => "更新",
                FormMain.PageType.Setup => "个性化", FormMain.PageType.Download => "游戏安装",
                FormMain.PageType.ResourceDetail => window.GlassPageTitle, FormMain.PageType.Other => "关于与鸣谢", _ => ""
            },
            AccountName = "Steve", AccountMethod = "离线登录", AccountAvatar = avatar,
            HasInstance = true, InstanceIcon = _sceneForge,
            InstanceName = _sceneForge != null ? "26.3-Forge_66.1.9" : _sceneRecent ? "Fabulously Optimized" : "Minecraft 1.21.4",
            InstanceDescription = _sceneForge != null ? "正式版 26.3，Forge 66.1.9" : "Fabric 0.16.10 · Java 21",
            RecentWorldAvailable = _sceneRecent, RecentWorldName = _sceneRecent ? "新的世界" : "",
            RecentWorldDetail = _sceneRecent ? "今天 12:39" : "",
            CanLaunch = true, DependencyCheckEnabled = true, AutoFillEnabled = true,
            UseDarkText = !ModTheme.IsDarkTheme
        };
    }

    private static void ConfigureScenePreview(FormMain window, GlassLauncherView view, object integration)
    {
        // IsolatePreviewActions has already removed the launch, account and navigation services.
        // Never call EndProgram on a user-owned launcher or write preferences outside the fixture.
        view.CloseRequested -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), integration, Native.Method(integration.GetType(), "OnClose"));
        view.ThemeToggleRequested -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), integration, Native.Method(integration.GetType(), "OnThemeToggle"));
        object runtime = Native.Get(integration, "_runtime")!;
        view.ShowLaunchLogChanged -= (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), runtime, Native.Method(runtime.GetType(), "OnShowLaunchLogChanged"));
        view.CloseRequested += (_, _) => window.Close();
        view.ThemeToggleRequested += (_, _) => {
            Native.Cache("UiLauncherColorMode", ModTheme.IsDarkTheme ? 0 : 1);
            Native.Static("PCL.ModSecret", "ThemeRefresh", 0);
            Refresh(window);
        };
        view.NavigationRequested += page => {
            if (page == (int)FormMain.PageType.Setup)
                window.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUI);
            else if (page == (int)FormMain.PageType.Launch)
                window.PageChange(FormMain.PageType.Launch);
            else if (page == (int)FormMain.PageType.Music)
                window.PageChange(FormMain.PageType.Music);
            else return;
            Refresh(window);
        };
        // Preview-only controls can show hover feedback but cannot perform file, game or login actions.
        view.SetAccountContent(new TextBlock { Text = "Steve · 离线登录", Margin = new Thickness(16) });
        Part<Button>(view, "LaunchButton").ToolTip = "预览窗口不会启动游戏";
        Part<FrameworkElement>(view, "SidebarScroller").IsHitTestVisible = false;
        Part<FrameworkElement>(view, "WorkspaceSurface").IsHitTestVisible = false;
        window.PreviewKeyDown += (_, e) => {
            if (e.Key == Key.Escape && window.PageCurrent.Page == FormMain.PageType.Setup)
                Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (e.Key != Key.System) e.Handled = true;
        };
    }

    // Exercise the vectorized row loop, a short tail and a strided crop on the
    // same pattern. Both the visible picture and its frosted image must agree.
    private static void CheckSceneFrameFormats(Action<string> log)
    {
        const int width = 45, height = 35, stride = (width + 12) * 4;
        var bgra = new byte[width * height * 4];
        var web = new byte[bgra.Length];
        var video = new byte[stride * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) {
                int p = (y * width + x) * 4, q = ((height - y - 1) * width + x) * 4;
                bgra[p] = web[q + 2] = (byte)(x * 5);
                bgra[p + 1] = web[q + 1] = (byte)(x + y);
                bgra[p + 2] = web[q] = (byte)(y * 7);
                bgra[p + 3] = web[q + 3] = 255;
                bgra.AsSpan(p, 4).CopyTo(video.AsSpan(y * stride + (x + 4) * 4));
            }
        var size = new Size(width, height);
        var frames = new SceneWallpaperFrames(width, height);
        var frost = (BitmapSource)((ImageDrawing)frames.FrostedSource.Drawing).ImageSource;
        byte[] Read(BitmapSource bitmap) {
            var data = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(data, bitmap.PixelWidth * 4, 0);
            return data;
        }
        Native.Check(frames.TryPresent(bgra, size, 0, () => { }), "Reference frame was rejected.");
        var reference = Read(frost);
        foreach (bool webGL in new[] { true, false }) {
            var output = new SceneWallpaperFrames(width, height);
            bool drawn = webGL ? output.TryPresentWebGL(web, size, 0, () => { }) :
                output.TryPresentVideo(video.AsSpan(16), stride, size, () => { });
            Native.Check(drawn && Read((BitmapSource)output.BaseFrame).SequenceEqual(bgra) &&
                Read((BitmapSource)((ImageDrawing)output.FrostedSource.Drawing).ImageSource).SequenceEqual(reference),
                $"Scene frame orientation, channel order, stride or frost mismatch: webGL={webGL}.");
        }
        log("PASS WebGL and native video pixel parity, including unaligned tail and frosted sample.");
    }

    // Track a white square against black through the actual 1/5-resolution frosted bitmap.
    private static void CheckFrostMotion(Action<string> log)
    {
        CheckSceneFrameFormats(log);
        var frames = new SceneWallpaperFrames(400, 300);
        var black = new byte[400 * 300 * 4];
        var white = BitmapSource.Create(20, 20, 96, 96, PixelFormats.Pbgra32, null,
            Enumerable.Repeat((byte)255, 20 * 20 * 4).ToArray(), 20 * 4);
        var plane = frames.AddPlane(white, new Rect(.375, 1d / 3, .25, 1d / 3));
        var frost = (BitmapSource)((ImageDrawing)frames.FrostedSource.Drawing).ImageSource;
        int w = frost.PixelWidth, h = frost.PixelHeight;
        var pixels = new byte[w * h * 4];

        Point Centroid(double offset, bool newVideoFrame = true)
        {
            void Move() => plane.Rect = new Rect(150 + offset, 100 - offset, 100, 100);
            bool updated = newVideoFrame
                ? frames.TryPresent(black, new Size(400, 300), 0, Move)
                : frames.TryPresentLayers(new Size(400, 300), 0, Move);
            Native.Check(updated, "Frost frame was dropped.");
            frost.CopyPixels(pixels, w * 4, 0);
            double mass = 0, mx = 0, my = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    int weight = pixels[(y * w + x) * 4];
                    mass += weight;
                    mx += (x + .5) * weight;
                    my += (y + .5) * weight;
                }
            Native.Check(mass > 0, "Missing plane in frosted frame.");
            return new Point(mx / mass, my / mass);
        }

        bool smooth = true;
        foreach (double scale in new[] { 1d, .8 }) {
            frames.SetPlaneScale(scale);
            const int steps = 20;
            double expected = 1.25 * scale / 5, peakError = 0;
            var first = Centroid(.375);
            var previous = first;
            for (int i = 1; i <= steps; i++) {
                var current = Centroid(.375 + 1.25 * i, newVideoFrame: i % 2 == 0);
                var delta = current - previous;
                peakError = Math.Max(peakError, Math.Max(Math.Abs(delta.X - expected), Math.Abs(delta.Y + expected)));
                previous = current;
            }
            var travel = previous - first;
            log($"frost motion scale={scale:F2} peakStepError={peakError:F3} travel=({travel.X:F3},{travel.Y:F3}) frost px");
            smooth &= peakError < .04 && Math.Abs(travel.X - steps * expected) < .1 && Math.Abs(travel.Y + steps * expected) < .1;
        }
        Native.Check(smooth, "Frosted motion jumped or drifted away from the sharp plane.");
    }

    // Sample the live material behind the launch button. Count distinct pixel
    // changes while the WebView frame number is unchanged, not just timer ticks.
    private static void CheckLiveFrost(GlassSurface card, Image image, Action<string> log)
    {
        var source = (DrawingImage)card.WallpaperSource!;
        var bitmap = (BitmapSource)((ImageDrawing)source.Drawing).ImageSource;
        var center = card.TranslatePoint(new Point(card.ActualWidth * .6, card.ActualHeight * .8), image);
        double scale = Math.Max(image.ActualWidth / bitmap.PixelWidth, image.ActualHeight / bitmap.PixelHeight);
        var area = new Int32Rect(
            (int)((center.X - image.ActualWidth / 2) / scale + bitmap.PixelWidth / 2) - 19,
            (int)((center.Y - image.ActualHeight / 2) / scale + bitmap.PixelHeight / 2) - 10, 38, 20);
        var last = new byte[area.Width * area.Height * 4];
        var next = new byte[last.Length];
        bitmap.CopyPixels(area, last, area.Width * 4, 0);
        int first = NeuroSceneOptions.Frames, video = first, changes = 0, between = 0, ticks = 0;
        TimeSpan previous = TimeSpan.MinValue;
        void Sample(object? sender, EventArgs e)
        {
            if (e is not RenderingEventArgs frame || previous == frame.RenderingTime) return;
            previous = frame.RenderingTime;
            ticks++;
            bitmap.CopyPixels(area, next, area.Width * 4, 0);
            if (!next.AsSpan().SequenceEqual(last)) {
                changes++;
                if (video == NeuroSceneOptions.Frames) between++;
            }
            (last, next) = (next, last);
            video = NeuroSceneOptions.Frames;
        }
        NeuroSceneOptions.PushPointer(.1, .2);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        CompositionTarget.Rendering += Sample;
        try {
            VisualAssetChecks.Observe(550);
            NeuroSceneOptions.PushPointer(.9, .8);
            VisualAssetChecks.Observe(550);
        } finally {
            CompositionTarget.Rendering -= Sample;
            NeuroSceneOptions.PushPointer(.5, .5);
        }
        log($"Launch card frost: elapsedMs={timer.ElapsedMilliseconds} ticks={ticks} video={video - first} changed={changes} betweenVideoFrames={between}.");
        Native.Check(changes > 1 && (ticks <= (video - first) * 1.5 || between > 0),
            "The launch card did not update its frost between available video frames.");
    }

    private static void WaitForScreenEntrance(Action<string> capture, Action<string> log, string shot)
    {
        var screen = (Panel)((Panel)NeuroSceneOptions.FloatingContent!).Children[0];
        var faces = screen.Children.OfType<Image>().Select(item => item.Source).OfType<DrawingImage>()
            .Select(image => (DrawingGroup)image.Drawing).Select(group =>
                (Group: group, Face: group.Children.OfType<ImageDrawing>().Single())).ToArray();
        Native.Check(faces.Length == 15, $"Expected 15 independent windows, got {faces.Length}.");
        int Started() => faces.Count(item => item.Face.Rect.Width > .01);
        int Arrived() => faces.Count(item => item.Face.Rect.Width >= item.Group.Bounds.Width - .01);
        int initial = Started();
        if (initial < faces.Length) {
            VisualAssetChecks.Pump(() => Started() >= 7, "staggered wallpaper windows");
            log($"Window entrance: {Started()} emerging, {Arrived()} at rest.");
            capture(shot);
        }
        VisualAssetChecks.Pump(() => Arrived() == faces.Length, "all wallpaper windows settled", 4500);
        log($"PASS {faces.Length} individual windows settled for {shot}.");
    }

    private static void RunScenePreview(FormMain window, GlassLauncherView view, bool interactive, PCLLF.Presentation.Controls.WindowResizer resizer)
    {
        string? output = Environment.GetEnvironmentVariable("PCLLF_NEURO_EVIDENCE");
        if (!string.IsNullOrEmpty(output)) Directory.CreateDirectory(output);
        var notes = new List<string>();
        void Log(string value)
        {
            Console.WriteLine(value);
            notes.Add(value);
            if (!string.IsNullOrEmpty(output)) File.WriteAllLines(Path.Combine(output, "neuro-preview.txt"), notes);
        }

        if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2" &&
            Environment.GetEnvironmentVariable("PCLLF_NEURO_RESIZE_PROBE") != "1")
            CheckFrostMotion(Log);

        bool packed = !interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_PACKED_PREVIEW") == "1";
        if (packed) CheckPackedIsolation(window, Log);
        var surface = (FrameworkElement)window.Content;
        var root = NeuroSceneOptions.Workbench ?? throw new InvalidOperationException("No scene workbench.");
        var inset = NeuroSceneOptions.WorkbenchInset;
        void SetSize(double width, double height)
        {
            window.Width = width + inset.Left + inset.Right;
            window.Height = height + inset.Top + inset.Bottom;
            window.UpdateLayout();
            Native.Check(Math.Abs(root.ActualWidth - width) < 2 && Math.Abs(root.ActualHeight - height) < 2,
                $"Unexpected workbench bounds {root.RenderSize} for {width}x{height}.");
        }

        Rect WorkbenchBounds() => root.TransformToAncestor(surface).TransformBounds(new Rect(root.RenderSize));
        void CheckFloating(string reason)
        {
            VisualAssetChecks.Pump(() => NeuroSceneOptions.FloatingVisible &&
                NeuroSceneOptions.FloatingContent is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 },
                "floating wallpaper " + reason, 5000);
            var content = NeuroSceneOptions.FloatingContent!;
            var bounds = content.TransformToAncestor(surface).TransformBounds(new Rect(content.RenderSize));
            Native.Check(ReferenceEquals(Window.GetWindow(content), window) && !content.IsHitTestVisible &&
                ReferenceEquals(PresentationSource.FromVisual(content), PresentationSource.FromVisual(view)),
                "The workbench and non-interactive floating tiles must share one HWND.");
            Native.Check(!bounds.IsEmpty && !WorkbenchBounds().Contains(bounds),
                "The floating wallpaper did not extend beyond the workbench.");
            Log($"Floating {reason}: bounds={bounds}, hitTest={content.IsHitTestVisible}.");
        }

        void CheckControlsFrost()
        {
            var caption = Part<Canvas>(view, "WindowControlsWallpaperFrost");
            var bounds = caption.TransformToAncestor(surface).TransformBounds(new Rect(caption.RenderSize));
            var integration = Native.Get(window, "glassShell")!;
            var mapped = (IReadOnlyList<GlassWindowRegion>)Native.Call(integration.GetType(), "BackdropRegions",
                integration, surface.RenderSize, view.GetSurfaceRegions())!;
            Native.Check(mapped.Any(r => (r.Bounds.TopLeft - bounds.TopLeft).Length < 1 &&
                (r.Bounds.BottomRight - bounds.BottomRight).Length < 1), "Desktop blur missed the caption bounds.");

            // The backdrop HWND is absent in the fixture. Put a marker only in
            // the artwork outside the body and read the actual blurred WPF strip.
            var tiles = (Panel)((Panel)NeuroSceneOptions.FloatingContent!).Children[0];
            var origin = caption.TranslatePoint(new Point(), tiles);
            int w = (int)caption.ActualWidth, h = (int)caption.ActualHeight;
            var marker = new Border { Width = w + 40, Height = h + 40, IsHitTestVisible = false };
            var cut = new RectangleGeometry(new Rect(0, 0, w + 40, h + 40));
            var body = Part<Border>(view, "BodyFrame");
            var bodyBox = body.TransformToVisual(caption).TransformBounds(new Rect(body.RenderSize));
            bodyBox.Offset(20, 20);
            marker.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, cut, new RectangleGeometry(bodyBox));
            Canvas.SetLeft(marker, origin.X - 20);
            Canvas.SetTop(marker, origin.Y - 20);
            byte[] Read(Brush color)
            {
                marker.Background = color;
                window.UpdateLayout();
                var layer = new DrawingVisual();
                using (var context = layer.RenderOpen()) {
                    var brush = new VisualBrush(caption) { ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = new Rect(caption.RenderSize), Stretch = Stretch.Fill };
                    context.DrawRectangle(brush, null, new Rect(caption.RenderSize));
                }
                var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(layer);
                var pixels = new byte[w * h * 4];
                bitmap.CopyPixels(pixels, w * 4, 0);
                return pixels;
            }
            tiles.Children.Add(marker);
            try {
                var dark = Read(Brushes.Black);
                var green = Read(Brushes.Lime);
                int Delta(int x, int y) => green[(y * w + x) * 4 + 1] - dark[(y * w + x) * 4 + 1];
                int top = Delta(w / 2, 4), right = Delta(w - 5, h / 2), inner = Delta(w / 2, h - 5);
                Log($"Controls frost outside the body: top={top}, right={right}, inside={inner}.");
                Native.Check(top > 20 && right > 20 && Math.Abs(inner) < 5,
                    "Caption failed to sample only the overhanging part of the artwork.");
            } finally {
                tiles.Children.Remove(marker);
                window.UpdateLayout();
            }
        }

        int restingOutside = 0;
        var unbalanced = new List<string>();
        void Capture(string name)
        {
            bool measureSides = name is "neuro-preview" or "neuro-small" or "neuro-small-center" or "neuro-settings" or
                "neuro-tall" or "neuro-wide" or "neuro-ultrawide" or "neuro-pointer-left" or "neuro-pointer";
            bool verify = !interactive && (measureSides || name is "neuro-alt" or "neuro-return" or "neuro-after-resize" or
                "neuro-during-resize" or "neuro-rail-hover" or "neuro-rail-restored" or "neuro-after-navigation" or "neuro-dialog");
            if (!verify && string.IsNullOrEmpty(output)) return;
            window.UpdateLayout();
            Rect main = WorkbenchBounds();
            var floating = NeuroSceneOptions.FloatingVisible ? NeuroSceneOptions.FloatingContent : null;
            RenderTargetBitmap Bitmap() => new((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight),
                96, 96, PixelFormats.Pbgra32);

            // The screenshot is the real, single WPF presentation. Never reconstruct the
            // visible scene by aligning and combining two independent test images.
            var actual = Bitmap();
            actual.Render(surface);
            if (!string.IsNullOrEmpty(output)) VisualAssetChecks.Save(actual, Path.Combine(output, name + ".png"));
            if (!verify) return;
            if (floating is null) throw new InvalidOperationException("Missing floating artwork.");

            // Isolate each child only to measure coverage. Its transform is taken
            // from the live visual tree and clipped to the outer client rectangle.
            RenderTargetBitmap ChildMask(FrameworkElement element)
            {
                // RenderTargetBitmap includes the element's own placement.
                var pixels = Bitmap();
                pixels.Render(element);
                return pixels;
            }
            var layer = ChildMask(floating);
            if (name == "neuro-preview" && !string.IsNullOrEmpty(output)) {
                VisualAssetChecks.Save(ChildMask(root), Path.Combine(output, "neuro-base.png"));
                VisualAssetChecks.Save(layer, Path.Combine(output, "neuro-overlay.png"));
            }
            int stride = layer.PixelWidth * 4, outside = 0, railPixels = 0, overlap = 0;
            byte[] rgba = new byte[stride * layer.PixelHeight];
            Point? overflowPoint = null;
            actual.CopyPixels(rgba, stride, 0);
            for (int row = 0; row < layer.PixelHeight; row++)
                for (int col = 0; col < layer.PixelWidth; col++) {
                    if (col >= main.Left && col < main.Right && row >= main.Top && row < main.Bottom) continue;
                    byte alpha = rgba[row * stride + col * 4 + 3];
                    if (alpha > 16) outside++;
                    if (alpha >= 240 && col > main.Right + 10) overflowPoint ??= new Point(col + .5, row + .5);
                }

            layer.CopyPixels(rgba, stride, 0);
            if (name == "neuro-dialog") {
                // Render the same pose with the outside veil disabled. Compare
                // brightness and detail separately so a dark tint alone cannot pass.
                var veil = ((Panel)floating).Children.OfType<Grid>().Single();
                Native.Check(veil.IsVisible, "Missing modal frost on the outer tiles.");
                byte[] clear = new byte[rgba.Length];
                veil.Opacity = 0;
                try { ChildMask(floating).CopyPixels(clear, stride, 0); }
                finally { veil.Opacity = 1; }
                long before = 0, after = 0, edgesBefore = 0, edgesAfter = 0;
                int spill = 0;
                for (int y = 0; y < layer.PixelHeight; y++)
                    for (int x = 1; x < layer.PixelWidth; x++) {
                        if (main.Contains(x, y)) continue;
                        int i = y * stride + x * 4;
                        if (clear[i + 3] == 0 && rgba[i + 3] > 8) spill++;
                        if (clear[i + 3] < 250 || clear[i - 1] < 250) continue;
                        before += clear[i + 1];
                        after += rgba[i + 1];
                        edgesBefore += Math.Abs(clear[i + 1] - clear[i - 3]);
                        edgesAfter += Math.Abs(rgba[i + 1] - rgba[i - 3]);
                    }
                Log($"Outer modal frost: brightness={(double)after / before:F2}, relative detail={(double)edgesAfter * before / edgesBefore / after:F2}, spill={spill}.");
                Native.Check(before > 0 && after < before * .95 && edgesAfter * (double)before < edgesBefore * (double)after * .9 && spill == 0,
                    "Outer artwork did not blur and dim inside its silhouette.");
            }
            // GetSurfaceRegions orders the rail first, then the workbench body, caption,
            // account avatar and optional panels. Only the rail admits visible artwork.
            // The body edge has a narrow join with the external artwork. Its interior
            // (including the launch card and mode selector) must stay fully uncovered.
            const int railIndex = 0, bodyIndex = 1;
            var regions = view.GetSurfaceRegions();
            Native.Check(regions.Count >= 4, "Expected a settled workbench and navigation rail.");
            var transform = view.TransformToAncestor(surface);
            if (measureSides) {
                // The 96-DPI mask maps one pixel to one DIP. Measure the painted tile
                // edges below the characters, excluding any transparent canvas padding.
                var railBox = transform.TransformBounds(regions[railIndex].Bounds);
                var bodyBox = transform.TransformBounds(regions[bodyIndex].Bounds);
                int first = Math.Max(0, (int)Math.Ceiling(bodyBox.Top + bodyBox.Height * .40));
                int end = Math.Min(layer.PixelHeight, (int)bodyBox.Bottom);
                int leftmost = (int)Math.Ceiling(railBox.Left), rightmost = (int)bodyBox.Right;
                for (int y = first; y < end; y++) {
                    int alpha = y * stride + 3;
                    for (int x = 0; x < leftmost; x++)
                        if (rgba[alpha + x * 4] > 16) { leftmost = x; break; }
                    for (int x = layer.PixelWidth - 1; x >= rightmost; x--)
                        if (rgba[alpha + x * 4] > 16) { rightmost = x + 1; break; }
                }
                double left = Math.Max(0, railBox.Left - leftmost), right = Math.Max(0, rightmost - bodyBox.Right);
                double delta = Math.Abs(left - right);
                double limit = Math.Abs(NeuroSceneOptions.PointerX - .5) < .01 ? 8 : 34;
                Log(FormattableString.Invariant($"{name} tile overhang: left={left:F1} right={right:F1} delta={delta:F1} limit={limit} DIP pointerX={NeuroSceneOptions.PointerX:F2}."));
                bool wide = name is "neuro-wide" or "neuro-ultrawide";
                if (delta > limit || (!wide && Math.Min(left, right) < 1))
                    unbalanced.Add($"{name} ({left:F1}/{right:F1} DIP)");
            }
            for (int index = 0; index < regions.Count; index++) {
                var region = regions[index];
                if (region.Bounds.IsEmpty) continue;
                Rect area = transform.TransformBounds(region.Bounds);
                area.Intersect(new Rect(0, 0, layer.PixelWidth, layer.PixelHeight));
                if (area.IsEmpty) continue;
                double inset = index == bodyIndex ? 6 : 2;
                area.Inflate(-inset, -inset);
                if (area.IsEmpty) continue;
                double radius = Math.Max(0, region.CornerRadius - inset);
                for (int row = (int)Math.Ceiling(area.Top); row < (int)area.Bottom; row++)
                    for (int col = (int)Math.Ceiling(area.Left); col < (int)area.Right; col++) {
                        byte alpha = rgba[row * stride + col * 4 + 3];
                        if (alpha == 0) continue;
                        double dx = Math.Max(0, radius - Math.Min(col + .5 - area.Left, area.Right - col - .5));
                        double dy = Math.Max(0, radius - Math.Min(row + .5 - area.Top, area.Bottom - row - .5));
                        if (dx * dx + dy * dy > radius * radius) continue;
                        if (index != railIndex) overlap++;
                        else if (alpha > 16) railPixels++;
                    }
            }
            Log($"{name}: {layer.PixelWidth}x{layer.PixelHeight}, outside pixels={outside}, above rail={railPixels}, above protected surfaces={overlap}.");
            for (int row = 0; row < layer.PixelHeight; row++)
                Native.Check(rgba[row * stride + 3] == 0 && rgba[(row + 1) * stride - 1] == 0,
                    "Visible scene tiles were clipped at the outer window edge.");
            Native.Check(outside > 0, "Floating wallpaper has no visible pixels beyond the launcher.");
            if (name == "neuro-preview") {
                Native.Check(railPixels > 0, "Floating wallpaper was clipped at the left navigation rail.");
                restingOutside = outside;
                Native.Check(overflowPoint is Point point && SceneHit(surface, point) == -1,
                    "Painted overflow must return HTTRANSPARENT.");
                var launch = Part<Button>(view, "LaunchButton");
                Native.Check(SceneHit(launch, new Point(launch.ActualWidth / 2, launch.ActualHeight / 2)) == 1,
                    "The launch control lost its native client hit area.");
                Log("PASS actual WM_NCHITTEST on visible artwork and launch control.");
                Rect body = transform.TransformBounds(regions[bodyIndex].Bounds);
                int Solid(double left, double top, double width, double height) {
                    int result = 0;
                    for (int j = Math.Max(0, (int)top); j < Math.Min(layer.PixelHeight, top + height); j++)
                        for (int i = Math.Max(0, (int)left); i < Math.Min(layer.PixelWidth, left + width); i++)
                            if (rgba[j * stride + 4 * i + 3] >= 225) result++;
                    return result;
                }
                int topJoin = Solid(body.Left + .22 * body.Width, body.Top, .35 * body.Width, 2);
                int rightJoin = Solid(body.Right - 2, body.Top + .67 * body.Height, 2, .27 * body.Height);
                int evil = Solid(body.Right + 5, body.Top + 100, 95, 135);
                // Test the entire top-left area and bottom lock for partially
                // transparent fringe as well as opaque pixels on the desktop.
                int strayHair = 0;
                for (int j = 0; j < layer.PixelHeight; j++)
                    for (int i = 0; i < layer.PixelWidth; i++) {
                        if (rgba[j * stride + 4 * i + 3] == 0) continue;
                        bool left = i < body.Left - 3 && j < body.Top + body.Height * .38;
                        bool bottom = i > body.Left + 105 && i < body.Left + 305 && j > body.Bottom + 2;
                        if (left || bottom) strayHair++;
                    }
                int bottomTile = Solid(body.Left - 47, body.Bottom - 80, 44, 38);
                Log($"Opaque rim pixels top={topJoin} right={rightJoin}, Evil={evil}, hair fringe={strayHair}, lower left tile={bottomTile}.");
                Native.Check(topJoin > 75 && rightJoin > 65, "An outer tile left the window border exposed.");
                Native.Check(strayHair == 0, "Unexpected video cutout outside the left or bottom rim.");
                Native.Check(evil > 1200 && bottomTile > 300,
                    "Missing Evil or baked lower-left screen outside the workbench.");
            }
            if (name is "neuro-rail-hover" or "neuro-rail-restored") {
                Native.Check(outside > restingOutside / 2, "Hover hid artwork that did not overlap the rail.");
                Native.Check(name == "neuro-rail-hover" ? railPixels == 0 : railPixels > 0,
                    "The rail did not uncover and restore its own overlap.");
            }
            if (name == "neuro-ultrawide") {
                Rect body = transform.TransformBounds(regions[bodyIndex].Bounds);
                int bow = 0, detached = 0;
                for (int row = 0; row < layer.PixelHeight; row++)
                    for (int col = 0; col < layer.PixelWidth; col++) {
                        if (rgba[row * stride + col * 4 + 3] < 16) continue;
                        if (row < body.Top - 2 && col < body.Left + 180) bow++;
                        if (row < body.Top - 100 || row > body.Bottom + 115) detached++;
                    }
                Log($"Ultrawide clipped bow pixels={bow}, remote tiles={detached}.");
                Native.Check(bow == 0 && detached == 0, "Stray hair or detached windows above/below the wide viewport.");
            }
            Native.Check(overlap == 0, "Floating wallpaper obscured the workbench, caption, avatar or another protected panel.");
        }

        void CheckRailTransition()
        {
            var rail = Part<FrameworkElement>(view, "NavigationSurface");
            var floating = NeuroSceneOptions.FloatingContent!;
            // Measure just the pixels crossing the rail, excluding its rounded edge.
            double Alpha()
            {
                var artHost = (FrameworkElement)VisualTreeHelper.GetParent(floating);
                Rect crop = rail.TransformToVisual(artHost).TransformBounds(new Rect(rail.RenderSize));
                crop.Inflate(-12, -12);
                var layer = new DrawingVisual();
                using (var context = layer.RenderOpen()) {
                    var brush = new VisualBrush(artHost) {
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = crop,
                        Stretch = Stretch.Fill
                    };
                    context.DrawRectangle(brush, null, new Rect(crop.Size));
                }
                var bitmap = new RenderTargetBitmap((int)crop.Width, (int)crop.Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(layer);
                byte[] pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                int sum = 0;
                for (int i = 3; i < pixels.Length; i += 4) sum += pixels[i];
                return sum / 255d;
            }

            // A moving tile may triple its rail coverage between enter and leave.
            // Sample the fade value in the same frame as its visible pixels. Do
            // not force an expensive readback on every tick of a 200 ms fade.
            var front = ((Panel)floating).Children.OfType<Border>().Single(b => b.OpacityMask is null);
            double full = Alpha();
            Native.Check(full > 10, "No resting pixels over the rail.");
            foreach (bool enter in new[] { true, false }) {
                rail.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) {
                    RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
                });
                var timer = System.Diagnostics.Stopwatch.StartNew();
                double intermediate = 0, opacity = 0;
                while (timer.ElapsedMilliseconds < 450) {
                    VisualAssetChecks.Observe(12);
                    if (!front.IsVisible || front.Opacity is <= .05 or >= .95) continue;
                    opacity = front.Opacity;
                    intermediate = Alpha();
                    if (intermediate > 0) break;
                }
                if (timer.ElapsedMilliseconds < 450) VisualAssetChecks.Observe(450 - (int)timer.ElapsedMilliseconds);
                double final = Alpha();
                Log($"Rail {(enter ? "enter" : "leave")}: full={full:F0}, intermediate={intermediate:F0} at {opacity:F2}, final={final:F0}.");
                Native.Check(intermediate > 0 && opacity is > .05 and < .95,
                    "The rail overlap switched abruptly without an intermediate fade.");
                Native.Check(enter ? final < 1 : final > 10, "The artwork did not finish changing rail depth.");
                Capture(enter ? "neuro-rail-hover" : "neuro-rail-restored");
            }
        }

        var life = new DispatcherFrame();
        window.Closed += (_, _) => life.Continue = false;
        if (interactive) window.Activate();
        window.UpdateLayout();
        Refresh(window);
        var image = Part<Image>(view, "WallpaperImage");
        var card = Part<GlassSurface>(view, "SecondarySurface");
        try {
            VisualAssetChecks.Pump(() => !life.Continue || NeuroSceneOptions.Error.Length != 0 || NeuroSceneOptions.Frames >= 4 &&
                image.Source is not null && image.IsVisible, "first wallpaper frames", 30000);
            if (!life.Continue) return;
            Native.Check(NeuroSceneOptions.Error.Length == 0, NeuroSceneOptions.Error);
            Log($"Scene source video={NeuroSceneOptions.VideoWidth}x{NeuroSceneOptions.VideoHeight}");
            int start = NeuroSceneOptions.Frames;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            VisualAssetChecks.Observe(1100);
            if (!life.Continue) return;
            Native.Check(NeuroSceneOptions.Error.Length == 0, NeuroSceneOptions.Error);
            int frames = NeuroSceneOptions.Frames - start;
            var bounds = card.TransformToAncestor(root).TransformBounds(new Rect(card.RenderSize));
            Log(FormattableString.Invariant($"Window={root.ActualWidth:F0}x{root.ActualHeight:F0} card={bounds} blur={card.BlurRadius} transparency={card.IsTransparencyActive} material={card.WallpaperSource?.GetType().Name} source={image.Source?.GetType().Name} frames={frames} elapsedMs={timer.ElapsedMilliseconds}"));
            if (!interactive) {
                Native.Check(Math.Abs(root.ActualWidth - 1152) < 2 && Math.Abs(root.ActualHeight - 720) < 2,
                    $"Unexpected initial workbench size: {root.RenderSize}.");
                CheckFloating("on home");
            }
            if (packed) {
                CheckNeuroPacked(window, view, SetSize, Capture, Log);
                return;
            }
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_RESIZE_PROBE") == "1") {
                CheckSceneMove(window, Log);
                for (int pass = 1; pass <= 4; pass++) {
                    Log($"Top-left resize pass {pass}");
                    MeasureSceneResize(window, resizer, Log, pass == 1 ? () => Capture("neuro-during-resize") : null);
                    CheckFloating("after grip release");
                }
                Capture("neuro-after-resize");
                return;
            }
            CompanionProbe? companions = null;
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_GUIDE_PREVIEW") == "1") {
                CheckNeuroGuide(window, view, SetSize, Capture, Log);
                return;
            }
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_INSTANCE_PREVIEW") == "1") {
                CheckNeuroMusic(window, view, SetSize, Capture, Log);
                return;
            }
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_MUSIC_PREVIEW") == "1") {
                LaunchLogChecks.CheckNeuroLaunchLog(window, output, Log);
                CheckNeuroUpdate(window, view, SetSize, Capture, Log);
                CheckNeuroCredits(window, view, Capture, Log, SetSize);
                CheckNeuroMusic(window, view, SetSize, Capture, Log);
                return;
            }
            if (!interactive && Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2") {
                // Exercise game sleep while the offscreen host is still inactive,
                // before any control takes keyboard focus or shows a dialog.
                CheckNeuroSleep(window, view, card, image, CheckFloating, CheckControlsFrost, Log);
                CheckNeuroIntro(window, view, output, Log);
                CheckFloating("after opening");
                WaitForScreenEntrance(Capture, Log, "neuro-screens-opening");
                if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "NeuroScene", "Companions"))) {
                    companions = new CompanionProbe(window, view, Log);
                }
            }
            Capture("neuro-preview");
            if (!interactive) {
                CheckNeuroVersionIcons(view, output, Log);
                CheckSceneChrome(view, surface, true, Log, Capture);
                CheckNeuroDrag(view, Log);
                CheckRecentLaunchCard(window, view, surface, Capture, Log);
                try {
                    _sceneForge = GlassInstallRow.MinecraftIcon(ModBase.PathImage + "Blocks/Anvil.png");
                    Refresh(window);
                    VisualAssetChecks.Observe(350);
                    Native.Check(_sceneForge is DrawingImage && ReferenceEquals(Part<Image>(view, "InstanceImage").Source, _sceneForge),
                        "The homepage lost the automatic Forge icon.");
                    Capture("neuro-forge");
                } finally {
                    _sceneForge = null;
                    Refresh(window);
                    VisualAssetChecks.Observe(250);
                }
                companions?.CheckInteractions(Capture);
                Native.Check(frames > 1 && image.Source is DrawingImage, "The preview did not display a moving scene.");
                Native.Check(bounds.Left > root.ActualWidth * .5 && bounds.Right <= root.ActualWidth, "Launch panel not on right.");
                Native.Check(card.IsTransparencyActive && card.WallpaperSource != null && card.BlurRadius > 0,
                    "The launch panel did not inherit a live glass material.");
                CheckControlsFrost();
                CheckLiveFrost(card, image, Log);
                CheckRailTransition();
                var rail = Part<GlassSurface>(view, "NavigationSurface");
                var viewport = Part<FrameworkElement>(view, "WallpaperViewport");
                Rect ScreenBounds(FrameworkElement part) =>
                    part.TransformToAncestor(surface).TransformBounds(new Rect(part.RenderSize));
                var beforeRail = ScreenBounds(rail);
                var beforeViewport = ScreenBounds(viewport);
                var beforeCard = ScreenBounds(card);
                var railToggle = Part<Button>(view, "RailToggleButton");
                railToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Observe(1100);
                var expanded = ScreenBounds(rail);
                Log($"Rail {beforeRail} -> {expanded}; viewport {beforeViewport} -> {ScreenBounds(viewport)}.");
                Native.Check(expanded.Left < beforeRail.Left - 90 && Math.Abs(expanded.Right - beforeRail.Right) < 1 &&
                    ScreenBounds(viewport) == beforeViewport && ScreenBounds(card) == beforeCard,
                    "Rail expansion must go left without pushing the wallpaper or the launch card.");
                Capture("neuro-rail-expanded");
                var railPhoto = (Image)Native.Get(view, "_railPhoto")!;
                Rect toggleBounds = ScreenBounds(railToggle);
                Native.Check(railPhoto.IsVisible && ScreenBounds(railPhoto).Bottom + 7 <= toggleBounds.Top &&
                    ScreenBounds(railPhoto).Top >= ScreenBounds(Part<FrameworkElement>(view, "NavigationViewport")).Bottom,
                    $"Rail picture {ScreenBounds(railPhoto)} collides with navigation or toggle {toggleBounds}.");
                rail.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                VisualAssetChecks.Observe(400);
                Capture("neuro-rail-photo");
                CheckRailPhotoTravel(view, surface, false, Capture, Log);
                SetSize(1152, 620);
                VisualAssetChecks.Observe(400);
                Native.Check(!railPhoto.IsVisible && railToggle.IsVisible &&
                    SceneHit(railToggle, new Point(railToggle.ActualWidth / 2, railToggle.ActualHeight / 2)) == 1,
                    "Short rail must reserve space for its toggle and hide the photo.");
                Capture("neuro-rail-short");
                CheckRailPhotoTravel(view, surface, true, Capture, Log);
                SetSize(1152, 720);
                VisualAssetChecks.Observe(400);
                Native.Check(railPhoto.IsVisible && ScreenBounds(railPhoto).Bottom + 7 < ScreenBounds(railToggle).Top,
                    "The rail picture did not return above the toggle after a resize.");
                Log($"PASS rail artwork {ScreenBounds(railPhoto)}, toggle {ScreenBounds(railToggle)}; compact rail hides artwork.");
                rail.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                railToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Observe(1100);
                Native.Check(Math.Abs(ScreenBounds(rail).Left - beforeRail.Left) < 1 && ScreenBounds(viewport) == beforeViewport,
                    "Rail did not restore its original position.");
                void Pointer(double x, double y, bool trackUi = false)
                {
                    int count = NeuroSceneOptions.Frames;
                    NeuroSceneOptions.PushPointer(x, y);
                    VisualAssetChecks.Pump(() => Math.Abs(NeuroSceneOptions.PointerX - x) < .01 &&
                        Math.Abs(NeuroSceneOptions.PointerY - y) < .01 && NeuroSceneOptions.Frames >= count + 3,
                        "wallpaper pointer acknowledgment", 5000);
                    if (trackUi) {
                        // Wallpaper clocks run during navigation, but the UI
                        // camera intentionally waits for the springs to settle.
                        var stable = System.Diagnostics.Stopwatch.StartNew();
                        int frame = NeuroSceneOptions.Frames;
                        VisualAssetChecks.Pump(() => {
                            if (view.IsTransitioning || view.IsAwaitingPageContent || !view.IsEnabled ||
                                !view.IsHitTestVisible || view.IsMouseCaptureWithin ||
                                Mouse.LeftButton != MouseButtonState.Released || Mouse.RightButton != MouseButtonState.Released) {
                                stable.Restart();
                                frame = NeuroSceneOptions.Frames;
                            }
                            return stable.ElapsedMilliseconds >= 350 && NeuroSceneOptions.Frames >= frame + 4;
                        }, "uninterrupted UI parallax sample after page transition", 6500);
                    } else VisualAssetChecks.Observe(350);
                    Log(FormattableString.Invariant($"Pointer=({NeuroSceneOptions.PointerX:F3}, {NeuroSceneOptions.PointerY:F3}) frame={NeuroSceneOptions.Frames}"));
                }
                var movingScreen = ((Panel)NeuroSceneOptions.FloatingContent!).Children.OfType<Panel>()
                    .SelectMany(panel => panel.Children.OfType<Image>()).MinBy(tile => Canvas.GetLeft(tile))!;
                double ScreenX() => movingScreen.TranslatePoint(new Point(), surface).X;
                Pointer(.10, .20, trackUi: true);
                var checkHomeDrift = ObserveNeuroParallax(view, surface, true, Log);
                double leftX = ScreenX();
                Capture("neuro-pointer-left");
                Pointer(.90, .80, trackUi: true);
                checkHomeDrift();
                double travel = leftX - ScreenX();
                Log(FormattableString.Invariant($"Outer screen pointer travel={travel:F2} DIP"));
                Native.Check(travel is > 9 and < 22, "Unexpected outer screen parallax.");
                Capture("neuro-pointer");
                // Track the same image through navigation and the dialog lifecycle. Checking only the
                // final page would miss a brief disappearance or a replaced canvas.
                bool disappeared = false;
                void WatchTile(object sender, DependencyPropertyChangedEventArgs e) => disappeared |= !(bool)e.NewValue;
                movingScreen.IsVisibleChanged += WatchTile;
                try {
                    Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassPersonalizationPage",
                        "the glass personalization page");
                    VisualAssetChecks.Observe(950);
                    CheckFloating("on settings");
                    companions?.CheckHidden();
                    CheckSceneChrome(view, surface, false, Log);
                    int beforeSettingsMotion = NeuroSceneOptions.Frames;
                    double settingsX = ScreenX();
                    Pointer(.10, .20, trackUi: true);
                    var checkSettingsDrift = ObserveNeuroParallax(view, surface, false, Log);
                    double settingsTravel = ScreenX() - settingsX;
                    Log($"Settings: video frames={NeuroSceneOptions.Frames - beforeSettingsMotion}, tile travel={settingsTravel:F2} DIP.");
                    Native.Check(settingsTravel > 5, "The floating tile stopped responding to parallax on Settings.");
                    Capture("neuro-settings");
                    Pointer(.90, .80, trackUi: true);
                    checkSettingsDrift();
                    Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    VisualAssetChecks.Pump(() => window.PageCurrent.Page == FormMain.PageType.Launch && card.IsVisible, "return to launch");
                    VisualAssetChecks.Observe(800);
                    Native.Check(card.TranslatePoint(new Point(), root).X > root.ActualWidth * .5, "Launch panel moved after navigation.");
                    CheckFloating("after navigation");
                    CheckSceneChrome(view, surface, true, Log);
                    companions?.CheckHome();
                    Native.Check(!disappeared && movingScreen.IsVisible, "A floating tile disappeared during navigation.");
                    Capture("neuro-after-navigation");

                    var shell = Native.Get(window, "glassShell")!;
                    var inputBefore = (view.IsEnabled, view.IsHitTestVisible);
                    var request = new ModMain.MyMsgBoxConverter {
                        Title = "动态壁纸", Text = "弹窗打开时，窗外的小窗仍会随鼠标移动。", Button1 = "确定"
                    };
                    Native.Call(shell.GetType(), "TryPresentMessage", shell, request);
                    try {
                        VisualAssetChecks.Observe(550);
                        var dialog = Native.Get(shell, "_directMessage") as FrameworkElement
                            ?? throw new InvalidOperationException("The message did not open.");
                        Native.Check(movingScreen.IsVisible && NeuroSceneOptions.FloatingVisible,
                            "The floating artwork disappeared behind a dialog.");
                        double startX = ScreenX();
                        int startFrame = NeuroSceneOptions.Frames;
                        Pointer(.10, .20);
                        double dialogTravel = ScreenX() - startX;
                        var confirm = ((Button[])Native.Get(dialog, "_buttons")!)[0];
                        var point = confirm.TranslatePoint(new Point(confirm.ActualWidth / 2, confirm.ActualHeight / 2), surface);
                        var hit = surface.InputHitTest(point) as DependencyObject;
                        Native.Check(!view.IsEnabled && !view.IsHitTestVisible, "The modal did not block background input.");
                        Native.Check(dialogTravel > 5 && confirm.IsEnabled && hit != null &&
                            (hit == confirm || confirm.IsAncestorOf(hit)), "Modal parallax or button hit testing failed.");
                        Log($"Dialog: video frames={NeuroSceneOptions.Frames - startFrame}, tile travel={dialogTravel:F2} DIP, button hit.");
                        companions?.CheckModal();
                        Capture("neuro-dialog");
                    } finally {
                        Native.Call(shell.GetType(), "HandleDirectMessageKey", shell, Key.Escape);
                    }
                    VisualAssetChecks.Pump(() => Native.Get(shell, "_directMessage") == null, "closing scene dialog");
                    VisualAssetChecks.Observe(350);
                    companions?.CheckHome();
                    Native.Check(!disappeared && movingScreen.IsVisible, "Floating artwork blinked during the modal transition.");
                    Native.Check((view.IsEnabled, view.IsHitTestVisible) == inputBefore, "Closing the dialog did not restore input.");
                    Native.Check(!((Panel)NeuroSceneOptions.FloatingContent!).Children.OfType<Grid>().Single().IsVisible,
                        "Outer frost remained after closing the dialog.");
                    Pointer(.90, .80);
                } finally { movingScreen.IsVisibleChanged -= WatchTile; }
                SetSize(1320, 720);
                CheckNeuroDownloads(window, view, Capture, Log);
                CheckNeuroDetail(window, view, SetSize, Capture, Log);
                CheckNeuroCredits(window, view, Capture, Log, SetSize);
                CheckNeuroUpdate(window, view, SetSize, Capture, Log);
                SetSize(1152, 720);
                VisualAssetChecks.Observe(400);
                bool wasDark = ModTheme.IsDarkTheme;
                var toggle = Part<Button>(view, "ThemeToggleButton");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Pump(() => ModTheme.IsDarkTheme != wasDark, "theme toggle");
                VisualAssetChecks.Observe(700);
                Capture("neuro-alt");
                Part<Button>(view, "NavSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Pump(() => view.PageContentHost.Content?.GetType().Name == "GlassPersonalizationPage",
                    "settings in the alternate theme");
                VisualAssetChecks.Observe(900);
                CheckSceneChrome(view, surface, false, Log);
                Capture("neuro-settings-alt");
                CheckNeuroRailTint(view, Log);
                Part<Button>(view, "NavLaunch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VisualAssetChecks.Pump(() => window.PageCurrent.Page == FormMain.PageType.Launch && card.IsVisible, "return from alternate settings");
                VisualAssetChecks.Observe(800);
                CheckNeuroDetail(window, view, SetSize, Capture, Log);
                SetSize(980, 620);
                VisualAssetChecks.Observe(550);
                CheckFloating("after resize");
                CheckSceneChrome(view, surface, true, Log);
                companions?.CheckHome();
                Capture("neuro-small");
                Pointer(.50, .50);
                Capture("neuro-small-center");
                Pointer(.90, .80);
                var compact = card.TransformToAncestor(root).TransformBounds(new Rect(card.RenderSize));
                Native.Check(compact.Left > root.ActualWidth / 2 && compact.Right <= root.ActualWidth &&
                    compact.Bottom <= root.ActualHeight && card.IsTransparencyActive, "Compact layout clipped or lost the glass.");
                Log($"Compact {root.ActualWidth}x{root.ActualHeight}, card {compact}");
                window.WindowState = WindowState.Minimized;
                VisualAssetChecks.Observe(450);
                Native.Check(!NeuroSceneOptions.FloatingVisible, "Floating wallpaper stayed visible while minimized.");
                companions?.CheckPaused();
                int held = NeuroSceneOptions.Frames;
                VisualAssetChecks.Observe(300);
                Native.Check(NeuroSceneOptions.Frames == held, "Scene still delivering frames while minimized.");
                window.WindowState = WindowState.Normal;
                VisualAssetChecks.Pump(() => NeuroSceneOptions.Frames > held + 2, "scene did not resume");
                CheckFloating("after restore");
                companions?.CheckHome();
                SetSize(980, 810);
                VisualAssetChecks.Observe(500);
                CheckFloating("tall layout");
                CheckControlsFrost();
                Capture("neuro-tall");
                SetSize(1320, 700);
                VisualAssetChecks.Observe(650);
                CheckFloating("wide layout");
                Log($"Wide {root.ActualWidth}x{root.ActualHeight}");
                Capture("neuro-wide");
                // Windows caps the offscreen HWND at the display's maximum
                // track width. Keep the same aspect ratio on high-DPI displays.
                double minHeight = window.MinHeight;
                double available = SystemParameters.MaximumWindowTrackWidth - inset.Left - inset.Right;
                double fit = Math.Min(1, (available - 4) / 1780);
                try {
                    if (fit < 1) window.MinHeight = 620 * fit + inset.Top + inset.Bottom;
                    SetSize(1780 * fit, 620 * fit);
                    VisualAssetChecks.Observe(600);
                    CheckFloating("ultrawide layout");
                    Log($"Ultrawide {root.ActualWidth}x{root.ActualHeight}");
                    Capture("neuro-ultrawide");
                } finally { window.MinHeight = minHeight; }
                SetSize(1152, 720);
                VisualAssetChecks.Observe(500);
                CheckFloating("return to original aspect");
                companions?.VerifyCleanupOnClose();
                Capture("neuro-return");
                Native.Check(unbalanced.Count == 0, "Unbalanced floating tiles: " + string.Join(", ", unbalanced));
                Log("PASS scene playback, glass, pointer, right launch card, floating screens over rail, protected controls, navigation, theme change, compact and wide layouts, minimize and resume.");
                CheckNeuroAccounts(window, view, SetSize, Capture, Log);
                LaunchLogChecks.CheckNeuroLaunchLog(window, output, Log);
                CheckNeuroPresets(window, view, surface, SetSize, Capture, Log);
                CheckNeuroCustomWallpaper(window, view, surface, Capture, Log);
                CheckNeuroParallaxToggle(window, view, surface, Capture, Log);
            } else {
                Log("READY");
            }
        } catch (Exception error) {
            Log($"Scene preview failed: {error.Message}. Renderer: {NeuroSceneOptions.Error}");
            if (!interactive) throw;
        }
        if (interactive && life.Continue) Dispatcher.PushFrame(life);
    }
}
