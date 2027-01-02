// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PCL;

/// <summary>
/// The colour of each part. The brushes stay the same objects and only change colour, so a theme change recolours
/// every line already on screen without rebuilding it.
/// </summary>
internal sealed class LaunchLogPalette
{
    private readonly SolidColorBrush[] _brushes;

    internal LaunchLogPalette()
    {
        _brushes = new SolidColorBrush[Enum.GetValues<LaunchLogTone>().Length];
        for (int index = 0; index < _brushes.Length; index++) _brushes[index] = new SolidColorBrush(Colors.Gray);
    }

    internal Brush this[LaunchLogTone tone] => _brushes[(int)tone];

    /// <summary>
    /// Sets every colour from the theme: its text colours, the accent for the launcher's own lines, and fixed hues for
    /// levels, threads and loggers tuned for a dark or a light background.
    /// </summary>
    internal void Apply(bool dark, Color text, Color secondary, Color accent)
    {
        Set(LaunchLogTone.Text, text);
        Set(LaunchLogTone.Muted, secondary);
        Set(LaunchLogTone.Time, Fade(secondary, .85));
        Set(LaunchLogTone.Thread, dark ? Color.FromRgb(0x7D, 0xB8, 0xD8) : Color.FromRgb(0x1F, 0x76, 0x99));
        Set(LaunchLogTone.Source, dark ? Color.FromRgb(0xB9, 0xA2, 0xF0) : Color.FromRgb(0x77, 0x4B, 0xC9));
        Set(LaunchLogTone.LevelInfo, dark ? Color.FromRgb(0x6F, 0xCF, 0x8A) : Color.FromRgb(0x1C, 0x8A, 0x4C));
        Set(LaunchLogTone.LevelWarn, dark ? Color.FromRgb(0xF2, 0xC3, 0x6B) : Color.FromRgb(0xB4, 0x6F, 0x12));
        Set(LaunchLogTone.LevelError, dark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xD1, 0x38, 0x3D));
        Set(LaunchLogTone.LevelDebug, secondary);
        Set(LaunchLogTone.Warn, dark ? Color.FromRgb(0xF0, 0xD2, 0x9A) : Color.FromRgb(0x95, 0x5E, 0x12));
        Set(LaunchLogTone.Error, dark ? Color.FromRgb(0xFF, 0x9C, 0x95) : Color.FromRgb(0xBC, 0x2F, 0x35));
        Set(LaunchLogTone.Debug, secondary);
        Set(LaunchLogTone.Stack, dark ? Color.FromRgb(0xE0, 0x8F, 0x89) : Color.FromRgb(0xA8, 0x45, 0x40));
        Set(LaunchLogTone.Launcher, accent);
        Set(LaunchLogTone.Notice, accent);
    }

    internal Run Run(string text, LaunchLogTone tone)
    {
        var run = new Run(text) { Foreground = _brushes[(int)tone] };
        if (tone is LaunchLogTone.LevelInfo or LaunchLogTone.LevelWarn or LaunchLogTone.LevelError or LaunchLogTone.Notice)
            run.FontWeight = FontWeights.SemiBold;
        return run;
    }

    private void Set(LaunchLogTone tone, Color color)
    {
        SolidColorBrush brush = _brushes[(int)tone];
        if (brush.Color != color) brush.Color = color;
    }

    private static Color Fade(Color color, double alpha) => Color.FromArgb((byte)Math.Round(color.A * alpha), color.R, color.G, color.B);
}

/// <summary>
/// Draws one line in its colours: the prefix (time, thread, level, logger) in a column of its own and the message beside
/// it, so a wrapped message continues under its own first letter, never under the time. The palette and wrapping come
/// down from the list it sits in.
/// </summary>
internal sealed class LaunchLogLineView : Grid
{
    private static readonly DependencyProperty SelectionProperty = DependencyProperty.RegisterAttached(
        "Selection", typeof(LogTextSelection), typeof(LaunchLogLineView),
        new FrameworkPropertyMetadata(default(LogTextSelection), FrameworkPropertyMetadataOptions.Inherits,
            (target, _) => (target as LaunchLogLineView)?.RefreshSelection()));

    internal static void SetSelection(DependencyObject target, LogTextSelection selection) => target.SetValue(SelectionProperty, selection);
    private (int Start, int End) _highlight;

    private void RefreshSelection()
    {
        if (DataContext is LaunchLogLine line && _highlight != ((LogTextSelection)GetValue(SelectionProperty)).Slice(line))
            Render();
    }

    // Ask WPF for a caret position so CJK, variable-width glyphs, UTF-16 pairs and wrapped lines
    // follow the actual layout. TextPointer offsets alone would include the Run formatting symbols.
    internal LogPosition PositionAt(Point point)
    {
        var line = (LaunchLogLine)DataContext;
        bool prefix = line.PrefixLength > 0 && point.X < _prefix.ActualWidth;
        TextBlock block = prefix ? _prefix : _message;
        Point local = TranslatePoint(point, block);
        TextPointer? caret = block.GetPositionFromPoint(local, true);
        int column = caret is null ? 0 : new TextRange(block.ContentStart, caret).Text.Length;
        return new LogPosition(line.Sequence, Math.Min(line.Text.Length, column + (prefix ? 0 : line.PrefixLength)));
    }
    internal static readonly DependencyProperty PaletteProperty = DependencyProperty.RegisterAttached(
        "Palette", typeof(LaunchLogPalette), typeof(LaunchLogLineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (target, _) => (target as LaunchLogLineView)?.Render()));

    internal static readonly DependencyProperty WrapProperty = DependencyProperty.RegisterAttached(
        "Wrap", typeof(bool), typeof(LaunchLogLineView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (target, args) => (target as LaunchLogLineView)?.ApplyWrap((bool)args.NewValue)));

    internal static void SetPalette(DependencyObject target, LaunchLogPalette palette) => target.SetValue(PaletteProperty, palette);
    internal static void SetWrap(DependencyObject target, bool wrap) => target.SetValue(WrapProperty, wrap);

    /// <summary>
    /// A fixed-width face, set on each line itself: the launcher's own text style (merged into the workbench's window)
    /// would otherwise give the log its proportional font.
    /// </summary>
    internal static readonly FontFamily LogFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    internal const double LogFontSize = 12.5;
    private readonly TextBlock _prefix = new() { TextWrapping = TextWrapping.NoWrap, FontFamily = LogFont, FontSize = LogFontSize };
    private readonly TextBlock _message = new() { FontFamily = LogFont, FontSize = LogFontSize };

    // Public: the list's item template creates it by reflection, which only finds public constructors.
    public LaunchLogLineView()
    {
        Cursor = System.Windows.Input.Cursors.IBeam;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(_message, 1);
        Children.Add(_prefix);
        Children.Add(_message);
        ApplyWrap((bool)GetValue(WrapProperty));
        DataContextChanged += (_, args) => {
            Render();
            AnimateNewLine(args.NewValue as LaunchLogLine);
        };
    }

    // Only realised rows animate. A recycled row must never replay the entrance when reading history.
    private static readonly DoubleAnimation Fade = Motion(.32, 1);
    private static readonly DoubleAnimation Depth = Motion(.963, 1);
    private static readonly DoubleAnimation Rise = Motion(5, 0);
    private static DoubleAnimation Motion(double from, double to)
    {
        var motion = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(175)) {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        };
        motion.Freeze();
        return motion;
    }

    private void AnimateNewLine(LaunchLogLine? line)
    {
        if (RenderTransform is TransformGroup) {
            BeginAnimation(OpacityProperty, null);
            RenderTransform = Transform.Identity;
        }
        if (line is null || line.ArrivedAt == 0 || Environment.TickCount64 - line.ArrivedAt > 300) return;
        line.ArrivedAt = 0;
        var scale = new ScaleTransform();
        var shift = new TranslateTransform();
        RenderTransformOrigin = new Point(0, .5);
        RenderTransform = new TransformGroup { Children = { scale, shift } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Depth);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Depth);
        shift.BeginAnimation(TranslateTransform.YProperty, Rise);
        BeginAnimation(OpacityProperty, Fade);
    }

    private void ApplyWrap(bool wrap) => _message.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    private void Render()
    {
        _prefix.Inlines.Clear();
        _message.Inlines.Clear();
        if (DataContext is not LaunchLogLine line) return;
        _highlight = ((LogTextSelection)GetValue(SelectionProperty)).Slice(line);
        if (GetValue(PaletteProperty) is not LaunchLogPalette palette) {
            _message.Text = line.Text;
            return;
        }
        string text = line.Text;
        int at = 0;
        foreach (LaunchLogSpan span in line.Spans) {
            if (span.Start > at) Write(palette, text, at, span.Start - at, LaunchLogTone.Text, line.PrefixLength);
            Write(palette, text, span.Start, span.Length, span.Tone, line.PrefixLength);
            at = span.Start + span.Length;
        }
        if (at < text.Length) Write(palette, text, at, text.Length - at, LaunchLogTone.Text, line.PrefixLength);
        _prefix.Visibility = line.PrefixLength > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // A stretch may straddle the end of the prefix: its two sides go to their own columns.
    private void Write(LaunchLogPalette palette, string text, int start, int length, LaunchLogTone tone, int prefix)
    {
        int end = start + length;
        if (start < prefix) Add(_prefix, start, Math.Min(end, prefix));
        if (end > prefix) Add(_message, Math.Max(start, prefix), end);

        void Add(TextBlock block, int from, int to)
        {
            int left = Math.Max(from, _highlight.Start), right = Math.Min(to, _highlight.End);
            if (left >= right) {
                block.Inlines.Add(palette.Run(text[from..to], tone));
                return;
            }
            if (from < left) block.Inlines.Add(palette.Run(text[from..left], tone));
            var selected = palette.Run(text[left..right], tone);
            selected.Background = SystemColors.HighlightBrush;
            selected.Foreground = SystemColors.HighlightTextBrush;
            block.Inlines.Add(selected);
            if (right < to) block.Inlines.Add(palette.Run(text[right..to], tone));
        }
    }
}

internal readonly record struct LogPosition(long Row, int Column);

// Logical positions survive recycling and prepended history being trimmed.
internal readonly record struct LogTextSelection(LogPosition Anchor, LogPosition Caret)
{
    internal bool IsEmpty => Anchor == Caret;
    private bool Forward => Anchor.Row < Caret.Row || Anchor.Row == Caret.Row && Anchor.Column <= Caret.Column;
    internal LogPosition Start => Forward ? Anchor : Caret;
    internal LogPosition End => Forward ? Caret : Anchor;

    internal (int Start, int End) Slice(LaunchLogLine line)
    {
        if (IsEmpty || line.Sequence < Start.Row || line.Sequence > End.Row) return default;
        return (line.Sequence == Start.Row ? Start.Column : 0, line.Sequence == End.Row ? End.Column : line.Text.Length);
    }
}
