// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PCL;

internal static class ShellStyleThumbnail
{
    // Null indicates a return to the owner, never a persisted shell style.
    internal static (int? Id, string Name, string Note)[] Choices(bool preview)
    {
        (int?, string, string) modern = (1, preview ? "WPF 现代版" : "现代工作台", "窄导航栏、磨砂面板与分栏布局");
        (int?, string, string) classic = (0, preview ? "PCL 经典版" : "经典界面", "顶部标题栏、左侧栏与卡片布局");
        return preview ? [modern, classic, (null, "Avalonia", "返回跨平台预览窗口")] : [modern, classic];
    }

    internal static FrameworkElement Build(bool classic, ShellStylePalette palette)
    {
        var canvas = new Canvas { Width = ShellStyleLayout.Width, Height = ShellStyleLayout.Height, SnapsToDevicePixels = true };
        ShellStyleLayout.Draw(classic, palette, (x, y, w, h, r, key) => Block(canvas, x, y, w, h, r, key));
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    }

    private static void Block(Canvas canvas, double x, double y, double width, double height, double radius, string brush)
    {
        var shape = new Rectangle { Width = width, Height = height, RadiusX = radius, RadiusY = radius };
        shape.SetResourceReference(Shape.FillProperty, brush);
        Canvas.SetLeft(shape, x);
        Canvas.SetTop(shape, y);
        canvas.Children.Add(shape);
    }
}
