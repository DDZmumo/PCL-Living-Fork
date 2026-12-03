// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PCL;

/// <summary>
/// The classic window's part of a shell switch. Its stack, bottom to top: the window frame (background), the title
/// bar, the sidebar, the page content and the floating buttons. Leaving, the layers sink into depth from the top
/// down, each shrinking, while the window fades into darkness; the frame goes last and vanishes. Arriving, the window
/// appears dark and the layers rise out of depth from the frame up while it lights up. Matches the workbench's motion
/// so the two windows hand over as one gesture.
/// </summary>
internal sealed class ClassicShellFade
{
    private const double FrameScale = .9, LayerScale = .94, EnterSeconds = .42, ExitSeconds = .3, Stagger = .07;
    // Of the frame's progress p (0 = deep, 1 = in place): it is fully dark below DarkSpan and visible above FadeSpan.
    private const double DarkSpan = .35, FadeSpan = .3;
    private readonly FormMain _window;
    private readonly FrameworkElement[][] _layers;
    private readonly double[] _depth;
    private readonly Dictionary<FrameworkElement, Transform> _saved = new();
    private readonly Rectangle _dark = new() { Fill = new SolidColorBrush(Color.FromRgb(8, 8, 10)), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private EventHandler? _frame;

    private ClassicShellFade(FormMain window)
    {
        _window = window;
        _layers = new[] {
            new FrameworkElement[] { window.BorderForm },
            new FrameworkElement[] { window.PanTitle },
            new FrameworkElement[] { window.PanLeft, window.SidebarCard },
            new FrameworkElement[] { (FrameworkElement)window.PanMainRight.Parent },
            new FrameworkElement[] { (FrameworkElement)window.BtnExtraBack.Parent }
        };
        _depth = Enumerable.Repeat(1d, _layers.Length).ToArray();
        foreach (FrameworkElement element in _layers.SelectMany(layer => layer)) _saved[element] = element.RenderTransform;
        // Inside the frame's rounded clip, above everything it holds.
        Grid.SetRowSpan(_dark, 2);
        Panel.SetZIndex(_dark, int.MaxValue);
        window.PanForm.Children.Add(_dark);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FormMain, ClassicShellFade> Motions = new();
    private static ClassicShellFade For(FormMain window) => Motions.GetValue(window, owner => new ClassicShellFade(owner));

    internal static void PrepareEnter(FormMain window)
    {
        ClassicShellFade motion = For(window);
        Array.Fill(motion._depth, 0d);
        motion._window.IsHitTestVisible = false;
        motion.Apply();
    }

    internal static Task Play(FormMain window, bool entering)
    {
        var finished = new TaskCompletionSource();
        For(window).Run(entering, () => finished.TrySetResult());
        return finished.Task;
    }

    internal static void Reset(FormMain window)
    {
        ClassicShellFade motion = For(window);
        motion.Stop();
        Array.Fill(motion._depth, 1d);
        motion.Restore();
    }

    private void Run(bool entering, Action done)
    {
        Stop();
        _window.IsHitTestVisible = false;
        bool animate = ModAnimation.AniControlEnabled == 0 && SystemParameters.ClientAreaAnimation && _window.IsLoaded && _window.IsVisible &&
            _window.WindowState != WindowState.Minimized;
        if (!animate)
        {
            Array.Fill(_depth, entering ? 1d : 0d);
            Finish(entering);
            done();
            return;
        }
        double[] from = (double[])_depth.Clone();
        double duration = entering ? EnterSeconds : ExitSeconds;
        var clock = Stopwatch.StartNew();
        _frame = (_, _) =>
        {
            double time = clock.Elapsed.TotalSeconds;
            bool settled = true;
            for (int layer = 0; layer < _depth.Length; layer++)
            {
                // Entering starts with the frame at the bottom of the stack; leaving starts with the top layer.
                int order = entering ? layer : _depth.Length - 1 - layer;
                double t = Math.Clamp((time - order * Stagger) / duration, 0, 1);
                if (t < 1) settled = false;
                double eased = entering ? EaseOutBack(t) : t * t * (3 - 2 * t);
                _depth[layer] = from[layer] + ((entering ? 1 : 0) - from[layer]) * eased;
            }
            Apply();
            if (!settled) return;
            Stop();
            Finish(entering);
            done();
        };
        CompositionTarget.Rendering += _frame;
    }

    private static double EaseOutBack(double t)
    {
        const double overshoot = 1.1;
        double p = t - 1;
        return 1 + (overshoot + 1) * p * p * p + overshoot * p * p;
    }

    private void Apply()
    {
        for (int layer = 0; layer < _layers.Length; layer++)
        {
            double p = _depth[layer];
            double least = layer == 0 ? FrameScale : LayerScale;
            double scale = least + (1 - least) * p;
            foreach (FrameworkElement element in _layers[layer])
            {
                element.RenderTransformOrigin = new Point(.5, .5);
                element.RenderTransform = new ScaleTransform(scale, scale);
                // The frame fades out at the very end; the layers on it stay opaque and darken with it.
                element.Opacity = layer == 0 ? Math.Clamp(p / FadeSpan, 0, 1) : 1;
            }
        }
        // The whole window darkens with the average depth of its layers, so it follows the stagger.
        double dark = Math.Clamp((1 - _depth.Average()) / (1 - DarkSpan), 0, 1);
        _dark.Opacity = dark;
        _dark.Visibility = dark > .001 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Finish(bool entering)
    {
        if (entering) Restore();
        else Apply(); // the leaving window stays hidden until it closes
    }

    private void Restore()
    {
        foreach (var (element, transform) in _saved)
        {
            element.RenderTransform = transform;
            element.Opacity = 1;
        }
        _dark.Visibility = Visibility.Collapsed;
        _window.IsHitTestVisible = true;
    }

    private void Stop()
    {
        if (_frame is null) return;
        CompositionTarget.Rendering -= _frame;
        _frame = null;
    }
}
