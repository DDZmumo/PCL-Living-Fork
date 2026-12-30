// SPDX-License-Identifier: MPL-2.0
#nullable enable
using PCLCS.Applications;

namespace PCL;

public partial class FormMain
{
    // PageChange normally posts a refresh. A save and an Agent action need the actual mount result now,
    // before the resource controller leaves its page or the caller reports success.
    internal bool OpenWorldExplorer(WorldSeedRequest request)
    {
        const PageSubType route = PageSubType.OtherWorldExplorer;
        if (glassShell == null || !IsLoaded || !ShowMorePage(route) || ModModpackMode.BlocksRoute(PageType.Other, (int)route))
            return false;

        var previous = PageCurrent;
        var previousLast = PageLast;
        var previousMore = GlassMoreSubPage;
        var previousStack = PageStack.ToArray();
        var candidate = new GlassWorldExplorerPage(request: request);
        bool mounted = false;
        try
        {
            PageChange(new PageStackData { Page = PageType.Other, Additional = request }, route);
            if (PageCurrent.Page != PageType.Other || PageCurrentSub != route || !Equals(PageCurrent.Additional, request))
                return false;
            mounted = glassShell.MountWorldExplorer(candidate);
            return mounted;
        }
        finally
        {
            if (!mounted)
            {
                PageCurrent = previous;
                PageLast = previousLast;
                GlassMoreSubPage = previousMore;
                PageStack.Clear();
                PageStack.AddRange(previousStack);
                candidate.Dispose();
                glassShell.RequestPageRefresh();
            }
        }
    }
}
