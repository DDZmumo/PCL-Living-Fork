// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace PCL;

/// <summary>A single-shot safety net for window transitions. It can complete on the UI dispatcher even
/// when the composition clock has stopped. It does not authorize closing or bypass the launch checks.</summary>
internal sealed class WindowMotion {
    private DispatcherTimer? _timer;
    private Action? _onTimeout, _reducedMotion;
    internal bool Armed => _timer != null;

    internal void Arm(Dispatcher dispatcher, double seconds, Action timeout, Action? reducedMotion = null) {
        Stop();
        _onTimeout = timeout;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromSeconds(seconds) };
        _timer.Tick += Expire;
        if (reducedMotion != null) {
            _reducedMotion = reducedMotion;
            SystemParameters.StaticPropertyChanged += OnPreferencesChanged;
            dispatcher.ShutdownStarted += Shutdown;
        }
        _timer.Start();
    }

    private void Shutdown(object? sender, EventArgs args) => Stop();

    // Only active transitions subscribe. Ignore a notification already queued when a
    // window closes or a second animation replaces this one. Performance mode still
    // keeps its initial loading feedback when Windows permits motion.
    private void OnPreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) {
        if (args.PropertyName is not (null or "" or nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast)) ||
            _timer is not { } timer || timer.Dispatcher.HasShutdownStarted) return;
        timer.Dispatcher.InvokeAsync(() => {
            if (timer == _timer) ReviewAccessibility(SystemParameters.ClientAreaAnimation, SystemParameters.HighContrast);
        }, DispatcherPriority.Normal);
    }

    internal void ReviewAccessibility(bool allowMotion, bool highContrast) {
        if ((allowMotion && !highContrast) || _reducedMotion is not { } finish) return;
        Stop();
        Mark("motion-suppressed");
        finish();
    }
    private void Expire(object? sender, EventArgs args) {
        if (sender != _timer) return;
        var complete = _onTimeout;
        Stop();
        complete?.Invoke();
    }
    internal void Stop() {
        if (_timer != null) {
            if (_reducedMotion != null) {
                SystemParameters.StaticPropertyChanged -= OnPreferencesChanged;
                _timer.Dispatcher.ShutdownStarted -= Shutdown;
                _reducedMotion = null;
            }
            _timer.Stop();
            _timer.Tick -= Expire;
            _timer = null;
        }
        _onTimeout = null;
    }

    // Do not skip the entrance on a slow frame. This clamps integration time, not rendering frequency.
    internal static double Step(double now, ref double previous) {
        double dt = double.IsNaN(previous) ? 0 : Math.Clamp(now - previous, 0, .025);
        previous = now;
        return dt;
    }

    internal static double LoadingProgress(bool folders, bool selection, bool workspace) =>
        selection && workspace ? 1 : (folders ? .25 : 0) + (selection ? .5 : 0) + (workspace ? .25 : 0);

    // The percentage uses vector glyph outlines. Only rebuild it at displayable precision
    // and at most 60 times per second. Completion and resets still appear immediately.
    internal struct Figure {
        private int _value;
        private DecorationCadence _cadence;
        internal bool Changed(double progress, double time) {
            int value = (int)(Math.Clamp(progress, 0, 1) * 10000);
            if (_value == value) return false;
            if (value is > 0 and < 10000 && !_cadence.Take(TimeSpan.FromSeconds(time), 60, out _)) return false;
            _value = value;
            return true;
        }
    }

    // Only a local replay installs a sink. No UI references, wall-clock timer or trace allocation at rest.
    [ThreadStatic] internal static Action<string, double, double>? Trace;
    internal static long Begin() => Trace == null ? 0 : Stopwatch.GetTimestamp();
    internal static void Mark(string stage, double progress = 0, long start = 0) {
        Trace?.Invoke(stage, progress, start == 0 ? 0 : Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
