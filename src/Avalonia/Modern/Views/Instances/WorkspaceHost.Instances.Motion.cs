// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.UI.Shared;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    // A hidden compositor may defer its next callback indefinitely. Detach the page and
    // its realized controls from that callback as soon as the visual or window disappears.
    private sealed class InstanceFrame
    {
        private Action<TimeSpan>? pending;
        private void Invoke(TimeSpan time) => pending?.Invoke(time);

        internal Action Start(Control owner, TopLevel root, Func<double, bool> advance, Action finish)
        {
            TimeSpan? last = null;
            void Tick(TimeSpan now)
            {
                var delta = last.HasValue ? Math.Clamp((now - last.Value).TotalSeconds, 0, .025) : 0;
                last = now;
                if (!root.IsVisible || !owner.IsEffectivelyVisible || TopLevel.GetTopLevel(owner) != root ||
                    !advance(delta)) { End(); return; }
                if (pending != null) root.RequestAnimationFrame(Invoke);
            }
            void Detached(object? sender, VisualTreeAttachmentEventArgs e) => End();
            void Hide(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == Visual.IsVisibleProperty && !root.IsVisible) End();
            }
            void End()
            {
                if (pending == null) return;
                pending = null;
                owner.DetachedFromVisualTree -= Detached;
                root.PropertyChanged -= Hide;
                finish();
            }
            pending = Tick;
            owner.DetachedFromVisualTree += Detached;
            root.PropertyChanged += Hide;
            root.RequestAnimationFrame(Invoke);
            return End;
        }
    }

    // Preserve the full natural height inside the clip. A virtualized lane can report
    // its first real extent after opening, or change it as a nested family expands.
    private sealed class InstanceFold : Panel
    {
        private readonly WorkspaceData data;
        private readonly CancellationToken lifetime;
        private readonly Action<double, double>? header;
        private Action? stop;
        private double amount, velocity, angle, startAngle, rule, startRule, elapsed;
        private bool open;

        internal InstanceFold(WorkspaceLayout host, bool expanded, Action<double, double>? header = null)
        {
            data = host.Data;
            lifetime = host.Token;
            this.header = header;
            ClipToBounds = true;
            open = expanded;
            Finish();
        }

        internal void Show(bool expand, Action reveal)
        {
            bool entering = expand && !IsVisible;
            open = IsHitTestVisible = expand;
            IsVisible = true;
            startAngle = angle;
            startRule = rule;
            elapsed = 0;
            if (!data.Motion || data.VisualMode == 2 || lifetime.IsCancellationRequested ||
                TopLevel.GetTopLevel(this) is not { IsVisible: true } root)
            {
                if (stop == null) Finish();
                else stop();
                return;
            }
            // Retarget in place. Replaying a cascade on reversal hides already visible rows.
            stop ??= new InstanceFrame().Start(this, root, Advance, Finish);
            if (entering) reveal();
        }

        private bool Advance(double dt)
        {
            if (!data.Motion || data.VisualMode == 2 || lifetime.IsCancellationRequested) return false;
            // GlassExpandMotion uses the same critically damped .22 s response as Reveal,
            // with a 25 ms frame cap even if realizing a large group stalls a frame.
            const double frequency = 2 * Math.PI / .22;
            double target = open ? 1 : 0;
            double displacement = amount - target;
            double combined = velocity + frequency * displacement;
            double decay = Math.Exp(-frequency * dt);
            amount = target + decay * (displacement + combined * dt);
            velocity = decay * (velocity - frequency * combined * dt);
            Opacity = Motion.Unit(amount);
            InvalidateMeasure();
            elapsed += dt;
            if (header != null)
            {
                // GlassPresentationExpander uses BackEase Out for the chevron and a linear rule.
                double t = 1 - Motion.Unit(elapsed / (open ? .34 : .30));
                angle = target + (startAngle - target) * (t * t * t - .35 * t * Math.Sin(Math.PI * t));
                rule = startRule + (target - startRule) * Motion.Unit(elapsed / (open ? .24 : .16));
                header(angle, rule);
            }
            return Math.Abs(amount - target) > .0001 || Math.Abs(velocity) > .001;
        }

        private void Finish()
        {
            stop = null;
            velocity = 0;
            amount = rule = angle = open ? 1 : 0;
            IsVisible = IsHitTestVisible = open;
            Opacity = amount;
            header?.Invoke(angle, rule);
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children.Count == 0) return default;
            var body = Children[0];
            body.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            return new Size(body.DesiredSize.Width, body.DesiredSize.Height * Motion.Unit(amount));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count > 0)
                Children[0].Arrange(new Rect(0, 0, finalSize.Width, Children[0].DesiredSize.Height));
            return finalSize;
        }
    }

    private sealed class InstanceColumns : Grid
    {
        internal Action? Stop;
    }

    // Each reveal has one clock, including the first few layouts while the effective
    // viewport reaches the virtualizer. A later scroll never starts a second cascade.
    private void RevealInstances(InstanceColumns layout, ScrollViewer viewport, CancellationToken lifetime)
    {
        layout.Stop?.Invoke();
        bool Enabled() => Data.Motion && Data.VisualMode != 2 && !lifetime.IsCancellationRequested &&
            string.IsNullOrWhiteSpace(instanceFilter);
        if (!Enabled()) return;
        void Ready(object? sender, EventArgs args)
        {
            layout.LayoutUpdated -= Ready;
            layout.Stop = null;
            if (!Enabled() || !layout.IsEffectivelyVisible ||
                TopLevel.GetTopLevel(layout) is not { IsVisible: true } root ||
                layout.TranslatePoint(default, viewport) is not { } top || top.Y >= viewport.Bounds.Height ||
                top.Y + layout.Bounds.Height < 0) return;
            var active = new List<(Control Card, Entrance Motion)>();
            var seen = new HashSet<Control>();
            double elapsed = 0;
            var offset = viewport.Offset;
            void Collect()
            {
                foreach (var lane in layout.Children.OfType<ViewportList<Instance[]>>())
                foreach (var container in lane.GetRealizedContainers())
                {
                    if (container is not Border { Child: { } card } || seen.Contains(card) ||
                        !card.IsEffectivelyVisible || card.IsKeyboardFocusWithin || card.Bounds.Height <= 0 ||
                        card.TranslatePoint(default, viewport) is not { } point ||
                        point.Y >= viewport.Bounds.Height || point.Y + card.Bounds.Height <= 0) continue;
                    int index = lane.IndexFromContainer(container);
                    if (index < 0) continue;
                    seen.Add(card);
                    double delay = layout.Children.Count == 1 ? index * .026 : Grid.GetColumn(lane) * .055 + index * .014;
                    active.Add((card, new Entrance(card, Math.Min(.21, delay))));
                }
            }
            void End()
            {
                layout.Stop = null;
                foreach (var (_, entrance) in active) entrance.Restore();
                active.Clear();
                seen.Clear();
            }
            bool Advance(double dt)
            {
                if (!Enabled() || viewport.Offset != offset) return false;
                elapsed += dt;
                if (elapsed <= .10) Collect();
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var (card, entrance) = active[i];
                    if (!entrance.Advance(card.IsKeyboardFocusWithin ? 1 : elapsed)) active.RemoveAt(i);
                }
                return active.Count > 0 || elapsed <= .10;
            }
            Collect();
            layout.Stop = new InstanceFrame().Start(layout, root, Advance, End);
        }
        layout.Stop = () => layout.LayoutUpdated -= Ready;
        layout.LayoutUpdated += Ready;
    }
}
