// SPDX-License-Identifier: MPL-2.0
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PCLLF.Presentation.Controls;

namespace PCL;

/// <summary>Client-only presentation choices; source data and download implementations remain intact.</summary>
internal static class GlassClientUiPolicy
{
    internal static bool Excludes(DependencyObject source) => source switch
    {
        MenuItem item => ServerAction(Caption(item.Header)),
        ButtonBase button => ServerAction(Caption(button.Content)),
        _ => false,
    };

    internal static bool ServerAction(string caption)
        => caption?.Trim().TrimEnd('…') is "下载服务端" or "安装服务端" or "安装为服务端" or "服务端文件" or "下载服务端文件";

    private static string Caption(object content) => content switch
    {
        string text => text,
        TextBlock text => text.Text,
        AccessText text => text.Text,
        ToolTip tip => Caption(tip.Content),
        ContentControl control => Caption(control.Content),
        Panel panel => string.Concat(panel.Children.OfType<FrameworkElement>().Select(Caption)),
        _ => null,
    };
}
