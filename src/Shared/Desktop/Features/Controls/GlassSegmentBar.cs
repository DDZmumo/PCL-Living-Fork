// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>
/// A pill of equal-width segments with a sliding thumb, like the home page's 主页 / Living switch. Each segment can
/// carry a small marker dot (unsaved edits on a settings tab).
/// </summary>
internal sealed class GlassSegmentBar : Decorator, IDisposable
{
#if PCLLF_CLASSIC
    private static readonly ControlTemplate ClassicTemplate = CreateTemplate(ClassicPageStyle.ControlRadius);
#endif
    private readonly TextBlock[] _captions;
    private readonly Ellipse[] _markers;
    private readonly TranslateTransform _shift = new();
    private readonly SpringMotion _motion;
    private readonly double _width;

    internal string SelectedLabel => _captions[SelectedIndex].Text;
    internal int Count => _captions.Length;
    internal int SelectedIndex { get; private set; } = -1;
    /// <summary>Raised when the user picks a segment.</summary>
    internal event Action<int>? Selected;

    internal GlassSegmentBar(IReadOnlyList<string> labels, double width, string name, bool classic)
    {
        _width = width;
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(this, name);
#if PCLLF_CLASSIC
        var surface = GlassControls.SegmentTrack(width, labels.Count, _shift, out var grid,
            classic ? new CornerRadius(ClassicPageStyle.CardRadius) : null,
            classic ? new CornerRadius(ClassicPageStyle.ControlRadius) : null);
#else
        var surface = GlassControls.SegmentTrack(width, labels.Count, _shift, out var grid);
#endif
        _captions = new TextBlock[labels.Count];
        _markers = new Ellipse[labels.Count];
        for (int index = 0; index < labels.Count; index++)
        {
            int segment = index;
            _captions[index] = new TextBlock { Text = labels[index], FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            _markers[index] = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed };
            _markers[index].SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
            var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _captions[index], _markers[index] } };
            Button button;
#if PCLLF_CLASSIC
            if (classic)
            {
                button = new Button { Template = ClassicTemplate, Content = content, Height = 28, Cursor = Cursors.Hand };
                button.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
                AutomationProperties.SetName(button, labels[index]);
            }
            else
#endif
            button = GlassControls.Segment(content, labels[index]);
            button.Click += (_, _) =>
            {
                if (segment == SelectedIndex) return;
                Select(segment, animate: true);
                Selected?.Invoke(segment);
            };
            Grid.SetColumn(button, index);
            grid.Children.Add(button);
        }
        Child = surface;
        _motion = new SpringMotion(this, 0, x => _shift.X = x, MotionTokens.Toggle);
    }

    internal void Select(int index, bool animate)
    {
        if (index == SelectedIndex) return;
        SelectedIndex = index;
        for (int segment = 0; segment < _captions.Length; segment++)
        {
            bool active = segment == index;
            _captions[segment].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            _captions[segment].SetResourceReference(TextBlock.ForegroundProperty, active ? "GlassPresentationText" : "GlassPresentationSecondary");
        }
        if (animate) _motion.Retarget(index * _width);
        else _motion.Snap(index * _width);
    }

    public void Dispose()
    {
        _motion.Dispose();
        Selected = null;
    }

    internal void SetMarker(int index, bool visible) =>
        _markers[index].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

#if PCLLF_CLASSIC
    private static ControlTemplate CreateTemplate(double radius)
    {
        var hover = new FrameworkElementFactory(typeof(Border), "Hover");
        hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        root.AppendChild(hover);
        root.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var trigger = new Trigger { Property = IsMouseOverProperty, Value = true };
        trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("GlassPresentationHoverBand"), "Hover"));
        template.Triggers.Add(trigger);
        template.Seal();
        return template;
    }
#endif
}
