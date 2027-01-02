// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLLF.Wpf.Motion;

/// <summary>
/// Staggered list entrance: each item fades in while rising a few pixels and growing from 96 %, one after another.
/// Timing follows the list entrance of BlockHelm Launcher (330 ms cubic ease-out, 30 ms steps, at most 12 steps);
/// independent implementation.
/// <para>
/// The start state is applied synchronously, so items never flash at rest before the cascade. The cascade is
/// frame-driven: time starts at the first rendered frame and each frame advances at most <see cref="MaxFrame"/>, so a
/// stalled UI thread pauses the entrance instead of skipping it. Original opacity and transforms are restored when an
/// item finishes or when it is replayed; reduced motion leaves items untouched.
/// </para>
/// </summary>
public static class StaggeredEntrance {
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(330);
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(30);
    public const int MaxSteps = 12;
    public const double StartScale = .96, Rise = 14;
    private const double MaxFrame = 1 / 40d;

    private static readonly List<Entry> Active = new();
    private static readonly Dictionary<UIElement, Entry> ByElement = new(ReferenceEqualityComparer.Instance);
    private static double _last = double.NaN;

    /// <summary>True while any entrance is still playing.</summary>
    public static bool IsPlaying => Active.Count > 0;

    // Layout can still be pending on first entry. Never force a synchronous measure just to
    // decide which rows to animate. Once placed, skip rows clipped by the owning scroll viewer.
    public static bool ShouldAnimate(UIElement item, int index = 0) {
        if (!MotionPreferences.AllowsAnimation || item.Visibility != Visibility.Visible) return false;
        if (MotionPreferences.Profile == PCLCS.VisualProfile.Quality) return true;
        if (!item.IsArrangeValid || item.RenderSize.Width <= 0 || item.RenderSize.Height <= 0)
            return index < 16;
        for (var parent = VisualTreeHelper.GetParent(item); parent is Visual; parent = VisualTreeHelper.GetParent(parent)) {
            if (parent is not ScrollContentPresenter viewport || !viewport.IsArrangeValid) continue;
            var bounds = PCLLF.Wpf.Glass.GlassBackdropSampling.ViewportBounds(item, viewport, new Rect(item.RenderSize));
            if (!bounds.IntersectsWith(new Rect(viewport.RenderSize))) return false;
        }
        return true;
    }

    /// <summary>Columns lead the reveal. In a single-column view the rows take over.</summary>
    public static void PlayGridItem(UIElement item, int row, int column, int columns) {
        if (!ShouldAnimate(item)) return;
        double delay = columns == 1 ? row * .026 : column * .055 + row * .014;
        Start(item, Math.Min(.21, delay), null);
    }

    public static void Play(IEnumerable<UIElement> items) {
        if (!MotionPreferences.AllowsAnimation) return;
        int index = 0;
        foreach (UIElement item in items) {
            if (!ShouldAnimate(item, index)) continue;
            // Long lists only stagger the first screenful; later items enter with the last step.
            Start(item, Step.TotalSeconds * Math.Min(index, MaxSteps), null);
            index++;
        }
    }

    /// <summary>One ordered reveal across multiple dispatcher batches. Append in visual order.</summary>
    public sealed class RowSequence {
        private readonly List<Entry> _rows = new();

        public void Append(UIElement item, int screenRows) {
            if (!ShouldAnimate(item)) return;
            // Use the actual frame clock, including its stall clamp. A late batch never has to
            // wait for earlier rows that have already appeared, and cannot overtake pending rows.
            double gap = Math.Min(.026, .30 / Math.Max(1, screenRows - 1));
            double delay = _rows.Count == 0 ? 0 : Math.Max(0, _rows[^1].RemainingDelay + gap);
            _rows.Add(Start(item, delay, this));
        }

        public void Stop() {
            while (_rows.Count > 0) Cancel(_rows[^1]);
        }

        internal void Forget(UIElement item) {
            for (int i = _rows.Count - 1; i >= 0; i--)
                if (_rows[i].Element == item) { _rows.RemoveAt(i); return; }
        }
    }

    private static Entry Start(UIElement item, double delay, RowSequence? sequence) {
        if (ByElement.TryGetValue(item, out Entry? previous)) { previous.Restore(); Active.Remove(previous); }
        var entry = new Entry(item, delay, sequence);
        Active.Add(entry); ByElement[item] = entry;
        if (double.IsNaN(_last)) {
            _last = double.NegativeInfinity; // first rendered frame sets the time origin
            CompositionTarget.Rendering += OnFrame;
        }
        return entry;
    }

    /// <summary>The first panel under <paramref name="root"/> that lays out several visible items (cards, rows).</summary>
    public static Panel? FindItemsPanel(DependencyObject root, int maxDepth = 10) {
        var queue = new Queue<(DependencyObject Node, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0) {
            (DependencyObject node, int depth) = queue.Dequeue();
            if (node is Panel panel && panel.Children.OfType<UIElement>().Count(child => child.Visibility == Visibility.Visible) >= 2) return panel;
            if (depth >= maxDepth) continue;
            int count = node is Visual ? VisualTreeHelper.GetChildrenCount(node) : 0;
            for (int i = 0; i < count; i++) queue.Enqueue((VisualTreeHelper.GetChild(node, i), depth + 1));
        }
        return null;
    }

    private static void OnFrame(object? sender, EventArgs args) {
        if (!MotionPreferences.AllowsAnimation) {
            while (Active.Count > 0) Cancel(Active[^1]);
            return;
        }
        double now = (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
        double step = double.IsNegativeInfinity(_last) ? 0 : Math.Clamp(now - _last, 0, MaxFrame);
        _last = now;
        for (int index = Active.Count - 1; index >= 0; index--) {
            Entry entry = Active[index];
            if (entry.Advance(step)) continue;
            Active.RemoveAt(index);
            if (ByElement.TryGetValue(entry.Element, out Entry? current) && ReferenceEquals(current, entry)) ByElement.Remove(entry.Element);
        }
        if (Active.Count > 0) return;
        CompositionTarget.Rendering -= OnFrame;
        _last = double.NaN;
    }

    private static void Cancel(Entry entry) {
        entry.Restore(); Active.Remove(entry);
        if (ByElement.TryGetValue(entry.Element, out Entry? current) && ReferenceEquals(current, entry)) ByElement.Remove(entry.Element);
        if (Active.Count != 0) return;
        CompositionTarget.Rendering -= OnFrame; _last = double.NaN;
    }

    private sealed class Entry {
        private readonly object _localOpacity;
        private readonly double _targetOpacity;
        private readonly Transform _transform;
        private readonly Point _origin;
        private readonly Transform _motion;
        private readonly MatrixTransform _pose;
        private readonly double _distance, _duration;
        private readonly double _delay;
        private double _elapsed;
        private bool _done;
        internal UIElement Element { get; }
        internal RowSequence? Sequence { get; }
        internal double RemainingDelay => _delay - _elapsed;

        internal Entry(UIElement element, double delay, RowSequence? sequence) {
            Element = element;
            Sequence = sequence;
            _delay = delay;
            _duration = sequence is null ? Duration.TotalSeconds : .24;
            _distance = sequence is null ? Rise : 8;
            double scale = sequence is null ? StartScale : 1;
            _pose = new MatrixTransform(scale, 0, 0, scale, 0, _distance);
            _localOpacity = element.ReadLocalValue(UIElement.OpacityProperty);
            _targetOpacity = element.Opacity; // disabled or dimmed items keep their own resting opacity
            _transform = element.RenderTransform;
            _origin = element.RenderTransformOrigin;
            // Publish scale and rise together. A wallpaper reader now sees one complete
            // transform instead of realigning its blur after each of three property writes.
            _motion = _transform?.Value.IsIdentity == false
                ? new TransformGroup { Children = { _transform, _pose } } : _pose;
            if (sequence is null) element.SetCurrentValue(UIElement.RenderTransformOriginProperty, new Point(.5, .5));
            element.SetCurrentValue(UIElement.RenderTransformProperty, _motion);
            element.Opacity = 0;
            if (element is FrameworkElement framework) framework.Unloaded += OnUnloaded;
        }

        private void OnUnloaded(object sender, RoutedEventArgs args) => Cancel(this);

        /// <returns>False once the item has finished and its original state is restored.</returns>
        internal bool Advance(double step) {
            if (_done) return false;
            if (!ReferenceEquals(Element.RenderTransform, _motion)) { Restore(); return false; }
            _elapsed += step;
            if (_elapsed <= _delay) return true;
            double t = Math.Min((_elapsed - _delay) / _duration, 1);
            double eased = 1 - (1 - t) * (1 - t) * (1 - t);
            Element.Opacity = _targetOpacity * eased;
            double scale = Sequence is null ? StartScale + (1 - StartScale) * eased : 1;
            _pose.Matrix = new Matrix(scale, 0, 0, scale, 0, _distance * (1 - eased));
            if (t < 1) return true;
            Restore();
            return false;
        }

        internal void Restore() {
            if (_done) return;
            _done = true;
            Sequence?.Forget(Element);
            if (Element is FrameworkElement framework) framework.Unloaded -= OnUnloaded;
            if (_localOpacity == DependencyProperty.UnsetValue) Element.ClearValue(UIElement.OpacityProperty);
            else if (_localOpacity is System.Windows.Data.BindingExpressionBase binding)
                System.Windows.Data.BindingOperations.SetBinding(Element, UIElement.OpacityProperty, binding.ParentBindingBase);
            else Element.SetValue(UIElement.OpacityProperty, _localOpacity);
            if (!ReferenceEquals(Element.RenderTransform, _motion)) return;
            Element.SetCurrentValue(UIElement.RenderTransformProperty, _transform);
            if (Sequence is null) Element.SetCurrentValue(UIElement.RenderTransformOriginProperty, _origin);
        }
    }
}
