// SPDX-License-Identifier: MPL-2.0
#nullable enable
#if PCLLF_CLASSIC
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PCLLF.Presentation.Controls;
using PCLLF.Wpf.Glass;

namespace PCL;

internal static class ClassicPageStyle
{
    internal const double CardRadius = ClassicTheme.CardRadius;
    internal const double ControlRadius = ClassicTheme.ControlRadius;

    internal static ScrollViewer Scroll() => new MyScrollViewer {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly
    };

    internal static FrameworkElement Card(UIElement body, Thickness padding, string title = "")
    {
        var card = new MyCard { Title = title, UseAnimation = false };
        card.Children.Add(new Border { Child = body, Padding = padding });
        return card;
    }

    internal static T Adopt<T>(T view) where T : FrameworkElement
    {
        view.SetResourceReference(GlassMaterial.FallbackBrushProperty, "ColorBrushCard");
        // Sample the local classic wallpaper, sharing its blurred frame by host and radius.
        view.SetBinding(GlassMaterial.WallpaperHostProperty, new Binding {
            RelativeSource = RelativeSource.Self, Path = new PropertyPath("(0)", ClassicFrost.BackdropProperty) });
        view.SetBinding(GlassMaterial.WallpaperSourceProperty, new Binding {
            RelativeSource = RelativeSource.Self, Path = new PropertyPath("(0).(1).(2)",
                ClassicFrost.BackdropProperty, Panel.BackgroundProperty, ImageBrush.ImageSourceProperty),
            FallbackValue = null });
        GlassMaterial.SetOpacityMultiplier(view, .78);
        GlassMaterial.SetMinimumBackdropOpacity(view, .67);
        view.Resources[typeof(ClassicPageStyle)] = true;
        ClassicGlassBridge.AdoptPage(view);
        return view;
    }
}
#endif
