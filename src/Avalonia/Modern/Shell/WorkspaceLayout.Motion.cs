// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using PCL;
using PCLCS;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    internal sealed class Scene(Grid root, Control sidebar, Control heading, Control view, Group group, Route route)
    {
        internal Grid Root { get; } = root;
        internal Pose Side { get; } = new(sidebar);
        internal Pose Title { get; } = new(heading);
        internal Pose Body { get; } = new(view);
        internal Group Section { get; } = group;
        internal Route Page { get; } = route;
    }

    private Scene? scene;
    internal Route? VisiblePage => scene?.Page;
    private Scene? retiring;
    private Motion? changePage, changeTitle;
    private int navigation;
    private readonly Dictionary<Group, double> selection = [];
    private readonly Dictionary<Group, Vector> scroll = [];

    // Both pages remain mounted during the transition. Only the incoming page accepts input.
    internal void Switch(Scene? next)
    {
        int turn = ++navigation;
        // A superseded frame must not write into, or keep scheduling, an old page.
        changePage?.To(1, true);
        changeTitle?.To(1, true);
        changePage = changeTitle = null;
        var old = scene;
        if (retiring != null) deck.Children.Remove(retiring.Root);
        retiring = old;
        scene = next;
        deck.IsHitTestVisible = next != null;
        if (old != null) old.Root.IsHitTestVisible = false;
        if (next != null) deck.Children.Add(next.Root);
        if (next == null && old == null) return;

        bool same = old != null && next != null && old.Section == next.Section;
        if (same && (old!.Page == Route.Skins) != (next!.Page == Route.Skins))
        {
            bool opening = next.Page == Route.Skins;
            var behind = new Pose(old.Root);
            var entering = new Pose(next.Root);
            entering.Apply(0, 0, opening ? 1.06 : .93);
            changePage = new Motion(deck, 0, .32, 1, p => {
                if (turn != navigation) return;
                if (p == 1) changePage = null;
                behind.Apply(1 - p, 0, 1 + (opening ? -.08 : .06) * p);
                if (p >= .995 && retiring == old) { deck.Children.Remove(old.Root); retiring = null; }
            });
            changePage.To(1, !Data.Motion);
            changeTitle = new Motion(deck, 0, .46, .84, p => {
                if (turn != navigation) return;
                if (p == 1) changeTitle = null;
                entering.Apply(p * 1.3 - .2, 0, 1 + (opening ? .06 : -.07) * (1 - p));
            });
            changeTitle.To(1, !Data.Motion);
            return;
        }
        int direction = next == null || old != null && (same ? next.Page < old.Page :
            next.Section.Row != 0 && next.Section.Row < old.Section.Row) ? -1 : 1;
        bool account = next?.Section.Pages[0].Page == Route.Accounts;
        double initialOpacity = old?.Body.Element.Opacity ?? 1;
        double initialY = old?.Body.Offset.Y ?? 0;
        double initialScale = old?.Body.Scale.ScaleY ?? 1;
        double sideOpacity = old?.Side.Element.Opacity ?? 1;
        double titleOpacity = old?.Title.Element.Opacity ?? 1;
        double titleY = old?.Title.Offset.Y ?? 0;

        // WPF keeps an unchanged section title still while its subpages swap.
        // A changed title has a separate, faster spring with a 10/12 DIP travel.
        var sameHeading = same && old!.Title.Element.Tag is string previous &&
            next!.Title.Element.Tag is string current && previous == current;
        void PaintTitle(double value)
        {
            if (turn != navigation) return;
            if (value == 1) changeTitle = null;
            double fade = Motion.Unit(value / .45);
            old?.Title.Apply(titleOpacity * (1 - fade), titleY - 10 * fade);
            next?.Title.Apply(Motion.Smooth(value), 12 * (1 - value));
        }

        void Paint(double value)
        {
            if (turn != navigation) return;
            if (value == 1) changePage = null;
            var leaving = Motion.Unit(value / .68);
            var recede = 1 - (1 - leaving) * (1 - leaving);
            var enter = Math.Clamp((value - .34) / .66, 0, 1.10);
            var opacity = Motion.Smooth((value - .34) / .52);
            if (old != null)
            {
                old.Body.Apply(initialOpacity * (1 - Motion.Smooth(leaving)),
                    initialY + (-16 * direction - initialY) * recede, initialScale + (.94 - initialScale) * recede);
                old.Side.Apply(same ? 0 : sideOpacity * (1 - Motion.Smooth(leaving)),
                    -direction * 38 * recede, 1 - .04 * recede);
                if (leaving >= 1 && retiring == old)
                {
                    deck.Children.Remove(old.Root);
                    retiring = null;
                }
            }
            if (next == null) return;
            next.Body.Apply(opacity, 22 * direction * (1 - enter), .97 + .03 * enter);
            if (!same) next.Side.Apply(opacity, (account ? 56 : 38) * direction * (1 - enter), .96 + .04 * enter);
        }
        PaintTitle(0);
        changeTitle = new Motion(deck, 0, .32, .9, PaintTitle);
        changeTitle.To(1, !Data.Motion || sameHeading);
        Paint(0);
        changePage = new Motion(deck, 0, .46, .86, Paint);
        changePage.To(1, !Data.Motion || sameHeading && old!.Page == next!.Page);
    }

    private GlassPanel Sidebar(StackPanel tabs, Group group)
    {
        var panel = new Grid();
        var marker = new Border { CornerRadius = new CornerRadius(8), IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
        marker.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Picked"));
        var translate = new TranslateTransform();
        marker.RenderTransform = translate;
        panel.Children.Add(marker);
        panel.Children.Add(tabs);
        var list = Scroll(panel);
        list.Classes.Add("sidebarScroll");
        if (Data.VisualMode != 2) FadeScrollEdges(list);
        SmoothScroll(list);
        var ct = Token;
        var active = tabs.Children.FirstOrDefault(row => row.Classes.Contains("chosen"));
        if (active != null)
        {
            void RevealSelection()
            {
                if (ct.IsCancellationRequested || active.Bounds.Height <= 0 || list.Viewport.Height <= 0) return;
                // Leave room for the fade mask at either edge. BringIntoView alone
                // can put the newly selected row entirely inside the bottom fade.
                double inset = list.Viewport.Height * .06 + 2;
                double low = active.Bounds.Bottom + inset - list.Viewport.Height;
                double high = active.Bounds.Top - inset;
                double offset = Math.Max(low, Math.Min(high, list.Offset.Y));
                list.Offset = new Vector(0, Math.Clamp(offset, 0, Math.Max(0, list.Extent.Height - list.Viewport.Height)));
            }
            active.Loaded += (_, _) =>
            {
                if (ct.IsCancellationRequested) return;
                var target = active.Bounds.Y;
                bool moving = selection.TryGetValue(group, out var from);
                marker.Height = active.Bounds.Height;
                marker.IsVisible = true;
                translate.Y = moving ? from : target;
                new Motion(marker, translate.Y, .3, .82, y =>
                {
                    if (!ct.IsCancellationRequested) selection[group] = translate.Y = y;
                }).To(target, !moving || !Data.Motion);
                if (scroll.TryGetValue(group, out var offset)) list.Offset = offset;
                RevealSelection();
            };
            list.ScrollChanged += (_, e) =>
            {
                if (e.ViewportDelta.Y != 0 || e.ExtentDelta.Y != 0) RevealSelection();
            };
        }
        list.ScrollChanged += (_, _) => { if (!ct.IsCancellationRequested) scroll[group] = list.Offset; };
        // Only the WPF SideRail scrolls. The secondary heading is a sibling in
        // the 70 DIP ContextStrip, so bringing a lower tab into view cannot hide it.
        var title = Text(group.Title, 20, true);
        title.Classes.Add("sidebarTitle");
        title.MaxLines = 1;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Top;
        title.Margin = new Thickness(10, 18, 10, 0);
        var content = new Grid { RowDefinitions = new("70,*") };
        Grid.SetRow(list, 1);
        content.Children.AddRange([title, list]);
        return new GlassPanel { Child = content, Padding = new Thickness(13, 1, 13, 13), Subtle = true };
    }
    private Control WithTabAction(Route route, Button tab)
    {
        bool reset = route is Route.Launch or Route.DownloadSettings or Route.Appearance or Route.GameOptions or Route.Experiments or Route.System;
        bool refresh = route is Route.Help or Route.Logs or Route.Mods or Route.Saves or Route.Screenshots or Route.Packs
            or Route.Shaders or Route.Keybindings or Route.Export or Route.Clone or Route.Backups or Route.InstanceSchematics or Route.GameModify;
        if (!refresh && !reset) return tab;
        var page = Token;
        var action = Symbol(ReloadIcon, reset ? "初始化本页设置" : "刷新", () =>
        {
            if (page.IsCancellationRequested) return;
            if (reset) _ = Guard(() => Pages.Settings.ResetPage(route));
            else if (route == vm.Page) Refresh();
            else Go(route);
        });
        return HoverAction(tab, action);
    }
}
