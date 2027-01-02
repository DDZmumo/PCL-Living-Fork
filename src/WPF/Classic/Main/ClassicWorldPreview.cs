// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using PCLCS;
using PCLCS.Applications;

namespace PCL;

public partial class FormMain
{
    private ClassicLogsPage? _logs;
    private ClassicLinksPage? _links;
    private ClassicWorldPage? _worldPage;

    internal MyPageRight OtherSection(PageSubType route) => route switch
    {
        PageSubType.OtherLogs => _logs ??= new ClassicLogsPage(this),
        PageSubType.OtherLinks => _links ??= new ClassicLinksPage(),
        PageSubType.OtherAgent => AgentSettingsPage(),
        PageSubType.OtherWorldExplorer => WorldPage(),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private ClassicWorldPage WorldPage()
    {
        if (_worldPage == null)
        {
            _worldPage = new ClassicWorldPage();
            Closed += (_, _) => _worldPage.Release();
        }
        return _worldPage;
    }

    internal void RefreshLogs()
    {
        if (_logs?.IsLoaded == true) _logs.Reload();
        else PageChange(PageType.Other, PageSubType.OtherLogs);
    }

    internal bool OpenWorldExplorer(WorldSeedRequest request)
    {
        const PageSubType route = PageSubType.OtherWorldExplorer;
        if (!IsLoaded || ModModpackMode.BlocksRoute(PageType.Other, (int)route) ||
            !PageSetupUI.HiddenForceShow && LauncherVisibility.Hidden(LauncherVisibility.More, (int)route, key => Settings.Get<bool>(key)))
            return false;
        var page = WorldPage();
        return page.TryOpen(request, () =>
        {
            if (PageCurrent.Page != PageType.Other || PageCurrentSub != route)
                PageChange(PageType.Other, route);
            return PageCurrent.Page == PageType.Other && PageCurrentSub == route && ReferenceEquals(PageRight, page);
        });
    }
}

internal sealed class ClassicWorldPage : MyPageRight
{
    private static readonly WorldPreviewStyle StyleOptions = new(ClassicPageStyle.CardRadius,
        ClassicPageStyle.ControlRadius, (child, padding) => ClassicPageStyle.Card(child, padding));
    private bool _opening;

    internal ClassicWorldPage()
    {
        PageEntering += Open;
        Unloaded += (_, _) => Release();
    }

    internal static GlassWorldExplorerPage Create(PreviewSelection? entry = null, Action? close = null,
        Func<WorldSeedRequest, bool>? explore = null, WorldSeedRequest? request = null)
    {
        var view = new GlassWorldExplorerPage(entry, close, request, explore, StyleOptions);
        try { return ClassicPageStyle.Adopt(view); }
        catch { view.Dispose(); throw; }
    }

    internal void Open()
    {
        if (Child == null && !_opening) TryOpen(null, () => true);
    }

    // The legacy navigation controller may synchronously raise PageEntering or post it after the transition.
    // Create once before navigation and keep the current explorer alive until the new child is mounted.
    internal bool TryOpen(WorldSeedRequest? request, Func<bool> navigate)
    {
        if (_opening) return false;
        _opening = true;
        GlassWorldExplorerPage? candidate = null;
        try
        {
            candidate = Create(request: request);
            candidate.Margin = new Thickness(25);
            if (!navigate()) return false;
            var previous = Child as IDisposable;
            Child = candidate;
            AnimationSections = candidate;
            candidate = null;
            previous?.Dispose();
            return true;
        }
        finally
        {
            _opening = false;
            candidate?.Dispose();
        }
    }

    internal void Release()
    {
        var previous = Child as IDisposable;
        AnimationSections = null;
        Child = null;
        previous?.Dispose();
    }
}

public partial class PageInstanceResources
{
    private void PreviewSave(InstanceResourceEntry entry)
    {
        if (Controller.Busy || entry is not { IsDirectory: true } || Controller.Owner is not { } instance ||
            ModMain.FrmMain is not { } owner) return;
        ClassicOverlay? overlay = null;
        var preview = ClassicWorldPage.Create(PreviewSettings.Select(instance, entry), () => overlay?.Close(), owner.OpenWorldExplorer);
        preview.Margin = new Thickness(0);
        overlay = ClassicOverlay.Show(owner, null, preview, fill: true);
    }
}
