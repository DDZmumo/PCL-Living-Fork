// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using PCLCS;
using PCLLF.Wpf.Motion;

namespace PCL;

// Switch layout during measurement, without reparenting the room controls or losing keyboard focus.
internal sealed class TerracottaLobbyLayout : Panel
{
    private const double Gap = 40;
    private readonly Border _divider = new() { IsHitTestVisible = false };
    private readonly FrameworkElement _room, _diagnostics;

    internal TerracottaLobbyLayout(FrameworkElement room, FrameworkElement diagnostics, string edge)
    {
        _room = room;
        _diagnostics = diagnostics;
        room.VerticalAlignment = diagnostics.VerticalAlignment = VerticalAlignment.Center;
        _divider.SetResourceReference(BackgroundProperty, edge);
        Children.Add(room);
        Children.Add(_divider);
        Children.Add(diagnostics);
    }

    private static double RightWidth(double width) => width >= 640 ? Math.Min(390, (width - Gap) * .47) : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 840;
        double right = RightWidth(width);
        _room.Measure(new Size(right > 0 ? width - right - Gap : width, double.PositiveInfinity));
        _diagnostics.Measure(new Size(right > 0 ? right : width, double.PositiveInfinity));
        _divider.Measure(new Size(width, 1));
        return new Size(width, right > 0 ? Math.Max(_room.DesiredSize.Height, _diagnostics.DesiredSize.Height)
            : _room.DesiredSize.Height + Gap + _diagnostics.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double right = RightWidth(size.Width);
        if (right > 0) {
            double left = size.Width - right - Gap;
            _room.Arrange(new Rect(0, 0, left, size.Height));
            _divider.Arrange(new Rect(left + Gap / 2, 0, 1, size.Height));
            _diagnostics.Arrange(new Rect(left + Gap, 0, right, size.Height));
        } else {
            double top = _room.DesiredSize.Height;
            _room.Arrange(new Rect(0, 0, size.Width, top));
            _divider.Arrange(new Rect(0, top + Gap / 2, size.Width, 1));
            _diagnostics.Arrange(new Rect(0, top + Gap, size.Width, _diagnostics.DesiredSize.Height));
        }
        return size;
    }
}

internal sealed record TerracottaDiagnosticTheme(string Accent, string Field,
    string? Heading = null, string? Secondary = null, string? Value = null);

/// <summary>Each shell supplies its own card, button, text factory and resource keys.</summary>
internal sealed class TerracottaDiagnosticPanel : StackPanel
{
    private readonly TextBlock _summary, _hint;
    private readonly StackPanel _rows = new();
    private readonly FrameworkElement _action;
    private readonly Action<string> _caption;
    private readonly Func<string, double, TextBlock> _text;
    private readonly StaggeredEntrance.RowSequence _reveal = new();
    private NetworkDiagnosis? _result;
    private string? _lastCaption;
    private readonly TerracottaDiagnosticTheme _theme;

    internal TerracottaDiagnosticPanel(FrameworkElement action, Action<string> caption,
        Func<string, double, TextBlock> text, TerracottaDiagnosticTheme theme)
    {
        Unloaded += (_, _) => _reveal.Stop();
        _action = action;
        _caption = caption;
        _text = text;
        _theme = theme;
        var title = text(LauncherText.Get("网络诊断"), 16);
        title.FontWeight = FontWeights.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.TextWrapping = TextWrapping.Wrap;
        _summary = text("", 14);
        _summary.FontWeight = FontWeights.SemiBold;
        _summary.TextWrapping = TextWrapping.Wrap;
        _summary.Margin = new Thickness(0, 10, 0, 0);
        _hint = text("", 12.5);
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 5, 0, 4);
        var header = new DockPanel();
        DockPanel.SetDock(action, Dock.Right);
        action.Margin = new Thickness(12, 0, 0, 0);
        header.Children.Add(action);
        var pulse = new Path { Data = Geometry.Parse("M1,12 H6 L9,3 L14,21 L17,12 H23"),
            StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform,
            Width = 20, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        pulse.SetResourceReference(Path.StrokeProperty, theme.Accent);
        header.Children.Add(pulse);
        header.Children.Add(title);
        if (theme.Heading is { } heading) {
            title.SetResourceReference(TextBlock.ForegroundProperty, heading);
            _summary.SetResourceReference(TextBlock.ForegroundProperty, heading);
        }
        if (theme.Secondary is { } secondary) _hint.SetResourceReference(TextBlock.ForegroundProperty, secondary);
        Children.Add(header);
        Children.Add(_summary);
        Children.Add(_hint);
        var inset = new Border { Child = _rows, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 9, 0, 0),
            Padding = new Thickness(12, 5, 12, 5) };
        inset.SetResourceReference(BackgroundProperty, theme.Field);
        Children.Add(inset);
    }

    internal void Refresh(TerracottaLobbyController page)
    {
        string caption = LauncherText.Get(page.DiagnosisAction);
        if (_lastCaption != caption) {
            _lastCaption = caption;
            _caption(caption);
            AutomationProperties.SetName(_action, caption);
        }
        _summary.Text = page.Diagnosis is { } report ? LauncherText.Get(report.Title) : "";
        _summary.Visibility = page.Diagnosis is null ? Visibility.Collapsed : Visibility.Visible;
        _hint.Text = LauncherText.Get(page.DiagnosisHint);
        ((Border)_rows.Parent).Visibility = page.Diagnosis?.Checks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(_result, page.Diagnosis)) return;
        _reveal.Stop();
        _result = page.Diagnosis;
        _rows.Children.Clear();
        if (_result is null) return;
        foreach (var check in _result.Checks) {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5), MinHeight = 19 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            var mark = new Path { Data = Geometry.Parse(check.Passed switch {
                true => "M2,8 L6,12 L14,4", false => "M8,2 V9 M8,13 V14", null => "M2,8 H14"
            }), Width = 10, Height = 10, StrokeThickness = 1.7, Stretch = Stretch.Uniform,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var dot = new Border { Child = mark, Width = 17, Height = 17, CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            if (SystemParameters.HighContrast) {
                mark.Stroke = SystemColors.HighlightTextBrush;
                dot.Background = SystemColors.HighlightBrush;
            } else {
                mark.Stroke = Brushes.White;
                dot.Background = check.Passed switch { true => Brushes.SeaGreen, false => Brushes.DarkGoldenrod, _ => Brushes.SlateGray };
            }
            AutomationProperties.SetName(dot, check.Passed switch { true => "✓", false => "!", _ => "—" });
            var label = _text(LauncherText.Get(check.Label), 12.5);
            label.TextWrapping = TextWrapping.Wrap;
            var value = _text(LauncherText.Get(check.Value), 12.5);
            if (_theme.Value is { } foreground) value.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            if (_theme.Secondary is { } secondary) label.SetResourceReference(TextBlock.ForegroundProperty, secondary);
            label.VerticalAlignment = value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(6, 0, 0, 0);
            value.TextWrapping = TextWrapping.Wrap;
            value.TextAlignment = TextAlignment.Right;
            value.FontWeight = FontWeights.Medium;
            Grid.SetColumn(label, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(dot);
            row.Children.Add(label);
            row.Children.Add(value);
            _rows.Children.Add(row);
        }
        // Only a newly completed check reveals results. Leave the action available throughout.
        if (!IsVisible || !IsLoaded) return;
        int count = _rows.Children.Count + 2;
        _reveal.Append(_summary, count);
        _reveal.Append(_hint, count);
        foreach (UIElement row in _rows.Children) _reveal.Append(row, count);
    }
}
