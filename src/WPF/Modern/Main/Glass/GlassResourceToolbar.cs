// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace PCL;

/// <summary>Keep a row of local resource commands together. Labels get their natural
/// width, while the space between commands stays constant when the page resizes.</summary>
public sealed class GlassResourceToolbar : Panel
{
    internal const double Gap = 8;
    private const double IconWidth = 36;
    private const double ExtraLabelSpace = 12;
    private readonly List<(Button Button, object? Caption)> _measured = [];
    private bool _icons;
    private double _labelWidth;
    private double _extraWidth;

    private static void ShowLabel(Button button)
    {
        button.Padding = new Thickness(8, 0, 8, 0);
        button.SetResourceReference(ContentControl.ContentTemplateProperty,
            Equals(button.Tag, ModBase.Logo.IconButtonOpen) ? "GlassResourceFolderLabel" : "GlassResourceCommandLabel");
    }

    private bool CommandsChanged()
    {
        int i = 0;
        foreach (Button button in InternalChildren)
        {
            if (button.Visibility == Visibility.Collapsed) continue;
            if (i >= _measured.Count || button != _measured[i].Button || !Equals(button.Content, _measured[i].Caption))
                return true;
            i++;
        }
        return i != _measured.Count;
    }

    protected override Size MeasureOverride(Size available)
    {
        // Keep the measured breakpoint in icon mode. An icon's own width must never
        // cause its label to reappear and start another layout cycle.
        if (!_icons || available.Width >= _labelWidth || CommandsChanged())
        {
            _measured.Clear();
            double width = 0, height = 0;
            foreach (Button button in InternalChildren)
            {
                // Reset hidden commands too. A policy change can bring a button
                // back after the rest of the toolbar returned to text mode.
                if (_icons || button.ContentTemplate == null) ShowLabel(button);
                if (button.Visibility == Visibility.Collapsed) continue;
                button.Measure(new Size(double.PositiveInfinity, available.Height));
                if (_measured.Count > 0) width += Gap;
                width += Math.Ceiling(button.DesiredSize.Width);
                height = Math.Max(height, button.DesiredSize.Height);
                _measured.Add((button, button.Content));
            }
            _labelWidth = width;
            _icons = width > available.Width;
            if (!_icons)
            {
                _extraWidth = Math.Min(ExtraLabelSpace, (available.Width - width) / Math.Max(1, _measured.Count));
                return new Size(width + _extraWidth * _measured.Count, height);
            }
            foreach (var (button, _) in _measured)
            {
                button.Padding = new Thickness();
                button.SetResourceReference(ContentControl.ContentTemplateProperty, "GlassResourceCommandIcon");
            }
        }

        double icon = IconSize(available.Width);
        double iconHeight = 0;
        foreach (var (button, _) in _measured)
        {
            button.Measure(new Size(icon, available.Height));
            iconHeight = Math.Max(iconHeight, button.DesiredSize.Height);
        }
        return new Size(Math.Min(available.Width, (IconWidth + Gap) * _measured.Count - Gap), iconHeight);
    }

    private double IconGap(double width) => Math.Min(Gap, Math.Max(0, (width - 24 * _measured.Count) / Math.Max(1, _measured.Count - 1)));
    private double IconSize(double width) =>
        Math.Min(IconWidth, Math.Max(0, width - IconGap(width) * (_measured.Count - 1)) / _measured.Count);

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        double gap = _icons ? IconGap(final.Width) : Gap;
        double icon = _icons ? IconSize(final.Width) : 0;
        foreach (var (button, _) in _measured)
        {
            double width = _icons ? icon : Math.Ceiling(button.DesiredSize.Width) + _extraWidth;
            button.Arrange(new Rect(x, 0, width, final.Height));
            x += width + gap;
        }
        return final;
    }
}
