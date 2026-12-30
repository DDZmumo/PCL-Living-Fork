// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace PCL;

public sealed partial class GlassHeroCard
{
    /// <summary>A small rounded status chip; <paramref name="accent"/> tints it with the accent colour.</summary>
    internal static Border Chip(string text, bool accent = false) => Chip(new TextBlock { Text = text }, accent);

    internal static Border Chip(TextBlock label, bool accent = false)
    {
        label.FontSize = 12;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SetResourceReference(TextBlock.ForegroundProperty, accent ? "GlassPresentationText" : "GlassPresentationSecondary");
        var chip = new Border { Child = label, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 6, 0) };
        chip.SetResourceReference(Border.BackgroundProperty, accent ? "GlassPresentationSelected" : "GlassPresentationField");
        return chip;
    }
}
