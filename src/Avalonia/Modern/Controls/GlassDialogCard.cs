// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PCLLF.Modern;

// Like GlassMessageDialog, one wallpaper sample sits behind the entire form.
// The title, scrolling content and commands remain on the sharp foreground.
internal sealed class GlassDialogCard : Border
{
    private readonly Grid layers = new();
    private readonly Border face;
    private GlassPanel? frost;

    internal GlassDialogCard(Control content)
    {
        Classes.Add("messageCard");
        CornerRadius = new CornerRadius(22);
        Background = Brushes.Transparent;
        face = new Border
        {
            CornerRadius = CornerRadius, BorderThickness = new Thickness(1),
            Padding = new Thickness(30, 25, 30, 23), Child = content
        };
        layers.Children.Add(face);
        Child = layers;
    }

    internal void ApplyMaterial(Workbench? model, WallpaperScene? scene)
    {
        bool dark = model?.Dark == true;
        bool glass = scene is { Mode: not 2 };
        if (glass && frost == null)
        {
            frost = new GlassPanel
            {
                CornerRadius = CornerRadius, Edge = false, Untinted = true, IsHitTestVisible = false
            };
            layers.Children.Insert(0, frost);
        }
        else if (!glass && frost != null)
        {
            layers.Children.Remove(frost);
            frost = null;
        }

        // GlassPageResources dialog palette and GlassMessageDialog's .70 opacity floor.
        var tint = dark ? Color.FromRgb(34, 34, 37) : Color.FromRgb(250, 250, 251);
        double density = Math.Clamp(model?.PanelOpacity ?? 1, 0, 1);
        double alpha = glass ? Math.Max(.70, density * (dark ? 206 : 214) / 255) : 1;
        face.Background = new SolidColorBrush(scene?.ApplyPanelTint(tint) ?? tint, alpha);
        var top = Color.FromArgb(dark ? (byte)46 : (byte)200, 255, 255, 255);
        var bottom = dark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0);
        face.BorderBrush = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(top, 0), new(top, .9), new(bottom, 1) }
        };
        BoxShadow = glass ? BoxShadows.Parse("0 10 36 0 #38000000") : default;
    }

    internal void SampleBackdrop() => frost?.SampleBackdrop();
}
