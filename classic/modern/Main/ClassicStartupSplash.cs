// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// The classic window's startup splash: a black (dark theme) or white (light theme) poster. The LF logo, the name and
/// the loading stage stay in the middle, as in the workbench splash; the loading percentage is set bottom-right as a
/// very large figure (the workbench splash's poster figure: digits, small decimals and a raised "%", solid over an
/// offset outline echo, popping when the whole percent changes). While loading, translucent water rises from the
/// bottom-right corner towards the top-left with the progress; its surface is a row of round bubbles, bobbing and
/// drifting, in two layers. Under the surface the water deepens towards the corner, faint light lines ripple
/// parallel to the surface, and small bubbles rise from the depths and vanish at the surface.
/// It follows the workbench's loading flow: folders 25 %, the instance selection 50 % and the window 25 %; the
/// release notes and the latest release are fetched meanwhile (<see cref="GlassStartupPreload"/>); the figure rises
/// at a steady pace but never above the real progress, and the splash stays at least 2.2 s and at most 10 s. Once
/// loaded, the logo swells into depth while bubbles burst out from the centre one ring after another and open the
/// poster onto the interface; only then do the release notes and the update prompt open. Message boxes (the user
/// agreement) stay above it.
/// </summary>
internal sealed class ClassicStartupSplash
{
    private const double MinSeconds = 2.2, MaxSeconds = 10, FillSeconds = 1.6, FillDelay = .45, FrameCap = 1 / 40d;
    private const double RevealSpread = .6, RevealGrow = .46;
    private static readonly Typeface PosterTypeface = new(new FontFamily("Segoe UI Variable Display, Bahnschrift, Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.SemiCondensed);
    private static readonly FontFamily TextFont = new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");

    private readonly FormMain _window;
    private readonly Color _ink;
    private readonly bool _dark;
    private readonly Random _random = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly Grid _root = new() { ClipToBounds = true };
    private readonly Path _waterBack = new() { IsHitTestVisible = false }, _waterFront = new() { IsHitTestVisible = false };
    private readonly Surface _back = new(), _front = new();
    private double _level; // the water level drawn, easing after the loading figure
    private readonly Path[] _ripples = { new() { IsHitTestVisible = false }, new() { IsHitTestVisible = false }, new() { IsHitTestVisible = false } };
    private readonly Path _fizz = new() { IsHitTestVisible = false, StrokeThickness = 1 };
    private readonly Fizz[] _fizzes = new Fizz[16];
    private readonly LinearGradientBrush _depth = new() { MappingMode = BrushMappingMode.Absolute };

    // A small bubble rising through the water towards the surface.
    private sealed class Fizz
    {
        public double X, Y, Radius, Speed, Sway, Phase, Age;
        public bool Live;
    }
    private readonly Path _foam = new() { IsHitTestVisible = false, StrokeThickness = 1.4 };
    private readonly StackPanel _heading = new() { Margin = new Thickness(0, 0, 0, 36), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _logo = new() { Width = 92, Height = 92, HorizontalAlignment = HorizontalAlignment.Center, RenderTransformOrigin = new Point(.5, .5) };
    private readonly TextBlock _name = new() { Text = "PCL Living Fork", FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stage = new() { FontSize = 13, Margin = new Thickness(0, 12, 0, 0), Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _words = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _figure = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 46, 34) };
    private readonly Path _solid = new(), _echo = new() { StrokeThickness = 1.8, Opacity = .34 };
    private readonly Grid _poster = new() { HorizontalAlignment = HorizontalAlignment.Right, RenderTransformOrigin = new Point(1, 1) };
    private readonly ScaleTransform _pop = new(1, 1), _fit = new(1, 1), _logoScale = new(1, 1);
    private readonly TranslateTransform _nameShift = new(), _figureShift = new();
    private double _lastStep = -1;


    private double _time, _lastFrame = double.NaN, _shown, _exitAt = -1, _popAt = -10;
    private string _posterText = "", _stageText = "";
    private int _lastWhole = -1;
    private List<Cell>? _cells;
    private bool _finished;

    // One layer of the water's bubbly surface: bubble sizes and motions, repeating along the surface.
    private sealed class Surface
    {
        public double[] Size = [], Phase = [], Rate = [];
        public double Spacing, Drift, Lead, Swell;
    }

    private sealed record Cell(double X, double Y, double Start, double Radius);

    /// <summary>Puts the splash over a classic window opened at startup (not for a shell switch).</summary>
    internal static void Attach(FormMain window)
    {
        if (!SystemParameters.ClientAreaAnimation ||
            string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)) return;
        // The release notes and the latest release load meanwhile; their dialogs wait until the splash has gone.
        GlassStartupPreload.Begin();
        try { _ = new ClassicStartupSplash(window); }
        catch (Exception error) {
            Logger.Warn(error, "无法显示经典界面启动动画");
            GlassStartupPreload.MarkInterfaceShown();
        }
    }

    private ClassicStartupSplash(FormMain window)
    {
        _window = window;
        _dark = Settings.Get<int>("UiLauncherColorMode") == 1;
        _ink = _dark ? Color.FromRgb(246, 246, 248) : Color.FromRgb(20, 20, 24);
        Brush ink = Frozen(new SolidColorBrush(_ink));
        _root.Background = Frozen(new SolidColorBrush(_dark ? Color.FromRgb(12, 12, 14) : Color.FromRgb(248, 248, 249)));
        _root.Resources["GlassTextBrush"] = ink; // the LF logo is drawn in the text colour

        // Heading, top-left.
        _logo.RenderTransform = _logoScale;
        _logo.Opacity = 0;
        try { _logo.Source = (ImageSource)Application.LoadComponent(new Uri("/LivingPCL;component/Images/Branding/PCLLF.Logo.xaml", UriKind.Relative)); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { _logo.Visibility = Visibility.Collapsed; }
        RenderOptions.SetBitmapScalingMode(_logo, BitmapScalingMode.HighQuality);
        _name.FontFamily = _stage.FontFamily = TextFont;
        _name.Foreground = _stage.Foreground = ink;
        _name.Opacity = 0;
        _name.RenderTransform = _nameShift;
        _words.Children.Add(_name);
        _words.Children.Add(_stage);
        _heading.Children.Add(_logo);
        _heading.Children.Add(_words);

        // The figure, bottom-right.
        _solid.Fill = ink;
        _echo.Stroke = ink;
        _echo.RenderTransform = new TranslateTransform(9, 9);
        _poster.Children.Add(_echo);
        _poster.Children.Add(_solid);
        _poster.RenderTransform = _pop;
        var label = new TextBlock { Text = "L O A D I N G", FontFamily = TextFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = ink, Opacity = .5,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 6) };
        _figure.Children.Add(label);
        _figure.Children.Add(_poster);
        _figure.LayoutTransform = _fit;
        _figure.RenderTransform = _figureShift;
        _figure.Opacity = 0;
        RenderPoster("0.00");

        _foam.Stroke = ink;
        _waterBack.Fill = ink;
        // The front water deepens towards the corner (the gradient runs from the surface to the corner).
        _depth.GradientStops.Add(new GradientStop(Color.FromArgb(150, _ink.R, _ink.G, _ink.B), 0));
        _depth.GradientStops.Add(new GradientStop(Color.FromArgb(255, _ink.R, _ink.G, _ink.B), 1));
        _waterFront.Fill = _depth;
        foreach (Path ripple in _ripples) { ripple.Stroke = ink; ripple.StrokeThickness = 1.2; }
        _fizz.Stroke = ink;
        _fizz.Opacity = _dark ? .34 : .26;
        for (int index = 0; index < _fizzes.Length; index++) _fizzes[index] = new Fizz();
        _waterBack.Opacity = _dark ? .055 : .04;
        _waterFront.Opacity = _dark ? .12 : .085;
        Shape(_back, 18, 1.3, -9, .055, 1.15);
        Shape(_front, 22, 1.05, 13, 0, 1);
        _root.Children.Add(_waterBack);
        _root.Children.Add(_waterFront);
        foreach (Path ripple in _ripples) _root.Children.Add(ripple);
        _root.Children.Add(_fizz);
        _root.Children.Add(_foam);
        _root.Children.Add(_heading);
        _root.Children.Add(_figure);

        // Over the whole frame (title bar included), under the message boxes.
        Grid.SetRowSpan(_root, 2);
        int below = window.PanForm.Children.IndexOf(window.PanMsg);
        window.PanForm.Children.Insert(below < 0 ? window.PanForm.Children.Count : below, _root);
        _root.MouseLeftButtonDown += (_, args) => { if (_exitAt < 0 && args.ButtonState == System.Windows.Input.MouseButtonState.Pressed) try { _window.DragMove(); } catch (InvalidOperationException) { } };
        _root.SizeChanged += (_, _) => _fit.ScaleX = _fit.ScaleY = Math.Clamp(_root.ActualHeight / 720, .72, 1.35);
        window.Closed += (_, _) => { if (!_finished) GlassStartupPreload.Cancel(); Finish(); };
        CompositionTarget.Rendering += OnFrame;
    }

    private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }
    private static double Segment(double value, double start, double end) => Math.Clamp((value - start) / (end - start), 0, 1);
    private static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private void OnFrame(object? sender, EventArgs args)
    {
        if (_finished) return;
        // Splash time counts rendered frames (each at most 1/40 s), so a heavy first frame does not skip the intro.
        double now = _clock.Elapsed.TotalSeconds;
        double step = double.IsNaN(_lastFrame) ? 0 : Math.Min(now - _lastFrame, FrameCap);
        _lastFrame = now;
        _time += step;
        double width = _root.ActualWidth, height = _root.ActualHeight;
        if (width <= 0 || height <= 0) return;

        if (_exitAt < 0) UpdateLoading(now);
        double exit = _exitAt < 0 ? 0 : _time - _exitAt;
        UpdateWater(step, width, height, exit);
        UpdateContent(exit);
        if (_exitAt >= 0 && !UpdateReveal(width, height, exit)) Finish();
    }

    // The workbench's loading flow: what is ready, the stage text and the figure, and when to leave.
    private void UpdateLoading(double now)
    {
        bool folders = ModMinecraft.McFolderListLoader.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Waiting);
        bool selection = folders && (ModMinecraft.McInstanceSelected is not null ||
            ModMinecraft.McInstanceListLoader.State is not (ModBase.LoadState.Loading or ModBase.LoadState.Waiting));
        bool workspace = _window.IsLoaded && _window.IsShellWindowReady;
        bool ready = selection && workspace;
        double progress = ready ? 1 : (folders ? .25 : 0) + (selection ? .5 : 0) + (workspace ? .25 : 0);
        SetStage(!selection
            ? folders ? "正在读取本地游戏实例" : "正在查找游戏文件夹"
            : GlassStartupPreload.CheckingForUpdate ? "正在检查启动器更新" : "正在进入主界面");
        // Small UI-thread preloads (the dialogs' bodies, the next pages), at the workbench's refresh pace.
        if (now - _lastStep >= .2 && _time > 1) { _lastStep = now; GlassStartupPreload.Step(); }
        // Rises at a steady pace (full in about 1.6 s) but never above the real progress.
        _shown = Math.Min(progress, Math.Max(0, (_time - FillDelay) / FillSeconds));
        SetFigure(_shown);
        if (ready && _time > MinSeconds && _shown >= .995 || now > MaxSeconds) BeginExit();
    }

    private void BeginExit()
    {
        _exitAt = _time;
        SetFigure(1);
        _root.IsHitTestVisible = false;
        Logger.Info($"经典界面启动动画结束（{_time:0.00} s）");
    }

    private void SetStage(string text)
    {
        if (text == _stageText) return;
        bool first = _stageText.Length == 0;
        _stageText = text;
        if (first) { _stage.Text = text; return; }
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        fadeOut.Completed += (_, _) =>
        {
            _stage.Text = _stageText;
            _stage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.62, TimeSpan.FromMilliseconds(220)));
        };
        _stage.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    private void SetFigure(double value)
    {
        int hundredths = value >= 1 ? 10000 : Math.Min(9999, (int)(value * 10000));
        RenderPoster((hundredths / 100d).ToString("0.00", CultureInfo.InvariantCulture));
        int whole = hundredths / 100;
        if (whole != _lastWhole) { _lastWhole = whole; _popAt = _time; }
    }

    // The workbench's poster figure, set large: digits, small decimals and a small raised "%".
    private void RenderPoster(string figure)
    {
        if (figure == _posterText) return;
        _posterText = figure;
        double pixels = VisualTreeHelper.GetDpi(_window).PixelsPerDip;
        int dot = figure.IndexOf('.');
        FormattedText Format(string text, double size) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PosterTypeface, size, Brushes.Black, pixels);
        var digits = Format(figure[..dot], 150);
        var decimals = Format(figure[dot..], 96);
        var unit = Format("%", 58);
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(digits.BuildGeometry(new Point(0, 0)));
        double decimalsStart = digits.WidthIncludingTrailingWhitespace + 3;
        group.Children.Add(decimals.BuildGeometry(new Point(decimalsStart, digits.Baseline - decimals.Baseline)));
        group.Children.Add(unit.BuildGeometry(new Point(decimalsStart + decimals.WidthIncludingTrailingWhitespace + 6, digits.Baseline - unit.Baseline - digits.Baseline * .46)));
        Rect ink = group.Bounds;
        group.Transform = new TranslateTransform(-ink.X, -ink.Y);
        group.Freeze();
        _solid.Data = _echo.Data = group;
    }

    private void UpdateContent(double exit)
    {
        double t = _time;
        double logo = EaseOut(Segment(t, .08, .6)), name = EaseOut(Segment(t, .22, .8)), figure = EaseOut(Segment(t, .32, 1));
        // Leaving, the words go first; the logo swells towards the viewer as the bubbles burst out around it.
        double words = Segment(exit, 0, .26), depth = Segment(exit, 0, .62);
        _logo.Opacity = logo * (1 - Segment(exit, .12, .55));
        _logoScale.ScaleX = _logoScale.ScaleY = (.82 + .18 * logo) * (1 + .75 * EaseOut(depth));
        _name.Opacity = name;
        _nameShift.Y = 16 * (1 - name);
        if (_stage.HasAnimatedProperties == false) _stage.Opacity = .62 * Segment(t, .55, .95);
        _words.Opacity = 1 - words;
        double figureLeave = Segment(exit, 0, .28);
        _figure.Opacity = figure * (1 - figureLeave);
        _figureShift.Y = 34 * (1 - figure) - 18 * figureLeave;
        // A short pop whenever the whole percent changes.
        double pop = Math.Max(0, 1 - (t - _popAt) / .26);
        _pop.ScaleX = _pop.ScaleY = 1 + .055 * pop * pop;
    }

    // A surface layer: `count` bubble sizes (relative), spaced `spacing` radii apart, drifting along the surface.
    private void Shape(Surface surface, int count, double spacing, double drift, double lead, double swell)
    {
        surface.Size = new double[count];
        surface.Phase = new double[count];
        surface.Rate = new double[count];
        for (int index = 0; index < count; index++)
        {
            surface.Size[index] = .62 + .76 * _random.NextDouble();
            surface.Phase[index] = _random.NextDouble() * Math.PI * 2;
            surface.Rate[index] = .5 + .9 * _random.NextDouble();
        }
        surface.Spacing = spacing;
        surface.Drift = drift;
        surface.Lead = lead;
        surface.Swell = swell;
    }

    // The water rises from the bottom-right corner along the diagonal with the loading figure: at 0 % a small pool
    // in the corner, at 100 % up to the top-left corner. Its surface is a row of round bubbles across the diagonal,
    // each bobbing and breathing, the row drifting sideways; the back layer runs a little ahead in larger bubbles.
    private void UpdateWater(double step, double width, double height, double exit)
    {
        double target = _exitAt < 0 ? _shown : 1;
        _level += (target - _level) * Math.Min(1, step * 5.5);
        double appear = EaseOut(Segment(_time, 0, .8));
        double diagonal = Math.Sqrt(width * width + height * height);
        double bubble = Math.Min(width, height) * .052;
        double reach = diagonal * .07 + (diagonal + bubble * .4) * _level;
        _waterBack.Data = Water(_back, width, height, diagonal, bubble, (reach + diagonal * _back.Lead) * appear);
        _waterFront.Data = Water(_front, width, height, diagonal, bubble, reach * appear);
        UnderWater(step, width, height, diagonal, bubble, reach * appear);
    }

    // Under the surface: the depth gradient, three light lines rippling parallel to the surface (fainter deeper),
    // and small bubbles rising to the surface.
    private void UnderWater(double step, double width, double height, double diagonal, double bubble, double reach)
    {
        double dx = -width / diagonal, dy = -height / diagonal, nx = -dy, ny = dx;
        double px = width + dx * reach, py = height + dy * reach;
        _depth.StartPoint = new Point(px, py);
        _depth.EndPoint = new Point(width, height);

        double[] depths = { 1.9, 3.9, 6.8 }, strengths = { 1, .62, .38 }, speeds = { .9, -.6, .45 };
        for (int line = 0; line < _ripples.Length; line++)
        {
            double back = bubble * depths[line];
            Path ripple = _ripples[line];
            if (reach - back < bubble) { ripple.Visibility = Visibility.Collapsed; continue; }
            ripple.Visibility = Visibility.Visible;
            ripple.Opacity = (_dark ? .16 : .12) * strengths[line] * Segment(reach - back, bubble, bubble * 3);
            double qx = px - dx * back, qy = py - dy * back;
            var geometry = new StreamGeometry();
            using (StreamGeometryContext context = geometry.Open())
            {
                double stepAlong = bubble * .7, amplitude = bubble * (.14 + .05 * line), wave = 2 * Math.PI / (bubble * (4.5 + line * 1.5));
                bool started = false;
                for (double along = -diagonal; along <= diagonal; along += stepAlong)
                {
                    double swell = amplitude * Math.Sin(along * wave + _time * speeds[line] * 2.4 + line * 1.9);
                    var point = new Point(qx + nx * along - dx * swell, qy + ny * along - dy * swell);
                    if (point.X < -bubble || point.Y < -bubble || point.X > width + bubble || point.Y > height + bubble) { started = false; continue; }
                    if (!started) { context.BeginFigure(point, false, false); started = true; }
                    else context.LineTo(point, true, true);
                }
            }
            geometry.Freeze();
            ripple.Data = geometry;
        }

        // Small bubbles: born somewhere deep in the water, they rise towards the top-left with a sway and vanish
        // just under the surface; fewer while the water is still a small pool.
        double deep = reach - bubble * 1.4;
        var fizz = new StreamGeometry();
        using (StreamGeometryContext context = fizz.Open())
        {
            for (int index = 0; index < _fizzes.Length; index++)
            {
                Fizz item = _fizzes[index];
                if (!item.Live && deep > bubble * 2 && index < 4 + _fizzes.Length * Math.Clamp(reach / diagonal, 0, 1)) Respawn(item, width, height, diagonal, deep);
                if (!item.Live) continue;
                item.Age += step;
                double sway = item.Sway * Math.Sin(item.Phase + item.Age * 2.2);
                item.X += dx * item.Speed * step;
                item.Y += dy * item.Speed * step;
                double x = item.X + nx * sway, y = item.Y + ny * sway;
                double depthFromCorner = ((width - x) * width + (height - y) * height) / diagonal;
                if (depthFromCorner > deep || x < -8 || y < -8) { item.Live = false; continue; }
                double radius = item.Radius * Math.Min(1, item.Age / .35);
                context.BeginFigure(new Point(x + radius, y), false, true);
                context.ArcTo(new Point(x - radius, y), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                context.ArcTo(new Point(x + radius, y), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
            }
        }
        fizz.Freeze();
        _fizz.Data = fizz;
    }

    private void Respawn(Fizz item, double width, double height, double diagonal, double deep)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            double x = width * (.35 + .65 * _random.NextDouble()), y = height * (.3 + .7 * _random.NextDouble());
            double depthFromCorner = ((width - x) * width + (height - y) * height) / diagonal;
            if (depthFromCorner > deep * .8) continue; // well under the surface
            item.X = x; item.Y = y;
            item.Radius = 1.6 + 3.6 * Math.Pow(_random.NextDouble(), 1.5);
            item.Speed = 28 + 46 * _random.NextDouble();
            item.Sway = 2 + 5 * _random.NextDouble();
            item.Phase = _random.NextDouble() * Math.PI * 2;
            item.Age = 0;
            item.Live = true;
            return;
        }
    }

    private Geometry Water(Surface surface, double width, double height, double diagonal, double bubble, double reach)
    {
        // Along the diagonal towards the top-left (dx, dy) and across it (nx, ny).
        double dx = -width / diagonal, dy = -height / diagonal, nx = -dy, ny = dx;
        double px = width + dx * reach, py = height + dy * reach; // the middle of the surface
        double half = diagonal;
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (StreamGeometryContext context = geometry.Open())
        {
            // The water body behind the surface line, wound clockwise like the bubbles so that the fill is one union.
            var body = new[] {
                new Point(px + nx * half, py + ny * half), new Point(px - nx * half, py - ny * half),
                new Point(px - nx * half - dx * (reach + diagonal), py - ny * half - dy * (reach + diagonal)),
                new Point(px + nx * half - dx * (reach + diagonal), py + ny * half - dy * (reach + diagonal)) };
            if (SignedArea(body) < 0) Array.Reverse(body);
            context.BeginFigure(body[0], true, true);
            context.PolyLineTo(body[1..], false, false);
            // The bubbles along the surface, repeating the layer's sizes, drifting sideways and bobbing in and out.
            double spacing = bubble * surface.Spacing;
            double shift = (_time * surface.Drift) % spacing;
            int count = (int)Math.Ceiling(2 * half / spacing) + 2;
            for (int index = 0; index < count; index++)
            {
                int kind = ((index % surface.Size.Length) + surface.Size.Length) % surface.Size.Length;
                double along = -half + index * spacing + shift;
                double wave = Math.Sin(surface.Phase[kind] + _time * surface.Rate[kind] * 1.6);
                double radius = bubble * surface.Swell * surface.Size[kind] * (1 + .12 * wave);
                double bob = radius * (.22 * Math.Sin(surface.Phase[kind] * 1.7 + _time * surface.Rate[kind])) - radius * .3;
                double cx = px + nx * along + dx * bob, cy = py + ny * along + dy * bob;
                if (cx < -radius || cy < -radius || cx > width + radius || cy > height + radius) continue;
                context.BeginFigure(new Point(cx + radius, cy), true, true);
                context.ArcTo(new Point(cx - radius, cy), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
                context.ArcTo(new Point(cx + radius, cy), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    // Twice the polygon's area, positive when it runs clockwise on screen (y pointing down).
    private static double SignedArea(Point[] points)
    {
        double sum = 0;
        for (int index = 0; index < points.Length; index++)
        {
            Point a = points[index], b = points[(index + 1) % points.Length];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum;
    }

    // Leaving: bubbles burst out from the centre, ring after ring, and open the poster onto the interface (holes in its
    // opacity mask), each edged with a thin line of foam. False once all is open.
    private bool UpdateReveal(double width, double height, double exit)
    {
        _cells ??= Cells(width, height);
        var holes = new GeometryGroup { FillRule = FillRule.Nonzero };
        var foam = new GeometryGroup { FillRule = FillRule.Nonzero };
        bool open = true;
        foreach (Cell cell in _cells)
        {
            double grow = Segment(exit, cell.Start, cell.Start + RevealGrow);
            if (grow < 1) open = false;
            if (grow <= 0) continue;
            double radius = cell.Radius * EaseOut(grow);
            holes.Children.Add(new EllipseGeometry(new Point(cell.X, cell.Y), radius, radius));
            if (grow < 1) foam.Children.Add(new EllipseGeometry(new Point(cell.X, cell.Y), radius + 5, radius + 5));
        }
        if (open) return false;
        var mask = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), holes);
        _root.OpacityMask = new DrawingBrush(new GeometryDrawing(Brushes.Black, null, mask)) {
            Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height),
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, height) };
        _foam.Data = foam;
        _foam.Opacity = .32 * (1 - Segment(exit, RevealSpread, RevealSpread + RevealGrow));
        return true;
    }

    // Bubble centres on a jittered grid over the window; each starts by its distance from the centre, and is large
    // enough that, grown, they cover everything.
    private List<Cell> Cells(double width, double height)
    {
        double spacing = Math.Max(width, height) / 6.5;
        double reach = Math.Sqrt(width * width + height * height) / 2;
        var cells = new List<Cell>();
        for (double y = -spacing * .3; y < height + spacing * .5; y += spacing * .86)
        for (double x = -spacing * .3; x < width + spacing * .5; x += spacing)
        {
            double cx = x + (_random.NextDouble() - .5) * spacing * .45;
            double cy = y + (_random.NextDouble() - .5) * spacing * .45;
            double along = Math.Clamp(Math.Sqrt((cx - width / 2) * (cx - width / 2) + (cy - height / 2) * (cy - height / 2)) / reach, 0, 1);
            cells.Add(new Cell(cx, cy, .1 + RevealSpread * along + .05 * _random.NextDouble(), spacing * (.86 + .3 * _random.NextDouble())));
        }
        // The first, largest bubble breaks out of the centre, behind the swelling logo.
        cells.Add(new Cell(width / 2, height / 2, .04, spacing * 1.6));
        return cells;
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        CompositionTarget.Rendering -= OnFrame;
        _root.OpacityMask = null;
        if (_root.Parent is Panel parent) parent.Children.Remove(_root);
        GlassStartupPreload.MarkInterfaceShown(); // now the release notes, then the update prompt
    }
}
