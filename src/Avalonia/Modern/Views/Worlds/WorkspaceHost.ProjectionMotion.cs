// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private bool enteringProjection;

        private async Task AnimateProjection(WorldPreviewSession source, WorldView camera, CancellationToken ct)
        {
            // A single render in flight, no frame queue. The settled frame uses
            // the native viewport size. Only transient frames use fewer rays.
            double ratio = Math.Min(1, Math.Min(540d / camera.Width, 390d / camera.Height));
            var width = Math.Max(1, (int)(camera.Width * ratio));
            var preview = camera with
            {
                Width = width, Height = Math.Max(1, (int)(camera.Height * ratio)),
                Scale = source.ClampScale(camera.Scale * camera.Width / width, true)
            };
            enteringProjection = true;
            try
            {
                var clock = new Stopwatch();
                while (host.ResourceMotion && viewport.IsEffectivelyVisible && clock.Elapsed.TotalSeconds < .9)
                {
                    ct.ThrowIfCancellationRequested();
                    double progress = clock.Elapsed.TotalSeconds / .9;
                    var frame = await Task.Run(() => source.RenderAsync(preview.ProjectionEntrance(progress), ct), ct);
                    ct.ThrowIfCancellationRequested();
                    Present(frame, Math.Clamp(progress * 2.6, 0, 1));
                    if (!clock.IsRunning) clock.Start();
                    await Task.Delay(12, ct);
                }
            }
            finally
            {
                enteringProjection = false;
                image.Opacity = 1;
            }
        }

        // Use a held-key set instead of OS repeat timing. Stop immediately on
        // focus loss, navigation or an interrupted gesture.
        private void BindProjectionKeys()
        {
            var held = new HashSet<Key>();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            bool accelerated = false;
            void Move()
            {
                if (token.IsCancellationRequested || session?.IsSchematic != true || !viewport.IsKeyboardFocusWithin)
                {
                    Stop();
                    return;
                }
                double step = view.ProjectionStep * (accelerated ? 3 : 1);
                double Axis(Key positive, Key negative) => (held.Contains(positive) ? step : 0) - (held.Contains(negative) ? step : 0);
                view = view.MoveProjection(Axis(Key.D, Key.A), Axis(Key.W, Key.S), Axis(Key.Q, Key.E));
                if (request == null || enteringProjection) Schedule();
            }
            void Stop()
            {
                timer.Stop();
                held.Clear();
            }
            timer.Tick += (_, _) => Move();
            viewport.KeyDown += (_, e) =>
            {
                if (session?.IsSchematic != true || loading || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
                accelerated = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                if (e.Key is not (Key.A or Key.D or Key.W or Key.S or Key.Q or Key.E)) return;
                e.Handled = true;
                if (!held.Add(e.Key)) return;
                if (!timer.IsEnabled) { Move(); if (held.Count != 0) timer.Start(); }
            };
            viewport.KeyUp += (_, e) =>
            {
                accelerated = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                if (!held.Remove(e.Key)) return;
                e.Handled = true;
                if (held.Count == 0) { Stop(); Schedule(); }
            };
            viewport.LostFocus += (_, _) => Stop();
            viewport.DetachedFromVisualTree += (_, _) => Stop();
        }
    }
}
