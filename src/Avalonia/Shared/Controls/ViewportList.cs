// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;

namespace PCLLF.UI.Shared;

/// <summary>Use the host scroll viewer's effective viewport. Row controls are created on demand.</summary>
public sealed class ViewportList<T> : ItemsControl where T : class
{
    private readonly Func<T, Control> render;
    private readonly double spacing;
    public int CreatedContainers { get; private set; }
    public int BoundRows { get; private set; }
    protected override Type StyleKeyOverride => typeof(ItemsControl);

    public ViewportList(Func<T, Control> render, double spacing = 0)
    {
        this.render = render;
        this.spacing = spacing;
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { CacheLength = .5 });
    }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        recycleKey = typeof(T);
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        CreatedContainers++;
        return new Border { Padding = new Thickness(0, 0, 0, spacing) };
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        // A recycled shell must not retain an image subscription or a command for the previous item.
        ((Border)container).Child = render((T)item!);
        BoundRows++;
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        ((Border)container).Child = null;
    }
}

internal static class InputChanges
{
    public static void Coalesce(TextBox input, CancellationToken lifetime, Action apply)
    {
        bool pending = false;
        input.TextChanged += (_, _) =>
        {
            if (pending || lifetime.IsCancellationRequested) return;
            pending = true;
            Dispatcher.UIThread.Post(() =>
            {
                pending = false;
                if (!lifetime.IsCancellationRequested) apply();
            }, DispatcherPriority.Background);
        };
    }
}
