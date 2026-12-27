// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

// The art is external data from NeurolingsCE. See NeuroScene/Companions/CREDITS.txt.
// No Shimeji expressions, pack scripts or external processes run in the launcher.
internal sealed class NeuroCompanions : Canvas, IDisposable
{
    const double SizeDip = 90, Gap = 78;
    const double Gravity = 1100;
    const double HugDuration = 1.65;
    static readonly string[] Stride = ["shime1a", "shime2", "shime1b", "shime3"];
    static readonly string[] Run = ["run1", "run2", "run3", "run4"];
    static readonly string[] Hug = ["hug01", "hug02", "hug03", "hug04", "hug06", "hug07", "hug08", "hug09", "hug10"];
    // The source pack's floor-sitting images end at the sweater hem. The
    // dangling pose includes both shoes and can sit on the floating shadow.
    const string SeatedPose = "shime31";
    static readonly string[] Common = ["shime1", "shime1pat", "shime4", "shime5", SeatedPose,
        "shime18", "shime19a", "shime22", "shime47", .. Stride, .. Run];

    sealed record Frame(BitmapSource Picture, byte[] Alpha, double FootInset)
    {
        internal static Frame Load(string file, bool alignFeet = false)
        {
            using var stream = NeuroSceneOptions.OpenRead(file);
            var image = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            if (image.PixelWidth is < 1 or > 192 || image.PixelHeight is < 1 or > 136)
                throw new InvalidDataException("桌宠帧尺寸不匹配。");
            var source = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            source.Freeze();
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            // Hit tests only need one bit per texel. Preserve the original
            // threshold and the last occupied pixel for seated foot alignment.
            int count = pixels.Length / 4, last = -1;
            var alpha = new byte[(count + 7) / 8];
            for (int i = 0; i < count; i++) {
                if (pixels[i * 4 + 3] < 48) continue;
                alpha[i >> 3] |= (byte)(1 << (i & 7));
                last = i;
            }
            // The two seated sprites have different transparent margins.
            // Move the whole, unmodified image so its last solid row meets the shadow.
            double inset = 0;
            if (alignFeet) {
                if (last >= 0) inset = SizeDip * (source.PixelHeight - 1 - last / source.PixelWidth) / source.PixelHeight;
            }
            return new Frame(source, alpha, inset);
        }
    }

    sealed class Sprite : Image
    {
        readonly MatrixTransform transform = new();
        Frame? current;
        internal double X, Y, Speed, Wait, ReactFor, LandFor;
        internal int Direction;
        internal bool Seated;
        internal readonly System.Windows.Shapes.Ellipse Shadow = new() {
            Width = 56, Height = 10, IsHitTestVisible = false,
            Fill = new RadialGradientBrush(Color.FromArgb(70, 58, 28, 66), Color.FromArgb(0, 58, 28, 66)),
            RenderTransform = new TranslateTransform()
        };
        internal Sprite(int index)
        {
            Name = index == 0 ? "Neuron" : "Eviling";
            AutomationProperties.SetName(this, index == 0 ? "Neuro 桌宠" : "Evil 桌宠");
            ToolTip = "点击互动 · 拖到另一位身边抱抱";
            RenderTransform = transform;
            Width = Height = SizeDip;
            Stretch = Stretch.Fill;
            Cursor = Cursors.Hand;
            SetValue(GlassLauncherView.PreventWindowDragProperty, true);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
            Direction = index == 0 ? 1 : -1;
            Wait = index == 0 ? 2.8 : 4.3;
        }

        internal void Ground(double x, double floor, double altitude)
        {
            var offset = (TranslateTransform)Shadow.RenderTransform;
            offset.X = x - Shadow.Width * .5;
            offset.Y = floor - Shadow.Height * .5;
            Shadow.Opacity = Math.Clamp(1 - altitude / 175, .12, 1);
        }

        internal void Show(Frame frame, double x, double foot, bool mirror)
        {
            if (current != frame) {
                current = frame;
                Source = frame.Picture;
                Width = SizeDip * frame.Picture.PixelWidth / frame.Picture.PixelHeight;
            }
            var matrix = new Matrix(mirror ? -1 : 1, 0, 0, 1, x + Width * (mirror ? .5 : -.5), foot - Height + frame.FootInset);
            if (transform.Matrix != matrix) transform.Matrix = matrix;
        }

        // Only opaque parts of a pose take input. In particular the transparent
        // corners and all the space between companions still belong to the page.
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit)
        {
            var p = hit.HitPoint;
            if (current == null || p.X < 0 || p.Y < 0 || p.X >= ActualWidth || p.Y >= ActualHeight) return null;
            int w = current.Picture.PixelWidth, h = current.Picture.PixelHeight;
            int x = Math.Min(w - 1, (int)(p.X * w / ActualWidth));
            int y = Math.Min(h - 1, (int)(p.Y * h / ActualHeight));
            int pixel = y * w + x;
            return (current.Alpha[pixel >> 3] & (1 << (pixel & 7))) != 0 ? new PointHitTestResult(this, p) : null;
        }
    }

    readonly Grid parent;
    readonly FrameworkElement launchCard;
    readonly Button launch;
    readonly Sprite[] twins = [new(0), new(1)];
    readonly Dictionary<string, Frame>[] frames = [new(), new()];
    DecorationCadence cadence;
    bool disposed, ready, animate, active, enabled, launching, positioned;
    int held = -1;
    Point press;
    Vector grip;
    bool dragging;
    double left, right, floor, time, hugTime, hugX, launchStart;
    internal bool Hugging => hugTime > 0;
    internal bool IsAnimating { get; private set; }

    internal NeuroCompanions(GlassLauncherView view)
    {
        parent = (Grid)view.FindName("MainColumn");
        launchCard = (FrameworkElement)view.FindName("SecondarySurface");
        launch = (Button)view.FindName("LaunchButton");
        Grid.SetRow(this, 1);
        ClipToBounds = true;
        Visibility = Visibility.Hidden;
        foreach (var twin in twins) {
            twin.MouseLeftButtonDown += Press;
            twin.MouseMove += Drag;
            twin.MouseLeftButtonUp += Release;
            twin.LostMouseCapture += Lost;
            Children.Add(twin);
        }
        foreach (var twin in twins) {
            SetZIndex(twin.Shadow, -1);
            Children.Add(twin.Shadow);
        }
        SizeChanged += Resize;
        launchCard.SizeChanged += Resize;
        IsVisibleChanged += OnVisibility;
        parent.Children.Add(this);
        _ = LoadAsync();
    }

    async Task LoadAsync()
    {
        try {
            await Task.Run(() => {
                for (int i = 0; i < 2; i++) {
                    string folder = Path.Combine(NeuroSceneOptions.Assets, "Companions", i == 0 ? "neuron" : "eviling");
                    foreach (string pose in Common)
                        frames[i][pose] = Frame.Load(Path.Combine(folder, pose + ".png"), alignFeet: pose == SeatedPose);
                    string[] extras = i == 0 ? ["shime29", "shime29a"] : ["tutel1", .. Hug];
                    foreach (string pose in extras) frames[i][pose] = Frame.Load(Path.Combine(folder, pose + ".png"));
                }
            });
            if (disposed) return;
            ready = true;
            ArrangeLane();
            ApplyState();
        } catch (Exception error) {
            if (!disposed) {
                ready = false;
                ApplyState();
                MeloongCore.Logger.Warn(error, "无法加载 Neuro 桌宠");
            }
        }
    }

    internal void Update(bool show, bool interactive, bool allowMotion, bool starting)
    {
        if (show && !enabled) Dispatcher.InvokeAsync(RefreshLane, System.Windows.Threading.DispatcherPriority.Loaded);
        enabled = show;
        active = interactive;
        animate = allowMotion;
        if (starting && !launching) launchStart = time;
        launching = starting;
        ApplyState();
    }

    void OnVisibility(object sender, DependencyPropertyChangedEventArgs e) => SyncClock();
    void Resize(object sender, SizeChangedEventArgs e) { ArrangeLane(); ApplyState(); }

    internal void RefreshLane()
    {
        if (disposed || !enabled) return;
        ArrangeLane();
        ApplyState();
    }

    void ArrangeLane()
    {
        if (disposed || ActualWidth < 1 || ActualHeight < 1 || !launchCard.IsLoaded) return;
        bool cardLeft = NeuroSceneOptions.CardOnLeft;
        double edge = launchCard.TranslatePoint(new Point(cardLeft ? launchCard.ActualWidth : 0, 0), this).X;
        // Keep the active lane opposite the launch card, including after a
        // preset change where the card size stays exactly the same.
        double oldLeft = left, oldWidth = right - left;
        left = (cardLeft ? Math.Max(0, edge) : 0) + SizeDip / 2 + 15;
        double end = (cardLeft ? ActualWidth - 148 : Math.Min(ActualWidth, edge)) - SizeDip / 2 - 12;
        double bottom = ActualHeight - 12;
        if (end < left + 2 * Gap || bottom < SizeDip + 70) { positioned = false; return; }
        double lane = end - left;
        if (!positioned) {
            twins[0].X = left + lane * .18;
            twins[1].X = left + lane * .65;
            twins[1].Seated = true;
        } else {
            foreach (var twin in twins) {
                twin.X = left + (twin.X - oldLeft) * lane / oldWidth;
                if (twin.Y > 0) twin.Y = Math.Min(twin.Y, bottom - SizeDip - 50);
            }
            hugX = Math.Clamp(left + (hugX - oldLeft) * lane / oldWidth, left + Gap / 2, end - Gap / 2);
        }
        right = end;
        floor = bottom;
        positioned = true;
    }

    void ApplyState()
    {
        if (disposed) return;
        bool show = ready && enabled && positioned;
        if (!show || !active || !animate) CancelGrip();
        if (!show || !animate) {
            hugTime = 0;
            foreach (var twin in twins) {
                twin.Y = twin.Speed = twin.ReactFor = twin.LandFor = 0;
                if (twin.Wait < 0) twin.Wait = 2;
            }
        }
        Visibility = show ? Visibility.Visible : Visibility.Hidden;
        IsHitTestVisible = show && active && animate;
        SyncClock();
        if (show) Paint();
    }

    // The same output tap as the spectrum. No second decoder, FFT or timer.
    float[]? samples;
    double energy, pulse;
    internal double MusicPulse => pulse;

    void FollowMusic(double dt)
    {
        bool playing = ModMusic.MusicState == ModMusic.MusicStates.Play;
        ModMusic.MusicSamples.SetRhythmCapture(playing);
        if (!playing) { energy = pulse = 0; return; }
        samples ??= new float[512];
        pulse *= Math.Exp(-9 * dt);
        if (!ModMusic.MusicSamples.Snapshot(samples, .01)) return;
        double total = 0;
        foreach (float sample in samples) total += sample * sample;
        double rms = Math.Sqrt(total / samples.Length);
        if (!double.IsFinite(rms)) return;
        double attack = Math.Max(0, rms - energy);
        energy += (rms - energy) * (1 - Math.Exp(-4 * dt));
        pulse = Math.Max(pulse, Math.Clamp(attack * 5 + rms * .35, 0, 1));
    }

    void SyncClock()
    {
        bool run = !disposed && ready && enabled && IsVisible && active && animate;
        if (run == IsAnimating) return;
        IsAnimating = run;
        cadence = default;
        if (run) DecorationClock.Add(Tick);
        else {
            DecorationClock.Remove(Tick);
            ModMusic.MusicSamples.SetRhythmCapture(false);
            energy = pulse = 0;
        }
    }

    void Tick(TimeSpan now)
    {
        if (!IsAnimating || !cadence.Take(now, 30, out double dt)) return;
        time += dt;
        FollowMusic(dt);
        if (Hugging) {
            hugTime = Math.Max(0, hugTime - dt);
            if (!Hugging) {
                for (int i = 0; i < twins.Length; i++) {
                    var twin = twins[i];
                    twin.X = hugX + (i == 0 ? -Gap : Gap) / 2;
                    twin.Wait = 1.6 + i;
                    twin.Seated = false;
                    twin.ReactFor = .8;
                    twin.Direction = i == 0 ? 1 : -1;
                }
            }
        } else {
            for (int i = 0; i < twins.Length; i++) {
                var twin = twins[i];
                if (held == i) continue;
                twin.ReactFor = Math.Max(0, twin.ReactFor - dt);
                twin.LandFor = Math.Max(0, twin.LandFor - dt);
                if (twin.Y > 0 || twin.Speed != 0) {
                    twin.Speed -= Gravity * dt;
                    twin.Y += twin.Speed * dt;
                    if (twin.Y <= 0) {
                        twin.Y = twin.Speed = 0;
                        Land(i);
                        if (Hugging) break;
                    }
                    continue;
                }
                if (twin.ReactFor > 0 || twin.LandFor > 0 || twin.IsMouseOver || launch.IsMouseOver || launching) continue;
                twin.Wait -= dt;
                if (twin.Wait >= 0) continue;
                twin.Seated = false;
                double next = twin.X + twin.Direction * 39 * dt;
                bool near = Math.Abs(next - twins[1-i].X) < Gap;
                if (near || next < left || next > right || twin.Wait <= -2.25) {
                    twin.Direction *= -1;
                    twin.Wait = 3.3 + i;
                    twin.Seated = true;
                } else twin.X = next;
            }
        }
        Paint();
    }

    void Paint()
    {
        twins[1].Visibility = twins[1].Shadow.Visibility = Hugging ? Visibility.Hidden : Visibility.Visible;
        if (Hugging) {
            int n = Math.Clamp((int)((HugDuration - hugTime) / .125), 0, Hug.Length - 1);
            twins[0].Ground(hugX, floor, 0);
            twins[0].Show(frames[1][Hug[n]], hugX, floor, false);
            return;
        }
        for (int i = 0; i < twins.Length; i++) {
            var twin = twins[i];
            string pose;
            bool mirror = twin.Direction > 0;
            if (held == i && dragging) pose = "shime5";
            else if (twin.Y > 0 || twin.Speed != 0) pose = twin.Speed > 0 ? "shime22" : "shime4";
            else if (twin.LandFor > 0) pose = twin.LandFor > .12 ? "shime18" : "shime19a";
            else if (twin.ReactFor > .9) pose = "shime1pat";
            else if (twin.ReactFor > 0) pose = i == 1 ? "tutel1" : (int)(time * 5) % 2 == 0 ? "shime29" : "shime29a";
            else if (launching) {
                mirror = true;
                pose = time - launchStart < 1.4 ? Run[(int)(time * 10) % Run.Length] : "shime47";
            }
            else if (launch.IsMouseOver) { pose = "shime47"; mirror = true; }
            else if (twin.IsMouseOver) pose = "shime1";
            else if (twin.Wait < 0) pose = Stride[(int)(time * 7) % Stride.Length];
            else pose = twin.Seated ? SeatedPose : "shime1";
            double bounce = held == i || launching || twin.Y > 0 || twin.ReactFor > 0 || twin.LandFor > 0
                ? 0 : pulse * (i == 0 ? 6 : 5);
            twin.Ground(twin.X, floor, twin.Y + bounce);
            twin.Show(frames[i][pose], twin.X, floor - twin.Y - bounce, mirror);
        }
    }

    internal void React(int index)
    {
        if (!IsAnimating || Hugging) return;
        var twin = twins[index];
        twin.ReactFor = 1.25;
        twin.Wait = 3.5;
        Paint();
    }

    internal void DropCompanion(int index, Point position)
    {
        if (!IsAnimating || Hugging) return;
        var twin = twins[index];
        twin.X = Math.Clamp(position.X, left, right);
        twin.Y = Math.Clamp(floor - position.Y - SizeDip * .5, 0, floor - SizeDip - 50);
        twin.Speed = 0;
        twin.Seated = false;
        twin.Wait = 2;
        if (twin.Y < SizeDip * .55) {
            twin.Y = 0;
            Land(index);
        }
        Paint();
    }

    void Land(int index)
    {
        var twin = twins[index];
        var other = twins[1-index];
        if (held < 0 && Math.Abs(other.X - twin.X) < Gap && other.Y == 0) {
            hugX = Math.Clamp((other.X + twin.X) / 2, left + Gap / 2, right - Gap / 2);
            hugTime = HugDuration;
        } else twin.LandFor = .22;
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        if (!IsAnimating || Hugging || held >= 0) return;
        int index = sender == twins[0] ? 0 : 1;
        var pos = e.GetPosition(this);
        if (!twins[index].CaptureMouse()) return;
        held = index;
        press = pos;
        grip = new Point(twins[index].X, floor - twins[index].Y) - pos;
        e.Handled = true;
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (held < 0 || e.LeftButton != MouseButtonState.Pressed) return;
        Point p = e.GetPosition(this);
        if (!dragging && Math.Abs(p.X - press.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - press.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragging = true;
        var twin = twins[held];
        twin.X = Math.Clamp(p.X + grip.X, left, right);
        twin.Y = Math.Clamp(floor - p.Y - grip.Y, 0, floor - SizeDip - 50);
        Paint();
        e.Handled = true;
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        if (held < 0) return;
        int index = held;
        bool moved = dragging;
        var twin = twins[index];
        CancelGrip();
        if (moved) DropCompanion(index, new Point(twin.X, floor - twin.Y - SizeDip / 2));
        else React(index);
        e.Handled = true;
    }

    void Lost(object sender, MouseEventArgs e)
    {
        if (held < 0) return;
        held = -1;
        dragging = false;
    }

    void CancelGrip()
    {
        int index = held;
        held = -1;
        dragging = false;
        if (index >= 0 && twins[index].IsMouseCaptured) twins[index].ReleaseMouseCapture();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelGrip();
        SyncClock();
        launchCard.SizeChanged -= Resize;
        SizeChanged -= Resize;
        IsVisibleChanged -= OnVisibility;
        parent.Children.Remove(this);
    }
}
