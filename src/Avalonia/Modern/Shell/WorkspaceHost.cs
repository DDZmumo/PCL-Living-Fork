// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using PCLCS;

namespace PCLLF.Modern;

public sealed class TrExtension(string source) : Avalonia.Markup.Xaml.MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => LauncherText.Get(source);
}

/// <summary>Mount one page tree and one model subscription per workbench.</summary>
public sealed class WorkspaceHost : UserControl
{
    private WorkspacePages? pages;
    internal WorkspacePages Pages => pages ?? throw new InvalidOperationException("工作台尚未初始化。");

    public WorkspaceHost()
    {
        SizeChanged += (_, _) => pages?.Layout.UpdateWidth();
        DataContextChanged += (_, _) =>
        {
            ReleasePage();
            if (DataContext is not Workbench model) return;
            var current = pages = new WorkspacePages(model);
            Content = current.Surface.Deck;
            model.PageUpdated += current.Layout.RenderPage;
            current.Living.RestoreLocalAgent();
            current.Layout.RenderPage();
        };
    }

    internal void ReleasePage()
    {
        if (pages is not { } current) return;
        pages = null;
        current.Context.Model.PageUpdated -= current.Layout.RenderPage;
        current.Worlds.ResetWorldPreview();
        current.Living.StopLiving();
        current.Media.Dispose();
        current.Context.Dispose();
        Content = null;
    }

    public bool ConsumeBack(bool escape) => pages?.Layout.ConsumeBack(escape) == true;
    public void Refresh() => pages?.Layout.Refresh();
    public void ToggleHidden() => pages?.Layout.ToggleHidden();
    public bool FindVersion() => pages?.Layout.FindVersion() == true;
}
