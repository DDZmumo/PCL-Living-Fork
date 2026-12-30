// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLCS;

internal static class ModDependencyDialogStyle {
    internal const double GraphNodeWidth = 184;
    internal static bool HasGraphLead => false;
    internal static double GraphWidth(double canvasWidth) => canvasWidth + 84;

    internal const double CheckWidth = 740, CheckMinHeight = 110, CheckMaxHeight = 430, CheckHeaderHeight = 36;
    internal const string PrimaryText = "ColorBrush1", SecondaryText = "ColorBrushGray3";

    internal static void StyleChoice(RadioButton radio) =>
        radio.SetResourceReference(Control.ForegroundProperty, PrimaryText);

    internal static FrameworkElement CheckSummary(string title, IEnumerable<string> actions, bool fixable, bool canDisable) {
        TextBlock summary = new() { Text = title + " · " + string.Join(" · ", actions),
            Margin = new Thickness(3, 0, 3, 12), TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        summary.SetResourceReference(TextBlock.ForegroundProperty, PrimaryText);
        return summary;
    }

    internal static Border FindingCard(ImageSource? icon, string? title, string? reason, bool warning, string? path) {
        Grid content = new();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(new Image { Source = icon, Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Top,
            Clip = new RectangleGeometry(new Rect(0, 0, 28, 28), 5, 5) });
        StackPanel text = new() { Margin = new Thickness(9, 0, 0, 0) };
        TextBlock name = new() { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, FontSize = 13 };
        name.SetResourceReference(TextBlock.ForegroundProperty, PrimaryText);
        text.Children.Add(name);
        TextBlock detail = new() { Text = reason, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), FontSize = 12 };
        detail.SetResourceReference(TextBlock.ForegroundProperty, warning ? "ColorBrushRedLight" : "ColorBrush3");
        text.Children.Add(detail);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        Border box = new() { Child = content, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(10),
            Margin = new Thickness(4), Background = ModDependencyVisualTheme.Brush("ColorBrushWhite"), ToolTip = path };
        box.SetResourceReference(Border.BorderBrushProperty, warning ? "ColorBrushRedLight" : "ColorBrush5");
        return box;
    }
}
