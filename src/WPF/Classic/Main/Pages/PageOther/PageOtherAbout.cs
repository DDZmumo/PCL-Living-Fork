// LF PageOtherAbout adapter. Original update visibility and named scroll behavior retained under the repository LICENCE.
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLCS;

namespace PCL;

public sealed class PageOtherAbout : MyPageRight
{
    public PageOtherAbout() : this(new AboutView.Actions(CanCheckUpdates, ModSecret.UpdateCheckByButton,
        ModBase.OpenWebsite, AboutLicenses.SaveTransformerSource)) { }

    internal PageOtherAbout(AboutView.Actions actions)
    {
        var scroll = ClassicPageStyle.Scroll();
        PanScroll = "PanBack";
        NameScope.SetNameScope(this, new NameScope());
        RegisterName(PanScroll, scroll);
        var layout = new AboutView.Layout(new Thickness(25), MaxWidth: 850, Gap: 15, ArtworkMinWidth: 430,
            Card: (body, padding) => ClassicPageStyle.Card(body, padding));
        var view = new AboutView(new InformationViewport(scroll, scroll), layout, actions);
        Child = ClassicPageStyle.Adopt(view);
        AnimationSections = (StackPanel)scroll.Content;
        view.Loaded += (_, _) => view.Open();
        PageEntering += () => { if (view.IsLoaded) view.Open(); };
    }

    private static bool CanCheckUpdates()
    {
        bool Hidden(string key) => !PageSetupUI.HiddenForceShow && Settings.Get<bool>(key);
        return !ModModpackMode.Enabled && !Hidden("UiHiddenPageSetup") &&
            !LauncherVisibility.Hidden(LauncherVisibility.Setup, (int)FormMain.PageSubType.SetupUpdate, Hidden);
    }
}
