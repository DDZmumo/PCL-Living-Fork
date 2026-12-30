// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLLF.Wpf.Glass;

public static partial class GlassMaterial {
    public static readonly DependencyProperty MinimumBackdropOpacityProperty = DependencyProperty.RegisterAttached(
        "MinimumBackdropOpacity", typeof(double), typeof(GlassMaterial),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.Inherits, OnContextChanged),
        value => value is double number && double.IsFinite(number) && number >= 0 && number <= 1);
    public static double GetMinimumBackdropOpacity(DependencyObject element) => (double)element.GetValue(MinimumBackdropOpacityProperty);
    public static void SetMinimumBackdropOpacity(DependencyObject element, double value) => element.SetValue(MinimumBackdropOpacityProperty, value);
}

public sealed partial class GlassSurface : Border {
    public static readonly DependencyProperty IsBackdropSurfaceProperty = DependencyProperty.Register(
        nameof(IsBackdropSurface), typeof(bool), typeof(GlassSurface), new FrameworkPropertyMetadata(false, OnPaintPropertyChanged));
    /// <summary>Whether this surface faces the external backdrop and supplies the theme base for its content.</summary>
    public bool IsBackdropSurface { get => (bool)GetValue(IsBackdropSurfaceProperty); set => SetValue(IsBackdropSurfaceProperty, value); }

    private double BackdropBaseOpacity(bool transparent, Brush? background, double opacity) {
        if (transparent && (IsBackdropSurface || PaintsWallpaper && WallpaperSource is not null)) {
            double minimum = GlassMaterial.GetMinimumBackdropOpacity(this);
            double tint = background is SolidColorBrush brush ? opacity * brush.Opacity * brush.Color.A / 255d : 0;
            if (tint < minimum) {
                // Only supply the tint missing from the shared base. Cards that simply sit over a
                // protected surface need no second base, and stronger user tints already supply it.
                return (minimum - tint) / (1 - tint);
            }
        }
        return 0;
    }
}
