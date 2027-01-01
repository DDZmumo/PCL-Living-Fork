// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using SchematicKit;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private (int Width, int Height) Resolution(bool voxels)
        {
            double width = Math.Max(1, viewport.Bounds.Width), height = Math.Max(1, viewport.Bounds.Height);
            if (width < 2 || height < 2) return (640, 400);
            double ratio = session?.IsSchematic == true
                ? Math.Min(TopLevel.GetTopLevel(host.deck)?.RenderScaling ?? 1, Math.Min(1400 / width, 1000 / height))
                : Math.Min((voxels ? 680 : 960) / width, (voxels ? 440 : 600) / height);
            return (Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
        }

        private void ResetView()
        {
            var prior = view;
            var size = Resolution(session!.IsSchematic);
            view = session.Initial(size.Width, size.Height);
            if (session.IsSchematic && prior.Width > 0)
            {
                view = view with { Slice = prior.Slice, SmoothLighting = prior.SmoothLighting,
                    DirectionalShadows = prior.DirectionalShadows };
            }
            cameraMode = WorldCameraMode.Auto;
            view = view with { Scale = session.ClampScale(view.Scale, view.ThreeD) };
        }

        private void Zoom(double factor, Point? anchor = null)
        {
            if (session == null || loading) return;
            double dx = 0, dy = 0;
            if (anchor is { } at && viewport.Bounds.Width > 0 && viewport.Bounds.Height > 0)
            {
                dx = (at.X / viewport.Bounds.Width - .5) * view.Width;
                dy = (at.Y / viewport.Bounds.Height - .5) * view.Height;
            }
            double scale = view.Scale * factor;
            if (cameraMode == WorldCameraMode.Auto && !session.IsSlime && !session.IsSchematic)
            {
                // The bounded CPU volume supports a smaller distance than WPF's GPU stage.
                // Use hysteresis for entry and exit while keeping the pointer anchor.
                if (!view.ThreeD && scale <= HybridMapCamera.Enter3D && factor < 1)
                {
                    view = view.Zoom(session.ClampScale(scale, false), dx, dy);
                    ChangeCamera(WorldCameraMode.Auto, true);
                    return;
                }
                if (view.ThreeD && scale > session.ClampScale(1, true) && factor > 1)
                {
                    ChangeCamera(WorldCameraMode.Auto, false);
                    return;
                }
            }
            view = view.Zoom(session.ClampScale(scale, view.ThreeD), dx, dy);
            Schedule(debounce: true);
        }

        private void BuildCommands(WorldPreviewSession source, Func<CancellationToken, WorldPreviewSession> reopen)
        {
            commands.Children.Clear();
            headerActions.Children.Clear();
            locator.IsVisible = false;
            materialsButton = panelClose = null;
            sidePanel.Child = null;
            ShowSidePanel(false, snap: true);
            syncControls = null;
            if (source.IsSchematic)
            {
                BuildSchematicPanel(source);
                return;
            }
            foreach (var child in stage.Children.Where(c => c != viewport && c != commandPlate && c != footer && c != locator).ToArray())
                stage.Children.Remove(child);
            lastSurvey = null;
            BuildMapHud(source, reopen);
        }

        private void BindViewport()
        {
            BindProjectionKeys();
            Point? pressed = null;
            bool rotate = false;
            void Resize()
            {
                if (loading || session == null || token.IsCancellationRequested) return;
                var size = Resolution(view.ThreeD || session.IsSchematic);
                if (view.Width == size.Width && view.Height == size.Height) return;
                double scale = session.IsSchematic
                    ? session.ClampScale(view.Scale * session.Initial(size.Width, size.Height).Scale /
                        session.Initial(view.Width, view.Height).Scale, true)
                    : session.ClampScale(view.Scale * view.Width / size.Width, view.ThreeD);
                view = view with { Width = size.Width, Height = size.Height, Scale = scale };
                Schedule(debounce: true);
            }
            viewport.SizeChanged += (_, _) => Resize();
            TopLevel? root = null;
            void ScaleChanged(object? sender, EventArgs e) => Resize();
            viewport.AttachedToVisualTree += (_, _) =>
            {
                root = TopLevel.GetTopLevel(viewport);
                if (root != null) root.ScalingChanged += ScaleChanged;
            };
            viewport.DetachedFromVisualTree += (_, _) =>
            {
                if (root != null) root.ScalingChanged -= ScaleChanged;
                root = null;
            };
            viewport.PointerWheelChanged += (_, e) =>
            {
                if (pressed.HasValue || e.Delta.Y == 0) return;
                Zoom(Math.Pow(session?.IsSchematic == true ? 1.15 : 1.32, -Math.Clamp(e.Delta.Y, -3, 3)), e.GetPosition(viewport));
                e.Handled = true;
            };
            viewport.PointerPressed += (_, e) =>
            {
                if (loading || session == null || token.IsCancellationRequested) return;
                var buttons = e.GetCurrentPoint(viewport).Properties;
                var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                var orbit = session.IsSchematic || view.FreeFlight;
                rotate = view.ThreeD && (orbit ? buttons.IsLeftButtonPressed :
                    buttons.IsRightButtonPressed || shift && buttons.IsLeftButtonPressed);
                if (!rotate && !(orbit ? buttons.IsRightButtonPressed : buttons.IsLeftButtonPressed)) return;
                if (enteringProjection) Schedule();
                pressed = e.GetPosition(viewport);
                if (!rotate && session.IsSchematic) viewport.Cursor = new Cursor(StandardCursorType.SizeAll);
                viewport.Focus();
                e.Pointer.Capture(viewport);
                e.Handled = true;
            };
            viewport.PointerMoved += (_, e) =>
            {
                if (loading) return;
                if (pressed is not { } origin)
                {
                    if (session is { IsSchematic: false } map) ProbeAt(e.GetPosition(viewport), map);
                    return;
                }
                var delta = e.GetPosition(viewport) - origin;
                if (rotate)
                {
                    view = view.IsPerspective ? view.Look(view.Yaw + delta.X * .5, delta.Y * .4)
                        : view.Look(view.Yaw + delta.X * .45, delta.Y * .35);
                    pressed = e.GetPosition(viewport);
                    // Sample the latest angle when the previous frame finishes. Cancelling
                    // on every pointer move starves the renderer during a continuous drag.
                    if (request == null) Schedule();
                }
                else { drag.X = delta.X; drag.Y = delta.Y; invalidatePlates?.Invoke(); }
                e.Handled = true;
            };
            viewport.PointerReleased += (_, e) =>
            {
                if (pressed is not { } origin) return;
                pressed = null;
                var delta = e.GetPosition(viewport) - origin;
                if (!rotate && viewport.Bounds.Width > 0 && viewport.Bounds.Height > 0)
                    view = view.Pan(-delta.X * view.Width / viewport.Bounds.Width, -delta.Y * view.Height / viewport.Bounds.Height);
                e.Pointer.Capture(null);
                Schedule();
                e.Handled = true;
            };
            viewport.PointerCaptureLost += (_, _) =>
            {
                viewport.Cursor = null;
                if (pressed.HasValue)
                {
                    drag.X = drag.Y = 0;
                    invalidatePlates?.Invoke();
                    if (rotate) Schedule();
                }
                pressed = null;
            };
            viewport.KeyDown += (_, e) =>
            {
                if (loading || session == null || token.IsCancellationRequested || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
                if (view.FreeFlight)
                {
                    double move = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 12 : 3;
                    double side = e.Key switch { Key.D => move, Key.A => -move, _ => 0 };
                    double forward = e.Key switch { Key.W => move, Key.S => -move, _ => 0 };
                    double up = e.Key switch { Key.E => move, Key.Q => -move, _ => 0 };
                    if (side != 0 || forward != 0 || up != 0)
                    {
                        view = view.Fly(side, forward, up);
                        Schedule(debounce: true);
                        e.Handled = true;
                        return;
                    }
                }
                switch (e.Key)
                {
                    case Key.R:
                    case Key.Home: ResetView(); break;
                    case Key.Add or Key.OemPlus: Zoom(1 / 1.4); e.Handled = true; return;
                    case Key.Subtract or Key.OemMinus: Zoom(1.4); e.Handled = true; return;
                    case Key.N when view.ThreeD: view = view with { Yaw = 0 }; break;
                    case Key.PageUp or Key.PageDown when !session.IsSlime:
                        var range = session.Height(view.Dimension);
                        if (range.Min == range.Max) return;
                        var next = (view.Slice ?? range.Surface) + (e.Key == Key.PageUp ? 10 : -10);
                        view = view with { Slice = Math.Clamp(next, range.Min, range.Max) };
                        break;
                    case Key.Up: view = view.Pan(0, -50); break;
                    case Key.Down: view = view.Pan(0, 50); break;
                    case Key.Left: view = view.Pan(-50, 0); break;
                    case Key.Right: view = view.Pan(50, 0); break;
                    default: return;
                }
                e.Handled = true;
                Schedule(debounce: true);
            };
        }
    }
}
