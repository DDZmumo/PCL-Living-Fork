// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
extern alias classicWpf;
using ClassicShell = classicPresentation::PCLLF.Presentation.Shell;
using ClassicEffects = classicWpf::PCLLF.Wpf.Glass.UiEffects;
using System.Reflection;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Glass;
using PCLLF.Presentation.Shell;

namespace PCLLF.Native.Facade.Tests;

internal static class GlassModalLifecycleChecks {
    internal static void WallpaperFit(FixtureEnvironment environment) {
        var pattern = new DrawingGroup();
        using (var dc = pattern.Open()) {
            dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, 320, 180));
            dc.DrawEllipse(Brushes.Orange, null, new Point(160, 90), 46, 46);
        }
        pattern.Freeze();
        var source = new DrawingImage(pattern);
        source.Freeze();
        var image = new Image();
        var viewport = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Children = { image } };
        var window = new Window { Content = new Grid { Children = { viewport } }, Width = 950, Height = 640,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            foreach (bool classic in new[] { false, true }) {
                foreach (int fit in new[] { 4, 1, 3, 5, 11, 6, 9, 2, 10, 7, 12, 8, 0 }) {
                    var initial = new Size(500, 360);
                    viewport.Width = initial.Width; viewport.Height = initial.Height;
                    window.UpdateLayout();
                    int mode = GlassBackdropSampling.WallpaperMode(source, fit, initial, false);
                    image.Source = classic ? classicWpf::PCLLF.Wpf.Glass.GlassBackdropSampling.PlaceWallpaper(image, source, mode, initial) :
                        GlassBackdropSampling.PlaceWallpaper(image, source, mode, initial);
                    foreach (var size in new[] { initial, new Size(772, 238), new Size(295, 510), new Size(188, 134), initial }) {
                        viewport.Width = size.Width; viewport.Height = size.Height;
                        window.UpdateLayout();
                        var rect = image.TransformToVisual(viewport).TransformBounds(new Rect(image.RenderSize));
                        if (fit is 3 or 4) {
                            Native.Check(Math.Abs(rect.Width - size.Width) < 1 && Math.Abs(rect.Height - size.Height) < 1,
                                $"Fill or tile coverage drifted at {size} (fit {fit}, {rect}).");
                            if (fit == 4) Native.Check(image.Source is DrawingImage { Drawing: GeometryDrawing {
                                Brush: ImageBrush { TileMode: TileMode.Tile, Viewport: { Width: 320, Height: 180 } } } },
                                "Window resize changed tile size.");
                            continue;
                        }
                        double scale = fit == 1 ? 1 : Math.Max(size.Width / 320, size.Height / 180);
                        double x = fit is 5 or 7 or 9 ? 0 : fit is 6 or 8 or 10 ? 1 : .5;
                        double y = fit is 5 or 6 or 11 ? 0 : fit is 7 or 8 or 12 ? 1 : .5;
                        Native.Check(ReferenceEquals(source, image.Source) && Math.Abs(rect.Width - 320 * scale) < 1 &&
                            Math.Abs(rect.Height - 180 * scale) < 1 && Math.Abs(rect.Left - (size.Width - rect.Width) * x) < 1 &&
                            Math.Abs(rect.Top - (size.Height - rect.Height) * y) < 1,
                            $"Wallpaper fit={fit}, classic={classic}, size={size}, source bounds={rect}, scale={scale}.");
                    }
                }
            }
            Native.Check(GlassBackdropSampling.WallpaperMode(source, 0, new Size(900, 500), false) == 4 &&
                GlassBackdropSampling.WallpaperMode(source, 4, new Size(900, 500), true) == 2,
                "Automatic tiling or live video policy changed.");
            Console.WriteLine("PASS 13 wallpaper modes across 5 viewport sizes in both shells, no timer-driven refresh.");
        } finally { window.Close(); }
    }

    internal static void Run(FixtureEnvironment environment) {
        using var scope = new VisualAssetChecks.Scope(environment, "modal-lifecycle");
        if (Environment.GetEnvironmentVariable("PCLLF_RENDER_BENCH") is { Length: > 0 } mode) {
            RenderingMapChecks.Run(mode);
            environment.AssertNoForbiddenIo();
            return;
        }
        if (Environment.GetEnvironmentVariable("PCLLF_TEST_MOTION_GPU") == "1") {
            CaptureBlur(Environment.GetEnvironmentVariable("PCLLF_MODAL_SAMPLE"));
            CheckLiveModal(false);
            CheckLiveModal(true);
        }
        StateOnly();
        DialogTextRendering();
        DismissalDoesNotChooseAnAction();
        PresentationFailureDoesNotChooseAnAction();
        Effects();
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS modal lifecycle: login/text/input/select logical exit state, unknown visible fallback, immediate scrim input ownership, resized DPI-aware frozen snapshot, independent projected input and reversible blur/close cleanup; no authentication work.");
    }

    private static void CaptureBlur(string? directory) {
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var content = new Grid { Background = new SolidColorBrush(Color.FromRgb(31, 32, 37)) };
        var lines = new StackPanel { Margin = new Thickness(28, 20, 0, 0) };
        foreach (string name in new[] { "实例管理", "实例设置", "模组", "资源包", "光影包", "Sodium Options API", "Fabric API Base" })
            lines.Children.Add(new TextBlock { Text = name, FontSize = 17, Foreground = Brushes.White,
                Height = 38, FontWeight = FontWeights.SemiBold });
        content.Children.Add(lines);
        var point = new Border { Background = Brushes.White, Width = 2, Height = 2, Margin = new Thickness(280, 80, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        content.Children.Add(point);
        var bar = new Border { Background = Brushes.White, Width = 2, Height = 100, Margin = new Thickness(280, 142, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        content.Children.Add(bar);
        var body = new Border { Child = content, CacheMode = new BitmapCache(.6) };
        var dialog = new Border { HorizontalAlignment = HorizontalAlignment.Right, Background = new SolidColorBrush(Color.FromArgb(175, 32, 33, 37)),
            Width = 240, Margin = new Thickness(0, 30, 24, 30), CornerRadius = new CornerRadius(16),
            Child = new TextBlock { Text = "模组依赖关系", Margin = new Thickness(22), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White } };
        var root = new Grid { Children = { body, new Border { Background = Brushes.Black, Opacity = .18 }, dialog } };
        var window = new Window { Content = root, Width = 620, Height = 310, WindowStyle = WindowStyle.None,
            Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            VisualAssetChecks.Drain();
            var blur = new BlurEffect { Radius = 6, KernelType = KernelType.Gaussian };
            UiEffects.SetBackend(window, 1);
            VisualAssetChecks.Pump(() => UiEffects.CanUseShader(body), "GPU modal comparison", 3000);
            UiEffects.AttachModalBlur(body, blur);
            Native.Check(body.Effect?.GetType().Name == "SceneBlurEffect" && content.Effect?.GetType().Name == "SceneBlurEffect"
                && dialog.Effect == null, "The two modal passes must stay on the background.");
            var pixels = new RenderTargetBitmap(620, 310, 96, 96, PixelFormats.Pbgra32);
            pixels.Render(root);
            var scan = new byte[28 * 4];
            pixels.CopyPixels(new Int32Rect(267, 190, 28, 1), scan, scan.Length, 0);
            var profile = Enumerable.Range(0, 28).Select(i => (int)scan[i * 4 + 2]).ToArray();
            int peak = Array.IndexOf(profile, profile.Max());
            int ripple = 0;
            for (int i = 1; i < profile.Length; i++)
                ripple += Math.Max(0, i <= peak ? profile[i - 1] - profile[i] : profile[i] - profile[i - 1]);
            Native.Check(peak is >= 12 and <= 15 && profile.Max() - profile.Min() is > 10 and < 120 && ripple <= 10,
                "A single line produced secondary peaks in the modal blur: " + string.Join(",", profile));
            Console.WriteLine($"PASS modal Gaussian profile, secondary contrast={ripple}.");
            if (!string.IsNullOrWhiteSpace(directory)) VisualAssetChecks.Save(pixels, Path.Combine(directory, "gpu.png"));
            UiEffects.SetBackend(window, 0);
            UiEffects.RefreshModalBlur(body);
            Native.Check(body.Effect == blur && content.Effect == null && dialog.Effect == null, "Returning to WPF left a shader attached.");
            if (!string.IsNullOrWhiteSpace(directory)) VisualAssetChecks.Render(root, Path.Combine(directory, "wpf.png"), 620, 310);
            var other = new DropShadowEffect();
            content.Effect = other;
            UiEffects.SetBackend(window, 1);
            UiEffects.RefreshModalBlur(body);
            Native.Check(body.Effect == blur && content.Effect == other, "Overwrote an unrelated child effect.");
            UiEffects.DetachModalBlur(body, null);
        } finally { window.Close(); }
    }

    private static void CheckLiveModal(bool legacy) {
        var type = legacy ? typeof(classic::PCL.FormMain).Assembly.GetType("PCL.GlassModalEffects", true)! :
            Native.Type("PCL.GlassModalEffects");
        var background = new Border { Background = Brushes.SteelBlue };
        var scrim = new Border();
        var dialog = new Border { Child = new TextBox { Text = "Live input" }, Width = 180, Height = 64 };
        var root = new Grid { Children = { background, scrim, dialog } };
        var window = new Window { Content = root, Width = 460, Height = 320, ShowActivated = false,
            ShowInTaskbar = false, Left = -30000, Top = -30000 };
        try {
            window.Show();
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            if (legacy) ClassicEffects.SetBackend(window, 1);
            else UiEffects.SetBackend(window, 1);
            VisualAssetChecks.Pump(() => legacy ? ClassicEffects.CanUseShader(background) : UiEffects.CanUseShader(background),
                $"WPF hardware tier for modal, classic={legacy}", 3000);
            using var effects = (IDisposable)Activator.CreateInstance(type, Native.Flags, null,
                [root, background, scrim, dialog], null)!;
            void Set(object? message) => Native.Call(type, "SetMessage", effects, message);
            Set(new object());
            Native.Check(background.Effect?.GetType().Name == "SceneBlurEffect" && dialog.Effect == null &&
                dialog.IsHitTestVisible && !background.IsHitTestVisible, $"Missing modal shader or input isolation, classic={legacy}.");
            Set(null);
            Set(new object());
            VisualAssetChecks.Drain();
            Native.Check(background.Effect?.GetType().Name == "SceneBlurEffect" && dialog.IsHitTestVisible,
                "Reopening a modal lost its background shader.");
            Set(null);
            VisualAssetChecks.Pump(() => background.Effect == null && background.IsHitTestVisible, "live modal release");
            Console.WriteLine($"PASS live modal reversal and release classic={legacy}.");
        } finally { window.Close(); }
    }

    private static void DialogTextRendering() {
        foreach (var type in new[] { ModMain.MyMsgBoxType.Text, ModMain.MyMsgBoxType.Input }) {
            using var dialog = new GlassMessageDialog(new ModMain.MyMsgBoxConverter {
                Type = type, Title = type == ModMain.MyMsgBoxType.Input ? "重命名版本" : "删除版本",
                Text = "Rapid Optimization界", Content = "世界", Button1 = "确定", Button2 = "取消"
            }, () => { }, _ => { });
            var card = (GlassSurface)Native.Get(dialog, "_card")!;
            if (!SystemParameters.HighContrast) {
                dialog.RefreshPalette();
                Color Fill(string key) => ((SolidColorBrush)dialog.FindResource(key)).Color;
                var neutral = Fill("GlassPresentationDialogFill");
                dialog.Resources["GlassPanelTintBrush"] = new SolidColorBrush(Colors.SeaGreen) { Opacity = .25 };
                dialog.RefreshPalette();
                var tinted = Fill("GlassPresentationDialogFill");
                var field = Fill("GlassPresentationField");
                Native.Check(tinted != neutral && tinted.A == neutral.A && tinted.G > tinted.R &&
                    field.A is > 0 and < 255 && field.G > field.R && Fill("GlassPresentationPrimaryFill").A < 255,
                    "The dialog or its controls did not pick up the panel tint over the shared frost.");
            }
            Native.Check(card.Effect is null && card.MaterialEffect is DropShadowEffect && card.CacheMode is null && dialog.UseLayoutRounding &&
                TextOptions.GetTextFormattingMode(dialog) == TextFormattingMode.Display,
                "The dialog rasterizes its foreground with a card effect or lays out glyphs between device pixels.");
        }
    }

    private static void DismissalDoesNotChooseAnAction() {
        foreach (bool escape in new[] { true, false }) {
            int actions = 0;
            var request = new ModMain.MyMsgBoxConverter {
                Type = ModMain.MyMsgBoxType.Text, Button1 = "取消", Button2 = "保存",
                Button2Action = () => actions++
            };
            using var dialog = new GlassMessageDialog(request, () => { }, _ => { });
            if (escape) dialog.HandleKey(System.Windows.Input.Key.Escape);
            else dialog.Dispose();
            Native.Check(request.IsExited && request.Result is null && !request.WaitFrame.Continue && actions == 0,
                "Dismissing a dialog selected an action without an explicit choice.");
        }
    }

    internal static void ClassicReportDialog(FixtureEnvironment environment) {
        var window = new Window();
        try {
            foreach (int choice in new[] { 1, 3 }) {
                var panel = new Grid();
                var queue = new ConcurrentQueue<ClassicShell.MainMessageData<int, int>>();
                var host = new ClassicShell.MainMessageHost<ClassicShell.MainMessageData<int, int>, int> {
                    Window = () => window, Panel = () => panel, IsUiThread = () => true, DragStop = () => { },
                    Queue = () => queue, Create = () => new(), Text = 1,
                    CreateText = request => {
                        request.Result = choice;
                        request.WaitFrame.Continue = false;
                        return new Border();
                    }
                };
                var messages = new ClassicShell.MainMessageRuntime<ClassicShell.MainMessageData<int, int>, int, int>(host);
                int result = messages.Show("Fixture", "Minecraft 出现错误", "确定", "", "导出错误报告");
                Native.Check(result == choice && queue.IsEmpty && panel.Children.Count == 1,
                    $"Classic report returned before the user chose button {choice}.");
                messages.Show("Notice");
                Native.Check(queue.Count == 1, "An ordinary notification unexpectedly waited for input.");
            }
        } finally { window.Close(); }
    }

    private static void PresentationFailureDoesNotChooseAnAction() {
        var window = new Window();
        var queue = new ConcurrentQueue<ModMain.MyMsgBoxConverter>();
        var host = new MainMessageHost<ModMain.MyMsgBoxConverter, ModMain.MyMsgBoxType> {
            Window = () => window, CanPresent = () => true, IsDirectMessageActive = () => false,
            PresentDirectMessage = _ => false, DragStop = () => { }, IsUiThread = () => true,
            Queue = () => queue, Create = () => new ModMain.MyMsgBoxConverter(),
            Text = ModMain.MyMsgBoxType.Text, Login = ModMain.MyMsgBoxType.Login
        };
        var messages = new MainMessageRuntime<ModMain.MyMsgBoxConverter, ModMain.MyMsgBoxType, PCL.Validate>(host);
        int requests = 0;
        host.RequestTick = () => requests++;
        messages.Show("Queued notice");
        Native.Check(requests == 1 && queue.Count == 1, "A non-blocking notice waited for the main timer.");
        messages.Tick();
        int result = messages.Show("Fixture", button1: "取消", button2: "保存");
        Native.Check(result == 0 && queue.IsEmpty, "A missing presenter reported a selected button.");
        host.PresentDirectMessage = request => {
            request.ContentFactory?.Invoke();
            return true;
        };
        result = messages.ConfirmContent("Fixture", "Fixture", "保存", () => throw new InvalidOperationException("Fixture presentation error"));
        Native.Check(result == 0 && queue.IsEmpty, "A presentation error reported a selected button or left the caller waiting.");
        window.Close();
    }
    private static void StateOnly() {
        Type state = Native.Type("PCL.GlassModalState");
        var request = new ModMain.MyMsgBoxConverter();
        using var dialog = new GlassMessageDialog(request, () => { }, _ => { });
        Native.Check((bool)Native.Call(state, "IsOpen", null, dialog)!, "An open dialog does not own modal state.");
        request.IsExited = true;
        Native.Check(!(bool)Native.Call(state, "IsOpen", null, dialog)!, "An exited dialog still owns modal state.");
        var panel = new Grid(); var unknown = new Grid(); panel.Children.Add(unknown);
        Native.Check(ReferenceEquals(Native.Call(state, "FindActive", null, panel), unknown), "Unknown visible modal became invisible.");
        unknown.Visibility = Visibility.Collapsed;
        Native.Check(Native.Call(state, "FindActive", null, panel) is null, "Collapsed unknown modal kept the scrim active.");
    }
    private static void Effects() {
        var root = new Grid();
        var background = new Grid { Background = Brushes.SteelBlue };
        var videoWallpaper = new Image { Stretch = Stretch.UniformToFill, Margin = new Thickness(29, 12, 0, 0) };
        var markers = new Canvas { IsHitTestVisible = false };
        var overflow = new Border { Background = Brushes.Orange, Width = 46, Height = 26 };
        Canvas.SetLeft(overflow, -32); Canvas.SetTop(overflow, -28); markers.Children.Add(overflow);
        var marker = new Border { Background = Brushes.Lime, Width = 24, Height = 24 };
        Canvas.SetLeft(marker, 42); Canvas.SetTop(marker, 34); markers.Children.Add(marker);
        background.Children.Add(videoWallpaper);
        background.Children.Add(markers);
        background.Children.Add(new TextBlock { Text = "Owned application scene", FontSize = 20 });
        var resize = new Canvas(); resize.Children.Add(new Border { Width = 8, Height = 300, Background = Brushes.Transparent });
        Panel.SetZIndex(resize, 15);
        var scrim = new Border { Background = Brushes.Black }; Panel.SetZIndex(scrim, 25);
        var videoBrush = new ImageBrush();
        var crashSnapshot = new Image { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var videoOverlay = new Border { Background = videoBrush, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        Panel.SetZIndex(videoOverlay, 24);
        var input = new TextBox { Text = "before" };
        var modalCard = new GlassSurface { BlurRadius = 22, Child = input };
        var dialog = new Border { Width = 280, Height = 160, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = modalCard };
        Panel.SetZIndex(dialog, 30);
        root.Children.Add(background); root.Children.Add(crashSnapshot); root.Children.Add(resize); root.Children.Add(videoOverlay); root.Children.Add(scrim); root.Children.Add(dialog);
        var window = new Window { Content = root, Width = 640, Height = 440, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        object? effects = null;
        try {
            window.Show(); window.UpdateLayout(); VisualAssetChecks.Drain();
            var projectedInput = input;
            int windowKeys = 0;
            root.KeyDown += (_, _) => windowKeys++;
            foreach (var key in new[] { System.Windows.Input.Key.F5, System.Windows.Input.Key.Escape })
            {
                projectedInput.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(projectedInput), Environment.TickCount, key) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            }
            Native.Check(windowKeys == 2, $"Two projected shortcuts reached the window {windowKeys} times.");
            Type cacheType = typeof(GlassSurface).Assembly.GetType("PCLLF.Wpf.Glass.WallpaperBlurCache", true)!;
            long buildsBeforeOpen = (long)Native.Property(cacheType, "BuildCount").GetValue(null)!;
            Type type = Native.Type("PCL.GlassModalEffects");
            effects = Activator.CreateInstance(type, Native.Flags, null, [root, background, background, scrim, dialog, videoOverlay, crashSnapshot], null)!;
            double companionBlur = double.NaN;
            Native.Property(type, "Companion").SetValue(effects, (Action<double, double>)((_, radius) => companionBlur = radius));
            object message = new(); Native.Call(type, "SetMessage", effects, message);
            Native.Check(GlassMaterial.GetWallpaperSource(dialog) is null && background.Effect is BlurEffect,
                "Opening an ordinary modal synchronously rasterized its frost source.");
            Native.Check(scrim.Visibility == Visibility.Visible && scrim.IsHitTestVisible && !background.IsHitTestVisible && !background.IsEnabled && dialog.IsHitTestVisible &&
                System.Windows.Input.KeyboardNavigation.GetTabNavigation(dialog) == System.Windows.Input.KeyboardNavigationMode.Cycle &&
                ReferenceEquals(root.InputHitTest(new Point(3, 90)), scrim), "The first modal frame left an outer resize grip clickable.");
            VisualAssetChecks.Pump(() => (double)Native.Property(type, "Progress").GetValue(effects)! > .999, "modal open endpoint");
            VisualAssetChecks.Drain();
            long buildsAfterOpen = (long)Native.Property(cacheType, "BuildCount").GetValue(null)!;
            Native.Check(buildsAfterOpen - buildsBeforeOpen <= 1, $"Modal open spring triggered {buildsAfterOpen - buildsBeforeOpen} wallpaper blur rebuilds instead of <= 1.");
            var first = GlassMaterial.GetWallpaperSource(dialog) as BitmapSource;
            Native.Check(first is { IsFrozen: true } && dialog.Effect is null && background.Effect is BlurEffect bodyBlur &&
                companionBlur == bodyBlur.Radius && companionBlur > 0,
                "Modal source did not use a frozen app-only snapshot with sharp foreground.");
            Native.Check(Math.Abs(first!.Width - background.ActualWidth) < .01 &&
                Math.Abs(first.Height - background.ActualHeight) < .01, "Reduced snapshot changed its logical size.");
            var sample = new byte[4];
            first!.CopyPixels(new Int32Rect((int)(54 * first.DpiX / 96), (int)(46 * first.DpiY / 96), 1, 1), sample, 4, 0);
            Native.Check(sample.SequenceEqual(new byte[] { 0, 255, 0, 255 }), "A visual overflowing the body shifted the modal snapshot origin.");
            projectedInput.Text = "edited-in-modal";
            Native.Check(input.Text == "edited-in-modal", "Projected modal text did not update its actual source.");
            Native.Call(type, "SetWindowResizing", effects, true);
            background.Width = 480; background.Height = 280; window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(ReferenceEquals(GlassMaterial.GetWallpaperSource(dialog), first), "Dragging replaced the modal screenshot before the final layout.");
            Native.Call(type, "SetWindowResizing", effects, false);
            VisualAssetChecks.Pump(() => GlassMaterial.GetWallpaperSource(dialog) is BitmapSource next && !ReferenceEquals(next, first), "modal resized snapshot");
            var resized = (BitmapSource)GlassMaterial.GetWallpaperSource(dialog)!; DpiScale dpi = VisualTreeHelper.GetDpi(background);
            Native.Check(resized.PixelWidth == (int)Math.Ceiling(background.ActualWidth * dpi.DpiScaleX) && resized.PixelHeight == (int)Math.Ceiling(background.ActualHeight * dpi.DpiScaleY),
                "Modal resize snapshot retained old bounds or ignored DPI.");
            // Populate the production cache even when the fixture's transparency preference is off.
            void CacheSnapshot(ImageSource source) {
                Native.Call(cacheType, "GetOrCreate", null, background, source, Stretch.Fill, modalCard.BlurRadius);
                Native.Check(HasCachedSnapshot(source), "The modal snapshot fixture did not populate the wallpaper cache.");
            }
            bool HasCachedSnapshot(ImageSource source) =>
                (bool)Native.Method(cacheType, "TryGet").Invoke(null, [background, source, Stretch.Fill, modalCard.BlurRadius, null])!;
            CacheSnapshot(resized);
            Native.Call(type, "SetMessage", effects, new object?[] { null });
            Native.Check(background.CacheMode == null && (background.Effect == null || background.Effect is BlurEffect),
                "Modal retained its downsampled cache into the sharp final frames.");
            Native.Check(background.IsHitTestVisible && background.IsEnabled && !dialog.IsHitTestVisible && !scrim.IsHitTestVisible, "Logical close delayed input ownership.");
            Native.Call(type, "SetMessage", effects, new object());
            Native.Check(background.CacheMode is BitmapCache && !background.IsHitTestVisible && dialog.IsHitTestVisible,
                "Reopening during close did not restore the blur cache and input ownership.");
            Native.Check(!HasCachedSnapshot(resized), "A replacement dialog retained the previous full-size snapshot in its wallpaper cache.");
            VisualAssetChecks.Drain();
            var reopened = (BitmapSource)GlassMaterial.GetWallpaperSource(dialog)!;
            CacheSnapshot(reopened);
            long buildsBeforeClose = (long)Native.Property(cacheType, "BuildCount").GetValue(null)!;
            Native.Call(type, "SetMessage", effects, new object?[] { null });
            VisualAssetChecks.Pump(() => background.Effect is null && scrim.Visibility == Visibility.Collapsed, "modal close fade endpoint");
            long buildsAfterClose = (long)Native.Property(cacheType, "BuildCount").GetValue(null)!;
            Native.Check(buildsAfterClose == buildsBeforeClose, $"Modal close spring triggered {buildsAfterClose - buildsBeforeClose} redundant wallpaper blur rebuilds.");
            Native.Check(GlassMaterial.GetWallpaperSource(dialog) is null, "Closed modal retained its focus snapshot.");
            Native.Check(!HasCachedSnapshot(reopened), "Closing the modal retained its full-size snapshot in the wallpaper cache.");

            Native.Call(type, "SetMessage", effects, new object());
            var queued = (System.Windows.Threading.DispatcherOperation)Native.Get(effects, "_snapshotRefresh")!;
            Native.Call(type, "SetMessage", effects, new object?[] { null });
            Native.Check(queued.Status == System.Windows.Threading.DispatcherOperationStatus.Aborted,
                "Closing an ordinary modal before its first paint kept the rasterization scheduled.");

            using var report = new GlassMessageDialog(new ModMain.MyMsgBoxConverter { Title = "Minecraft 出现错误", Text = "fixture", Button1 = "确定" }, () => { }, _ => { });
            Native.Call(type, "SetMessage", effects, report);
            VisualAssetChecks.Pump(() => (double)Native.Property(type, "Progress").GetValue(effects)! > .999, "static crash report opens");
            var still = crashSnapshot.Source as BitmapSource;
            Native.Check(still is { IsFrozen: true } && ReferenceEquals(GlassMaterial.GetWallpaperSource(dialog), still) &&
                ReferenceEquals(GlassMaterial.GetWallpaperHost(dialog), crashSnapshot) && crashSnapshot.Effect is BlurEffect &&
                background.Effect is null && background.CacheMode is null && background.Opacity == 0,
                "The static crash report needs one still shared by the visible body and the dialog.");
            marker.Background = Brushes.Blue;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(ReferenceEquals(crashSnapshot.Source, still), "A background control update invalidated the crash report's still.");
            Native.Call(type, "SetWindowResizing", effects, true);
            background.Width = 450; window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Check(ReferenceEquals(crashSnapshot.Source, still), "A live resize replaced the crash report's still.");
            Native.Call(type, "SetWindowResizing", effects, false);
            VisualAssetChecks.Pump(() => crashSnapshot.Source is BitmapSource next && !ReferenceEquals(next, still), "static crash report finishes resizing");
            var resizedStill = (BitmapSource)crashSnapshot.Source;
            resizedStill.CopyPixels(new Int32Rect((int)(54 * resizedStill.DpiX / 96), (int)(46 * resizedStill.DpiY / 96), 1, 1), sample, 4, 0);
            Native.Check(sample.SequenceEqual(new byte[] { 255, 0, 0, 255 }) && background.Opacity == 0,
                "Resizing captured a transparent or stale body behind the crash report.");
            Native.Call(type, "SetMessage", effects, new object?[] { null });
            VisualAssetChecks.Pump(() => crashSnapshot.Source is null && scrim.Visibility == Visibility.Collapsed, "static crash report releases its still");
            Native.Check(background.Opacity == 1 && background.IsEnabled && crashSnapshot.Visibility == Visibility.Collapsed && crashSnapshot.Effect is null,
                "Closing the crash report did not restore the live workspace.");

            var liveFrame = new WriteableBitmap(24, 16, 96, 96, PixelFormats.Pbgra32, null);
            videoWallpaper.Source = liveFrame;
            window.UpdateLayout(); VisualAssetChecks.Drain();
            Native.Call(cacheType, "RegisterVideoFrame", null, liveFrame);
            Native.Call(type, "SetVideoBackdrop", effects, videoWallpaper, liveFrame);
            Native.Call(type, "SetMessage", effects, report);
            VisualAssetChecks.Pump(() => (double)Native.Property(type, "Progress").GetValue(effects)! > .999, "live video modal opens");
            Native.Check(background.Effect is null && background.CacheMode is null && background.Opacity == 1 && crashSnapshot.Source is null &&
                companionBlur == 0 &&
                ReferenceEquals(GlassMaterial.GetWallpaperHost(dialog), videoWallpaper) &&
                ReferenceEquals(GlassMaterial.GetWallpaperSource(dialog), liveFrame) && ReferenceEquals(videoBrush.ImageSource, liveFrame),
                "Video modal did not reuse the same live frost for the dialog and its backdrop.");
            CheckVideoAlignment();
            background.Width = 460; window.UpdateLayout(); VisualAssetChecks.Drain();
            CheckVideoAlignment();
            Native.Check(background.Effect is null && ReferenceEquals(GlassMaterial.GetWallpaperSource(dialog), liveFrame),
                "Resizing the video modal replaced live frost with a whole-window snapshot.");
            Native.Call(type, "SetVideoBackdrop", effects, null, null);
            Native.Check(crashSnapshot.Source is BitmapSource { IsFrozen: true } && background.Opacity == 0,
                "Removing a video during the report did not switch to a static body.");
            Native.Call(type, "SetVideoBackdrop", effects, videoWallpaper, liveFrame);
            Native.Check(crashSnapshot.Source is null && background.Opacity == 1 && ReferenceEquals(videoBrush.ImageSource, liveFrame),
                "Switching to a video during the report left its live body concealed.");
            Native.Call(type, "SetMessage", effects, new object?[] { null });
            VisualAssetChecks.Pump(() => videoBrush.ImageSource is null && scrim.Visibility == Visibility.Collapsed,
                "video modal releases its shared texture after fading out");

            void CheckVideoAlignment() {
                Rect arranged = videoWallpaper.TransformToVisual(videoOverlay).TransformBounds(new Rect(videoWallpaper.RenderSize));
                Native.Check(videoBrush.ViewportUnits == BrushMappingMode.Absolute && videoBrush.Viewport == arranged && videoBrush.Stretch == Stretch.Fill,
                    "The video frost was cropped from a different location than the arranged wallpaper.");
            }
        } finally {
            (effects as IDisposable)?.Dispose(); window.Content = null; window.Close(); VisualAssetChecks.Drain();
        }
    }
    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root) {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (DependencyObject child in VisualDescendants(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }
}
