// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private const string InstanceLockIcon = "M7,10 V7 A5,5 0 0 1 17,7 V10 M6,10 H18 Q20,10 20,12 V20 Q20,22 18,22 H6 Q4,22 4,20 V12 Q4,10 6,10 Z M12,15 V17";

    private void InstanceAccountPage(Instance game)
    {
        var options = Data.For(game);
        var page = Token;
        var current = vm.CaptureSelection();
        bool SameInstance() => current() && ReferenceEquals(game, vm.Selected);
        var draft = options.LoginMethod;
        var settings = new[] {
            (LoginMethod.Follow, "Default", "保持默认", "跟随启动器的登录方式。", "M3,7 H21 L16,2 M21,17 H3 L8,22"),
            (LoginMethod.Microsoft, "Ms", "正版登录", "选择或登录 Microsoft 账号。", "M12,2 L21,5 V11 Q21,18 12,22 Q3,18 3,11 V5 Z M8,11 L11,14 16,9"),
            (LoginMethod.Offline, "Legacy", "离线登录", "使用最近选择的离线角色。", "M17,7 A5,5 0 1 1 7,7 A5,5 0 1 1 17,7 Z M3,22 V20 C3,13 21,13 21,20 V22"),
            (LoginMethod.External, "Auth", "外置登录", "选择皮肤站和游戏角色。", "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 Z M2,12 H22 M12,2 C6,8 6,16 12,22 C18,16 18,8 12,2")
        };
        var title = Text("", 20, true);
        var note = Text("", 13);
        note.Classes.Add("muted");
        note.TextTrimming = TextTrimming.None;
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        var scope = SingleLine("", 12);
        var name = SingleLine("", 15, true);
        var action = SingleLine("", 12);
        action.Classes.Add("muted");
        var avatar = new Border { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        Button choose = null!;
        GlassPanel hero = null!;
        choose = Btn("选择账号", () => Apply(true));
        hero = LoginPreview(game.Id, title, scope, choose, avatar, name, action);
        void Update()
        {
            var effective = draft == LoginMethod.Follow ? vm.DefaultMethod : draft;
            title.Text = LauncherText.Get(settings.FirstOrDefault(s => s.Item1 == effective).Item3 ?? "登录方式");
            scope.Text = LauncherText.Get(draft != options.LoginMethod ? "待确定" :
                draft == LoginMethod.Follow ? "跟随默认" : "实例固定");
            note.Text = LauncherText.Get(draft switch {
                LoginMethod.Microsoft => "确定后选择正版账号，可直接使用已登录的账号。",
                LoginMethod.Offline => "确定后前往离线账号页，选择或创建角色。",
                LoginMethod.External => "确定后选择外置登录服务器，再选择角色。",
                _ => "确定后跟随启动器的登录方式，不再单独固定。"
            });
            var local = effective == LoginMethod.Offline ?
                Data.Profiles.FirstOrDefault(p => p.Name == (draft == LoginMethod.Follow ? Data.ProfileName : options.Profile)) ??
                Data.Profiles.FirstOrDefault(p => p.Name == Data.ProfileName) ?? Data.Profiles[0] : null;
            var ms = effective == LoginMethod.Microsoft ?
                draft == LoginMethod.Follow ? vm.DefaultMicrosoft : vm.Account ?? signedAccounts.LastOrDefault() : null;
            var external = draft == LoginMethod.Follow ? vm.DefaultExternal : vm.External;
            name.Text = local?.Name ?? ms?.Name ?? (effective == LoginMethod.External ? external?.Name : null) ?? LauncherText.Get("未登录");
            var select = LauncherText.Get(effective == LoginMethod.Microsoft ? "选择账号" : "选择角色");
            action.Text = effective == LoginMethod.External && external != null ? new Uri(external.Server).IdnHost : select;
            using var skin = ms?.OpenSkin();
            if (local != null || skin != null)
            {
                avatar.Child = new Viewbox { Child = PixelHead(local, ms), Stretch = Stretch.Uniform };
            }
            else
            {
                var unknown = Text("?", 18, true);
                unknown.Classes.Add("muted");
                unknown.HorizontalAlignment = HorizontalAlignment.Center;
                avatar.Child = Surface(unknown, "Picked", 8, false);
            }
            ToolTip.SetTip(choose, name.Text + "\n" + select);
            AutomationProperties.SetName(choose, select + " · " + name.Text);
            AutomationProperties.SetName(hero, $"{title.Text} · {game.Id} · {name.Text}");
        }
        void Apply(bool shortcut)
        {
            // A retiring scene can still own keyboard focus. The draft itself
            // survives navigation, but its old entry buttons must not reopen it.
            if (page.IsCancellationRequested || vm.PickingAccount != null) return;
            if (vm.Running || vm.Working || vm.Scanning || !SameInstance())
            {
                note.Text = LauncherText.Get("当前无法更改登录方式，请等待任务结束后重试。");
                return;
            }
            if (!shortcut && draft == LoginMethod.Follow)
            {
                if (!vm.TrySaveAccountChoice(options, draft))
                {
                    note.Text = LauncherText.Get("登录方式未能保存，请重新打开实例设置。");
                    return;
                }
                vm.ApplyGamePreferences();
                Update();
                note.Text = LauncherText.Get("已恢复默认登录方式。");
                return;
            }
            vm.PickingAccount = new(draft, SameInstance);
            try { Go(Route.Accounts); }
            catch { vm.PickingAccount = null; throw; }
        }

        var heading = new GlassPanel { Child = SingleLine("登录方式", 15, true), Edge = false,
            CornerRadius = new(8), HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 0, 8) };
        var choices = new UniformGrid { Columns = 2, Margin = new Thickness(-5, -5, -5, 9) };
        choices.SizeChanged += (_, e) => choices.Columns = e.NewSize.Width < 530 ? 1 : 2;
        string group = "InstanceLogin" + Guid.NewGuid().ToString("N");
        foreach (var (method, id, label, text, glyph) in settings)
        {
            var tile = LoginChoiceTile(group, label, text, glyph, method == draft);
            AutomationProperties.SetAutomationId(tile, "Instance.Login." + id);
            tile.IsCheckedChanged += (_, _) =>
            {
                if (tile.IsChecked != true || draft == method) return;
                draft = method;
                Update();
            };
            choices.Children.Add(tile);
        }
        LoginChoiceEntrance(choices);
        var confirm = Btn("确定", () => Apply(false), true);
        confirm.MinWidth = 100;
        confirm.Height = 34;
        confirm.FontSize = 13.5;
        confirm.Padding = new Thickness(14, 0);
        confirm.Bind(Button.ForegroundProperty, new DynamicResourceExtension("Ink"));
        void PaintCommand()
        {
            bool dark = confirm.ActualThemeVariant == ThemeVariant.Dark;
            confirm.Background = Brush.Parse(dark ? "#34FFFFFF" : "#B6FFFFFF");
            confirm.BorderBrush = Brush.Parse(dark ? "#46FFFFFF" : "#28000000");
        }
        confirm.ActualThemeVariantChanged += (_, _) => PaintCommand();
        PaintCommand();
        AutomationProperties.SetAutomationId(confirm, "Instance.Login.Confirm");
        var footer = Pair(note, confirm);
        footer.ColumnSpacing = 12;
        footer.Margin = new Thickness(15, 9, 15, 10);
        var details = new GlassPanel { Child = footer, Padding = new Thickness(17, 3), CornerRadius = new(12) };
        Update();
        var sections = Stack(hero, heading, choices, details);
        sections.Spacing = 0;
        Add(sections);
    }

    // PageInstanceLogin.Appearance and GlassHeroCard use independent breakpoints
    // for the account badge and the grid. A compact badge never spans the title.
    private GlassPanel LoginPreview(string instance, TextBlock title, TextBlock scope, Button choose,
        Border avatar, TextBlock player, TextBlock method)
    {
        var disc = new Grid { Width = 52, Height = 52, Margin = new Thickness(0, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center };
        var tint = new Ellipse { Opacity = .18 };
        var ring = new Ellipse { Opacity = .35, StrokeThickness = 1 };
        var glyph = AgentIcon(Icon(Route.GameAccount), 24);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        tint.Bind(Shape.FillProperty, new DynamicResourceExtension("Action"));
        ring.Bind(Shape.StrokeProperty, new DynamicResourceExtension("Action"));
        glyph.Bind(Shape.FillProperty, new DynamicResourceExtension("Action"));
        disc.Children.AddRange([tint, ring, glyph]);
        var profile = SingleLine(instance, 13);
        profile.Classes.Add("muted");
        ToolTip.SetTip(profile, instance);
        AutomationProperties.SetLiveSetting(profile, AutomationLiveSetting.Polite);
        var labels = Stack(title, profile);
        labels.Spacing = 6;
        labels.Margin = new Thickness(0, 0, 16, 0);

        var words = Stack(player, method);
        words.Spacing = 1;
        words.Margin = new Thickness(9, 0, 14, 0);
        var arrow = AgentIcon("M1,1 L6,6 1,11", 12, 1.6);
        arrow.Width = 7;
        arrow.Bind(Shape.StrokeProperty, new DynamicResourceExtension("Muted"));
        var account = new Grid { ColumnDefinitions = new("34,*,7"), Children = { avatar, words, arrow } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(arrow, 2);
        var badge = Surface(account, "Field", 11);
        badge.Padding = new Thickness(10, 7, 12, 7);
        var focus = new Border { BorderThickness = new Thickness(1), CornerRadius = new(11), IsHitTestVisible = false };
        focus.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Action"));
        var tile = new Grid { Children = { badge, focus } };
        choose.Content = tile;
        choose.MaxWidth = 235;
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        choose.VerticalAlignment = VerticalAlignment.Center;
        LoginTileFeedback(choose, tile, over => focus.IsVisible = over);
        AutomationProperties.SetAutomationId(choose, "Instance.Login.Account");

        var chip = Surface(scope, "Picked", 10, false);
        chip.HorizontalAlignment = HorizontalAlignment.Right;
        chip.VerticalAlignment = VerticalAlignment.Center;
        chip.Padding = new Thickness(9, 3);
        chip.Margin = new Thickness(0, 0, 6, 0);
        var header = new Grid { ColumnDefinitions = new("Auto,*,*,Auto"), RowDefinitions = new("Auto,Auto"),
            Children = { disc, labels, choose, chip } };
        Grid.SetColumn(labels, 1);
        Grid.SetColumn(chip, 3);
        void ArrangeInline(bool stacked)
        {
            header.ColumnDefinitions[1].MaxWidth = stacked ? double.PositiveInfinity : 200;
            Grid.SetColumnSpan(labels, stacked ? 2 : 1);
            Grid.SetColumn(choose, stacked ? 0 : 2);
            Grid.SetRow(choose, stacked ? 1 : 0);
            Grid.SetColumnSpan(choose, stacked ? 4 : 1);
            choose.Margin = stacked ? new Thickness(0, 12, 0, 0) : new Thickness(0, 0, 12, 0);
        }
        ArrangeInline(false);
        header.SizeChanged += (_, e) => ArrangeInline(e.NewSize.Width < 505);
        var wash = new Border { CornerRadius = new(16), Opacity = 38d / 255, IsHitTestVisible = false,
            OpacityMask = new LinearGradientBrush {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Colors.Transparent, .6) }
            } };
        wash.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Action"));
        var hero = new GlassPanel { CornerRadius = new(16), Margin = new Thickness(0, 0, 0, 18),
            Child = new Grid { Children = { wash, new Border { Padding = new Thickness(23, 21), Child = header } } } };
        AutomationProperties.SetAutomationId(hero, "Instance.Login.Preview");
        return hero;
    }

    private RadioButton LoginChoiceTile(string group, string label, string detail, string path, bool selected)
    {
        var glyph = AgentIcon(path, 21, 1.8);
        var inverted = AgentIcon(path, 21, 1.8);
        glyph.HorizontalAlignment = inverted.HorizontalAlignment = HorizontalAlignment.Center;
        inverted.Bind(Shape.StrokeProperty, new DynamicResourceExtension("Contrast"));
        var icon = Surface(glyph, "Picked", 12, false);
        var accentIcon = Surface(inverted, "Action", 12, false);
        var icons = new Grid { Width = 40, Height = 40, Margin = new Thickness(0, 0, 13, 0),
            VerticalAlignment = VerticalAlignment.Center, Children = { icon, accentIcon } };
        var help = Hint(detail);
        help.TextTrimming = TextTrimming.None;
        var words = Stack(Text(label, 15, true), help);
        words.Spacing = 4;
        var mark = AgentIcon("M1,6 L5,10 13,2", 12, 1.8);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.Height = 10;
        mark.Bind(Shape.StrokeProperty, new DynamicResourceExtension("Contrast"));
        var tick = Surface(mark, "Action", 10, false);
        tick.Width = tick.Height = 20;
        tick.Margin = new Thickness(6, 0, 0, 0);
        tick.VerticalAlignment = VerticalAlignment.Top;
        // Reserve the tick column even when hidden so text never moves on selection.
        var content = new Grid { ColumnDefinitions = new("53,*,26"), Margin = new Thickness(17, 15, 15, 15),
            MinHeight = 54, Children = { icons, words, tick } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(tick, 2);
        var hover = new Border { CornerRadius = new(13), IsHitTestVisible = false };
        hover.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Hover"));
        var wash = new Border { CornerRadius = new(13), IsHitTestVisible = false, Opacity = .075 };
        wash.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Action"));
        var outline = new Border { CornerRadius = new(14), BorderThickness = new Thickness(1.4), IsHitTestVisible = false };
        outline.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Action"));
        var edge = new Border { CornerRadius = new(14), BorderThickness = new Thickness(1.4),
            Child = new Grid { Children = { hover, wash, content } } };
        edge.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("LineBrush"));
        var surface = new GlassPanel { Edge = false, CornerRadius = new(14), MinHeight = 87,
            Child = new Grid { Children = { edge, outline } } };
        var radio = new RadioButton { GroupName = group, Content = surface, IsChecked = selected,
            MinHeight = 87, Margin = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(radio, LauncherText.Get(label));
        AutomationProperties.SetHelpText(radio, LauncherText.Get(detail));
        void Paint(bool highlighted)
        {
            bool active = radio.IsChecked == true;
            tick.IsVisible = accentIcon.IsVisible = outline.IsVisible = wash.IsVisible = active;
            icon.IsVisible = !active;
            hover.IsVisible = !active && highlighted;
        }
        radio.IsCheckedChanged += (_, _) => Paint(radio.IsPointerOver || radio.IsFocused);
        LoginTileFeedback(radio, surface, Paint);
        return radio;
    }

    private void LoginTileFeedback(Button button, Control surface, Action<bool> highlight)
    {
        button.Classes.Remove("slim");
        button.Padding = button.BorderThickness = default;
        button.Height = double.NaN;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        // The generic Button:pressed style would otherwise scale a second time.
        button.RenderTransform = new ScaleTransform(1, 1);
        button.Cursor = new Cursor(StandardCursorType.Hand);
        button.Template = new FuncControlTemplate<Button>((control, _) => new ContentPresenter {
            Name = "PART_ContentPresenter", Content = control.Content, Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center
        });
        var scale = new ScaleTransform(1, 1);
        surface.RenderTransform = scale;
        surface.RenderTransformOrigin = RelativePoint.Center;
        var press = new Motion(surface, 1, .16, 1, t => scale.ScaleX = scale.ScaleY = t);
        void State()
        {
            highlight(button.IsPointerOver || button.IsFocused);
            surface.Opacity = button.IsPressed ? .8 : 1;
            press.To(button.IsPressed && button.IsPointerOver && Data.Motion ? .98 : 1, !Data.Motion);
        }
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsPressedProperty || e.Property == InputElement.IsPointerOverProperty ||
                e.Property == InputElement.IsFocusedProperty) State();
        };
        State();
    }

    // Same frame-clamped cubic entrance as PCLLF.WPF.Core/Motion/StaggeredEntrance.
    private void LoginChoiceEntrance(UniformGrid choices)
    {
        if (!Data.Motion) return;
        var lifetime = Token;
        var poses = choices.Children.Select(tile => new Pose(tile)).ToArray();
        foreach (var pose in poses) pose.Apply(0, 14, .96);
        choices.Loaded += (_, _) =>
        {
            TimeSpan? last = null;
            double elapsed = 0;
            void Frame(TimeSpan timestamp)
            {
                if (lifetime.IsCancellationRequested || TopLevel.GetTopLevel(choices) is not { } root) return;
                if (last.HasValue) elapsed += Math.Clamp((timestamp - last.Value).TotalMilliseconds, 1, 25);
                last = timestamp;
                bool pending = false;
                for (int i = 0; i < poses.Length; i++)
                {
                    double t = Data.Motion ? Motion.Unit((elapsed - 30 * i) / 330) : 1;
                    double rest = (1 - t) * (1 - t) * (1 - t);
                    poses[i].Apply(1 - rest, 14 * rest, 1 - .04 * rest);
                    pending |= t < 1;
                }
                if (pending) root.RequestAnimationFrame(Frame);
            }
            TopLevel.GetTopLevel(choices)?.RequestAnimationFrame(Frame);
        };
    }
}
