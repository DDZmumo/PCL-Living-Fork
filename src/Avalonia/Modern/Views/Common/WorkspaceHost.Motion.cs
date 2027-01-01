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

public sealed partial class WorkspaceHost
{
    private sealed class Scene(Grid root, Control sidebar, Control heading, Control view, Group group, Route route)
    {
        internal Grid Root { get; } = root;
        internal Pose Side { get; } = new(sidebar);
        internal Pose Title { get; } = new(heading);
        internal Pose Body { get; } = new(view);
        internal Group Section { get; } = group;
        internal Route Page { get; } = route;
    }

    private Scene? scene;
    private Scene? retiring;
    private Motion? changePage, changeTitle;
    private readonly Grid deck = new();
    private int navigation;
    private readonly Dictionary<Group, double> selection = [];
    private readonly Dictionary<Group, Vector> scroll = [];

    // Both pages remain mounted during the transition. Only the incoming page accepts input.
    private void Switch(Scene? next)
    {
        int turn = ++navigation;
        // A superseded frame must not write into, or keep scheduling, an old page.
        changePage?.To(1, true);
        changeTitle?.To(1, true);
        changePage = changeTitle = null;
        if (Content != deck) Content = deck;
        var old = scene;
        if (retiring != null) deck.Children.Remove(retiring.Root);
        retiring = old;
        scene = next;
        IsHitTestVisible = next != null;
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
            changePage = new Motion(this, 0, .32, 1, p => {
                if (turn != navigation) return;
                if (p == 1) changePage = null;
                behind.Apply(1 - p, 0, 1 + (opening ? -.08 : .06) * p);
                if (p >= .995 && retiring == old) { deck.Children.Remove(old.Root); retiring = null; }
            });
            changePage.To(1, !Data.Motion);
            changeTitle = new Motion(this, 0, .46, .84, p => {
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
        changeTitle = new Motion(this, 0, .32, .9, PaintTitle);
        changeTitle.To(1, !Data.Motion || sameHeading);
        Paint(0);
        changePage = new Motion(this, 0, .46, .86, Paint);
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

    private Action<Vector> SmoothScroll(ScrollViewer view, CancellationToken? lifetime = null)
    {
        Motion? motion = null;
        double destination = 0;
        var ct = lifetime ?? Token;
        view.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Handled || !Data.Motion || e.Delta.Y == 0 || e.Source is not Visual source ||
                source.GetVisualAncestors().Any(p => p is ComboBox or ListBox or NumericUpDown or TextBox { AcceptsReturn: true })) return;
            double limit = Math.Max(0, view.Extent.Height - view.Viewport.Height);
            if (limit < 1) return;
            e.Handled = true;
            if (motion == null)
            {
                destination = view.Offset.Y;
                motion = new Motion(view, destination, .275, .96, value =>
                {
                    if (ct.IsCancellationRequested) return;
                    view.Offset = new Vector(0, value);
                    if (value == destination) motion = null;
                });
            }
            destination = Math.Clamp(destination - e.Delta.Y * 92, 0, limit);
            motion.To(destination);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void ScrollTo(Vector offset)
        {
            if (ct.IsCancellationRequested) return;
            // Retire the pending wheel frame before restoring a document position.
            destination = offset.Y;
            motion?.To(destination, true);
            motion = null;
            view.Offset = offset;
        }
        view.AddHandler(PointerPressedEvent, (_, _) => ScrollTo(view.Offset), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        return ScrollTo;
    }

    private static void FadeScrollEdges(ScrollViewer view)
    {
        var fade = new LinearGradientBrush {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative)
        };
        var start = new GradientStop(Colors.Black, 0);
        var end = new GradientStop(Colors.Black, 1);
        fade.GradientStops.Add(start);
        fade.GradientStops.Add(new GradientStop(Colors.Black, .045));
        fade.GradientStops.Add(new GradientStop(Colors.Black, .94));
        fade.GradientStops.Add(end);
        view.ScrollChanged += (_, _) =>
        {
            if (view.Extent.Height <= view.Viewport.Height + .5) { view.OpacityMask = null; return; }
            start.Color = view.Offset.Y > .5 ? Colors.Transparent : Colors.Black;
            end.Color = view.Offset.Y + view.Viewport.Height + .5 < view.Extent.Height ? Colors.Transparent : Colors.Black;
            view.OpacityMask = fade;
        };
    }

    private static string? Section(Route route) => route switch
    {
        Route.Mod => "社区资源", Route.Saves => "游戏资源", Route.PackUpdate => "版本工具",
        Route.GameOptions => "版本配置", Route.Agent => "工具", Route.Help => "帮助与信息",
        Route.Launch => "游戏", Route.DownloadSettings => "资源与存档", Route.Appearance => "启动器", _ => null
    };
    private static TextBlock SectionLabel(string label, bool first = false)
    {
        var t = Hint(label);
        t.Height = 20;
        t.Margin = new Thickness(12, first ? 0 : 8, 0, 0);
        return t;
    }

    private Button SideTab(string label, Route route, bool selected, Action action)
    {
        var b = Tab(label, selected, action);
        var text = (TextBlock)b.Content!;
        text.FontSize = SidebarRowLayout.LabelSize;
        b.Height = SidebarRowLayout.Height;
        b.Padding = new Thickness(SidebarRowLayout.HorizontalInset, SidebarRowLayout.VerticalInset);
        var icon = Glyph(Icon(route));
        FitGlyph(icon, SidebarRowLayout.IconSize);
        icon.Margin = new Thickness(0, 0, SidebarRowLayout.IconSpacing, 0);
        b.Content = null;
        b.Content = Leading(icon, text, 0);
        ToolTip.SetTip(b, SidebarRowLayout.Hint(text.Text, LauncherText.Get(label)));
        Avalonia.Automation.AutomationProperties.SetName(b, text.Text);
        return b;
    }

    private const string ReloadIcon = "F0 " + LegacyBaseIcons.IconButtonRefresh;
    private Control WithTabAction(Route route, Button tab)
    {
        bool reset = route is Route.Launch or Route.DownloadSettings or Route.Appearance or Route.GameOptions or Route.Experiments or Route.System;
        bool refresh = route is Route.Help or Route.Logs or Route.Mods or Route.Saves or Route.Screenshots or Route.Packs
            or Route.Shaders or Route.Keybindings or Route.Export or Route.Clone or Route.Backups or Route.InstanceSchematics or Route.GameModify;
        if (!refresh && !reset) return tab;
        var action = Symbol(ReloadIcon, reset ? "初始化本页设置" : "刷新", () =>
        {
            if (reset) _ = Guard(() => ResetPage(route));
            else if (route == vm.Page) Refresh();
            else Go(route);
        });
        return HoverAction(tab, action);
    }
    private static Grid HoverAction(Button tab, Button action)
    {
        var row = new Grid();
        if (tab.Classes.Contains("chosen")) row.Classes.Add("chosen");
        action.HorizontalAlignment = HorizontalAlignment.Right;
        action.Width = action.Height = SidebarRowLayout.AccessorySize;
        action.Margin = new Thickness(0, 0, SidebarRowLayout.AccessoryInset, 0);
        if (action.Content is Avalonia.Controls.Shapes.Path glyph)
            FitGlyph(glyph, SidebarRowLayout.AccessoryIcon);
        action.IsVisible = false;
        row.Children.Add(tab);
        row.Children.Add(action);
        void Reveal() => action.IsVisible = SidebarRowLayout.RevealAccessory(row.IsPointerOver, row.IsKeyboardFocusWithin);
        row.PointerEntered += (_, _) => Reveal();
        row.PointerExited += (_, _) => Reveal();
        row.PropertyChanged += (_, e) => { if (e.Property == IsKeyboardFocusWithinProperty) Reveal(); };
        return row;
    }

    private static Avalonia.Controls.Shapes.Path Glyph(string data)
    {
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform, Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var filled = data.StartsWith("F0 ") || data.StartsWith("F1 ");
        if (filled) icon.StrokeThickness = 0;
        icon.Bind(filled ? Avalonia.Controls.Shapes.Shape.FillProperty : Avalonia.Controls.Shapes.Shape.StrokeProperty,
            new DynamicResourceExtension("Ink"));
        return icon;
    }

    // Avalonia's Path scales non-square geometry to the leading edge of a square
    // layout slot. Give it the actual aspect ratio so the presenter centres the ink.
    private static void FitGlyph(Avalonia.Controls.Shapes.Path icon, double size)
    {
        var bounds = icon.Data!.Bounds;
        double extent = Math.Max(bounds.Width, bounds.Height);
        double stroke = icon.StrokeThickness;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        if (extent <= 0) return;
        icon.Width = stroke + (size - stroke) * bounds.Width / extent;
        icon.Height = stroke + (size - stroke) * bounds.Height / extent;
    }

    private Button Symbol(string path, string hint, Action click)
    {
        var b = Btn(hint, click);
        b.Classes.Remove("slim");
        b.Classes.Add("icon");
        var icon = Glyph(path);
        icon.Margin = default;
        FitGlyph(icon, 16);
        b.Content = icon;
        ToolTip.SetTip(b, hint);
        Avalonia.Automation.AutomationProperties.SetName(b, hint);
        return b;
    }

    private static string Filled(string data) => data.StartsWith('F') ? data : "F0 " + data;

    private static string Icon(Route route) => route switch
    {
        Route.Overview => Filled("M2,7 L12,2 22,7 V17 L12,22 2,17 Z M2,7 L12,12 22,7 M12,12 V22"),
        Route.Install => Filled(WorkbenchIcons.Install),
        Route.Mod or Route.Mods => Filled(WorkbenchIcons.Mod),
        Route.Modpack => Filled(WorkbenchIcons.Pack),
        Route.Shader or Route.Shaders => Filled(WorkbenchIcons.Shader),
        Route.Datapack or Route.Schematics or Route.InstanceSchematics => Filled(WorkbenchIcons.DataPack),
        Route.Packs or Route.ResourcePack or Route.Screenshots => Filled(WorkbenchIcons.ResourcePack),
        Route.Worlds or Route.Map or Route.Saves => Filled(WorkbenchIcons.Map),
        Route.Language => Filled(WorkbenchIcons.Language),
        Route.System => Filled(GlassSidebarIcons.System),
        Route.BackupSettings => Filled(LegacyBaseIcons.IconButtonSave),
        Route.Java or Route.GameJava => Filled(JavaGraphics.Icon),
        Route.Accounts => Filled(LegacyBaseIcons.IconButtonUser),
        Route.GameAccount => "F1 M12,2 A5,5 0 1 1 12,12 A5,5 0 1 1 12,2 Z M12,4 A3,3 0 1 0 12,10 A3,3 0 1 0 12,4 Z M3,22 V20 Q3,14 12,14 Q21,14 21,20 V22 H19 V20 Q19,16 12,16 Q5,16 5,20 V22 Z",
        Route.Skins or Route.Appearance => Filled(GlassSidebarIcons.Personalization),
        Route.Sync or Route.GamePersonal => Filled(WorkbenchIcons.Sync),
        Route.GameOptions => Filled(LegacyBaseIcons.IconButtonSetup),
        Route.GameModify => Filled(LegacyBaseIcons.IconButtonEdit),
        Route.Launch => Filled(GlassSidebarIcons.Launch),
        Route.DownloadSettings => Filled(GlassSidebarIcons.Download),
        Route.Help => Filled(GlassSidebarIcons.Help),
        Route.Agent => Filled(GlassSidebarIcons.Agent),
        Route.Backups => Filled(WorkbenchIcons.History),
        Route.Clone => Filled(WorkbenchIcons.Copy),
        Route.Updates or Route.PackUpdate => ReloadIcon,
        Route.Link => Filled(WorkbenchIcons.Link),
        Route.Join => Filled(WorkbenchIcons.Join),
        Route.Instances => Filled(LegacyBaseIcons.IconButtonOpen),
        Route.Component => Filled(WorkbenchIcons.Component),
        Route.Links => Filled(GlassSidebarIcons.Links),
        Route.Logs => Filled(GlassSidebarIcons.Logs),
        Route.Tools => Filled(GlassSidebarIcons.Toolbox),
        Route.Experiments => Filled(WorkbenchIcons.Experiments),
        Route.About => Filled(GlassSidebarIcons.About),
        Route.Favorites => Filled(LegacyBaseIcons.IconButtonLikeLine),
        Route.Export => "M14 3v4a1 1 0 0 0 1 1h4 M11.5 21h-4.5a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2h7l5 5v5m-5 6h7m-3 -3l3 3l-3 3",
        Route.Keybindings => "M2 8a2 2 0 0 1 2 -2h16a2 2 0 0 1 2 2v8a2 2 0 0 1 -2 2h-16a2 2 0 0 1 -2 -2l0 -8 M6 10l0 .01 M10 10l0 .01 M14 10l0 .01 M18 10l0 .01 M6 14l0 .01 M18 14l0 .01 M10 14l4 .01",
        Route.Tasks => "M3,6 L5,8 9,4 M12,6 H21 M3,13 L5,15 9,11 M12,13 H21 M3,20 H21",
        Route.Login => "M12,3 V21 M3,12 H21",
        _ => "M12,2 L22,7 12,12 2,7 Z M2,7 V17 L12,22 22,17 V7 M12,12 V22"
    };
}
