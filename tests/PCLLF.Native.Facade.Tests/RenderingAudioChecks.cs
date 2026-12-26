// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicWpf;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using System.Diagnostics;
using NAudio.Wave;
using PCLLF.Wpf.Glass;
using ClassicMotion = classicWpf::PCLLF.Wpf.Motion.MotionPreferences;
using PCLLF.Wpf.Motion;
using VisualProfile = PCLCS.VisualProfile;

namespace PCLLF.Native.Facade.Tests;

internal static class RenderingAudioChecks {
    // Device output is silence. Feed a separate synthetic signal of the same
    // duration to the analysis tap. The volume and audio inputs are untouched.
    internal sealed class SilentProvider(Action<float[], int> consume) : IWaveProvider {
        public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
        private readonly float[] _wave = Enumerable.Range(0, 48000).Select(i => .25f * (float)Math.Sin(i * .081)).ToArray();
        public int Read(byte[] buffer, int offset, int count) {
            Array.Clear(buffer, offset, count);
            int samples = count / WaveFormat.BlockAlign;
            while (samples > 0) {
                int take = Math.Min(samples, _wave.Length);
                consume(_wave, take);
                samples -= take;
            }
            return count;
        }
    }

    internal static void Device(Grid root) {
        var view = new GlassAudioVisualizer { Width = 820, Height = 300 };
        var tap = ModMusic.MusicSamples;
        var write = Native.Method(tap.GetType(), "Write").CreateDelegate<Action<int,float[],int,int,int>>(tap);
        var generation = (int)Native.Call(tap.GetType(), "Reset", tap, 48000)!;
        var offsets = new List<double>();
        using var wave = new WaveOutEvent();
        long callbackTicks = 0;
        int reads = 0;
        try {
            root.Children.Add(view);
            VisualAssetChecks.Drain();
            view.Update(true, true, GlassAudioVisualizer.SpectrumStyle.Bars);
            wave.Init(new SilentProvider((signal, samples) => {
                long start = Stopwatch.GetTimestamp();
                write(generation, signal, 0, samples, 1);
                Interlocked.Add(ref callbackTicks, Stopwatch.GetTimestamp() - start);
                Interlocked.Increment(ref reads);
            }));
            int bytes = wave.OutputWaveFormat.BlockAlign;
            Native.Call(tap.GetType(), "SetClock", tap, generation, (Func<long>)(() => wave.GetPosition()/bytes));
            var position = Native.Field(view.GetType(), "_position");
            view.MeasureStage = (stage, _) => {
                if (stage == "analyse" && position.GetValue(view) is ValueTuple<int,long> cursor)
                    offsets.Add(Math.Abs(cursor.Item2 - 4096 - wave.GetPosition()/bytes) / 48d);
            };
            wave.Play();
            long last = 0;
            for (int block = 0; block < 12; ++block) {
                UiEffects.SetBackend(view, block % 3);
                view.Update(true, true, (GlassAudioVisualizer.SpectrumStyle)(block % 2));
                VisualAssetChecks.Observe(5000);
                var next = wave.GetPosition();
                Native.Check(wave.PlaybackState == PlaybackState.Playing && next > last && tap.CaptureEnabled,
                    "The device stopped on a backend or style change.");
                Console.WriteLine($"CLOCK block={block} frames={next/bytes} analyses={offsets.Count}");
                last = next;
            }
            wave.Pause();
            view.Update(true, false, GlassAudioVisualizer.SpectrumStyle.Line);
            VisualAssetChecks.Observe(3750);
            Native.Check(!tap.CaptureEnabled && !(bool)Native.Get(view, "_hooked")! && offsets.Count > 300,
                "Device probe produced no data or kept rendering after pause.");
            var times = offsets.Order().ToArray();
            Console.WriteLine($"PASS silent device samples={times.Length} p50={times[times.Length/2]:F3}ms " +
                $"p95={times[(int)(times.Length*.95)]:F3}ms max={times[^1]:F3}ms writes={reads} " +
                $"tapUsPerWrite={callbackTicks*1e6/Stopwatch.Frequency/Math.Max(1, reads):F2}");
        } finally {
            view.MeasureStage = null;
            view.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Line);
            wave.Stop();
            Native.Call(tap.GetType(), "EndTrack", tap, generation);
            root.Children.Remove(view);
            VisualAssetChecks.Drain();
        }
    }

    internal static void Run(Grid root) {
        foreach (bool legacy in new[] { false, true }) {
            FrameworkElement view = legacy ? new classic::PCL.GlassAudioVisualizer() : new GlassAudioVisualizer();
            object input = legacy ? classic::PCL.ModMusic.MusicSamples : ModMusic.MusicSamples;
            Check(root, view, input, legacy);
        }
        CheckConcurrentSamples();
    }

    private static void Check(Grid root, FrameworkElement view, object tap, bool legacy) {
        var reset = Native.Method(tap.GetType(), "Reset").CreateDelegate<Func<int, int>>(tap);
        var write = Native.Method(tap.GetType(), "Write").CreateDelegate<Action<int, float[], int, int, int>>(tap);
        var setClock = Native.Method(tap.GetType(), "SetClock").CreateDelegate<Action<int, Func<long>>>(tap);
        var step = Native.Method(view.GetType(), "Advance").CreateDelegate<Action<TimeSpan>>(view);
        var stages = new Dictionary<string, List<double>>();
        void Measured(string name, double cost) {
            if (!stages.TryGetValue(name, out var items)) stages.Add(name, items = new());
            items.Add(cost);
        }
        Native.Property(view.GetType(), "MeasureStage").SetValue(view, (Action<string, double>)Measured);
        void Update(bool playing, int style = 0) => Native.Call(view.GetType(), "Update", view, true, playing,
            Enum.ToObject(view.GetType().GetNestedType("SpectrumStyle", Native.Flags)!, style));
        void Backend(int mode) {
            if (legacy) classicWpf::PCLLF.Wpf.Glass.UiEffects.SetBackend(view, mode);
            else UiEffects.SetBackend(view, mode);
        }
        byte[] Paint() {
            view.UpdateLayout();
            var bmp = new RenderTargetBitmap(800, 280, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(view);
            var bytes = new byte[800 * 280 * 4];
            bmp.CopyPixels(bytes, 3200, 0);
            return bytes;
        }

        var original = legacy ? ClassicMotion.Profile : MotionPreferences.Profile;
        void Select(VisualProfile profile) {
            if (legacy) ClassicMotion.SetProfile(profile); else MotionPreferences.SetProfile(profile);
        }
        view.HorizontalAlignment = HorizontalAlignment.Left;
        view.VerticalAlignment = VerticalAlignment.Top;
        view.Width = 800;
        view.Height = 280;
        root.Children.Add(view);
        root.UpdateLayout();
        VisualAssetChecks.Drain();
        try {
            Select(VisualProfile.Balanced);
            Update(true);
            Native.Check(!view.IsHitTestVisible && (bool)Native.Get(view, "_hooked")!, "Visible audio component did not subscribe.");
            var sample = new float[30720];
            long heard = 6144;
            int generation = 0;
            void Tone(int hz) {
                int old = generation;
                generation = reset(48000);
                setClock(generation, () => heard);
                for (int i = 0; i < sample.Length; ++i) sample[i] = .35f * (float)Math.Sin(2 * Math.PI * hz * i / 48000);
                write(generation, sample, 0, sample.Length, 1);
                write(old, new float[8192], 0, 8192, 1);
            }
            Tone(80);
            var start = TimeSpan.FromSeconds(1000);
            for (int i = 0; i < 144; i++) step(start + TimeSpan.FromSeconds(i / 144d));
            int balanced = stages["snapshot"].Count;
            Native.Check(stages["analyse"].Count == 1 && balanced is >= 29 and <= 31,
                "Balanced audio reanalysed unchanged samples or missed its 30 Hz limit.");
            Select(VisualProfile.Performance);
            Native.Check(!(bool)Native.Get(view, "_hooked")! && !(bool)Native.Property(tap.GetType(), "CaptureEnabled").GetValue(tap)!,
                "Performance mode retained the spectrum clock or sample tap.");
            Select(VisualProfile.Quality);
            Native.Check((bool)Native.Get(view, "_hooked")!, "The spectrum did not restart in quality mode.");
            Tone(80);
            start += TimeSpan.FromSeconds(1);
            for (int i = 0; i < 144; i++) step(start + TimeSpan.FromSeconds(i / 144d));
            int quality = stages["snapshot"].Count - balanced;
            int rate = PCLCS.VisualProfiles.SpectrumRate(VisualProfile.Quality,
                RenderCapability.Tier == 0 || RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly ||
                (legacy ? classicWpf::PCLLF.Wpf.Glass.UiEffects.IsCpu(view) : UiEffects.IsCpu(view)));
            Native.Check(Math.Abs(quality - rate) <= 1, "Quality audio missed its refresh budget.");
            Console.WriteLine($"PASS audio profiles classic={legacy} balanced={balanced} quality={quality} idle=0");
            double[] Targets() => (double[])Native.Get(view, "_targets")!;
            static int Peak(double[] x) => Array.IndexOf(x, x.Max());
            Native.Check(Targets().Length == 80 && Peak(Targets()) < 30 && Targets().Max() > .2, "Bass did not reach the low-frequency bands.");
            int analysis = stages["analyse"].Count;
            for (int i = 0; i < 40; ++i) {
                Tone(200 + i * 195);
                step(start + TimeSpan.FromSeconds(1 + i / (double)rate));
            }
            Native.Check(stages["analyse"].Count == analysis + 40 && Peak(Targets()) > 55, "Sweep missed an analysis frame or reversed direction.");
            Tone(0);
            start += TimeSpan.FromSeconds(40d / rate);
            step(start + TimeSpan.FromSeconds(2));
            Native.Check(Targets().All(x => x == 0), "Stale frequency energy on silent replacement.");
            Tone(820);
            for (int i = 0; i < 200; ++i) {
                heard = 6000 + i % 150 * 120; // Includes a backwards seek.
                step(start + TimeSpan.FromSeconds(2.1 + i / 60d));
            }
            foreach (int style in new[] { 0, 1 }) {
                Update(true, style);
                var levels = (double[])Native.Get(view, "_levels")!;
                for (int i = 0; i < levels.Length; ++i) levels[i] = .45 + .34 * Math.Sin(i * .19);
                Native.Set(view, "_presence", 1d);
                byte[]? reference = null;
                foreach (int backend in new[] { 0, 1, 2 }) {
                    Backend(backend);
                    stages.Remove("draw");
                    byte[] output = [];
                    for (int i = 0; i < 12; ++i) {
                        Native.Call(view.GetType(), "RefreshEffect", view);
                        view.InvalidateVisual();
                        output = Paint();
                    }
                    reference ??= output;
                    int Error(int i) => Math.Abs(output[i] - reference[i]);
                    var deltas = Enumerable.Range(0, 800 * 110).Select(i => Error((i + 800*170)*4+3)).Order().ToArray();
                    double mean = deltas.Average();
                    int coverage = Enumerable.Range(0, 800 * 280).Count(i => output[i * 4 + 3] > 8);
                    bool enabled = legacy ? classicWpf::PCLLF.Wpf.Glass.UiEffects.CanUseShader(view) : UiEffects.CanUseShader(view);
                    var draw = stages["draw"].Order().ToArray();
                    Console.WriteLine($"AUDIO classic={legacy} style={style} backend={backend} shader={view.Effect != null} " +
                        $"coverage={coverage} meanAlphaError={mean:F3} p95Alpha={deltas[(int)(.95*deltas.Length)]} drawUs={draw[draw.Length/2]*1000:F1}");
                    Native.Check(coverage > 5000 && enabled == (view.Effect != null) && (enabled ? mean < 7 : mean == 0),
                        "Spectrum did not preserve geometry, fallback or visual coverage.");
                    if (enabled) {
                        // Keep the existing drawing and change only the sampler. No InvalidateVisual
                        // here: a retained shader plane must show the new data and recover exactly.
                        var shader = view.Effect;
                        var saved = levels.ToArray();
                        Array.Fill(levels, .2);
                        Native.Call(view.GetType(), "RefreshEffect", view);
                        var changed = Paint();
                        saved.CopyTo(levels, 0);
                        Native.Call(view.GetType(), "RefreshEffect", view);
                        var restored = Paint();
                        Native.Check(ReferenceEquals(shader, view.Effect) && !changed.AsSpan().SequenceEqual(output) &&
                            restored.AsSpan().SequenceEqual(output), "Retained spectrum failed to track changed or restored bands.");
                        Console.WriteLine($"PASS retained spectrum classic={legacy} style={style}");
                    }
                }
            }
            int prior = stages["snapshot"].Count;
            for (int i = 0; i < 144; i++) step(start + TimeSpan.FromSeconds(6 + i / 144d));
            int capped = stages["snapshot"].Count - prior;
            Native.Check(capped is >= 29 and <= 31, "CPU mode missed the 30 Hz cap.");
            Update(false);
            for (int i = 0; i < 300 && (bool)Native.Get(view, "_hooked")!; i++) step(start + TimeSpan.FromSeconds(7 + i / 60d));
            Native.Check(!(bool)Native.Get(view, "_hooked")! && view.Effect == null && !(bool)Native.Property(tap.GetType(), "CaptureEnabled").GetValue(tap)!,
                "Audio rendering or capture survived pause decay.");
            int before = stages["snapshot"].Count;
            VisualAssetChecks.Observe(130);
            Native.Check(before == stages["snapshot"].Count, "Idle spectrum still updates.");
            foreach (var entry in stages) {
                var values = entry.Value.Skip(1).Order().ToArray();
                if (values.Length > 0) Console.WriteLine($"AUDIO-STAGE {legacy} {entry.Key} n={values.Length} medianUs={values[values.Length/2]*1000:F2} p95Us={values[(int)(.95*values.Length)]*1000:F2}");
            }
        } finally {
            root.Children.Remove(view);
            VisualAssetChecks.Drain();
            Select(original);
        }
    }

    private static void CheckConcurrentSamples() {
        var tap = new PCLLF.Presentation.Shell.MusicSampleTap { CaptureEnabled = true };
        var write = Native.Method(tap.GetType(), "Write").CreateDelegate<Action<int, float[], int, int, int>>(tap);
        var output = new float[8192];
        var input = new float[8192];
        using var started = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        var producer = Task.Run(() => {
            int i = 0;
            while (!stop.IsSet) {
                Array.Fill(input, (float)++i);
                write(0, input, 0, input.Length, 1);
                started.Set();
                Thread.Yield();
            }
        });
        int accepted = 0;
        try {
            Native.Check(started.Wait(3000), "Concurrent producer did not start.");
            for (int i = 0; i < 5000; ++i) {
                if (!tap.Snapshot(output, 0)) { Thread.Yield(); continue; }
                accepted++;
                Native.Check(output.AsSpan().IndexOfAnyExcept(output[0]) == -1, "Mixed two audio buffers.");
            }
        } finally { stop.Set(); producer.GetAwaiter().GetResult(); }
        Native.Check(accepted > 0, "Producer starved the consumer.");
        Console.WriteLine($"PASS spectrum sweep, seek, pause, 30/60 Hz and {accepted} coherent concurrent windows.");
    }
}
