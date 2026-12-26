// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

// Both assemblies use the same presentation and frame pacing. Their frequency
// analysis and envelope curves retain the original shell-specific tuning.
internal sealed partial class GlassAudioVisualizer {
    private Window? _host;
    private DecorationCadence _cadence;
    private bool _observing;
    internal Action<string, double>? MeasureStage { get; set; }
    private long Started() => MeasureStage == null ? 0 : Stopwatch.GetTimestamp();
    private void Finished(string stage, long start) {
        if (start != 0) MeasureStage?.Invoke(stage, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    private void Observe() {
        IsVisibleChanged += (_, _) => UpdateHook();
        Loaded += (_, _) => {
            if (_observing) return;
            _observing = true;
            _host = Window.GetWindow(this);
            if (_host != null) { _host.StateChanged += WindowChanged; _host.Closed += Detach; }
            SystemParameters.StaticPropertyChanged += AccessibilityChanged;
            MotionPreferences.ProfileChanged += ProfileChanged;
            UpdateHook();
        };
        Unloaded += Detach;
    }
    private void ProfileChanged(object? sender, EventArgs args) {
        _cadence = default;
        UpdateHook();
    }
    private void WindowChanged(object? sender, EventArgs args) => UpdateHook();
    private void AccessibilityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) {
        if (args.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))) return;
        if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(() => { if (_observing) UpdateHook(); });
    }
    private void Detach(object? sender, EventArgs args) {
        _observing = false;
        if (_host != null) { _host.StateChanged -= WindowChanged; _host.Closed -= Detach; _host = null; }
        SystemParameters.StaticPropertyChanged -= AccessibilityChanged;
        MotionPreferences.ProfileChanged -= ProfileChanged;
        Unhook();
    }
    internal void Update(bool enabled, bool playing, SpectrumStyle style)
    {
        if (_style != style) { _style = style; Effect = null; InvalidateVisual(); }
        bool active = enabled && playing;
        Visibility visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (_active == active && Visibility == visibility) return;
        _active = active;
        Visibility = visibility;
        if (!enabled) { _presence = 0; Array.Clear(_levels); }
        UpdateHook();
    }

    private void UpdateHook()
    {
        bool visible = _observing && IsLoaded && IsVisible && _host?.WindowState != WindowState.Minimized && MotionPreferences.AllowsAnimation;
        if (!visible && _presence > 0) { _presence = 0; Array.Clear(_levels); InvalidateVisual(); }
        SetCapture(visible && _active);
        bool want = visible && (_active || _presence > .001);
        if (want && !_hooked) { _hooked = true; _cadence = default; DecorationClock.Add(OnFrame); }
        else if (!want) Unhook();
    }

    private void Unhook()
    {
        SetCapture(false);
        if (Effect != null) Effect = null;
        if (!_hooked) return;
        _hooked = false;
        DecorationClock.Remove(OnFrame);
    }

    private void SetCapture(bool capture)
    {
        if (_capturing == capture) return;
        _capturing = capture;
        _position = null;
        ResetAnalysis();
        ModMusic.MusicSamples.CaptureEnabled = capture;
    }


    private void OnFrame(TimeSpan now) {
        if (_hooked) Advance(now);
    }

    internal void Advance(TimeSpan now) {
        int hz = PCLCS.VisualProfiles.SpectrumRate(MotionPreferences.Profile, UiEffects.IsCpu(this) ||
            RenderCapability.Tier == 0 || RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly);
        if (hz == 0 || !_cadence.Take(now, hz, out double dt)) return;
        if (dt == 0) dt = 1 / 60d;
        int count = BarCount(ActualWidth);
        if (_levels.Length != count) {
            _levels = new double[count];
            _targets = new double[count];
            _position = null;
            ResetAnalysis();
        }
        _presence += ((_active ? 1 : 0) - _presence) * (1 - Math.Exp(-dt / (_active ? .35 : .5)));
        var track = _position?.Generation;
        int rate = 0;
        bool changed = false;
        long stage = Started();
        bool valid = _active && count > 0 && ModMusic.MusicSamples.SnapshotIfChanged(_samples, Lag, _samples.Length / 2,
            ref _position, out changed, out rate);
        Finished("snapshot", stage);
        if (valid && changed) {
            if (track != _position?.Generation) {
                ResetAnalysis();
                if (track != null) Array.Clear(_levels);
            }
            stage = Started();
            Analyse(rate);
            Finished("analyse", stage);
        }
        Smooth(dt, count, valid);
        stage = Started();
        var previous = Effect;
        RefreshEffect();
        Finished("upload", stage);
        stage = Started();
        // The shader reads a retained transparent rectangle. WPF propagates sampler and
        // constant changes directly. Only CPU geometry and a path switch need a fresh drawing.
        if (Effect == null || !ReferenceEquals(previous, Effect)) InvalidateVisual();
        Finished("invalidate", stage);
        if (!_active && _presence < .002) { _presence = 0; Array.Clear(_levels); Unhook(); }
    }

    internal void RefreshEffect() {
        if (!UiEffects.Available || !UiEffects.CanUseShader(this) || _levels.Length == 0 || _presence < .001) {
            if (Effect != null) Effect = null;
            return;
        }
        double amplitude = ActualHeight * MaxHeightShare;
        var color = (Foreground as SolidColorBrush)?.Color ?? Colors.White;
        if (_style == SpectrumStyle.Bars)
            UiEffects.UpdateBars(this, _levels, _presence, color, amplitude, BarWidth);
        else if (PrepareWave(ActualWidth, ActualHeight, amplitude))
            UiEffects.UpdateLine(this, _points, _presence, color, ActualHeight, amplitude);
        else if (Effect != null) Effect = null;
    }

    private static int BarCount(double width) => Math.Clamp((int)((width + BarGap) / (BarWidth + BarGap)), 0, 200);

    protected override void OnRender(DrawingContext context) {
        long start = Started();
        Draw(context);
        Finished("draw", start);
    }

    private void Draw(DrawingContext context) {
        int bands = _levels.Length, count = BarCount(ActualWidth);
        double width = ActualWidth, height = ActualHeight;
        if (bands == 0 || count == 0 || _presence <= .001 || width <= 0 || height <= 0) return;
        double maxHeight = height * MaxHeightShare;
        if (Effect != null) {
            double visible = _style == SpectrumStyle.Line ? Math.Min(height, maxHeight + 6) : maxHeight;
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, height - visible, width, visible));
            return;
        }
        if (_style == SpectrumStyle.Line)
        {
            DrawLine(context, count, width, height, maxHeight);
            return;
        }
        // The gaps stretch a little so the first and last bars meet the left and right edges exactly.
        double gap = count > 1 ? (width - count * BarWidth) / (count - 1) : 0;
        double left = count > 1 ? 0 : (width - BarWidth) / 2, bottom = height;
        _fill ??= Gradient();
        _fill.StartPoint = new Point(0, bottom - maxHeight);
        _fill.EndPoint = new Point(0, bottom);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext stream = geometry.Open())
        {
            double radius = BarWidth / 2;
            for (int bar = 0; bar < count; bar++)
            {
                double level = LevelAt(bar, count);
                if (level < .015) continue; // silence draws nothing
                double barHeight = BarWidth + level * (maxHeight - BarWidth);
                double x = left + bar * (BarWidth + gap), y = bottom - barHeight;
                // Rounded top, square foot standing on the edge.
                stream.BeginFigure(new Point(x, y + radius), true, true);
                stream.ArcTo(new Point(x + BarWidth, y + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                stream.LineTo(new Point(x + BarWidth, bottom), true, false);
                stream.LineTo(new Point(x, bottom), true, false);
            }
        }
        geometry.Freeze();
        context.PushOpacity(_presence);
        context.DrawGeometry(_fill, null, geometry);
        context.Pop();
    }

    // Level of bar `index` of `count` (bass at index 0); the outermost few bars taper so the row melts into the corners.
    private double LevelAt(int index, int count)
    {
        int band = Math.Clamp((int)((double)index / count * _levels.Length), 0, _levels.Length - 1);
        double edge = Math.Min(index + 1, count - index) / Math.Min(5d, count / 2d);
        return _levels[band] * _presence * Math.Min(1, .55 + .45 * edge);
    }

    // Level at a horizontal fraction (0 = left / bass, 1 = right / treble), weighted towards the loudest band it spans.
    private double LevelAtFraction(double from, double to)
    {
        int length = _levels.Length;
        int first = Math.Clamp((int)(from * length), 0, length - 1), last = Math.Clamp((int)Math.Ceiling(to * length) - 1, first, length - 1);
        double peak = 0, sum = 0;
        for (int band = first; band <= last; band++) { peak = Math.Max(peak, _levels[band]); sum += _levels[band]; }
        double level = .6 * peak + .4 * sum / (last - first + 1);
        double edge = Math.Min(from + to, 2 - from - to) / 2 / .06; // taper the outer 6 %
        return level * _presence * Math.Min(1, .5 + .5 * edge);
    }

    // A smooth wave (Catmull-Rom through evenly spaced points) with a filled body fading upwards, a soft glow and a crisp line.
    private void DrawLine(DrawingContext context, int count, double width, double height, double maxHeight)
    {
        if (!PrepareWave(width, height, maxHeight)) return;
        var samples = _points;
        int points = samples.Length;
        var wave = new StreamGeometry();
        var body = new StreamGeometry();
        using (StreamGeometryContext line = wave.Open())
        using (StreamGeometryContext fill = body.Open())
        {
            line.BeginFigure(samples[0], false, false);
            fill.BeginFigure(new Point(0, height), true, true);
            fill.LineTo(samples[0], false, false);
            for (int index = 0; index < points - 1; index++)
            {
                Point p0 = samples[Math.Max(0, index - 1)], p1 = samples[index], p2 = samples[index + 1], p3 = samples[Math.Min(points - 1, index + 2)];
                var c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
                var c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
                line.BezierTo(c1, c2, p2, true, true);
                fill.BezierTo(c1, c2, p2, false, true);
            }
            fill.LineTo(new Point(width, height), false, false);
        }
        wave.Freeze();
        body.Freeze();

        Color color = Foreground is SolidColorBrush solid ? solid.Color : Colors.White;
        _area ??= new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, GradientStops = {
            new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0),
            new GradientStop(Color.FromArgb(78, color.R, color.G, color.B), .65),
            new GradientStop(Color.FromArgb(120, color.R, color.G, color.B), 1) } };
        _area.StartPoint = new Point(0, height - maxHeight);
        _area.EndPoint = new Point(0, height);
        if (_glowPen is null)
        {
            _glowPen = new Pen(new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)), 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _glowPen.Freeze();
        }
        if (_linePen is null)
        {
            _linePen = new Pen(new SolidColorBrush(Color.FromArgb(210, color.R, color.G, color.B)), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _linePen.Freeze();
        }
        context.PushOpacity(_presence);
        context.DrawGeometry(_area, null, body);
        context.DrawGeometry(null, _glowPen, wave);
        context.DrawGeometry(null, _linePen, wave);
        context.Pop();
    }

    // Theme text colour: faint at the top of the tallest bar, firmer at the base.
    private LinearGradientBrush Gradient()
    {
        Color color = Foreground is SolidColorBrush solid ? solid.Color : Colors.White;
        return new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(18, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(70, color.R, color.G, color.B), .65),
                new GradientStop(Color.FromArgb(105, color.R, color.G, color.B), 1)
            }
        };
    }
}
