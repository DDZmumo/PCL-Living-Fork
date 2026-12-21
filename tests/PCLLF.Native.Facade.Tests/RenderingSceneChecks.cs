// SPDX-License-Identifier: MPL-2.0
extern alias classicWpf;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using ClassicSurface = classicWpf::PCLLF.Wpf.Glass.GlassSurface;

namespace PCLLF.Native.Facade.Tests;

internal static class RenderingSceneChecks {
    private static BitmapSource Raster(DependencyObject card) {
        var layer = Native.Get(card, "_material")!;
        object frame = Native.Get(Native.Get(layer, "_wallpaper")!, "Frame") ??
            throw new InvalidOperationException("Surface was not ready.");
        return (BitmapSource)Native.Property(frame.GetType(), "Source").GetValue(frame)!;
    }

    internal static void Check(Grid root, BitmapSource source) {
        var host = new Image { Source = source, Stretch = Stretch.Fill };
        var items = new System.Windows.Controls.Primitives.UniformGrid { Rows = 5, Columns = 10 };
        var audio = new GlassAudioVisualizer();
        var cache = typeof(GlassMaterial).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
        long Builds() => (long)Native.Property(cache, "BuildCount").GetValue(null)!;
        long before = Builds();
        for (int i = 0; i < 50; ++i)
            items.Children.Add(new GlassSurface { WallpaperHost = host, WallpaperSource = source, BlurRadius = 24,
                Child = new TextBlock { Text = "text", Foreground = Brushes.White } });
        var rail = new GlassSurface { WallpaperHost = host, WallpaperSource = source, Width = 76, BlurRadius = 24 };
        root.Children.Add(host);
        root.Children.Add(audio);
        root.Children.Add(items);
        root.Children.Add(rail);
        audio.Update(true, true, GlassAudioVisualizer.SpectrumStyle.Bars);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        var shared = Raster(rail);
        Native.Check(Builds() == before + 1 && items.Children.Cast<GlassSurface>().All(item =>
            Raster(item) == shared && item.Child.Effect == null), "Fan-out duplicated raster or blurred text.");
        var popupRoot = new Grid();
        var small = new GlassSurface { Background = Brushes.Gray, BlurRadius = 24 };
        popupRoot.Children.Add(small);
        var popup = new Window { Content = popupRoot, Left = -29900, Top = -29900, Width = 240, Height = 144,
            ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        WallpaperPopupContext.SetEnable(popupRoot, true);
        GlassMaterial.SetWallpaperSource(popup, source);
        GlassMaterial.SetWallpaperHost(popup, host);
        try {
            popup.Show();
            popup.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(Raster(small) == shared && Builds() == before + 1,
                $"Popup did not share the same physical crop: {Builds()-before} builds.");
            rail.BlurRadius = 36;
            VisualAssetChecks.Drain();
            Native.Check(Raster(rail) != shared && Builds() == before + 2 && Raster(small) == shared, "Second radius replaced the first.");
        } finally {
            WallpaperPopupContext.SetEnable(popupRoot, false);
            popup.Close();
            audio.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
            VisualAssetChecks.Drain();
        }
        Native.Check(Raster(items.Children[0]) == shared && Builds() == before + 2, "Popup disposal invalidated the source.");
        Console.WriteLine("PASS T01 shared single source, 50 cards, sidebar, spectrum, independent popup, two radii.");
        root.Children.Clear();
        VisualAssetChecks.Drain();
        foreach (bool legacy in new[] { false, true }) {
            CheckRevisions(root, legacy);
            root.Children.Clear();
            VisualAssetChecks.Drain();
        }
        CheckNested(root);
    }

    internal static void Faults(Window owner, Grid root, BitmapSource picture) {
        var scroll = new ScrollViewer { Content = new Border { Height = 1800, Background = Brushes.Purple } };
        var image = new Image { Source = picture, Stretch = Stretch.Fill };
        var card = new GlassSurface {
            Width = 440, Height = 280, Background = Brushes.Black, WallpaperHost = image, WallpaperSource = picture,
            BorderBrush = Brushes.Red, Child = scroll
        };
        var chat = new TextBox { Text = "Unchanged", Width = 155, Height = 40, IsReadOnly = true };
        var audio = new GlassAudioVisualizer();
        var second = new Window { Width = 330, Height = 270, Left = -30000, Top = -30000, ShowInTaskbar = false,
            ShowActivated = false, Content = new GlassSurface { Background = Brushes.Navy, WallpaperSource = picture } };
        root.Children.Add(image);
        root.Children.Add(card);
        root.Children.Add(chat);
        root.Children.Add(audio);
        var logs = new List<string>();
        using var main = new UiEffectSession(owner, ModTheme.RefreshDecorations, logs.Add);
        using var other = new UiEffectSession(second, ModTheme.RefreshDecorations, logs.Add);
        var tap = ModMusic.MusicSamples;
        int generation = (int)Native.Call(tap.GetType(), "Reset", tap, 48000)!;
        var tone = Enumerable.Range(0, 24000).Select(i => (float)Math.Sin(i * .02)).ToArray();
        var write = Native.Method(tap.GetType(), "Write").CreateDelegate<Action<int,float[],int,int,int>>(tap);
        int ticks = 0;
        audio.MeasureStage = (stage, _) => { if (stage == "analyse") ticks++; };
        try {
            second.Show();
            root.UpdateLayout();
            chat.Select(2, 3);
            scroll.ScrollToVerticalOffset(300);
            main.Request(1);
            other.Request(1);
            audio.Update(true, true, GlassAudioVisualizer.SpectrumStyle.Bars);
            VisualAssetChecks.Drain();
            Native.Check(UiEffects.CanUseShader(card) && UiEffects.GetBackend(second) == 1, "Probe requires shader-capable adapters.");
            var saved = Raster(card);
            for (int step = 0; step < 60; ++step) {
                int top = 300 + step * 3;
                scroll.ScrollToVerticalOffset(top);
                write(generation, tone, 0, tone.Length, 1);
                if (step == 8) Native.Call(typeof(UiEffectSession), "RejectShader", main);
                if (step == 16) main.Request(1);
                if (step == 26) Native.Call(typeof(UiEffectSession), "RejectShader", main);
                if (step >= 27) main.Request(1);
                VisualAssetChecks.Observe(23);
                bool required = step < 8 || step is >= 16 and < 26;
                var plane = (FrameworkElement)Native.Get(Native.Get(card, "_material")!, "_wallpaper")!;
                Native.Check(UiEffects.CanUseShader(card) == required && (plane.Effect != null) == required &&
                    UiEffects.GetBackend(second) == 1 && chat.SelectedText == "cha" &&
                    Math.Abs(scroll.VerticalOffset - top) < 1 && tap.CaptureEnabled && Raster(card) == saved,
                    $"Hot recovery reset a peer, content, audio or wallpaper at step {step}.");
            }
            Native.Check(ticks > 30 && logs.Count == 1 && UiEffects.GetStatus(owner).Contains("停止重试"),
                $"Failure burst, lost spectrum or lockout ignored. ticks={ticks}, logs={logs.Count}");
            Console.WriteLine($"PASS T05 scroll, selection, retained wallpaper, music ticks={ticks}, independent peer and two-failure lockout.");
        } finally {
            audio.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
            Native.Call(tap.GetType(), "EndTrack", tap, generation);
            second.Close();
            root.Children.Clear();
            VisualAssetChecks.Drain();
        }
    }

    private static byte[] Read(BitmapSource frame) {
        var result = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        frame.CopyPixels(result, 4 * frame.PixelWidth, 0);
        return result;
    }
    private static void CheckRevisions(Grid root, bool legacy) {
        const int width = 320, height = 200;
        var image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        var pixels = Enumerable.Repeat(unchecked((int)0xff000000), width * height).ToArray();
        image.WritePixels(new Int32Rect(0,0,width,height), pixels, width*4, 0);
        var host = new Image { Width = width, Height = height, Source = image, Stretch = Stretch.Fill };
        FrameworkElement Card(ImageSource picture) => legacy
            ? new ClassicSurface { Width = 180, Height = 128, BlurRadius = 12, WallpaperSource = picture, WallpaperHost = host }
            : new GlassSurface { Width = 180, Height = 128, BlurRadius = 12, WallpaperSource = picture, WallpaperHost = host };
        var card = Card(image);
        root.Children.Add(host);
        root.Children.Add(card);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        int count = 0;
        foreach (int x in new[] { 0, 14, 49, 61, 69, 71, 83, 105, 221, 241, 252, 270, 306, 310 }) {
            Array.Fill(pixels, unchecked((int)0xff000000));
            for (int y = 91; y < 109; ++y) Array.Fill(pixels, -1, y * width + x, 10);
            image.WritePixels(new Int32Rect(0,0,width,height), pixels, width*4, 0);
            var immutable = BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,width*4);
            immutable.Freeze();
            var baseline = Card(immutable);
            root.Children.Add(baseline);
            root.UpdateLayout();
            VisualAssetChecks.Drain();
            var current = Raster(card);
            Native.Check(Read(current).AsSpan().SequenceEqual(Read(Raster(baseline))),
                $"Stale or shifted pixels after moving bright patch at x={x}, classic={legacy}.");
            root.Children.Remove(baseline);
            card.RenderTransform = new TranslateTransform(.25 + x % 5, 0);
            VisualAssetChecks.Drain();
            Native.Check(Raster(card) == current, "Subpixel movement reran the filter.");
            count++;
        }
        Console.WriteLine($"PASS T03 classic={legacy} moving high-contrast patch, {count} full-frame comparisons.");
        var currentFrame = Raster(card);
        void Material(bool enabled) {
            if (card is GlassSurface modern) modern.IsMaterialEnabled = enabled;
            else ((ClassicSurface)card).IsMaterialEnabled = enabled;
            root.UpdateLayout();
            VisualAssetChecks.Drain();
        }
        void VerifyReads(bool active) {
            var watches = (System.Collections.ICollection)Native.Get(card, "_transformWatches")!;
            Native.Check((bool)Native.Get(card, "_layoutSubscribed")! == active &&
                (Native.Get(card, "_watchedHost") == host) == active && (watches.Count != 0) == active &&
                ReferenceEquals(Native.Get(card, "_sharedAncestor"), active ? root : null) &&
                (Native.Get(card, "_watchedImage") == image) == active,
                $"Wallpaper readers outlived their surface: classic={legacy} active={active} watches={watches.Count}.");
        }
        VerifyReads(true);
        Material(false);
        VerifyReads(false);
        var plane = (FrameworkElement)Native.Get(Native.Get(card, "_material")!, "_wallpaper")!;
        Native.Check(Native.Get(plane, "Frame") == null && plane.Effect == null && card.IsHitTestVisible,
            "The opaque fallback retained a texture, effect or disabled input.");
        Material(true);
        VerifyReads(true);
        Native.Check(Raster(card) == currentFrame, "Re-enabling the material lost the shared texture.");
        card.Visibility = Visibility.Collapsed;
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        VerifyReads(false);
        Array.Fill(pixels, -1);
        image.WritePixels(new Int32Rect(0,0,width,height), pixels, width*4, 0);
        card.Visibility = Visibility.Visible;
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        VerifyReads(true);
        Native.Check(Raster(card) != currentFrame, "A hidden reader reused a stale image revision.");
        // Move the same host and reader under a different common parent, then
        // change both transforms without rebuilding the raster or the visual tree.
        root.Children.Remove(card);
        root.Children.Remove(host);
        VisualAssetChecks.Drain();
        var group = new Grid { Children = { host, card } };
        root.Children.Add(group);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        var raster = Raster(card);
        foreach (int offset in new[] { 0, 11, -17 }) {
            host.RenderTransform = new TranslateTransform(0, offset);
            card.RenderTransform = new TranslateTransform(-offset, 0);
            root.UpdateLayout();
            VisualAssetChecks.Drain();
            var expected = host.TransformToVisual(plane).TransformBounds(new Rect(host.RenderSize));
            var actual = (Rect)Native.Call(card.GetType(), "GetWallpaperBounds", card, plane, 0d)!;
            Native.Check(Native.Get(card, "_sharedAncestor") == group && actual == expected && Raster(card) == raster,
                $"Wallpaper sampling used a stale ancestor or transform: classic={legacy} offset={offset}.");
        }
        Console.WriteLine($"PASS T07 classic={legacy} opaque fallback, hidden watchers, reparenting and fresh recovery.");
    }

    private static void CheckNested(Grid root) {
        var wall = new Image { Source = new WriteableBitmap(40, 24, 96, 96, PixelFormats.Pbgra32, null) };
        var layer = new Grid { Background = Brushes.Navy };
        var scrim = new Border();
        var card = new Grid { Background = Brushes.DarkBlue };
        var title = new TextBlock { Text = "foreground", Foreground = Brushes.White };
        card.Children.Add(title);
        var nestedScrim = new Border();
        var still = new Image();
        var report = new Border { Width = 320, Height = 158, Background = Brushes.Black };
        foreach (var child in new UIElement[] { wall, layer, scrim, card, still, nestedScrim, report }) root.Children.Add(child);
        root.UpdateLayout();
        using var first = new GlassModalEffects(root, layer, scrim, card) { UseWorkspaceMaterial = true };
        using var nested = new GlassModalEffects(root, card, card, nestedScrim, report, null, still) { UseWorkspaceMaterial = true };
        using var message = new GlassMessageDialog(new ModMain.MyMsgBoxConverter {
            Title = "Minecraft 出现错误", Text = "fixture", Button1 = "确定"
        }, () => {}, _ => {});
        first.SetVideoBackdrop(wall, wall.Source);
        first.SetMessage(new object());
        var parent = GlassMaterial.GetWallpaperSource(card);
        for (int i = 0; i < 5; ++i) {
            nested.SetMessage(message);
            VisualAssetChecks.Drain();
            Native.Check(still.Source is BitmapSource && !ReferenceEquals(still.Source, parent) &&
                ReferenceEquals(GlassMaterial.GetWallpaperSource(report), still.Source) &&
                title.Effect == null && !card.IsHitTestVisible, "Nested report sampled the wrong layer.");
            nested.SetMessage(null);
            ((PCLLF.Wpf.Motion.SpringMotion)Native.Get(nested, "_motion")!).Snap(0);
            Native.Check(still.Source == null && GlassMaterial.GetWallpaperSource(report) == null &&
                GlassMaterial.GetWallpaperSource(card) == parent && card.IsHitTestVisible, "Closing child damaged the parent or leaked a private source.");
        }
        first.SetMessage(null);
        ((PCLLF.Wpf.Motion.SpringMotion)Native.Get(first, "_motion")!).Snap(0);
        Native.Check(GlassMaterial.GetWallpaperSource(card) == null && layer.IsHitTestVisible, "Outer dialog retained input.");
        Console.WriteLine("PASS T02 five nested crash previews, independent video material and foreground restoration.");
    }
}
