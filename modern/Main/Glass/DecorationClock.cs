// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows.Media;

namespace PCL;

/// <summary>One display callback for the active shell's audio and decor on the current Dispatcher.
/// WPF owns animation clocks and the player's decode clock remains independent.</summary>
internal static class DecorationClock {
    [ThreadStatic] private static Action<TimeSpan>? _tick;
    [ThreadStatic] private static TimeSpan? _last;

    internal static bool Active => _tick != null;
    internal static void Add(Action<TimeSpan> draw) {
        if (_tick == null) {
            _last = null;
            CompositionTarget.Rendering += Render;
        }
        _tick += draw;
    }
    internal static void Remove(Action<TimeSpan> draw) {
        if (_tick == null) return;
        _tick -= draw;
        if (_tick != null) return;
        CompositionTarget.Rendering -= Render;
        _last = null;
    }

    private static void Render(object? sender, EventArgs args) {
        if (args is not RenderingEventArgs frame || frame.RenderingTime == _last) return;
        _last = frame.RenderingTime;
        _tick?.Invoke(frame.RenderingTime);
    }
}

// Keep the sampling phase across display ticks. A 144 Hz display would otherwise
// degenerate to 48 Hz for a requested 60 Hz, and stalled windows might catch up in a burst.
internal struct DecorationCadence {
    private TimeSpan? _last;
    private TimeSpan _next;

    internal bool Take(TimeSpan now, int rate, out double step) {
        step = 0;
        if (_last == now) return false;
        if (now < _last) this = default;
        if (now + TimeSpan.FromTicks(5000) < _next) return false;
        var interval = TimeSpan.FromSeconds(1d / rate);
        _next = _last == null || now - _next >= interval ? now + interval : _next + interval;
        step = _last is { } previous ? Math.Clamp((now - previous).TotalSeconds, 0, .1) : 0;
        _last = now;
        return true;
    }
}

// Keep phase, not a paused WPF time-manager root, while a surface is dormant.
internal static class DecorationPhase {
    internal static TimeSpan Capture(System.Windows.Media.Animation.AnimationClock clock) {
        var position = clock.CurrentTime.GetValueOrDefault();
        if (clock.CurrentGlobalSpeed < 0 && clock.Timeline.Duration.HasTimeSpan) {
            var duration = clock.Timeline.Duration.TimeSpan;
            position = duration + duration - position;
        }
        return position;
    }
}
