// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;

namespace PCL;

/// <summary>Inline disclosure for a row with children, shared by instance copies and world backups.</summary>
internal sealed class GlassGroupToggle : Button
{
    private readonly TextBlock _count;
    private readonly Expander _expander;
    private readonly Func<bool, string, string> _hint;
    private readonly Border _chip;
    private readonly RotateTransform _rotation = new();
    internal TextBlock Caption { get; }

    internal GlassGroupToggle(GlassPageResources resources, Expander expander, string icon, string caption,
        Func<bool, string, string> hint)
    {
        _expander = expander;
        _hint = hint;
        Style = resources.Style("GlassPresentationBandRow");
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        Padding = new Thickness();
        MinHeight = 30;
        var glyph = new Path { Data = Geometry.Parse(icon), StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform, Width = 13, Height = 13 };
        var arrow = new Path { Data = Geometry.Parse("M1,1 L5,5 9,1"), Width = 10, Height = 6,
            StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(6, 0, 0, 0),
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = _rotation };
        foreach (var path in new[] { glyph, arrow }) path.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        _chip = GlassControls.GroupChip("");
        _chip.Margin = new Thickness();
        _count = (TextBlock)_chip.Child;
        _chip.Child = null;
        _count.FontWeight = FontWeights.Medium;
        _count.Margin = new Thickness(4, 0, 0, 0);
        Caption = resources.Text(caption);
        Caption.FontSize = 12;
        Caption.Margin = new Thickness(4, 0, 0, 0);
        _chip.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, Caption, _count, arrow } };
        Content = _chip;
        Click += (_, _) => expander.IsExpanded = !expander.IsExpanded;
        MouseEnter += (_, _) => Paint();
        MouseLeave += (_, _) => Paint();
        IsKeyboardFocusedChanged += (_, _) => Paint();
        expander.Expanded += OnExpandedChanged;
        expander.Collapsed += OnExpandedChanged;
    }

    internal void SetCount(int count)
    {
        _count.Text = count.ToString();
        Update();
    }

    private void Paint() => _chip.SetResourceReference(Border.BackgroundProperty,
        IsMouseOver || IsKeyboardFocused ? "GlassPresentationHover" :
        _expander.IsExpanded ? "GlassPresentationSelected" : "GlassPresentationTrack");

    private void OnExpandedChanged(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, _expander)) Update();
    }

    private void Update()
    {
        _rotation.Angle = _expander.IsExpanded ? 180 : 0;
        Paint();
        string hint = _hint(_expander.IsExpanded, _count.Text);
        ToolTip = hint;
        AutomationProperties.SetName(this, hint);
    }
}
