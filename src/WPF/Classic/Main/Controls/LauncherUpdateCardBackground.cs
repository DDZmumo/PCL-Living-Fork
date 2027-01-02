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

// This background belongs only to the launcher identity card. Native clocks
// animate brush transforms; no layout, file work or update state is animated.
internal sealed class LauncherUpdateCardBackground : Grid {
    private readonly Rectangle first = new(), second = new(), third = new();
    private readonly TranslateTransform firstFlow = new(), secondFlow = new();
    private readonly TranslateTransform thirdFlow = new();
    private readonly List<AnimationClock> clocks = new();
    private bool moving;
    private double speed = -1;
    // Circuits, pulses, stars and dust over the aurora (shared with the workbench's update page).
    internal UpdateAmbience Ambience { get; } = new() {
        Radius = 5,
        Ink = () => ModTheme.IsDarkTheme ? Color.FromRgb(226, 236, 255) : Color.FromRgb(26, 54, 104),
        Accent = () => ModTheme.IsDarkTheme ? Color.FromRgb(120, 178, 255) : Color.FromRgb(34, 108, 232),
        AllowsMotion = () => ModAnimation.AniControlEnabled == 0 && ModAnimation.AniSpeed < 200 && SystemParameters.ClientAreaAnimation
    };

    internal LauncherUpdateCardBackground() {
        IsHitTestVisible = false;
        Children.Add(first); Children.Add(second); Children.Add(third); Children.Add(new ThemeStarfield(16)); Children.Add(Ambience);
        SizeChanged += (_, args) => Clip = new RectangleGeometry(new Rect(new Point(), args.NewSize), 5, 5);
        ModTheme.WatchTheme(this, RefreshPalette);
        ModTheme.WatchDecoration(this, RefreshMotion);
        RefreshPalette();
    }
    private void Animate(Animatable target, DependencyProperty property, double from, double to, double seconds) {
        var animation = new DoubleAnimationUsingKeyFrames {
            Duration = TimeSpan.FromSeconds(seconds), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
        };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), new KeySpline(0.42, 0, 0.58, 1)));
        Timeline.SetDesiredFrameRate(animation, 20);
        var clock = (AnimationClock)animation.CreateClock(true);
        target.ApplyAnimationClock(property, clock);
        clock.Controller.Seek(offsets[clocks.Count], TimeSeekOrigin.BeginTime);
        clocks.Add(clock);
    }
    private readonly TimeSpan[] offsets = new TimeSpan[6];
    private void StartMotion() {
        Animate(firstFlow, TranslateTransform.XProperty, -0.32, 0.32, 8);
        Animate(firstFlow, TranslateTransform.YProperty, 0.24, -0.24, 8);
        Animate(secondFlow, TranslateTransform.XProperty, 0.3, -0.3, 11);
        Animate(secondFlow, TranslateTransform.YProperty, -0.2, 0.2, 11);
        Animate(thirdFlow, TranslateTransform.XProperty, -.25, .2, 13);
        Animate(thirdFlow, TranslateTransform.YProperty, .15, -.15, 13);
    }
    private void RefreshMotion(bool visible) {
        double currentSpeed = visible ? ModAnimation.AniSpeed : 0;
        if (!visible || currentSpeed <= 0 || currentSpeed >= 200) { PauseMotion(); return; }
        if (!moving) StartMotion();
        if (!moving || speed != currentSpeed) {
            speed = currentSpeed;
            foreach (var clock in clocks) clock.Controller.SpeedRatio = currentSpeed;
        }
        moving = true;
        RefreshShader();
    }
    private void PauseMotion() {
        if (!moving) return;
        moving = false;
        PCLLF.Wpf.Glass.UiEffects.RemoveGlow(first);
        second.Visibility = third.Visibility = Visibility.Visible;
        for (int i = 0; i < clocks.Count; ++i) {
            var clock = clocks[i];
            offsets[i] = DecorationPhase.Capture(clock);
            var target = i < 2 ? firstFlow : i < 4 ? secondFlow : thirdFlow;
            var property = i % 2 == 0 ? TranslateTransform.XProperty : TranslateTransform.YProperty;
            object value = target.GetValue(property);
            target.ApplyAnimationClock(property, null);
            target.SetValue(property, value);
            clock.Controller.Remove();
        }
        clocks.Clear();
    }
    private void RefreshPalette() {
        bool dark = ModTheme.IsDarkTheme;
        Background = new LinearGradientBrush {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops = new GradientStopCollection {
                new(dark ? Color.FromRgb(11, 23, 45) : Color.FromRgb(183, 222, 255), 0),
                new(dark ? Color.FromRgb(24, 39, 76) : Color.FromRgb(248, 252, 255), .48),
                new(dark ? Color.FromRgb(38, 56, 92) : Color.FromRgb(196, 206, 250), 1)
            }
        };
        Color blue = dark ? Color.FromArgb(110, 45, 117, 199) : Color.FromArgb(150, 70, 145, 245);
        Color clear = Color.FromArgb(0, blue.R, blue.G, blue.B);
        first.Fill = new LinearGradientBrush {
            StartPoint = new Point(0, 1), EndPoint = new Point(1, 0), RelativeTransform = firstFlow,
            GradientStops = new GradientStopCollection { new(clear, 0), new(blue, .45), new(clear, 1) }
        };
        second.Fill = Glow(dark ? Color.FromArgb(100, 93, 77, 161) : Color.FromArgb(160, 190, 171, 247), new Point(.78, .55), secondFlow);
        third.Fill = Glow(dark ? Color.FromArgb(90, 34, 122, 145) : Color.FromArgb(170, 134, 225, 237), new Point(.22, .65), thirdFlow);
        RefreshShader();
    }
    private void RefreshShader() {
        if (!moving || !PCLLF.Wpf.Glass.UiEffects.Available || second.Fill is not RadialGradientBrush a || third.Fill is not RadialGradientBrush b) return;
        bool composed = PCLLF.Wpf.Glass.UiEffects.UpdateGlow(first, a.GradientStops[0].Color, b.GradientStops[0].Color,
            clocks[2], clocks[3], clocks[4], clocks[5]);
        second.Visibility = third.Visibility = composed ? Visibility.Collapsed : Visibility.Visible;
    }
    private static Brush Glow(Color color, Point center, Transform flow) {
        var brush = new RadialGradientBrush { Center = center, GradientOrigin = center, RadiusX = 0.55, RadiusY = 1.0, RelativeTransform = flow };
        brush.GradientStops.Add(new GradientStop(color, 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
        return brush;
    }
}
