// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PCL;

// Sparse decoration only; no input, work progress or layout animation.
internal sealed class ThemeStarfield : Canvas {
    private static readonly Geometry Spark = Frozen(Geometry.Parse("M5,0 L6.1,3.9 10,5 6.1,6.1 5,10 3.9,6.1 0,5 3.9,3.9 Z"));
    private static readonly Brush Blue = Frozen(new SolidColorBrush(Color.FromRgb(190, 210, 255)));
    private static readonly Brush Ice = Frozen(new SolidColorBrush(Color.FromRgb(215, 246, 255)));
    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }

    private readonly List<AnimationClock> clocks = new();
    private readonly List<Point> positions = new();
    private readonly List<(double Duration, TimeSpan Offset)> phases = new();
    private bool moving;
    internal ThemeStarfield(int count) : this(count, Random.Shared) { }
    internal ThemeStarfield(int count, Random random) {
        IsHitTestVisible = false; ClipToBounds = true;
        for (int i = 0; i < count; i++) {
            Point position = new();
            for (int attempt = 0; attempt < 32; attempt++) {
                position = new Point(.03 + random.NextDouble() * .94, .08 + random.NextDouble() * .84);
                if (positions.TrueForAll(other => (other - position).Length > .1)) break;
            }
            positions.Add(position);
            double size = i % 4 == 0 ? 4 : i % 3 == 0 ? 2.2 : 1.4;
            Shape star = i % 4 == 0 ? new System.Windows.Shapes.Path { Data = Spark, Stretch = Stretch.Fill } : new Ellipse();
            star.Width = star.Height = size;
            star.Fill = i % 3 == 0 ? Blue : Ice;
            star.Opacity = .18;
            double duration = 1.2 + random.NextDouble() * .6;
            phases.Add((duration, TimeSpan.FromSeconds(random.NextDouble() * duration * 2)));
            Children.Add(star);
        }
        SizeChanged += (_, _) => { for (int i = 0; i < Children.Count; i++) {
            SetLeft(Children[i], Math.Max(0, ActualWidth - 6) * positions[i].X);
            SetTop(Children[i], Math.Max(0, ActualHeight - 6) * positions[i].Y);
        } };
        if (count > 0) ModTheme.WatchDecoration(this, RefreshActivity);
        ModTheme.WatchTheme(this, () => Visibility = ModTheme.IsDarkTheme ? Visibility.Visible : Visibility.Collapsed);
        Visibility = ModTheme.IsDarkTheme ? Visibility.Visible : Visibility.Collapsed;
    }
    private void RefreshActivity(bool visible) {
        double speed = visible ? ModAnimation.AniSpeed : 0;
        bool active = visible && ModTheme.IsDarkTheme && speed > 0 && speed < 200;
        if (!active) {
            if (!moving) return;
            moving = false;
            for (int i = 0; i < clocks.Count; ++i) {
                var clock = clocks[i];
                var star = Children[i];
                phases[i] = (phases[i].Duration, DecorationPhase.Capture(clock));
                double opacity = star.Opacity;
                star.ApplyAnimationClock(OpacityProperty, null);
                star.Opacity = opacity;
                clock.Controller.Remove();
            }
            clocks.Clear();
            return;
        }
        if (!moving) {
            for (int i = 0; i < phases.Count; ++i) {
                var phase = phases[i];
                var animation = new DoubleAnimation(.16, .66, TimeSpan.FromSeconds(phase.Duration)) {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Timeline.SetDesiredFrameRate(animation, 20);
                var clock = (AnimationClock)animation.CreateClock(true);
                Children[i].ApplyAnimationClock(OpacityProperty, clock);
                clock.Controller.Seek(phase.Offset, TimeSeekOrigin.BeginTime);
                clocks.Add(clock);
            }
            moving = true;
        }
        foreach (var clock in clocks) clock.Controller.SpeedRatio = speed;
    }
}
