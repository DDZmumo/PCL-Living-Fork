// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCL;

internal static partial class ShellNavigation {
    private const ShellKind Kind = ShellKind.Classic;
    private static bool Hidden(string key) => !PageSetupUI.HiddenForceShow && Settings.Get<bool>(key);
    private static void SetEditor(ModMinecraft.McInstance instance) => PageInstanceLeft.Instance = instance;

    static partial void ReleaseLocalPages() {
        ModMain.DragControl = null;
        Drop(ref ModMain.FrmLaunchLeft);
        Drop(ref ModMain.FrmLaunchRight);
        Drop(ref ModMain.FrmSelectLeft);
        Drop(ref ModMain.FrmSelectRight);
        Drop(ref ModMain.FrmSpeedLeft);
        Drop(ref ModMain.FrmSpeedRight);
        Drop(ref ModMain.FrmDownloadLeft);
        Drop(ref ModMain.FrmDownloadMod);
        Drop(ref ModMain.FrmDownloadPack);
        Drop(ref ModMain.FrmDownloadDataPack);
        Drop(ref ModMain.FrmDownloadShader);
        Drop(ref ModMain.FrmDownloadResourcePack);
        Drop(ref ModMain.FrmDownloadResourceDetail);
        Drop(ref ModMain.FrmFavorites);
        Drop(ref ModMain.FrmFavoritesLeft);
        Drop(ref ModMain.FrmSetupLeft);
        Drop(ref ModMain.FrmSetupLaunch);
        Drop(ref ModMain.FrmSetupUI);
        Drop(ref ModMain.FrmSetupUpdate);
        Drop(ref ModMain.FrmOtherLeft);
        Drop(ref ModMain.FrmOtherHelp);
        Drop(ref ModMain.FrmOtherAbout);
        Drop(ref ModMain.FrmLoginLegacy);
        Drop(ref ModMain.FrmLoginAuthSkin);
        Drop(ref ModMain.FrmLoginMs);
        Drop(ref ModMain.FrmLoginMsSkin);
        Drop(ref ModMain.FrmInstanceLeft);
        Drop(ref ModMain.FrmInstanceSetup);
#if LEGACY_LINK
        Drop(ref ModMain.FrmLinkMain);
        Drop(ref ModMain.FrmSetupLink);
#endif
        AuxiliaryPageRuntime.ReleaseSettingsPages();
    }

    static partial void ReleaseBindings(FrameworkElement page) {
        if (page is PageSelectLeft folders) folders.ReleaseFolderBinding();
        if (page is PageDownloadLeft { CachedMapPage: { } map }) ReleaseBindings(map);
        if (page is PageDownloadInstall installer) installer.ReleaseComponentBindings();
        if (page is MyPageRight right) {
            right.ReleaseLoaderBindings();
            if (right.Child is PageResource resources) resources.ReleaseSearchLabels();
        }
    }
}

public partial class FormMain {
    private IEnumerable<(string, FrameworkElement)> ShellNavigationButtons() {
        yield return ("NavLaunch", BtnTitleSelect0);
        yield return ("NavDownload", BtnTitleSelect1);
        yield return ("NavFavorites", BtnTitleSelect5);
        yield return ("NavLink", BtnTitleSelect2);
        yield return ("NavSettings", BtnTitleSelect3);
        yield return ("NavOther", BtnTitleSelect4);
    }

    internal Rect ShellSwitchBounds => ShellWindowPlacement.CaptureBounds(this);
    internal FrameworkElement? ShellPage => PanMainRight.Child == PageRight ? PageRight : null;
    internal ScrollViewer? ShellPageScroll {
        get {
            if (PageCurrent.Page == PageType.Launch && _agentSession?.ActiveScroll is { } home) return home;
            return ShellPage is MyPageRight { PanScroll: { Length: > 0 } name } page
                ? page.FindName(name) as ScrollViewer : null;
        }
    }
    internal string? ShellEditorPath => PageCurrent.Page == PageType.InstanceSetup ? PageInstanceLeft.Instance?.PathVersion : null;

    internal void RestoreShellPage(PageType page, PageSubType section) {
        // A preloaded appearance page skips the launch panel's Loaded handler.
        if (_startsOnPersonalization) OpenShellPersonalization();
        if (PageCurrent.Page != page || PageCurrentSub != section)
            Controller.RestorePage(page, (int)section);
        if (PageCurrent.Page != page && PageCurrent.Page != PageType.Launch)
            Controller.RestorePage(PageType.Launch, 0);
        if (ShellPage == null) throw new InvalidOperationException("经典界面未能挂载目标页面。");
    }
}
