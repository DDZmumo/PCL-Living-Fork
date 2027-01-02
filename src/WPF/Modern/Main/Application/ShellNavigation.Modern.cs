// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLCS.Applications;

namespace PCL;

internal static partial class ShellNavigation {
    private const ShellKind Kind = ShellKind.Modern;
    private static bool Hidden(string key) => LauncherAppearanceSettings.Hidden(key);
    private static void SetEditor(ModMinecraft.McInstance instance) => LauncherInstanceContext.Instance = instance;
}

public partial class FormMain {
    private IEnumerable<(string, FrameworkElement)> ShellNavigationButtons() {
        if (GlassView is not { } view) yield break;
        yield return ("NavLaunch", view.NavLaunch);
        yield return ("NavDownload", view.NavDownload);
        yield return ("NavFavorites", view.NavFavorites);
        yield return ("NavLink", view.NavLink);
        yield return ("NavSettings", view.NavSettings);
        yield return ("NavOther", view.NavOther);
    }

    internal FrameworkElement? ShellPage => glassShell?.MountedPage;
    internal ScrollViewer? ShellPageScroll => glassShell?.MountedScroll;
    internal string? ShellEditorPath => PageCurrent.Page switch {
        PageType.InstanceSetup => LauncherInstanceContext.Instance?.PathVersion,
        PageType.Other when PageCurrentSub == PageSubType.OtherSchematics =>
            (ShellPage as GlassSchematicManagerPage)?.SelectedInstancePath,
        _ => null
    };

    internal void RestoreShellPage(PageType page, PageSubType section) {
        PageChange(page, section);
        if (PageCurrent.Page != page && PageCurrent.Page != PageType.Launch)
            PageChange(PageType.Launch);
        glassShell.MountRestoredPage();
    }
}

internal sealed partial class GlassShellIntegration {
    internal FrameworkElement? MountedPage => _directPage == (_owner.PageCurrent.Page, _owner.PageCurrentSub)
        ? View.PageContentHost.Content as FrameworkElement : null;
    internal ScrollViewer? MountedScroll => MountedPage == null ? null : ActiveBackToTopScroll;

    internal void MountRestoredPage() {
        RefreshCore(forcePreferences: true, restoring: true);
        if (MountedPage == null) throw new InvalidOperationException("工作台未能挂载目标页面。");
    }
}
