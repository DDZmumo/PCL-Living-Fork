// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// A ComboBox popup can have its own native root. Start its entrance when the
// popup actually attaches, without delaying dismissal, focus return or Escape.
public sealed class GlassComboPopup : GlassPopupSurface
{
    private readonly List<ScrollViewer> hosts = [];
    private ComboBox? owner;
    private TopLevel? ownerRoot;
    private Entrance? entrance;
    private IDisposable? widthOverride;

    public GlassComboPopup() =>
        AddHandler(PointerWheelChangedEvent, OptionsWheel, RoutingStrategies.Tunnel);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        owner = TemplatedParent as ComboBox ?? (Parent as Popup)?.PlacementTarget as ComboBox;
        if (owner != null)
        {
            owner.PropertyChanged += OwnerChanged;
            owner.SizeChanged += QueueRefresh;
            foreach (var host in owner.GetVisualAncestors().OfType<ScrollViewer>())
            {
                hosts.Add(host);
                host.ScrollChanged += HostScrolled;
            }
            ownerRoot = TopLevel.GetTopLevel(owner);
            if (ownerRoot != null)
            {
                // Constrain the shadow host too. Otherwise a long Java path can
                // measure the native popup to the width of the entire monitor.
                OnPopupMetricsChanged(TopLevel.GetTopLevel(this)?.RenderScaling ?? ownerRoot.RenderScaling, Size.Infinity);
                ownerRoot.SizeChanged += QueueRefresh;
                if (hosts.Count != 0)
                    ownerRoot.AddHandler(PointerWheelChangedEvent, CapturedWheel, RoutingStrategies.Tunnel);
            }
        }
        if (Child is not Border surface || TopLevel.GetTopLevel(this) is not { } root) return;
        if (ReducedMotion)
        {
            surface.Opacity = 1;
            surface.RenderTransform = null;
            return;
        }
        entrance = new Entrance(this, surface);
        root.RequestAnimationFrame(entrance.Advance);
    }

    private bool ReducedMotion => owner != null &&
        (ownerRoot?.Classes.Contains("reducedMotion") == true ||
         owner.DataContext is Workbench { Data.Motion: false } or Workbench { Data.VisualMode: 2 });

    protected override void OnPopupMetricsChanged(double scale, Size available)
    {
        if (ownerRoot == null || ownerRoot.ClientSize.Width <= 0 || owner == null || Child is not Border plate) return;
        double ratio = ownerRoot.RenderScaling / scale;
        MaxWidth = Math.Min(available.Width, ownerRoot.ClientSize.Width * ratio);
        // The template binds MinWidth to the combo in owner DIPs. Override that binding
        // only when its physical width differs or the shadow would run off-screen.
        double min = Math.Min(owner.Bounds.Width * ratio, Math.Max(0, MaxWidth - Padding.Left - Padding.Right));
        if (widthOverride != null && Math.Abs(plate.MinWidth - min) < .01) return;
        widthOverride?.Dispose();
        widthOverride = Math.Abs(min - owner.Bounds.Width) < .01 ? null :
            plate.SetValue(MinWidthProperty, min, BindingPriority.Animation);
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsEffectivelyEnabledProperty && owner is { IsDropDownOpen: true, IsEffectivelyEnabled: false })
            owner.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
    }

    private void CapturedWheel(object? sender, PointerWheelEventArgs e)
    {
        // The light-dismiss overlay receives wheel events outside the popup.
        // Route them through the original page's ScrollContentPresenter so its
        // native scrolling and chaining still apply. Never reroute option events.
        if (e.Handled || e.Delta.Y == 0 || ownerRoot == null || owner is not { IsDropDownOpen: true } ||
            e.Source is not Visual origin || TopLevel.GetTopLevel(origin) != ownerRoot ||
            origin == this || this.IsVisualAncestorOf(origin)) return;
        foreach (var host in hosts)
        {
            if (host.Presenter is not { } presenter || !new Rect(host.Bounds.Size).Contains(e.GetPosition(host))) continue;
            if (origin == presenter) return;
            var forwarded = new PointerWheelEventArgs(presenter, e.Pointer, ownerRoot, e.GetPosition(ownerRoot),
                e.Timestamp, e.Properties, e.KeyModifiers, e.Delta);
            presenter.RaiseEvent(forwarded);
            e.Handled = forwarded.Handled;
            return;
        }
    }

    private void OptionsWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.Delta.Y == 0 || Child is not Border { Child: ScrollViewer list }) return;
        // Two 34 DIP items, each with one DIP above and below, per notch.
        double limit = Math.Max(0, list.Extent.Height - list.Viewport.Height);
        list.Offset = new Vector(list.Offset.X, Math.Clamp(list.Offset.Y - e.Delta.Y * 72, 0, limit));
        e.Handled = true;
    }

    private void HostScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (owner is { IsDropDownOpen: true } && ReferenceEquals(sender, e.Source) && e.OffsetDelta != default)
            owner.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (ownerRoot != null)
        {
            ownerRoot.SizeChanged -= QueueRefresh;
            ownerRoot.RemoveHandler(PointerWheelChangedEvent, CapturedWheel);
            ownerRoot = null;
        }
        if (owner != null)
        {
            owner.PropertyChanged -= OwnerChanged;
            owner.SizeChanged -= QueueRefresh;
        }
        widthOverride?.Dispose();
        widthOverride = null;
        foreach (var host in hosts) host.ScrollChanged -= HostScrolled;
        hosts.Clear();
        entrance?.Finish();
        owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private sealed class Entrance
    {
        private GlassComboPopup? host;
        private Border? target;
        private readonly ScaleTransform scale = new() { ScaleY = .96 };
        private readonly TranslateTransform slide = new() { Y = -8 };
        private readonly long started = Stopwatch.GetTimestamp();

        public Entrance(GlassComboPopup parent, Border surface)
        {
            host = parent;
            target = surface;
            surface.RenderTransform = new TransformGroup { Children = { scale, slide } };
            surface.Opacity = 0;
        }

        public void Advance(TimeSpan _)
        {
            if (target == null || host == null) return;
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed >= 300 || host.ReducedMotion || TopLevel.GetTopLevel(host) is not { } root)
            {
                Finish();
                return;
            }
            // WPF BackEase, EaseOut, Amplitude=.25. Opacity reaches one first.
            double t = 1 - elapsed / 300;
            double remaining = t * t * t - .25 * t * Math.Sin(Math.PI * t);
            target.Opacity = Math.Min(1, elapsed / 160);
            scale.ScaleY = 1 - .04 * remaining;
            slide.Y = -8 * remaining;
            root.RequestAnimationFrame(Advance);
        }

        public void Finish()
        {
            if (host != null) host.entrance = null;
            if (target != null)
            {
                target.Opacity = 1;
                target.RenderTransform = null;
                host?.InvalidateVisual();
            }
            // The compositor may keep an outstanding callback after close.
            host = null;
            target = null;
        }
    }
}
