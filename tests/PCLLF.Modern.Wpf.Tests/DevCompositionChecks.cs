// SPDX-License-Identifier: MPL-2.0
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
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
            Check(DevComposition.Eligible(host), $"D3D hardware unavailable. Tier={RenderCapability.Tier >> 16}, " +
                $"backend={UiEffects.GetBackend(host)}, embedded={UiEffects.Available}, highContrast={SystemParameters.HighContrast}");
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
            Check(CompositionNative.page_create(0, out var handle) == invalid && handle == 0, "Invalid HWND accepted.");
            Check(CompositionNative.page_show(0, Array.Empty<byte>(), 0, 0, 0, 0, 0, Array.Empty<float>(), 0) == invalid,
                "Invalid snapshot accepted.");
        }
        Console.WriteLine($"PASS Dev composition embedded={embedded}, software fallback, texture leases, 24 kernels and bounds.");
    }
}
