// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using PCLCS;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    internal GameLogWindow? OutputWindow { get; private set; }

    private void BindGameLog(Workbench model)
    {
        model.GameLogRequested += Open;
        model.GameLogRetired += Retire;
        Closed += (_, _) =>
        {
            model.GameLogRequested -= Open;
            model.GameLogRetired -= Retire;
            Retire();
        };

        void Retire() => OutputWindow?.Retire();

        void Open(bool activate)
        {
            if (closing || finishing || model.Lifetime.IsCancellationRequested) return;
            if (OutputWindow is { } existing)
            {
                existing.BringForward(activate);
                return;
            }

            try
            {
                var output = new GameLogWindow { DataContext = model, ShowActivated = activate };
                OutputWindow = output;
                output.Closed += (_, _) =>
                {
                    if (OutputWindow != output) return;
                    OutputWindow = null;
                    model.LogVisible = false;
                };
                output.Prepare(this, model);
                // As in MinecraftLaunchLogWindow, an owned window would be
                // hidden/minimized along with the launcher after game startup.
                output.Show();
                model.LogVisible = true;
                if (activate) output.Activate();
            }
            catch (Exception e)
            {
                // The optional diagnostic window must never interrupt launching.
                var failed = OutputWindow;
                OutputWindow = null;
                model.LogVisible = false;
                failed?.ReleaseLog();
                failed?.Close();
                System.Diagnostics.Trace.TraceWarning("Game log window: {0}", e);
                model.Notify(LauncherText.Get("无法打开启动日志窗口。请在「更多」中查看日志。"));
            }
        }
    }

    internal static WindowEdge? ResizeEdge(Window window, Point p)
    {
        if (window.WindowState != WindowState.Normal) return null;
        bool left = p.X < 5, right = p.X > window.Bounds.Width - 5;
        if (p.Y < 5) return left ? WindowEdge.NorthWest : right ? WindowEdge.NorthEast : WindowEdge.North;
        if (p.Y > window.Bounds.Height - 5) return left ? WindowEdge.SouthWest : right ? WindowEdge.SouthEast : WindowEdge.South;
        return left ? WindowEdge.West : right ? WindowEdge.East : null;
    }
}
