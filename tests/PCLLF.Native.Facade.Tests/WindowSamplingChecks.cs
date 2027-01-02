// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCL;
using PCLLF.Desktop.TestFixtures;

namespace PCLLF.Native.Facade.Tests;

internal static class WindowSamplingChecks
{
    internal static void Run(FormMain window, WindowSampling sample, Action setup)
    {
        var pages = new[] { FormMain.PageSubType.SetupSystem, FormMain.PageSubType.SetupUI,
            FormMain.PageSubType.SetupDownload, FormMain.PageSubType.SetupExperiments };
        void Open(int index)
        {
            setup();
            window.PageChange(FormMain.PageType.Setup, pages[index]);
            Native.Call(typeof(FormMain), "RefreshGlassShell", window);
            window.UpdateLayout();
        }

        // Re-subscribing and forcing layout can produce several callbacks in
        // one composition tick. Keep a single subscription for the run.
        TimeSpan? previous = null;
        TaskCompletionSource? pending = null;
        void Render(object? sender, EventArgs e)
        {
            if (pending == null || e is not RenderingEventArgs frame || previous == frame.RenderingTime) return;
            previous = frame.RenderingTime;
            var completed = pending;
            pending = null;
            completed.TrySetResult();
        }

        Task Frame()
        {
            pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return pending.Task;
        }
        var pump = new DispatcherFrame();
        Task? running = null;
        window.Dispatcher.BeginInvoke(new Action(async () =>
        {
            running = sample.Run("WPF", VisualTreeHelper.GetDpi(window).DpiScaleX, window.ActualWidth, window.ActualHeight,
                Frame, Open, away =>
                {
                    window.WindowState = away ? WindowState.Minimized : WindowState.Normal;
                    if (!away) window.Activate();
                }, () => window.IsVisible && window.IsHitTestVisible && window.WindowState == WindowState.Normal);
            try { await running; }
            catch { /* Rethrow on the owning test stack after the nested dispatcher exits. */ }
            finally { pump.Continue = false; }
        }));
        CompositionTarget.Rendering += Render;
        try { Dispatcher.PushFrame(pump); }
        finally { CompositionTarget.Rendering -= Render; }
        (running ?? throw new InvalidOperationException("Sampling did not start.")).GetAwaiter().GetResult();
    }
}
