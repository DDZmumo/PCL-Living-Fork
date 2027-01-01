// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// Leave content generation, accessibility, and disabled-owner hit testing to
// Avalonia. Match GlassCommandChrome's pointer placement and scroll quiet time.
internal static class GlassToolTips
{
    private const int QuietMs = 140;
    private static readonly ConditionalWeakTable<TopLevel, TipState> States = new();
    private static bool initialized;

    internal static void Initialize()
    {
        if (initialized) return;
        initialized = true;
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((owner, args) =>
        {
            if (args.NewValue == null) return;
            if (!owner.IsSet(ToolTip.ShowDelayProperty)) ToolTip.SetShowDelay(owner, 100);
            if (!owner.IsSet(ToolTip.BetweenShowDelayProperty)) ToolTip.SetBetweenShowDelay(owner, 100);
        });
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((root, e) =>
        {
            if (e.Pointer.Type != PointerType.Mouse) return;
            States.GetValue(root, static top => new TipState(top)).Move(e.GetPosition(root));
        }, RoutingStrategies.Tunnel, true);
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((owner, e) =>
        {
            if (e.Cancel || TopLevel.GetTopLevel(owner) is not { } root) return;
            var state = States.GetValue(root, static top => new TipState(top));
            if (!state.Open(owner)) e.Cancel = true;
        }, RoutingStrategies.Direct);
        ScrollViewer.ScrollChangedEvent.AddClassHandler<ScrollViewer>((view, e) =>
        {
            if (e.Source == view && e.OffsetDelta != default && TopLevel.GetTopLevel(view) is { } root &&
                States.TryGetValue(root, out var state)) state.Scroll(view);
        }, RoutingStrategies.Bubble, true);
    }

    internal static void Dismiss(TopLevel root)
    {
        if (States.TryGetValue(root, out var state)) state.Hide();
    }

    private sealed class TipState(TopLevel root)
    {
        private Control? current;
        private Point? lastPointer;
        private bool follows, pending;
        private long lastScroll;
        private WeakReference<ScrollViewer>? scrolling;
        private DispatcherTimer? resume;
        private readonly List<IDisposable> placement = [];

        internal void Move(Point point)
        {
            lastPointer = point;
            if (!follows || pending || current == null) return;
            pending = true;
            Dispatcher.UIThread.Post(() =>
            {
                pending = false;
                if (follows && current is { } owner && !Position(owner)) Hide();
            }, DispatcherPriority.Render);
        }

        private static void Place(CustomPopupPlacement popup)
        {
            popup.AnchorRectangle = new Rect(popup.AnchorRectangle.Position, default(Size));
            popup.Anchor = PopupAnchor.TopLeft;
            popup.Gravity = PopupGravity.BottomRight;
            popup.ConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX |
                PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX |
                PopupPositionerConstraintAdjustment.SlideY;
        }

        private bool Position(Control owner)
        {
            if (lastPointer is not { } pointer || root.TranslatePoint(pointer, owner) is not { } local ||
                !new Rect(owner.Bounds.Size).Contains(local)) return false;
            owner.SetCurrentValue(ToolTip.HorizontalOffsetProperty, local.X + 12);
            owner.SetCurrentValue(ToolTip.VerticalOffsetProperty, local.Y + 18);
            return true;
        }

        internal bool Open(Control owner)
        {
            if (owner is ComboBox { IsDropDownOpen: true }) return false;
            if (scrolling?.TryGetTarget(out var view) == true && view.IsVisualAncestorOf(owner) &&
                Environment.TickCount64 - lastScroll < QuietMs)
            {
                ResumeAfterScroll();
                return false;
            }
            Hide();
            current = owner;
            ToolTip.AddToolTipClosingHandler(owner, Closed);
            owner.DetachedFromVisualTree += Detached;
            root.PointerExited += Leave;
            if (root is Window window) window.Deactivated += Leave;
            if (owner is ComboBox combo) combo.DropDownOpened += Leave;
            // Explicit offsets and placement belong to the caller (e.g. a slider).
            if (owner.IsSet(ToolTip.PlacementProperty) || owner.IsSet(ToolTip.CustomPopupPlacementCallbackProperty) ||
                owner.IsSet(ToolTip.HorizontalOffsetProperty) || owner.IsSet(ToolTip.VerticalOffsetProperty)) return true;
            if (Position(owner))
            {
                follows = true;
                Track(owner.SetValue(ToolTip.CustomPopupPlacementCallbackProperty, Place, BindingPriority.Animation));
                Track(owner.SetValue(ToolTip.PlacementProperty, PlacementMode.Custom, BindingPriority.Animation));
            }
            else Track(owner.SetValue(ToolTip.PlacementProperty, PlacementMode.Top, BindingPriority.Animation));
            return true;
        }

        private void Track(IDisposable? value)
        {
            if (value != null) placement.Add(value);
        }

        private void Detached(object? sender, VisualTreeAttachmentEventArgs e) => Hide();
        private void Leave(object? sender, EventArgs e)
        {
            lastPointer = null;
            Hide();
        }

        private void Closed(object? sender, RoutedEventArgs e)
        {
            if (sender is Control owner) Release(owner);
        }

        private void Release(Control owner)
        {
            if (owner != current) return;
            current = null;
            ToolTip.RemoveToolTipClosingHandler(owner, Closed);
            owner.DetachedFromVisualTree -= Detached;
            root.PointerExited -= Leave;
            if (root is Window window) window.Deactivated -= Leave;
            if (owner is ComboBox combo) combo.DropDownOpened -= Leave;
            foreach (var value in placement) value.Dispose();
            placement.Clear();
            if (follows)
            {
                follows = false;
                owner.ClearValue(ToolTip.HorizontalOffsetProperty);
                owner.ClearValue(ToolTip.VerticalOffsetProperty);
            }
        }

        internal void Hide()
        {
            resume?.Stop();
            if (current is not { } owner) return;
            Release(owner);
            owner.SetCurrentValue(ToolTip.IsOpenProperty, false);
        }

        internal void Scroll(ScrollViewer view)
        {
            if (lastPointer == null && current == null) return;
            if (scrolling == null) scrolling = new(view);
            else scrolling.SetTarget(view);
            lastScroll = Environment.TickCount64;
            if (current == null || !view.IsVisualAncestorOf(current)) return;
            bool restart = follows;
            Hide();
            if (restart) ResumeAfterScroll();
        }

        private void ResumeAfterScroll()
        {
            if (lastPointer == null || resume?.IsEnabled == true) return;
            if (resume == null)
            {
                resume = new DispatcherTimer();
                resume.Tick += Settled;
            }
            resume.Interval = TimeSpan.FromMilliseconds(QuietMs);
            resume.Start();
        }

        private void Settled(object? sender, EventArgs e)
        {
            if (Environment.TickCount64 - lastScroll < QuietMs) return;
            resume!.Stop();
            if (current != null || !root.IsVisible || root is Window { IsActive: false } ||
                lastPointer is not { } pointer || scrolling?.TryGetTarget(out var view) != true) return;
            if (root.InputHitTest(pointer, enabledElementsOnly: false) is not Visual hit || !view.IsVisualAncestorOf(hit)) return;
            var owner = hit.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => ToolTip.GetTip(c) != null);
            if (owner != null && owner.IsPointerOver && ToolTip.GetServiceEnabled(owner) &&
                (owner.IsEffectivelyEnabled || ToolTip.GetShowOnDisabled(owner))) owner.SetCurrentValue(ToolTip.IsOpenProperty, true);
        }
    }
}
