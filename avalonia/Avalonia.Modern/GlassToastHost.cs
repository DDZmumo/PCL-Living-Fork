// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using PCLCS;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Path = Avalonia.Controls.Shapes.Path;

namespace PCLLF.Modern;

public enum GlassToastKind { Info, Success, Error }

internal sealed class GlassToastHost : IDisposable
{
    private const int MaxVisible = 4, MaxPending = 20;
    private const double Gap = 12, Right = 34, Bottom = 24, Width = 380;
    private readonly StackPanel stack;
    private readonly Grid stage;
    private readonly Workbench model;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly List<Hint> hints = [];
    private double messageHeight = 144;
    private bool Snap => !model.Data.Motion || model.Data.VisualMode == 2;

    private sealed class Hint(string text, GlassToastKind kind, long expires)
    {
        internal readonly string Text = text;
        internal readonly GlassToastKind Kind = kind;
        internal long Expires = expires;
        internal Card? Current;
    }

    internal GlassToastHost(StackPanel stack, Grid stage, Workbench model)
    {
        this.stack = stack;
        this.stage = stage;
        this.model = model;
        timer.Tick += Refresh;
        model.ToastRequested += Show;
        model.PageUpdated += MotionChanged;
        if (model.ToastVisible) Show(model.Toast, model.ToastKind);
    }

    private void Show(string text, GlassToastKind kind)
    {
        long until = Environment.TickCount64 + 800 + Math.Clamp(text.Length, 5, 60) * 180;
        var duplicate = hints.Find(h => h.Text == text);
        if (duplicate != null) duplicate.Expires = until;
        else if (hints.Count < MaxPending) hints.Add(new Hint(text, kind, until));
        if (!timer.IsEnabled)
        {
            stack.LayoutUpdated += Place;
            timer.Start();
        }
        Refresh(null, EventArgs.Empty);
    }

    private void Refresh(object? sender, EventArgs args)
    {
        long now = Environment.TickCount64;
        for (int i = hints.Count - 1; i >= 0; i--)
        {
            var item = hints[i];
            if (item.Current is { Reading: true }) item.Expires = Math.Max(item.Expires, now + 1500);
            if (item.Expires > now) continue;
            hints.RemoveAt(i);
            item.Current?.Leave(Snap);
        }
        FillSlots();
    }

    // A departing card retains its slot until the spring has collapsed its height.
    private void FillSlots()
    {
        if (hints.Count == 0 && stack.Children.Count == 0)
        {
            Clear();
            model.ToastVisible = false;
            return;
        }
        foreach (var hint in hints)
        {
            if (stack.Children.Count >= MaxVisible) break;
            if (hint.Current != null) continue;
            var card = hint.Current = new Card(hint, messageHeight, () =>
            {
                if (hints.Remove(hint)) hint.Current?.Leave(Snap);
            }, view =>
            {
                stack.Children.Remove(view);
                FillSlots();
            });
            stack.Children.Add(card);
            card.Spring.To(1, Snap);
        }
    }

    private void MotionChanged()
    {
        if (!Snap) return;
        foreach (var card in stack.Children.OfType<Card>().ToArray())
            card.Spring.To(card.Leaving ? 0 : 1, true);
    }

    // The player, floating commands and build watermark are bottom-right siblings.
    // Use their arranged bounds so a playlist or task appearing after a toast also moves it.
    private void Place(object? sender, EventArgs args)
    {
        var viewport = stage.Bounds.Size;
        if (viewport.Width <= 0 || viewport.Height <= 0) return;
        double height = Math.Clamp(Math.Floor((viewport.Height - Bottom - Gap) / MaxVisible) - 30, 38, 144);
        if (messageHeight != height)
        {
            messageHeight = height;
            foreach (var hint in hints)
                if (hint.Current is { } card) card.Scroll.MaxHeight = height;
        }
        double bottom = Bottom, right = Right;
        foreach (var peer in stage.Children)
        {
            if (peer == stack || !peer.IsVisible || peer.HorizontalAlignment != HorizontalAlignment.Right ||
                peer.VerticalAlignment != VerticalAlignment.Bottom || peer.Bounds.Width <= 1 || peer.Bounds.Height <= 1) continue;
            bottom = Math.Max(bottom, viewport.Height - peer.Bounds.Top + Gap);
            right = Math.Max(right, viewport.Width - peer.Bounds.Left + Gap);
        }
        double total = 0;
        foreach (var child in stack.Children) total += child.DesiredSize.Height;
        if (bottom + total + Gap <= viewport.Height) right = Right;
        else bottom = Bottom;
        stack.Margin = new Thickness(0, 0, right, bottom);
        stack.MaxWidth = Math.Clamp(viewport.Width - right - Gap, 0, Width);
    }

    internal void Clear()
    {
        timer.Stop();
        stack.LayoutUpdated -= Place;
        hints.Clear();
        stack.Children.Clear();
    }

    public void Dispose()
    {
        model.ToastRequested -= Show;
        model.PageUpdated -= MotionChanged;
        timer.Tick -= Refresh;
        Clear();
    }

    private sealed class Card : Border
    {
        internal readonly ScrollViewer Scroll;
        internal readonly Motion Spring;
        internal bool Reading => IsPointerOver || IsKeyboardFocusWithin;
        internal bool Leaving { get; private set; }
        private double leavingHeight;

        internal Card(Hint hint, double maxHeight, Action dismiss, Action<Border> remove)
        {
            Classes.Add("toastCard");
            HorizontalAlignment = HorizontalAlignment.Right;
            CornerRadius = new(12);
            Padding = new(12, 10, 14, 10);
            BorderThickness = new(1);
            Margin = new(0, 8, 0, 0);
            RenderTransformOrigin = new(1, 1, RelativeUnit.Relative);
            BoxShadow = BoxShadows.Parse("0 4 18 0 #47000000");
            var (color, path) = hint.Kind switch
            {
                GlassToastKind.Success => ("#30D158", "M6,10.2 L8.8,13 14,7.4"),
                GlassToastKind.Error => ("#FF453A", "M10,5.6 V11 M10,13.8 V14.2"),
                _ => ("#787878", "M10,8.5 V14 M10,5.6 V6")
            };
            var badge = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 1, 10, 0) };
            badge.Children.Add(new Ellipse { Fill = Brush.Parse(color) });
            badge.Children.Add(new Path { Data = Geometry.Parse(path), Stretch = Stretch.None,
                Stroke = hint.Kind == GlassToastKind.Success ? Brushes.Black : Brushes.White, StrokeThickness = 1.8,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round });
            var text = new TextBlock { Text = hint.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Scroll = new ScrollViewer { Content = text, MaxHeight = maxHeight, AllowAutoHide = false,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalAlignment = VerticalAlignment.Center };
            var cross = new Path { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"), Width = 10, Height = 10,
                StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round };
            var close = new Button { Content = cross, Padding = default, Background = Brushes.Transparent,
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, CornerRadius = new(12),
                VerticalAlignment = VerticalAlignment.Top, Margin = new(8, 0, 0, 0) };
            AutomationProperties.SetName(close, LauncherText.Get("关闭提示"));
            close.Click += (_, _) => dismiss();
            Grid.SetColumn(Scroll, 1);
            Grid.SetColumn(close, 2);
            Child = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Children = { badge, Scroll, close } };
            AutomationProperties.SetName(this, hint.Text);
            void ApplyTheme()
            {
                bool dark = ActualThemeVariant == ThemeVariant.Dark;
                Background = Brush.Parse(dark ? "#F52B2B2B" : "#FAFFFFFF");
                BorderBrush = Brush.Parse(dark ? "#22FFFFFF" : "#18000000");
                text.Foreground = cross.Stroke = Brush.Parse(dark ? "#F2F2F2" : "#1F1F1F");
            }
            ActualThemeVariantChanged += (_, _) => ApplyTheme();
            ApplyTheme();
            var pose = new Pose(this);
            Spring = new Motion(this, 0, .42, .72, value =>
            {
                var p = Math.Clamp(value, 0, 1.2);
                pose.Apply(value, 0, .92 + .08 * p);
                pose.Offset.X = (1 - p) * 28;
                if (!Leaving) return;
                if (value <= .001) remove(this);
                else MaxHeight = Math.Min(1, p) * leavingHeight;
            });
            Spring.To(0, true);
        }

        internal void Leave(bool immediate)
        {
            Leaving = true;
            IsHitTestVisible = IsEnabled = false;
            ClipToBounds = true;
            leavingHeight = Bounds.Height;
            Spring.To(0, immediate || leavingHeight <= 0);
        }
    }
}
