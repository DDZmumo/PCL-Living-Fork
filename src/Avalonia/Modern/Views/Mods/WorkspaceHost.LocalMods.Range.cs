// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class ModPage
    {
        private readonly DispatcherTimer edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(25) };
        private IPointer? rangePointer;
        private int rangeIndex = -1;
        private bool rangeValue, tracking;
        private Point pointerPosition;

        private void BeginRange(string path, PointerPressedEventArgs e)
        {
            if (lifetime.IsCancellationRequested || e.Pointer.Type != PointerType.Mouse ||
                e.KeyModifiers.HasFlag(KeyModifiers.Shift) || !e.GetCurrentPoint(rows).Properties.IsLeftButtonPressed) return;
            rangeIndex = Array.IndexOf(visible, path);
            rangePointer = e.Pointer;
            rangeValue = !selected.Contains(path);
        }

        private void EndRange()
        {
            edgeScroll.Stop();
            var pointer = rangePointer;
            rangePointer = null;
            rangeIndex = -1;
            if (pointer?.Captured == rows) pointer.Capture(null);
        }

        private void TrackRange()
        {
            // Capturing a pointer can synchronously generate another move and a capture-loss
            // notification on the original row. Only the outer event may advance the range.
            if (tracking) return;
            tracking = true;
            try { ExtendRange(); }
            finally { tracking = false; }
        }

        private void ExtendRange()
        {
            if (rangePointer == null || rangeIndex < 0 || rangeIndex >= visible.Length || lifetime.IsCancellationRequested ||
                !rows.IsVisible || !rows.IsAttachedToVisualTree() || scroll.Bounds.Height < 2)
            {
                EndRange();
                return;
            }
            var point = new Point(0, Math.Clamp(pointerPosition.Y, 1, scroll.Bounds.Height - 1));
            if (scroll.TranslatePoint(point, rows) is not { } local) return;
            // Walk only realized containers. Their index refers to the current filtered snapshot,
            // and no row is retained by the gesture after virtualization recycles its shell.
            int end = -1;
            double nearest = double.MaxValue;
            foreach (var shell in rows.GetRealizedContainers())
            {
                if (shell.TranslatePoint(default, rows) is not { } origin || shell.Bounds.Height < 1) continue;
                double distance = Math.Abs(origin.Y + shell.Bounds.Height / 2 - local.Y);
                if (distance >= nearest) continue;
                int item = rows.IndexFromContainer(shell);
                if (item < 0) continue;
                int index = pager.Offset + item;
                if (index >= visible.Length) continue;
                nearest = distance;
                end = index;
            }
            if (end >= 0 && end != rangeIndex)
            {
                // Leave ordinary clicks, keyboard toggles and touch scrolling to the buttons.
                if (rangePointer.Captured != rows) rangePointer.Capture(rows);
                if (rangePointer?.Captured != rows) { EndRange(); return; }
                for (int i = Math.Min(end, rangeIndex); i <= Math.Max(end, rangeIndex); i++)
                {
                    if (rangeValue) selected.Add(visible[i]);
                    else selected.Remove(visible[i]);
                }
                rangeIndex = end;
                anchor = visible[end];
                RefreshSelection();
            }
            if (rangePointer?.Captured == rows && ScrollStep() != 0)
            {
                if (!edgeScroll.IsEnabled) edgeScroll.Start();
            }
            else edgeScroll.Stop();
        }

        private double ScrollStep() =>
            pointerPosition.Y < 36 && scroll.Offset.Y > 0 ? -18 :
            pointerPosition.Y > scroll.Bounds.Height - 36 && scroll.Offset.Y < scroll.ScrollBarMaximum.Y ? 18 : 0;

        private void WireRange()
        {
            edgeScroll.Tick += (_, _) =>
            {
                if (lifetime.IsCancellationRequested || rangePointer?.Captured != rows) { EndRange(); return; }
                scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + ScrollStep(), 0, scroll.ScrollBarMaximum.Y));
                TrackRange();
            };
            rows.AddHandler(InputElement.PointerPressedEvent, (_, _) => EndRange(), RoutingStrategies.Tunnel);
            rows.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
            {
                if (rangePointer != e.Pointer) return;
                if (!e.GetCurrentPoint(rows).Properties.IsLeftButtonPressed) { EndRange(); return; }
                pointerPosition = e.GetPosition(scroll);
                TrackRange();
            }, RoutingStrategies.Tunnel, true);
            rows.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (rangePointer != e.Pointer) return;
                if (e.Pointer.Captured == rows) e.Handled = true;
                EndRange();
            }, RoutingStrategies.Tunnel, true);
            rows.PointerCaptureLost += (_, e) => { if (ReferenceEquals(e.Source, rows)) EndRange(); };
            rows.DetachedFromVisualTree += (_, _) => EndRange();
        }
    }
}
