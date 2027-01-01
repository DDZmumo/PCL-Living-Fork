// SPDX-License-Identifier: MPL-2.0
// Adapted from src/WPF/Modern/Main/Glass/GlassLogsPage.cs.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Platform;
using Path = System.IO.Path;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    internal void InformationRise(Control control, int delay)
    {
        if (!Data.Motion || Data.VisualMode == 2) return;
        var pose = new Pose(control);
        var token = Token;
        pose.Apply(0, 14);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        DispatcherTimer.Run(() =>
        {
            double ms = clock.Elapsed.TotalMilliseconds - delay;
            if (token.IsCancellationRequested || !Data.Motion || Data.VisualMode == 2 || TopLevel.GetTopLevel(control) is not { IsVisible: true })
            {
                pose.Apply(1, 0);
                return false;
            }
            if (ms < 0) return true;
            double Ease(double span) => 1 - Math.Pow(1 - Math.Min(ms / span, 1), 3);
            pose.Apply(Ease(260), 14 * (1 - Ease(340)));
            return ms < 340;
        }, TimeSpan.FromMilliseconds(16));
    }
}
