// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal Control ResourceLoader(double size)
    {
        var loader = new KeybindingLoader();
        loader.Loaded += (_, _) => loader.Start(Data.Motion && Data.VisualMode != 2);
        return new Viewbox { Child = loader, Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
    }

    internal static async Task LoadInto(StackPanel destination, Func<Task<Control[]>> loader, CancellationToken ct,
        Control? loading = null, Func<string, Button, Control>? failure = null)
    {
        destination.Children.Clear();
        destination.Children.Add(loading ?? new ProgressBar { IsIndeterminate = true, Height = 3 });
        try
        {
            var controls = await loader();
            if (ct.IsCancellationRequested) return;
            destination.Children.Clear();
            destination.Children.AddRange(controls);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            destination.Children.Clear();
            var retry = new Button { Content = PCLCS.LauncherText.Get("重试"), Classes = { "slim" } };
            retry.Click += async (_, _) =>
            {
                if (!ct.IsCancellationRequested) await LoadInto(destination, loader, ct, loading, failure);
            };
            var message = ex.GetBaseException().Message;
            destination.Children.Add(failure?.Invoke(message, retry) ?? Card(Pair(Hint(message), retry)));
        }
    }
}
