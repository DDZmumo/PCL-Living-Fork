// SPDX-License-Identifier: MPL-2.0
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using PCLLF.Wpf.Glass;

namespace PCLLF.Modern.Wpf.Tests;

// Local DLL only. All readbacks happen outside the measured submission path.
internal static partial class UiEffectsProbe {
    [DllImport(Library)] private static extern int ui_v1_options(IntPtr device, out IntPtr state);
    [DllImport(Library)] private static extern void ui_v1_options_release(ref IntPtr state);
    [DllImport(Library)] private static extern int ui_v1_filter(IntPtr state, [In] byte[] input, int bytes, int stride,
        [In] byte[] sample, int smallBytes, [In] int[] radii, int count, int layers, int offset, out double milliseconds);
    [DllImport(Library)] private static extern int ui_v1_draw_items(IntPtr state, [In] float[] data,
        int bytes, int count, out double milliseconds);

    private static void CompareVariants() {
        const int w = 1920, h = 1080, fw = 320, fh = 180, pad = 16, stride = 4*w + pad;
        var device = IntPtr.Zero;
        var state = IntPtr.Zero;
        try {
            Marshal.ThrowExceptionForHR(ui_v1_create(w, h, fw, fh, out device));
            Marshal.ThrowExceptionForHR(ui_v1_options(device, out state));
            var input = CreateInput(w, h, pad);
            var reduced = new byte[fw*fh*4];
            var cols = VideoWallpaperPlayback.SampleColumns(w, fw);
            const double sigma = 24d / 3 / 4;
            WallpaperBlurCache.ComputeBoxRadii(sigma, out int a, out int b, out int c);
            int[] radii = { a, a, b, b, c, c };
            var expected = Cpu(input, w, h, pad, fw, fh, sigma);
            var blurred = new byte[expected.Length];
            foreach (int layers in new[] { 0, 2, 3, 4 }) {
                foreach (int offset in layers == 0 ? new[] { 0 } : new[] { 0, 32, 64, 128, 192 }) {
                    foreach (bool small in new[] { false, true }) {
                        var elapsed = new double[24];
                        var costs = new double[elapsed.Length];
                        for (int i = -3; i < elapsed.Length; i++) {
                            long begin = Stopwatch.GetTimestamp();
                            if (small) VideoWallpaperPlayback.SampleFrost(MemoryMarshal.Cast<byte,uint>(input), stride/4,
                                h, cols, fh, reduced);
                            Marshal.ThrowExceptionForHR(ui_v1_filter(state, input, input.Length, stride, small ? reduced : null,
                                small ? reduced.Length : 0, radii, 6, layers, offset, out double milliseconds));
                            if (i < 0) continue;
                            elapsed[i] = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                            costs[i] = milliseconds;
                        }
                        Marshal.ThrowExceptionForHR(ui_v1_verify_pixels(device, 1, blurred, blurred.Length));
                        double error = 0, edge = 0;
                        int max = 0;
                        for (int i = 0; i < expected.Length; i++) {
                            int delta = Math.Abs(expected[i] - blurred[i]);
                            max = Math.Max(max, delta);
                            if (i % 4 == 3) {
                                if (blurred[i] != 255) throw new InvalidOperationException("Lost opaque alpha.");
                            } else {
                                error += delta;
                                if (i % 4 == 2) edge += delta;
                            }
                        }
                        if (layers == 0 && max != 0) throw new InvalidOperationException("CPU sampled upload changed the reference.");
                        if (costs.Any(t => t < 0)) throw new InvalidOperationException("Disjoint GPU timestamps.");
                        Array.Sort(elapsed);
                        Array.Sort(costs);
                        Console.WriteLine(FormattableString.Invariant($"FILTER,{layers},{offset},{(small ? "cpu-small" : "gpu-small")},{elapsed[12]:F4},{costs[12]:F4},{error/(fw*fh*3):F4},{edge/(fw*fh):F4},{max},{w*h*4+(small?reduced.Length:0)}"));
                    }
                }
            }
            CheckBatches(device, state, w, h);
            Console.WriteLine("PASS D3D11 exact filters, Kawase levels and ordered instancing.");
        } finally {
            ui_v1_options_release(ref state);
            ui_v1_options_release(ref state);
            ui_v1_destroy(ref device);
            ui_v1_destroy(ref device);
        }
    }

    private static void CheckBatches(IntPtr device, IntPtr state, int width, int height) {
        var output = new byte[width * height * 4];
        var quads = new float[256 * 12];
        void Item(int i, float x, float y, float w, float h, float r, float g, float b, float a, float radius, bool glass) {
            int start = i*12;
            quads[start] = x; quads[start+1] = y; quads[start+2] = w; quads[start+3] = h;
            quads[start+4] = r; quads[start+5] = g; quads[start+6] = b; quads[start+7] = a;
            quads[start+8] = radius; quads[start+9] = glass ? 1 : 0;
        }
        Item(0, 100, 100, 240, 136, 1, 0, 0, .5f, 10, false);
        Item(1, 140, 120, 240, 136, 0, 0, 1, .5f, 10, false);
        Marshal.ThrowExceptionForHR(ui_v1_draw_items(state, quads, 96, 2, out _));
        Marshal.ThrowExceptionForHR(ui_v1_verify_pixels(device, 0, output, output.Length));
        int mid = (150*width + 180)*4;
        if (Math.Abs(output[mid] - 128) > 1 || Math.Abs(output[mid+2] - 64) > 1 ||
            Math.Abs(output[mid+3] - 192) > 1 || output[(100*width+100)*4+3] != 0)
            throw new InvalidOperationException($"Compositing order or clip failed: {string.Join(',', output.AsSpan(mid,4).ToArray())}.");
        foreach (int n in new[] { 0, 12, 16, 256, 50 }) {
            var random = new Random(207);
            for (int i = 0; i < n; ++i) {
                if (n == 50) Item(i, (i%10)*192, i/10*216, 180, 204, .1f, .15f, .25f, .5f, 12, true);
                else Item(i, random.Next(width - 7), random.Next(height - 7), 6, 6, .82f, .91f, 1f, .5f, 3, false);
            }
            var elapsed = new double[30];
            var gpu = new double[elapsed.Length];
            for (int i = -3; i < elapsed.Length; ++i) {
                long start = Stopwatch.GetTimestamp();
                Marshal.ThrowExceptionForHR(ui_v1_draw_items(state, quads, n*48, n, out double cost));
                if (i < 0) continue;
                elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                gpu[i] = cost;
            }
            Marshal.ThrowExceptionForHR(ui_v1_verify_pixels(device, 0, output, output.Length));
            int covered = 0;
            for (int i = 3; i < output.Length; i += 4) if (output[i] != 0) covered++;
            if (n == 0 ? covered != 0 : covered < n*12 || (n == 50 && covered < 1700000))
                throw new InvalidOperationException("Unexpected instanced batch coverage.");
            Console.WriteLine(FormattableString.Invariant($"BATCH,{n},{n*48},{covered},{elapsed.Order().ElementAt(15):F4},{gpu.Order().ElementAt(15):F4}"));
        }
    }
}
