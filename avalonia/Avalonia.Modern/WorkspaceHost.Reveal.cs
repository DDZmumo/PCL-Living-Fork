// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private readonly ConditionalWeakTable<Control, FoldMotion> folds = new();
    private readonly ConditionalWeakTable<Control, Entrance> entrances = new();

    // Match GlassExpandMotion. The editor stays mounted during a reversal, and its
    // original constraints take over again once the viewport reaches either end.
    private void Reveal(Control body, bool expanded, bool snap = false)
    {
        folds.GetValue(body, static item => new FoldMotion(item))
            .Show(expanded, snap || !Data.Motion || Data.VisualMode == 2);
    }

    private sealed class FoldMotion
    {
        private readonly Control body;
        private readonly Motion progress;
        private double limit, natural, opacity;
        private bool clip, open, running;

        internal FoldMotion(Control body)
        {
            this.body = body;
            open = body.IsVisible;
            progress = new Motion(body, open ? 1 : 0, .22, 1, Paint);
        }

        internal void Show(bool expand, bool snap)
        {
            if (open == expand && running && !snap) return;
            if (!running)
            {
                limit = body.MaxHeight;
                clip = body.ClipToBounds;
                opacity = body.Opacity;
                snap |= body.IsVisible == expand;
                running = true;
                body.SizeChanged += Resize;
                body.DetachedFromVisualTree += Removed;
            }
            open = expand;
            body.IsHitTestVisible = open;
            body.IsVisible = true;
            if (!snap && body.IsAttachedToVisualTree())
            {
                body.ClipToBounds = true;
                Measure(body.Bounds.Width);
                if (expand && body.Bounds.Height <= 0)
                {
                    body.MaxHeight = 0;
                    body.Opacity = 0;
                }
            }
            progress.To(expand ? 1 : 0, snap || natural < 1);
        }

        private void Measure(double width)
        {
            var margin = body.Margin;
            width = width > 0 ? width + margin.Left + margin.Right :
                (body.GetVisualParent() as Control)?.Bounds.Width ?? 0;
            if (width <= 0) return;
            var previous = body.MaxHeight;
            body.MaxHeight = limit;
            body.Measure(new Size(width, double.PositiveInfinity));
            natural = Math.Max(0, body.DesiredSize.Height - margin.Top - margin.Bottom);
            body.MaxHeight = previous;
        }

        private void Resize(object? sender, SizeChangedEventArgs e)
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > .25) Measure(e.NewSize.Width);
        }

        private void Removed(object? sender, VisualTreeAttachmentEventArgs e) => progress.To(open ? 1 : 0, true);

        private void Paint(double t)
        {
            if (t != (open ? 1 : 0))
            {
                body.MaxHeight = Motion.Unit(t) * natural;
                body.Opacity = opacity * Motion.Unit(t);
                return;
            }
            running = false;
            body.SizeChanged -= Resize;
            body.DetachedFromVisualTree -= Removed;
            body.MaxHeight = limit;
            body.ClipToBounds = clip;
            body.Opacity = opacity;
            body.IsVisible = open;
        }
    }

    // WPF StaggeredEntrance uses a single clock for a batch. Preserve row transforms
    // and resting opacity (for example a disabled command or a dimmed resource).
    private void Cascade(IEnumerable<Control> rows)
    {
        if (!Data.Motion || Data.VisualMode == 2 || TopLevel.GetTopLevel(this) is not { IsVisible: true } top) return;
        var page = Token;
        var items = new List<Entrance>(16);
        foreach (var row in rows.Where(row => row.IsVisible).Take(16))
        {
            if (entrances.TryGetValue(row, out var previous)) previous.Restore();
            var item = new Entrance(row, .03 * Math.Min(items.Count, 12));
            entrances.Remove(row);
            entrances.Add(row, item);
            items.Add(item);
        }
        if (items.Count == 0) return;
        TimeSpan? last = null;
        double elapsed = 0;
        void Frame(TimeSpan now)
        {
            if (last != null) elapsed += Math.Clamp((now - last.Value).TotalSeconds, 0, .025);
            last = now;
            if (page.IsCancellationRequested || !top.IsVisible || !Data.Motion || Data.VisualMode == 2) elapsed = 1;
            for (var i = items.Count - 1; i >= 0; i--)
                if (!items[i].Advance(elapsed)) items.RemoveAt(i);
            if (items.Count > 0) top.RequestAnimationFrame(Frame);
        }
        top.RequestAnimationFrame(Frame);
    }

    private sealed class Entrance
    {
        private readonly Control row;
        private readonly ITransform? previous;
        private readonly MatrixTransform pose = new();
        private readonly double opacity, delay;
        private bool done;

        internal Entrance(Control row, double delay)
        {
            this.row = row;
            this.delay = delay;
            opacity = row.Opacity;
            previous = row.RenderTransform;
            row.SetCurrentValue(RenderTransformProperty, pose);
            row.DetachedFromVisualTree += Removed;
            Advance(0);
        }

        public bool Advance(double time)
        {
            if (done) return false;
            double t = Motion.Unit((time - delay) / .33);
            if (t == 1 || !ReferenceEquals(row.RenderTransform, pose))
            {
                Restore();
                return false;
            }
            double remaining = (1 - t) * (1 - t) * (1 - t);
            double scale = 1 - .04 * remaining;
            pose.Matrix = (previous?.Value ?? Matrix.Identity) * new Matrix(scale, 0, 0, scale, 0, remaining * 14);
            row.SetCurrentValue(OpacityProperty, opacity * (1 - remaining));
            return true;
        }

        private void Removed(object? sender, VisualTreeAttachmentEventArgs e) => Restore();

        internal void Restore()
        {
            if (done) return;
            done = true;
            row.DetachedFromVisualTree -= Removed;
            if (ReferenceEquals(row.RenderTransform, pose)) row.SetCurrentValue(RenderTransformProperty, previous);
            row.SetCurrentValue(OpacityProperty, opacity);
        }
    }
}
