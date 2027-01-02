// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Modern;
using SkiaSharp;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckGlassParity(Window window, Workbench vm)
    {
        var data = vm.Data;
        var main = (MainWindow)window;
        var desktop = main.DesktopGlass as PCLLF.Host.Windows.WindowsGlass;
        Check(desktop != null, "the Windows host supplies the desktop compositor");
        Console.WriteLine($"Windows backdrop: {main.GlassMode} · {desktop!.Status} · visible={desktop.Shown}");
        var saved = (data.VisualMode, data.Motion, data.BackgroundOpacity, data.BackgroundBlur,
            data.BackgroundSuit, data.SidebarColor, data.SidebarStrength, vm.PanelOpacity, vm.BackgroundPath);
        string hot = Path.Combine(vm.Root, "glass-red.png"), cold = Path.Combine(vm.Root, "glass-blue.png");
        string split = Path.Combine(vm.Root, "glass-split.png");
        // A solid plate and a sharp wallpaper both fail this check. The hue
        // identifies the current source, the green stripes identify its blur.
        static void Stripes(string path, bool red)
        {
            using var bitmap = new SKBitmap(800, 450);
            using var canvas = new SKCanvas(bitmap);
            using var paint = new SKPaint();
            for (int x = 0; x < bitmap.Width; x += 4)
            {
                byte green = x % 8 == 0 ? (byte)10 : (byte)240;
                paint.Color = red ? new SKColor(236, green, 24) : new SKColor(24, green, 236);
                canvas.DrawRect(x, 0, 4, bitmap.Height, paint);
            }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        static SKBitmap Pixels(Control control)
        {
            using var frame = new RenderTargetBitmap(PixelSize.FromSize(control.Bounds.Size, 1));
            frame.Render(control);
            using var buffer = new MemoryStream();
            frame.Save(buffer, new PngBitmapEncoderOptions());
            buffer.Position = 0;
            return SKBitmap.Decode(buffer) ?? throw new InvalidOperationException("Cannot read glass pixels.");
        }
        static bool Frosted(GlassPanel panel, bool red, bool diagnose = false, bool topPadding = false)
        {
            if (!panel.IsEffectivelyVisible || panel.Bounds.Width < 40 || panel.Bounds.Height < 20) return false;
            using var bmp = Pixels(panel);
            // Sample the interior. The caption extends over the transparent
            // window rim and the blur clamps the outermost wallpaper texels.
            int low = 255, high = 0, hue = 255, alpha = 255;
            int y = topPadding ? panel.Backdrop == GlassBackdrop.Section ? 2 : 5 : bmp.Height / 2;
            for (int x = bmp.Width / 4; x < bmp.Width * 3 / 4; x++)
            {
                var pixel = bmp.GetPixel(x, y);
                hue = Math.Min(hue, red ? pixel.Red - pixel.Blue : pixel.Blue - pixel.Red);
                alpha = Math.Min(alpha, pixel.Alpha);
                low = Math.Min(low, pixel.Green);
                high = Math.Max(high, pixel.Green);
            }
            bool passes = alpha >= 250 && hue >= 18 && high - low < 20;
            if (!passes && diagnose) Console.WriteLine($"Glass {panel.Name} {panel.Bounds} " +
                $"center={bmp.GetPixel(bmp.Width / 2, bmp.Height / 2)}, alpha={alpha}, hue={hue}, green={low}..{high}");
            return passes;
        }
        static int Alpha(GlassPanel panel)
        {
            using var image = Pixels(panel);
            return image.GetPixel(image.Width / 2, image.Height / 2).Alpha;
        }
        GlassPanel Part(string name) => window.FindControl<GlassPanel>(name)
            ?? throw new InvalidOperationException("Missing glass layer " + name);
        async Task CheckHeading(bool plain)
        {
            vm.Go(Route.Appearance);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var title = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.IsEffectivelyVisible && t.Classes.Contains("pageTitle"));
            var plate = ((Grid)title.Parent!).Children.OfType<GlassPanel>().Single();
            Check(plate.Backdrop == GlassBackdrop.Heading && !plate.IsHitTestVisible && title.Effect == null &&
                (plain ? plate.Effect == null && plate.CornerRadius == new CornerRadius(9)
                    : plate.Effect is BlurEffect { Radius: 10 } && plate.CornerRadius == new CornerRadius(14) &&
                      plate.Margin == new Thickness(-14, -6, -16, -6) && Frosted(plate, true, diagnose: true)),
                "the page heading feathers only its glass backing and uses a plain performance fallback");
        }
        var home = Part("HomeFrost");
        var rail = Part("NavigationFrost");
        var account = Part("AccountFrost");
        var caption = Part("CaptionFrost");
        var stage = window.FindControl<Grid>("Stage")!;
        var card = new GlassPanel
        {
            DataContext = new object(), Width = 160, Height = 74, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        try
        {
            Stripes(hot, true);
            Stripes(cold, false);
            data.Motion = false;
            vm.Home();
            data.BackgroundOpacity = 1000;
            data.BackgroundBlur = 0;
            data.BackgroundSuit = 3;
            data.SidebarColor = "#808080";
            data.SidebarStrength = 60;
            vm.PanelOpacity = 0;
            stage.Children.Add(card);
            Check(home.Subtle && rail.Backdrop == GlassBackdrop.Rail && account.Backdrop == GlassBackdrop.Rail &&
                caption.Backdrop == GlassBackdrop.Caption, "home, navigation, account and caption sample the correct surfaces");
            foreach (int profile in new[] { 1, 2, 0 })
            {
                data.VisualMode = profile;
                vm.BackgroundPath = profile == 2 ? cold : hot;
                window.UpdateLayout();
                if (profile == 2)
                {
                    var sharp = stage.GetVisualDescendants().OfType<Wallpaper>().Single(w => !w.Night);
                    await Until(() =>
                    {
                        using var frame = Pixels(sharp);
                        var center = frame.GetPixel(frame.Width / 2, frame.Height / 2);
                        return center.Blue - center.Red > 150;
                    }, "new sharp performance wallpaper");
                    Check(Alpha(home) is > 130 and < 240 && Alpha(card) is > 130 and < 240,
                        "plain mode uses readable alpha over the sharp wallpaper");
                    Check(Alpha(rail) == 255 && Alpha(account) == 255 && Alpha(caption) == 255,
                        "detached chrome is solid in performance mode");
                    Check(!desktop.Shown && desktop.Handle == 0 && main.GlassMode == DesktopGlassMode.Solid,
                        "performance mode releases the native desktop surface");
                    await CheckHeading(plain: true);
                    vm.Home();
                }
                else
                {
                    await Until(() => Frosted(home, true) && Frosted(card, true),
                        "home and data-bound cards share the blurred wallpaper");
                    await Until(() => main.GlassMode == DesktopGlassMode.Native || desktop.Handle == 0,
                        "finish compiling the native composition brush or release the companion");
                    if (main.GlassMode == DesktopGlassMode.Native)
                    {
                        await Until(() => desktop.Shown, "show the clipped Windows compositor");
                        Check(desktop.Regions.Count == 3 && desktop.Regions.All(r => r.Bounds.Width > 0 &&
                            r.Bounds.Height > 0 && r.Opacity > .99) &&
                            desktop.Regions[0].Bounds.Bottom < desktop.Regions[1].Bounds.Top &&
                            desktop.Regions[0].Bounds.Right < desktop.Regions[2].Bounds.Left,
                            "keep navigation, account and window-control surfaces separate");
                        Check(Alpha(rail) is > 0 and < 255 && Alpha(account) is > 0 and < 255,
                            "rail and account must let the native desktop through");
                        Console.WriteLine($"PASS clipped Windows desktop blur: {desktop.Status}");
                    }
                    else if (main.GlassMode == DesktopGlassMode.Solid)
                        Check(Alpha(rail) == 255 && Alpha(account) == 255, "accessibility or energy-saving fallback");
                    else
                        foreach (var plate in new[] { rail, account, caption })
                            Check(Frosted(plate, true, diagnose: true), $"{plate.Name} receives blurred pixels");
                }
            }
            // Move a parent without laying it out. Its glass child should still
            // sample the wallpaper directly under its new screen coordinates.
            using (var bitmap = new SKBitmap(800, 450))
            {
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(SKColors.Blue);
                using var paint = new SKPaint { Color = SKColors.Red };
                canvas.DrawRect(0, 0, 400, 450, paint);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(split, png.ToArray());
            }
            var moving = new Grid { IsHitTestVisible = false };
            var slide = new TranslateTransform(stage.Bounds.Width * .24, 0);
            var zoom = new ScaleTransform(.94, .94);
            moving.RenderTransform = new TransformGroup { Children = { zoom, slide } };
            stage.Children.Remove(card);
            moving.Children.Add(card);
            stage.Children.Add(moving);
            window.UpdateLayout();
            vm.BackgroundPath = split;
            await Until(() => Frosted(card, false), "right half is blue");
            slide.X = -stage.Bounds.Width * .24;
            zoom.ScaleX = zoom.ScaleY = 1.04;
            Check(Frosted(card, true, diagnose: true), "glass follows the current slide and scale in the same frame");
            stage.Children.Remove(moving);
            moving.Children.Remove(card);
            stage.Children.Add(card);
            vm.BackgroundPath = hot;
            await Until(() => Frosted(home, true), "restore striped wallpaper");
            var confirmation = vm.Confirm("确认操作", "本地测试");
            window.UpdateLayout();
            var dialog = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("messageCard"));
            var frost = ((Grid)dialog.Child!).Children.OfType<GlassPanel>().Single();
            await Until(() => Frosted(frost, true), "dialog uses the current frosted source");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!await confirmation.WaitAsync(TimeSpan.FromSeconds(3)) && !frost.IsAttachedToVisualTree(),
                "closing the dialog detaches its wallpaper sample");
            vm.BackgroundPath = cold;
            await Until(() => Frosted(home, false) && Frosted(card, false), "release old wallpaper after replacement");
            if (main.GlassMode == DesktopGlassMode.Wallpaper)
                Check(Frosted(rail, false), "fallback rail reuses the current wallpaper");
            if (main.GlassMode == DesktopGlassMode.Native)
            {
                Check(desktop.Shown && Alpha(rail) < 255, "native rail remains independent of the wallpaper");
                for (int turn = 0; turn < 5; ++turn)
                {
                    // The first pair deliberately tests an immediate reversal.
                    // Subsequent cycles start after the previous native restore
                    // has settled. DWM can otherwise keep a Normal HWND cloaked
                    // when the harness minimizes it repeatedly in the same frame.
                    if (turn > 1)
                    {
                        await Task.Delay(350);
                        Console.WriteLine($"Glass settle {turn - 1} {desktop.Snapshot} scale={window.RenderScaling} sample={desktop.Regions[0]}");
                        Check(desktop.Shown && !desktop.OwnerMinimized && window.WindowState == WindowState.Normal,
                            $"restored owner and desktop material stayed visible after turn {turn - 1}");
                    }
                    main.ApplyGameVisibility(started: true, mode: 3);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    await Until(() => window.WindowState == WindowState.Minimized && desktop.OwnerMinimized && !desktop.Shown,
                        "minimize hides desktop material");
                    if (turn == 1)
                    {
                        await Task.Delay(330);
                        Check(desktop.OwnerMinimized && !desktop.Shown, "a new minimize supersedes the old restore timer");
                    }
                    main.ApplyGameVisibility(started: false, mode: 2);
                    try { await Until(() => desktop.Shown && !desktop.OwnerMinimized &&
                        window.WindowState == WindowState.Normal && window.IsVisible, "restore desktop material"); }
                    catch (TimeoutException)
                    {
                        Console.WriteLine($"After restore {turn}: {window.WindowState}, visible={window.IsVisible}, " +
                            $"nativeMinimized={desktop.OwnerMinimized}, mode={main.GlassMode}, {desktop.Status}, " +
                            $"shown={desktop.Shown}, {desktop.Snapshot}, bounds={desktop.Regions[0]}");
                        throw;
                    }
                }
                Console.WriteLine("PASS repeated immediate native restore, newer minimize wins and glass returns");
            }
            stage.Children.Remove(card);
            vm.BackgroundPath = hot;
            await Until(() => Frosted(home, true), "restore red wallpaper while card is detached");
            stage.Children.Add(card);
            await Until(() => Frosted(card, true), "reattached card samples the current frame");
            stage.Children.Remove(card);
            vm.PanelOpacity = .68;
            Snapshot(window, "windows-glass-home");
            await CheckHeading(plain: false);
            var surfaces = window.GetVisualDescendants().OfType<WorkspaceHost>().Single().GetVisualDescendants()
                .OfType<GlassPanel>().Where(c => c.IsEffectivelyVisible).ToArray();
            Check(Frosted(surfaces.First(c => c.Subtle), true, diagnose: true, topPadding: true),
                "settings sidebar retains the current wallpaper");
            Check(Frosted(surfaces.First(c => c.Backdrop == GlassBackdrop.Section), true, diagnose: true, topPadding: true),
                "section labels blur the wallpaper behind their text");
            Check(Frosted(surfaces.First(c => !c.Subtle && c.Bounds.Width > 300 && c.Bounds.Height >= 64),
                    true, diagnose: true, topPadding: true),
                "settings card retains the current wallpaper");
            Snapshot(window, "windows-glass-cards");
            Console.WriteLine("PASS shared frost, window chrome, sharp performance fallback and scene replacement");
        }
        finally
        {
            stage.Children.Remove(card);
            vm.Home();
            (data.VisualMode, data.Motion, data.BackgroundOpacity, data.BackgroundBlur, data.BackgroundSuit,
                data.SidebarColor, data.SidebarStrength, vm.PanelOpacity, vm.BackgroundPath) = saved;
            File.Delete(hot);
            File.Delete(cold);
            File.Delete(split);
        }
    }
}
