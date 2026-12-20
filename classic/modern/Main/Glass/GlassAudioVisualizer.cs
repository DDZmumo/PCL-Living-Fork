// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Windows;
using System.Windows.Media;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>
/// Audio spectrum drawn in the body's backdrop: above the wallpaper, below the panes (whose frosted glass blurs it).
/// The spectrum runs from bass on the left to treble on the right. Bars: one rounded bar per band, standing on the bottom
/// edge from the left edge to the right. Line: a smooth wave through the spectrum with a soft glow and a filled body
/// fading upwards.
/// </summary>
internal sealed partial class GlassAudioVisualizer : FrameworkElement
{
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(GlassAudioVisualizer),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => {
            var spectrum = (GlassAudioVisualizer)d;
            spectrum._fill = null;
            spectrum._linePen = null;
            spectrum._glowPen = null;
            spectrum._area = null;
        }));

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private const int Size = 2048;           // FFT window (~46 ms at 44.1 kHz)
    private const double Lag = .25;          // the device plays about this far behind what it has been handed
    private const double LowHz = 40, HighHz = 16000;
    private const double FloorDb = -60, RangeDb = 44;
    private const double BarWidth = 5, BarGap = 5, MaxHeightShare = .38;
    private const double LineSpacing = 40; // horizontal distance between the wave's control points

    private readonly float[] _samples = new float[Size];
    private readonly double[] _re = new double[Size], _im = new double[Size], _window = new double[Size];
    private readonly int[] _reverse = new int[Size];
    private double[] _levels = Array.Empty<double>();
    private double[] _targets = Array.Empty<double>();
    private Point[] _points = Array.Empty<Point>();
    private (int Generation, long End)? _position;
    internal enum SpectrumStyle { Bars, Line }

    private SpectrumStyle _style;
    private bool _active, _hooked, _capturing;
    private double _presence; // 0–1, eases the whole spectrum in and out
    private LinearGradientBrush? _fill;
    private Pen? _linePen, _glowPen;
    private LinearGradientBrush? _area;

    public GlassAudioVisualizer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        for (int index = 0; index < Size; index++)
        {
            _window[index] = .5 - .5 * Math.Cos(2 * Math.PI * index / (Size - 1));
            int reversed = 0;
            for (int bit = 0, value = index; bit < 11; bit++, value >>= 1) reversed = (reversed << 1) | (value & 1);
            _reverse[index] = reversed;
        }
        SetResourceReference(ForegroundProperty, "GlassTextBrush");
        Observe();
    }

    private void ResetAnalysis() { }

    private void Smooth(double dt, int count, bool valid) {
        if (valid) {
            double attack = 1 - Math.Exp(-dt / .045), release = dt * 1.1;
            for (int i = 0; i < count; i++)
                _levels[i] = _targets[i] > _levels[i] ? _levels[i] + (_targets[i] - _levels[i]) * attack : Math.Max(_targets[i], _levels[i] - release);
        }
        else for (int index = 0; index < count; index++) _levels[index] = Math.Max(0, _levels[index] - dt * 1.2);
    }

    // Hann-windowed FFT, then the strongest bin within each bar's logarithmic band, in decibels.
    private void Analyse(int sampleRate)
    {
        for (int index = 0; index < Size; index++) { _re[_reverse[index]] = _samples[index] * _window[index]; _im[_reverse[index]] = 0; }
        for (int span = 2; span <= Size; span <<= 1)
        {
            double angle = -2 * Math.PI / span;
            double stepRe = Math.Cos(angle), stepIm = Math.Sin(angle);
            for (int start = 0; start < Size; start += span)
            {
                double wRe = 1, wIm = 0;
                for (int k = 0; k < span / 2; k++)
                {
                    int even = start + k, odd = even + span / 2;
                    double tRe = wRe * _re[odd] - wIm * _im[odd], tIm = wRe * _im[odd] + wIm * _re[odd];
                    _re[odd] = _re[even] - tRe; _im[odd] = _im[even] - tIm;
                    _re[even] += tRe; _im[even] += tIm;
                    double nextRe = wRe * stepRe - wIm * stepIm;
                    wIm = wRe * stepIm + wIm * stepRe; wRe = nextRe;
                }
            }
        }

        int count = _levels.Length;
        double binHz = (double)sampleRate / Size, top = Math.Min(HighHz, sampleRate / 2d);
        for (int bar = 0; bar < count; bar++)
        {
            double fromHz = LowHz * Math.Pow(top / LowHz, (double)bar / count);
            double toHz = LowHz * Math.Pow(top / LowHz, (bar + 1d) / count);
            int from = Math.Max(1, (int)Math.Floor(fromHz / binHz)), to = Math.Max(from, (int)Math.Ceiling(toHz / binHz));
            double peak = 0;
            for (int bin = from; bin <= to && bin < Size / 2; bin++) peak = Math.Max(peak, _re[bin] * _re[bin] + _im[bin] * _im[bin]);
            double amplitude = Math.Sqrt(peak) * 4 / Size; // a full-scale sine reads 1
            double centre = Math.Sqrt(fromHz * toHz);
            double db = 20 * Math.Log10(amplitude + 1e-9) + 3 * Math.Log2(centre / 1000); // treble tilt: music falls off upwards
            double target = Math.Clamp((db - FloorDb) / RangeDb, 0, 1);
            target = Math.Pow(target, 1.15); // keep quiet bands low, let loud ones reach high
            _targets[bar] = target;
        }
    }

    private bool PrepareWave(double width, double height, double maxHeight)
    {
        int points = Math.Max(8, (int)Math.Round(width / LineSpacing) + 1);
        double step = width / (points - 1), baseline = height - 2;
        if (_points.Length != points) _points = new Point[points];
        var samples = _points;
        bool any = false;
        for (int index = 0; index < points; index++)
        {
            double from = Math.Max(0, (index - .5) / (points - 1)), to = Math.Min(1, (index + .5) / (points - 1));
            double level = LevelAtFraction(from, to);
            any |= level >= .01;
            samples[index] = new Point(index * step, baseline - level * Math.Max(0, maxHeight - 2));
        }
        return any;
    }
}
