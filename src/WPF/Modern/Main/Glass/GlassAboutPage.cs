// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed class GlassAboutPage : AboutView
{
    internal GlassAboutPage() : this(new Actions(CanCheckUpdates, ModSecret.UpdateCheckByButton,
        ModBase.OpenWebsite, AboutLicenses.SaveTransformerSource)) { }

    internal GlassAboutPage(Actions actions) : base(GlassInformationPage.CreateViewport(),
        new Layout(new Thickness(0, 8, 10, 10), MaxWidth: 800, Gap: 12, ArtworkMinWidth: 475, Card: Plate), actions) { }

    private static bool CanCheckUpdates() => !ModModpackMode.Enabled && !LauncherAppearanceSettings.Hidden("UiHiddenPageSetup")
        && !LauncherAppearanceSettings.HideSetup((int)FormMain.PageSubType.SetupUpdate);

    private static FrameworkElement Plate(UIElement body, Thickness padding)
    {
        var plate = GlassPageResources.Plate(body, new Thickness());
        plate.Padding = padding;
        return plate;
    }
}

internal static class GlassInformationPage
{
    internal static InformationViewport CreateViewport()
    {
        var scroll = new ScrollViewer {
            Style = (Style)GlassPageResources.GetSharedResources()["GlassPresentationScrollViewer"],
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        SmoothScroll.SetIsEnabled(scroll, true);
        return new InformationViewport(scroll, new ScrollEdgeFade(scroll));
    }
}
