// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace PCL;

internal sealed class GlassLinksPage : LinksView
{
    internal GlassLinksPage() : this(ModBase.OpenWebsite) { }

    internal GlassLinksPage(Action<string> openWebsite) : base(GlassInformationPage.CreateViewport(),
        new Layout(new Thickness(0, 4, 10, 10), new Thickness(0, 4, 10, 6), ClassicTabs: false, Card: Plate), openWebsite) { }

    private static FrameworkElement Plate(Button button)
    {
        var plate = GlassPageResources.Plate(button, new Thickness());
        plate.Padding = new Thickness();
        plate.BorderThickness = new Thickness();
        plate.CornerRadius = GlassControls.ControlRadius;
        return plate;
    }
}
