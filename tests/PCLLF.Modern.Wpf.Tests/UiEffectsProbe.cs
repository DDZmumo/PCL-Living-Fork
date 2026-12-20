// SPDX-License-Identifier: MPL-2.0
// Explicit local experiment only. No native dependency is loaded by the launcher or normal WPF tests.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Threading;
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
    private const string Library = "PCLLF.LocalUiEffectsProbe";
    [DllImport(Library)] private static extern int ui_v1_create(int w, int h, int fw, int fh, out IntPtr device);
    [DllImport(Library)] private static extern void ui_v1_destroy(ref IntPtr device);
    [DllImport(Library)] private static extern IntPtr ui_v1_adapter(IntPtr device);
    [DllImport(Library)] private static extern IntPtr ui_v1_surface(IntPtr device, int plane);
    [DllImport(Library)] private static extern int ui_v1_submit(IntPtr device, [In] byte[] input, int bytes, int stride,
        [In] int[] radii, int count, out double milliseconds);
    [DllImport(Library)] private static extern int ui_v1_verify_pixels(IntPtr device, int plane, [Out] byte[] pixels, int bytes);

    private static void Load(string repository, string digest) {
        string path = Path.GetFullPath(Path.Combine(repository, "artifacts/ui-rendering-local/native",
            digest == "missing" ? "missing-test-library.dll" : "ui_effects.dll"));
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("UI probe DLL digest mismatch.");
        stream.Position = 0;
        using (var pe = new PEReader(stream, PEStreamOptions.LeaveOpen)) ValidateMachine(pe.PEHeaders.CoffHeader.Machine);
        var module = NativeLibrary.Load(path);
        foreach (string symbol in new[] { "ui_v1_create", "ui_v1_destroy", "ui_v1_submit", "ui_v1_surface",
            "ui_v1_verify_pixels", "ui_v1_adapter" }) ValidateExport(module, symbol);
        if (Environment.GetEnvironmentVariable("PCLLF_UI_RECOVERY") == "1") {
            try { ValidateMachine(Machine.I386); throw new InvalidOperationException("Wrong arch accepted."); }
            catch (BadImageFormatException) { Console.WriteLine("PASS wrong machine type rejected."); }
            try { ValidateExport(module, "ui_v0_incompatible"); throw new InvalidOperationException("Unknown API accepted."); }
            catch (EntryPointNotFoundException) { Console.WriteLine("PASS missing ABI rejected."); }
        }
        // One runner process, one module. The OS unloads it after all WPF COM references are gone.
        NativeLibrary.SetDllImportResolver(typeof(UiEffectsProbe).Assembly, (name, _, _) => name == Library ? module : IntPtr.Zero);
    }

    private static void ValidateMachine(Machine machine) {
        if (machine != Machine.Amd64 || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new BadImageFormatException();
    }
    private static void ValidateExport(IntPtr module, string symbol) {
        if (!NativeLibrary.TryGetExport(module, symbol, out _)) throw new EntryPointNotFoundException();
    }

    internal static int Run(string repository, string mode) {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = new Grid();
        var window = new Window {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = root,
            Width = 960, Height = 540, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false
        };
        int result = 1;
        root.Background = Brushes.DimGray;
        window.ContentRendered += Execute;
        async void Execute(object sender, EventArgs args) {
            window.ContentRendered -= Execute;
            try {
                if (mode != "cpu") {
                    try {
                        await Task.Run(() => Load(repository, mode));
                        if (Environment.GetEnvironmentVariable("PCLLF_UI_RECOVERY") == "1") {
                            await CheckRecovery(root);
                            result = 0;
                            return;
                        }
                        if (Environment.GetEnvironmentVariable("PCLLF_UI_VARIANTS") == "1") {
                            await Task.Run(CompareVariants);
                            result = 0;
                            return;
                        }
                        await Compare(root, 853, 479, 320, 179, 16, 1);
                        string clip = Environment.GetEnvironmentVariable("PCLLF_LOCAL_VIDEO_PROBE") switch {
                            "4k" => "perf-uhd.mp4",
                            "1080p" => "perf-video.mp4",
                            _ => null
                        };
                        await Compare(root, 1920, 1080, 320, 180, 0, 5,
                            clip == null ? null : Path.Combine(repository, "artifacts", "idle-investigation", clip));
                        Console.WriteLine("PASS native paired WPF sharing and exact pixel parity.");
                        result = 0;
                        return;
                    } catch (Exception ex) when (ex is IOException or InvalidDataException or DllNotFoundException or
                        BadImageFormatException or EntryPointNotFoundException or COMException or NotSupportedException) {
                        Console.WriteLine($"FALLBACK {ex.GetType().Name} {ex.HResult:X8} WPF");
                        if (mode != "missing" && mode != "bad-hash") result = 2;
                    }
                }
                var source = CreateInput(853, 479, 16);
                var plane = Cpu(source, 853, 479, 16, 320, 179, 2);
                var picture = BitmapSource.Create(853, 479, 96, 96, PixelFormats.Bgr32, null, source, 853*4 + 16);
                var frost = BitmapSource.Create(320, 179, 96, 96, PixelFormats.Pbgra32, null, plane, 320*4);
                Mount(root, picture, frost);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (root.Children.Count != 2 || plane.All(value => value == 0)) throw new InvalidOperationException("Missing CPU output.");
                Console.WriteLine("PASS CPU material mounted without the GPU bridge.");
                if (result != 2) result = 0;
            } catch (Exception error) { Console.Error.WriteLine(error); }
            finally { root.Children.Clear(); window.Close(); application.Shutdown(); }
        }
        window.Show();
        application.Run();
        return result;
    }

    private static void Mount(Grid root, ImageSource picture, ImageSource frost) {
        var host = new Image { Source = picture, Stretch = Stretch.Fill };
        if (!WallpaperBlurCache.IsVideoFrame(frost)) WallpaperBlurCache.RegisterVideoFrame(frost);
        root.Children.Add(host);
        root.Children.Add(new GlassSurface {
            WallpaperHost = host, WallpaperSource = frost, BlurRadius = 24, HighlightOpacity = 0,
            Margin = new Thickness(100, 80, 100, 80), CornerRadius = new CornerRadius(16),
            Background = Brushes.Transparent
        });
        root.UpdateLayout();
    }

    private static byte[] CreateInput(int w, int h, int pad) {
        int stride = w * 4 + pad;
        var bytes = new byte[stride * h];
        new Random(w).NextBytes(bytes); // random X byte and padding must not affect alpha or row alignment
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
            int i = y * stride + 4 * x;
            bytes[i] = (byte)((x / 17 + y / 29) % 2 * 255);
            bytes[i + 2] = (byte)(x < w / 2 ? 0 : 255);
        }
        return bytes;
    }

    private static byte[] Cpu(byte[] source, int w, int h, int padding, int fw, int fh, double sigma) {
        var result = new byte[fw * fh * 4];
        var columns = VideoWallpaperPlayback.SampleColumns(w, fw);
        VideoWallpaperPlayback.SampleFrost(MemoryMarshal.Cast<byte, uint>(source), w + padding / 4, h, columns, fh, result);
        WallpaperBlurCache.BlurPbgra32(result, fw, fh, sigma, sigma);
        return result;
    }

    // Unlike WriteableBitmap, D3DImage.LockImpl increments its nesting count
    // even on timeout. Balance that attempt before trying again on a later frame.
    private static bool TryAcquire(D3DImage plane) {
        if (plane.TryLock(new Duration(TimeSpan.Zero))) return true;
        plane.Unlock();
        return false;
    }

    // Keep the MF reader and COM teardown on a single MTA thread. One bounded
    // request at a time; the staging copy is common to the two benchmark paths.
    private sealed class Clip : IAsyncDisposable {
        private readonly BlockingCollection<TaskCompletionSource<bool>> requests = new(1);
        private readonly Task producer;
        internal Clip(string path, int w, int h, byte[] destination) {
            producer = Task.Factory.StartNew(() => {
                using var buffers = new VideoWallpaperBuffers(1);
                using var reader = new MediaFoundationVideoReader(path, new Size(w,h), buffers);
                foreach (var request in requests.GetConsumingEnumerable()) {
                    bool restarted = false;
                    while (true) {
                        if (!reader.Read(static _ => true, out var frame)) {
                            if (restarted) throw new InvalidDataException("Empty sample.");
                            reader.Seek(0);
                            restarted = true;
                            continue;
                        }
                        if (frame is not { } pixels) continue;
                        try {
                            if (pixels.Width != w || pixels.Height != h) throw new InvalidDataException("Unexpected decoded size.");
                            pixels.Buffer.Span.CopyTo(destination);
                        } finally { buffers.Return(pixels.Buffer); }
                        request.SetResult(true);
                        break;
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        internal async Task Read() {
            var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!requests.TryAdd(request)) throw new InvalidOperationException("Busy decoder.");
            Task completed = await Task.WhenAny(request.Task, producer).WaitAsync(TimeSpan.FromSeconds(10));
            await completed;
        }
        public async ValueTask DisposeAsync() {
            requests.CompleteAdding();
            await producer.WaitAsync(TimeSpan.FromSeconds(3));
            requests.Dispose();
        }
    }

    private static async Task Compare(Grid root, int w, int h, int fw, int fh, int pad, int rounds, string clip = null) {
        int stride = w * 4 + pad;
        var input = CreateInput(w, h, pad);
        double sigma = 24d / 3 / Math.Max(root.ActualWidth / fw, root.ActualHeight / fh);
        WallpaperBlurCache.ComputeBoxRadii(sigma, out int a, out int b, out int c);
        int[] radii = { a, a, b, b, c, c };
        var cpuFrost = new byte[fw * fh * 4];
        var samples = VideoWallpaperPlayback.SampleColumns(w, fw);
        var full = new Int32Rect(0, 0, w, h);
        var small = new Int32Rect(0, 0, fw, fh);
        var clearBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        var blurredBitmap = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Pbgra32, null);
        var pair = new[] { new D3DImage(), new D3DImage() };
        IntPtr device = IntPtr.Zero;
        try {
            long init = Stopwatch.GetTimestamp();
            await Task.Run(() => Marshal.ThrowExceptionForHR(ui_v1_create(w, h, fw, fh, out device)));
            Console.WriteLine($"ADAPTER {Marshal.PtrToStringUni(ui_v1_adapter(device))} init={Stopwatch.GetElapsedTime(init).TotalMilliseconds:F2} ms");
            double Submit() {
                Marshal.ThrowExceptionForHR(ui_v1_submit(device, input, input.Length, stride, radii, radii.Length, out double gpu));
                return gpu;
            }
            await Task.Run(() => {
                Submit();
                byte[] expected = Cpu(input, w, h, pad, fw, fh, sigma);
                byte[] clear = new byte[w * h * 4], blurred = new byte[expected.Length];
                Marshal.ThrowExceptionForHR(ui_v1_verify_pixels(device, 0, clear, clear.Length));
                Marshal.ThrowExceptionForHR(ui_v1_verify_pixels(device, 1, blurred, blurred.Length));
                for (int y = 0; y < h; ++y) for (int x = 0; x < w; ++x) {
                    int i = 4 * (y * w + x);
                    if (clear[i + 3] != 255 || !clear.AsSpan(i, 3).SequenceEqual(input.AsSpan(y*stride + x*4, 3)))
                        throw new InvalidOperationException($"Clear plane mismatch at {x},{y}.");
                }
                if (!expected.AsSpan().SequenceEqual(blurred))
                    throw new InvalidOperationException($"Blur plane mismatch at byte {Enumerable.Range(0, expected.Length).First(i => expected[i] != blurred[i])}.");
                Console.WriteLine($"PARITY {w}x{h} stride={stride} frost={fw}x{fh} readback={clear.Length+blurred.Length} bytes");
            });
            foreach (int index in new[] { 0, 1 }) {
                var plane = pair[index];
                if (!TryAcquire(plane)) throw new NotSupportedException("Cannot initialize a shared plane.");
                try { plane.SetBackBuffer(D3DResourceType.IDirect3DSurface9, ui_v1_surface(device, index)); }
                finally { plane.Unlock(); }
            }
            int busy = 0;
            using var process = Process.GetCurrentProcess();
            await using var video = clip == null ? null : new Clip(clip, w, h, input);
            int rate = clip == null ? 60 : clip.EndsWith("uhd.mp4", StringComparison.Ordinal) ? 24 : 30;
            int count = video == null ? 30 : 12 * rate;
            for (int round = 0; round < rounds; round++) {
                foreach (bool gpu in new[] { round % 2 == 0, round % 2 != 0 }) {
                    root.Children.Clear();
                    if (gpu) Mount(root, pair[0], pair[1]); else Mount(root, clearBitmap, blurredBitmap);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    long run = 0;
                    double initialCpu = 0;
                    for (int i = -2; i < count; i++) {
                        // Failed locks must obey the same cadence as successful submissions.
                        if (i != -2) {
                            double delay = video == null || i <= 0 ? 16 :
                                1000d*i/rate - Stopwatch.GetElapsedTime(run).TotalMilliseconds;
                            if (delay >= 1) await Task.Delay((int)delay);
                            else await Dispatcher.Yield(DispatcherPriority.Background);
                        }
                        if (i == 0) {
                            initialCpu = process.TotalProcessorTime.TotalMilliseconds;
                            run = Stopwatch.GetTimestamp();
                        }
                        long readStart = Stopwatch.GetTimestamp();
                        if (video == null) input[0] = (byte)(i + 2);
                        else await video.Read();
                        double decodeMs = Stopwatch.GetElapsedTime(readStart).TotalMilliseconds;
                        double gpuMs = -1;
                        long start = Stopwatch.GetTimestamp();
                        if (gpu) {
                            if (!pair[0].IsFrontBufferAvailable || !pair[1].IsFrontBufferAvailable)
                                throw new NotSupportedException("Shared front buffer is unavailable.");
                            if (!TryAcquire(pair[0])) { busy++; continue; }
                            try {
                                if (!TryAcquire(pair[1])) { busy++; continue; }
                                try {
                                    gpuMs = await Task.Run(Submit);
                                    pair[0].AddDirtyRect(full);
                                    pair[1].AddDirtyRect(small);
                                } finally { pair[1].Unlock(); }
                            } finally { pair[0].Unlock(); }
                        } else {
                            await Task.Run(() => {
                                VideoWallpaperPlayback.SampleFrost(MemoryMarshal.Cast<byte, uint>(input), stride/4, h, samples, fh, cpuFrost);
                                WallpaperBlurCache.BlurPbgra32(cpuFrost, fw, fh, sigma, sigma);
                            });
                            if (!clearBitmap.TryLock(new Duration(TimeSpan.Zero))) { busy++; continue; }
                            try {
                                if (!blurredBitmap.TryLock(new Duration(TimeSpan.Zero))) { busy++; continue; }
                                try {
                                    clearBitmap.WritePixels(full, input, stride, 0);
                                    blurredBitmap.WritePixels(small, cpuFrost, fw*4, 0);
                                } finally { blurredBitmap.Unlock(); }
                            } finally { clearBitmap.Unlock(); }
                        }
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (i >= 0) Console.WriteLine(FormattableString.Invariant($"SUBMIT,{w},{round},{(gpu ? "gpu" : "cpu")},{i},{ms:F4},{gpuMs:F4},{(gpu ? w*h*4 : 0)},{(gpu ? 0 : (w*h+fw*fh)*4)},0,{decodeMs:F4}"));
                    }
                    Console.WriteLine(FormattableString.Invariant($"COST,{w},{round},{(gpu ? "gpu" : "cpu")},{Stopwatch.GetElapsedTime(run).TotalMilliseconds:F1},{process.TotalProcessorTime.TotalMilliseconds-initialCpu:F1}"));
                }
            }
            Console.WriteLine($"BUSY {busy}");
            if (busy > 5) throw new InvalidOperationException("Too many missed texture locks for a representative comparison.");
        } finally { await Retire(root, pair, device); }
    }
}
