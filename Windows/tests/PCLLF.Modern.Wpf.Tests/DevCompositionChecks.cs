// SPDX-License-Identifier: MPL-2.0
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static class DevCompositionChecks {
    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Separate from the hardware-independent ABI test. A failed import,
    // fallback or missing DComp target is a failed hardware test.
    internal static void Hardware() {
        var host = new Border { Background = Brushes.DarkOrange };
        var window = new Window { Content = host, Width = 400, Height = 240, ShowActivated = false };
        using var exit = new ComposedPageExit();
        try {
            window.Show();
            window.UpdateLayout();
            UiEffects.SetBackend(window, 1);
            // WPF can report the startup tier until the first render messages arrive.
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) => frame.Continue = false;
            timer.Start();
            try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            Check(UiEffects.UnavailableShaders().Length == 0 &&
                !ClassicWaterEffect.Shader.IsValueCreated && !TideEffect.Shader.IsValueCreated &&
                !SpectrumBarsEffect.Shader.IsValueCreated && !BubbleDissolveEffect.Shader.IsValueCreated,
                "Checking availability eagerly loaded unused shaders.");
            Check(UiEffects.UpdateClassicWater(host, host.RenderSize, 120, 150, .4, false) &&
                host.Effect is ClassicWaterEffect && !TideEffect.Shader.IsValueCreated,
                "Classic water must load independently of the card shader.");
            UiEffects.ReleaseClassicWater(host);
            Console.WriteLine("PASS lazy shader readiness and single-pass classic water attachment.");
            Check(UiEffects.BubbleMask(host, .3, .6, .46, false, true) && host.Effect is BubbleDissolveEffect,
                "Classic opening bubbles were not attached.");
            Check(UiEffects.BubbleMask(host, .3, .46, .38, true, false), "Classic closing bubbles were not attached.");
            UiEffects.SetBackend(window, 2);
            Check(!UiEffects.BubbleMask(host, .4, .46, .38, true, true) && host.Effect == null,
                "Classic CPU fallback retained a shader.");
            UiEffects.SetBackend(window, 1);
            Check(DevComposition.Eligible(host), $"D3D hardware unavailable. Tier={RenderCapability.Tier >> 16}, " +
                $"backend={UiEffects.GetBackend(host)}, embedded={UiEffects.Available}, highContrast={SystemParameters.HighContrast}");
            var prepare = exit.PrepareAsync(host);
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (!prepare.IsCompleted && deadline.ElapsedMilliseconds < 8000)
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(prepare.IsCompletedSuccessfully, "DComp device preparation timed out.");
            nint monitor = GlassCompositionHost.MonitorFromWindow(new WindowInteropHelper(window).Handle, 2);
            Marshal.ThrowExceptionForHR(CompositionNative.ui_video_create(320, 180, 160, 90, monitor, out var device));
            using (device)
            using (var input = new VideoWallpaperBuffers.FrameBuffer(320 * 180 * 4)) {
                Marshal.Copy(Enumerable.Repeat((byte)128, input.Size).ToArray(), 0, input.Pixels, input.Size);
                var radii = new[] { 1, 1, 2, 2, 3, 3 };
                Marshal.ThrowExceptionForHR(CompositionNative.ui_v1_submit(device, input, input.Size, 1280, radii, 6, out _));
                for (int i = 0; i < 2; ++i) {
                    var image = new D3DImage();
                    image.Lock();
                    try {
                        image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, CompositionNative.ui_v1_surface(device, i));
                        Check(image.PixelWidth == (320 >> i) && image.PixelHeight == (180 >> i), "Invalid plane dimensions.");
                        image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
                    } finally { image.Unlock(); }
                }
            }
            Check(exit.TryShow(host, new float[] { 1,1,0, .5f,.97f,-3, 0,.94f,-6 }) && exit.IsAligned(), "DComp exit did not attach.");
            exit.Cancel();
            Check(!exit.IsAligned() && host.IsHitTestVisible && host.Opacity == 1, "Exit cancellation changed the live host.");
            Console.WriteLine("PASS paired D3DImage surfaces and DirectComposition commit/cancel.");
        } finally { exit.Dispose(); window.Close(); }
    }

    internal static void SpectrumUploads() {
        foreach (var (width, rows) in new[] { (80, 1), (20, 3) }) {
            var texture = new SpectrumTexture(width, rows);
            var copy = new int[width * rows];
            Check(texture.Upload(), "First silent frame was skipped.");
            for (int i = 0; i < 60; ++i) Check(!texture.Upload(), "Repeated silence dirtied the spectrum.");
            for (int row = 0; row < rows; ++row) {
                texture.Pixels[(row + 1) * width - 1] = 0x123400 + row;
                Check(texture.Upload() && !texture.Upload(), "Changed spectrum coefficient did not upload exactly once.");
                texture.Image.CopyPixels(copy, width * 4, 0);
                Check(copy.Select(value => value & 0xffffff).SequenceEqual(texture.Pixels), "Stale spectrum bytes.");
            }
            Array.Clear(texture.Pixels);
            Check(texture.Upload() && !texture.Upload(), "Returning to silence left old spectrum data.");
            Console.WriteLine($"PASS spectrum {width}x{rows} repeated=60 extraWrites=0 changedRows={rows}");
        }
    }

    internal static void MotionPlanes(bool requireHardware) {
        SpectrumUploads();
        Check(DevComposition.RailRequested == UiEffects.Available &&
              DevComposition.ModalRequested == UiEffects.Available &&
              !DevComposition.PageRequested && !DevComposition.VideoRequested, "Unexpected motion switches.");
        if (UiEffects.Available && !UiEffects.ForceCpu) {
            GlassPixelChecks.CheckSpectrum();
            GlassPixelChecks.CheckReveal();
        }
        var original = new DropShadowEffect();
        var blur = new BlurEffect { Radius = 3 };
        var body = new Border { Background = Brushes.SteelBlue, Effect = original };
        var rail = new GlassSurface {
            Width = 176, Height = 128, IsBackdropSurface = true, PaintsWallpaper = false,
            Background = Brushes.SteelBlue, BorderBrush = Brushes.White, HighlightOpacity = 0,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Child = new Button { Content = "Focus" }
        };
        var dialog = new TextBlock { Text = "Dialog" };
        var window = new Window { Content = new Grid { Children = { body, rail, dialog } },
            ShowActivated = false, Width = 480, Height = 320 };
        static int Planes(DependencyObject element) {
            int count = element is UIElement { Effect: RailRevealEffect } ? 1 : 0;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                count += Planes(VisualTreeHelper.GetChild(element, i));
            return count;
        }
        try {
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            UiEffects.SetBackend(window, 1);
            bool gpu = DevComposition.RailRequested && UiEffects.CanUseShader(rail);
            Check(!requireHardware || gpu, "Motion test requires active hardware shaders.");
            UiEffects.AttachModalBlur(body, blur);
            var first = body.Effect;
            foreach (int width in new[] { 64, 125, 93, 168, 64 }) {
                rail.SetPaintSize(width, 100);
                blur.Radius = width / 32d;
                UiEffects.RefreshModalBlur(body);
                window.UpdateLayout();
                Check(Planes(rail) == (gpu ? 1 : 0) && rail.Child.Effect == null && rail.Effect == null,
                    "Rail effect escaped its paint plane or was not mounted.");
                Check(first == body.Effect && (gpu ? first is SceneBlurEffect : first == blur) && dialog.Effect == null,
                    "Modal blur changed ownership or affected foreground.");
            }
            if (gpu) {
                rail.SetValue(UiEffects.DisabledShadersProperty, UiShader.Rail);
                Check(Planes(rail) == 0 && body.Effect == first && UiEffects.Supports(rail, UiShader.Glass),
                    "Local rail failure disabled other glass or modal shaders.");
                rail.ClearValue(UiEffects.DisabledShadersProperty);
                Check(Planes(rail) == 1, "Clearing a local failure did not restore the rail.");
            }
            UiEffects.SetBackend(window, 2);
            Check(Planes(rail) == 0 && body.Effect == blur, "CPU policy did not remove motion shaders.");
            UiEffects.SetBackend(window, 1);
            rail.SetPaintWidth(null);
            UiEffects.DetachModalBlur(body, original);
            UiEffects.SetBackend(window, 0);
            Check(Planes(rail) == 0 && body.Effect == original, "Motion cleanup left a retained effect.");
            Console.WriteLine($"PASS rail and live modal lifecycle, active={gpu} tier={RenderCapability.Tier >> 16}.");
        } finally { window.Close(); }
    }

    internal static void Run() {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        foreach (int hr in new[] { unchecked((int)0x80004001), unchecked((int)0x80004002) }) {
            var error = Marshal.GetExceptionForHR(hr, new IntPtr(-1));
            Check(error != null && VideoWallpaperPlayback.RecoverableImport(error),
                $"Unsupported decoder format 0x{hr:X8} did not select the upload fallback.");
        }
        var recovery = new VideoWallpaperPlayback.GpuRecovery();
        recovery.Fail(new InvalidOperationException(), 10);
        Check(!recovery.Allowed(2009) && recovery.Allowed(2010), "Front buffer retry delay.");
        recovery.Fail(new TimeoutException(), 3000);
        Check(!recovery.Allowed(90000), "Repeated device loss caused an unbounded retry.");
        recovery.Reset();
        Check(recovery.Allowed(90000), "Monitor change did not reset the retry budget.");
        recovery.Fail(new NotImplementedException(), 90000);
        Check(!recovery.Allowed(100000), "Incompatible device retried.");

        var poses = new float[] { 1,1,0, 0,.94f,-6 };
        Check(ComposedPageExit.DevicePoses(poses, 1.5f)[5] == -9 &&
            ComposedPageExit.DevicePoses(poses, 2)[5] == -12 && poses[5] == -6, "DPI offsets accumulated.");
        var page = new Border();
        var ancestor = new Border { Child = page };
        ancestor.Measure(new Size(200, 120));
        ancestor.Arrange(new Rect(0, 0, 200, 120));
        Check(ComposedPageExit.InsideClips(page), "Unclipped exit rejected.");
        ancestor.Clip = new RectangleGeometry(new Rect(0, 0, 170, 120));
        ancestor.Arrange(new Rect(0, 0, 200, 120));
        Check(!ComposedPageExit.InsideClips(page), "Exit escaped the ancestor clip.");

        var slots = new CompositionNative.TextureSlots();
        var held = Enumerable.Range(0, 6).Select(_ => slots.Rent()).ToArray();
        Check(held.Distinct().Count() == 6, "A decoded frame reused a live texture.");
        bool full = false;
        try { slots.Rent(); } catch (InvalidOperationException) { full = true; }
        Check(full, "Unbounded decoder surface pool.");
        slots.Return(held[2]);
        Check(slots.Rent() == held[2], "Returning a superseded frame did not release its texture.");

        var radii = new int[6];
        foreach (double x in new[] { 0, .25, 1, 3.5, 8, 16.2 })
        foreach (double y in new[] { 0, .5, 4.2, 8 }) {
            Check(VideoWallpaperPlayback.FillRadii(radii, x, y, 320, 180), "Valid radius rejected.");
            WallpaperBlurCache.ComputeBoxRadii(x, out int a, out int b, out int c);
            WallpaperBlurCache.ComputeBoxRadii(y, out int d, out int e, out int f);
            Check(radii.SequenceEqual(new[] { a,d,b,e,c,f }), "Blur kernels disagree.");
        }
        Check(VideoWallpaperPlayback.FillRadii(radii, 10, 10, 1, 1) && radii.All(r => r == 0),
            "Degenerate texture was sampled beyond its edge.");
        Check(!VideoWallpaperPlayback.FillRadii(radii, 50, 1, 320, 180), "Unsupported kernel was silently truncated.");

        var assembly = typeof(UiEffects).Assembly;
        bool embedded = assembly.GetManifestResourceInfo(DevComposition.Resource) != null;
        Check(embedded == UiEffects.Available, "Experimental resources were split.");
        Check(!assembly.GetManifestResourceNames().Any(r => r.EndsWith("ui_effects.dll")), "Probe in runtime package.");
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCLLF_D3D")))
            Check(DevComposition.VideoRequested == embedded && DevComposition.RetainedPages == embedded && !DevComposition.PageRequested &&
                DevComposition.ModalRequested == embedded && DevComposition.RailRequested == embedded &&
                !DevComposition.ImportRequested, "Prefer GPU must opt into composition and retain the isolated decoder.");
        if (Environment.GetEnvironmentVariable("PCLLF_D3D") == "both")
            Check(DevComposition.VideoRequested == embedded && DevComposition.PageRequested == embedded,
                "Composition flags ignored the build configuration.");

        var owner = new Window();
        UiEffects.SetBackend(owner, 1);
        Check(!DevComposition.Eligible(owner), "Software rendering did not override D3D preference.");
        if (embedded) {
            // Exercise the actual embedded module and its ABI on a host without a GPU.
            const int invalid = unchecked((int)0x80070057);
            Check(CompositionNative.ui_video_create(0, 0, 0, 0, 0, out var device) == invalid && device.IsInvalid,
                "Video component accepted invalid dimensions.");
            using (device) {
                Check(CompositionNative.ui_video_copy(device, 0, 0, 1, 1) == invalid, "Invalid sample accepted.");
                Check(CompositionNative.ui_video_submit(device, 6, radii, 6, out _) == invalid, "Invalid slot accepted.");
                Check(CompositionNative.ui_video_manager(device, 0) < 0, "Invalid manager accepted.");
            }
            Check(CompositionNative.page_attach(0, 0) == invalid, "Invalid HWND accepted.");
            Check(CompositionNative.page_show(0, Array.Empty<byte>(), 0, 0, 0, 0, 0, Array.Empty<float>(), 0) == invalid,
                "Invalid snapshot accepted.");
        }
        Console.WriteLine($"PASS Dev composition embedded={embedded}, software fallback, texture leases, 24 kernels and bounds.");
    }
}
