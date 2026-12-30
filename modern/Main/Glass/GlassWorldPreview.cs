// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    internal bool MountWorldExplorer(GlassWorldExplorerPage candidate)
    {
        if (_disposed || _closingVisuals || View.IsClosing || View.IsSwitchingShell) return false;
        var previous = View.PageContentHost.Content as UIElement;
        try { View.SetPageContent(candidate); }
        catch
        {
            if (previous != null) View.SetPageContent(previous);
            throw;
        }
        LeaveDirectPage();
        _worldExplorer = candidate;
        _directPage = (FormMain.PageType.Other, FormMain.PageSubType.OtherWorldExplorer);
        _owner.RefreshBackToTop();
        return true;
    }
}
