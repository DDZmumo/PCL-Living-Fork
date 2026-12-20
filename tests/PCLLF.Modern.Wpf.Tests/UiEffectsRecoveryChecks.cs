// SPDX-License-Identifier: MPL-2.0
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

internal static partial class UiEffectsProbe {
    // Keep all WPF locks on the owner dispatcher, and retire the device on a worker.
    private static Task Retire(Grid root, D3DImage[] pair, IntPtr device) {
        root.Children.Clear();
        return Detach(pair, device);
    }

    private static async Task Detach(D3DImage[] pair, IntPtr device) {
        bool detached = true;
        foreach (var plane in pair) {
            if (plane.PixelWidth == 0) continue;
            int attempt = 0;
            while (!TryAcquire(plane) && ++attempt < 40) await Task.Delay(5);
            if (attempt == 40) { detached = false; continue; }
            try { plane.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero); }
            finally { plane.Unlock(); }
        }
        if (!detached) throw new InvalidOperationException("Failed to retire shared WPF planes; aborting the isolated process.");
        if (device != IntPtr.Zero) await Task.Run(() => ui_v1_destroy(ref device));
    }

    // Real adapter/resources, synthetic fault notifications. Do not reset the user's graphics driver.
    private static async Task CheckRecovery(Grid root) {
        const int w = 853, h = 479, fw = 320, fh = 179, pad = 16, stride = w*4 + pad;
        var pixels = CreateInput(w, h, pad);
        int[] radii = { 1, 1, 1, 1, 2, 2 };
        var initial = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        var baseFrost = BitmapSource.Create(fw, fh, 96, 96, PixelFormats.Pbgra32, null,
            Cpu(pixels, w, h, pad, fw, fh, 2), fw*4);
        initial.Freeze();
        baseFrost.Freeze();
        Mount(root, initial, baseFrost);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        int generation = 0;
        foreach (var fault in new[] { "size", "stride", "format", "adapter", "upload", "present", "front-buffer", "removed", "none" }) {
            int current = ++generation;
            IntPtr handle = IntPtr.Zero;
            var planes = new[] { new D3DImage(), new D3DImage() };
            long started = Stopwatch.GetTimestamp();
            try {
                await Task.Run(() => Marshal.ThrowExceptionForHR(ui_v1_create(fault == "size" ? 0 : w, h, fw, fh, out handle)));
                if (fault is "format" or "adapter") throw new NotSupportedException();
                await Task.Run(() => Marshal.ThrowExceptionForHR(ui_v1_submit(handle, pixels, pixels.Length,
                    fault == "stride" ? 1 : stride, radii, fault == "upload" ? 5 : 6, out _)));
                for (int i = 0; i < planes.Length; i++) {
                    var plane = planes[i];
                    if (!TryAcquire(plane)) throw new InvalidOperationException("Initial WPF lock busy.");
                    try {
                        plane.SetBackBuffer(D3DResourceType.IDirect3DSurface9, ui_v1_surface(handle, i));
                        if (fault == "present" && i == 0) throw new COMException("Injected mid-bind fault", unchecked((int)0x887A0001));
                        plane.AddDirtyRect(new Int32Rect(0, 0, plane.PixelWidth, plane.PixelHeight));
                    } finally { plane.Unlock(); }
                }
                root.Children.Clear();
                Mount(root, planes[0], planes[1]);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (fault is "front-buffer" or "removed") {
                    if (fault == "front-buffer") {
                        await Task.Delay(50);
                        if (((Image)root.Children[0]).Source != planes[0]) throw new InvalidOperationException("Last frame was discarded.");
                    }
                    throw new COMException("Injected loss", unchecked((int)0x887A0005));
                }
                if (fault != "none") throw new InvalidOperationException("Fault did not stop submission.");
                Console.WriteLine($"RESTORE generation={current} gpuReadyMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}");
            } catch (Exception error) when (fault != "none" && error is ArgumentException or NotSupportedException or COMException) {
                ++generation;
                // A result already in the dispatcher queue must never reattach the old surface.
                var stale = root.Dispatcher.InvokeAsync(() => {
                    if (current == generation) throw new InvalidOperationException("Stale frame reattached.");
                }, DispatcherPriority.Background);
                var releasing = Retire(root, planes, handle);
                handle = IntPtr.Zero;
                await releasing;
                if (planes[0].PixelWidth != 0 || planes[1].PixelWidth != 0)
                    throw new InvalidOperationException("A retired image retained the device.");
                Mount(root, initial, baseFrost);
                await stale;
                if (root.Children.Count != 2 || !ReferenceEquals(((Image)root.Children[0]).Source, initial))
                    throw new InvalidOperationException("Missing CPU material after failure.");
                Console.WriteLine($"RECOVERY reason={fault} code={error.HResult:X8} generation={generation} cpuReadyMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}");
            } finally {
                if (handle != IntPtr.Zero) await Retire(root, planes, handle);
            }
        }
        Console.WriteLine("PASS real shared buffers and CPU handoff on injected failure; final GPU session rendered.");
        await CheckSharedRecovery(root, initial, baseFrost, pixels, stride, radii);
    }

    // One device backs both views. Clear both consumers before unbinding a plane.
    // Simulate a notification at the WPF boundary, not a machine-wide driver reset.
    private static async Task CheckSharedRecovery(Grid main, BitmapSource clear, BitmapSource frost,
        byte[] input, int stride, int[] radii) {
        var log = new Grid();
        var window = new Window { Content = log, ShowInTaskbar = false, ShowActivated = false,
            Width = 560, Height = 360, Left = -30000, Top = -30000 };
        var roots = new[] { main, log };
        int generation = 0, rejected = 0;
        void Replace(Grid root, ImageSource full, ImageSource small) {
            root.Children.Clear();
            Mount(root, full, small);
        }
        void CheckPair(ImageSource full, ImageSource small) {
            foreach (var root in roots) {
                if (root.Children.Count != 2 || ((Image)root.Children[0]).Source != full ||
                    ((GlassSurface)root.Children[1]).WallpaperSource != small ||
                    root.ActualWidth <= 0 || !root.IsVisible)
                    throw new InvalidOperationException("Host failed to retain a complete pair.");
            }
        }
        int w = clear.PixelWidth, h = clear.PixelHeight, fw = frost.PixelWidth, fh = frost.PixelHeight;
        try {
            window.Show();
            foreach (var root in roots) Replace(root, clear, frost);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            CheckPair(clear, frost);
            for (int pass = 0; pass < 3; ++pass) {
                var pair = new[] { new D3DImage(), new D3DImage() };
                int current = ++generation;
                IntPtr device = IntPtr.Zero;
                var timer = Stopwatch.StartNew();
                try {
                    await Task.Run(() => {
                        Marshal.ThrowExceptionForHR(ui_v1_create(w, h, fw, fh, out device));
                        Marshal.ThrowExceptionForHR(ui_v1_submit(device, input, input.Length, stride, radii, radii.Length, out _));
                    });
                    for (int i = 0; i < pair.Length; ++i) {
                        var plane = pair[i];
                        if (!plane.IsFrontBufferAvailable || !TryAcquire(plane))
                            throw new InvalidOperationException("Shared-window front buffer unavailable.");
                        try {
                            plane.SetBackBuffer(D3DResourceType.IDirect3DSurface9, ui_v1_surface(device, i));
                            plane.AddDirtyRect(new Int32Rect(0, 0, plane.PixelWidth, plane.PixelHeight));
                        } finally { plane.Unlock(); }
                    }
                    foreach (var root in roots) Replace(root, pair[0], pair[1]);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    CheckPair(pair[0], pair[1]);
                    // Dropping one reader must not evict the other reader's surface.
                    log.Children.Clear();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (((Image)main.Children[0]).Source != pair[0] || pair[0].PixelWidth != w || pair[1].PixelWidth != fw)
                        throw new InvalidOperationException("Detaching the log invalidated the primary surface.");
                    Mount(log, pair[0], pair[1]);
                    CheckPair(pair[0], pair[1]);
                    Console.WriteLine($"SHARED generation={generation} gpuReadyMs={timer.Elapsed.TotalMilliseconds:F2}");
                    var pending = new Task[roots.Length];
                    for (int index = 0; index < roots.Length; ++index) {
                        Grid recipient = roots[index];
                        pending[index] = recipient.Dispatcher.InvokeAsync(() => {
                            if (generation != current) { ++rejected; return; }
                            Replace(recipient, pair[0], pair[1]);
                        }, DispatcherPriority.Background).Task;
                    }
                    timer.Restart();
                    ++generation;
                    foreach (var root in roots) Replace(root, clear, frost);
                    CheckPair(clear, frost);
                    double ready = timer.Elapsed.TotalMilliseconds;
                    var releasing = Detach(pair, device);
                    device = IntPtr.Zero;
                    await Task.WhenAll(pending);
                    await releasing;
                    CheckPair(clear, frost);
                    if (pair[0].PixelWidth != 0 || pair[1].PixelWidth != 0 || rejected != 2 * (pass + 1))
                        throw new InvalidOperationException("Stale shared-frame callback or back buffer.");
                    Console.WriteLine($"SHARED generation={generation} cpuReadyMs={ready:F2} retireMs={timer.Elapsed.TotalMilliseconds:F2} rejected={rejected}");
                } finally {
                    if (device != IntPtr.Zero) {
                        log.Children.Clear();
                        await Retire(main, pair, device);
                    }
                }
            }
        } finally {
            log.Children.Clear();
            window.Close();
            main.Children.Clear();
        }
        Console.WriteLine("PASS shared D3D11 dual-host recovery, three teardown cycles, six stale frames rejected.");
    }
}
