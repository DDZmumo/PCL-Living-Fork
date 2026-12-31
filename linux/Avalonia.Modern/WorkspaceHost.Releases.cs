// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void InstallTransition(Control view, double distance)
    {
        var shift = new TranslateTransform();
        view.RenderTransform = shift;
        var slide = new Motion(view, 0, .30, .92, t =>
        {
            shift.X = (1 - t) * distance;
            view.Opacity = Motion.Unit(t * 1.35);
        });
        view.Loaded += (_, _) =>
        {
            slide.To(0, true);
            slide.To(1, !Data.Motion || TopLevel.GetTopLevel(view) is not { IsVisible: true });
        };
    }

    private Action? findVersion;
    public bool FindVersion()
    {
        if (findVersion == null || cancelSelection != null) return false;
        findVersion();
        return true;
    }

    private static Image Block(Channel channel, int size) => new()
    {
        Source = Asset(channel switch
        {
            Channel.Stable => "Grass", Channel.Preview => "CommandBlock",
            Channel.Special => "GoldBlock", _ => "CobbleStone"
        }),
        Width = size, Height = size, Stretch = Stretch.Uniform
    };

    private async Task SaveJar(Release item, bool server)
    {
        string target = (server ? "minecraft_server." : "minecraft.") + item.Id + ".jar";
        var ct = Token;
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = server ? "下载服务端" : "另存为",
            SuggestedFileName = target, DefaultExtension = "jar"
        });
        if (file?.TryGetLocalPath() is not { } path || ct.IsCancellationRequested) return;
        await vm.Job("保存 " + item.Name, (_, token) => Downloads.SaveJar(item, path, server, token));
    }

    private Control VersionRow(Release item, Action<Release> choose)
    {
        var details = Stack(SingleLine(item.Name, 15, true), Hint(item.Date));
        details.Spacing = 2;
        var open = Btn(item.Name, () => choose(item));
        open.Classes.Clear();
        open.Classes.Add("row");
        open.Padding = new Thickness(8, 0);
        open.Height = 52;
        open.Content = Leading(Block(item.Channel, 32), details);
        Avalonia.Automation.AutomationProperties.SetName(open, item.Name);
        var actions = Row(
            Symbol(Filled(LegacyBaseIcons.IconButtonSave), "另存为", () => _ = Guard(() => SaveJar(item, false))),
            Symbol(Filled(LegacyBaseIcons.IconButtonInfo), "更新日志", () => Visit("https://zh.minecraft.wiki/w/Java版" + Uri.EscapeDataString(item.Name))),
            Symbol(Filled(LegacyBaseIcons.IconButtonServer), "下载服务端", () => _ = Guard(() => SaveJar(item, true))));
        return WithHoverActions(open, actions);
    }

    private Grid WithHoverActions(Button open, StackPanel actions)
    {
        actions.Spacing = 0;
        actions.Opacity = 0;
        actions.IsHitTestVisible = false;
        var row = Pair(open, actions);
        var slide = new Pose(actions);
        var motion = new Motion(actions, 0, .22, .95, v => slide.Apply(v, 0, .88 + v * .12));
        void Update()
        {
            bool visible = row.IsPointerOver || row.IsKeyboardFocusWithin;
            actions.IsHitTestVisible = visible;
            motion.To(visible ? 1 : 0, !Data.Motion);
        }
        row.PointerEntered += (_, _) => Update();
        row.PointerExited += (_, _) => Update();
        row.GotFocus += (_, _) => Update();
        row.LostFocus += (_, _) => Update();
        return row;
    }

    private Control VersionGroup(string name, Release[] rows, Action<Release> choose, bool expanded)
    {
        var arrow = Glyph("M7,4 L15,12 7,20");
        arrow.Width = arrow.Height = 9;
        arrow.Margin = default;
        var rotate = new RotateTransform();
        arrow.RenderTransform = rotate;
        var circle = Surface(arrow, "Picked", 13, false);
        circle.Width = circle.Height = 26;
        var list = new ListBox
        {
            Classes = { "versions" }, Height = 0, IsVisible = false,
            Margin = new Thickness(10, 0, 10, 8),
            ItemTemplate = new FuncDataTemplate<Release>((entry, _) => VersionRow(entry, choose))
        };
        Avalonia.Automation.AutomationProperties.SetName(list, name + "版本列表");
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Source is Button || list.SelectedItem is not Release release) return;
            e.Handled = true;
            choose(release);
        };
        var motion = new Motion(list, 0, .31, .96, v =>
        {
            var t = Motion.Unit(v);
            rotate.Angle = 90 * t;
            list.Height = Math.Min(440, rows.Length * 52) * t;
            list.Opacity = t;
            list.IsVisible = t > 0;
        });
        void Expand(bool value, bool immediate)
        {
            expanded = value;
            if (expanded) list.ItemsSource ??= rows;
            motion.To(expanded ? 1 : 0, immediate || !Data.Motion);
        }
        var toggle = Btn(name, () => Expand(!expanded, false));
        toggle.Classes.Clear();
        toggle.Classes.Add("row");
        toggle.Height = 57;
        toggle.Padding = new Thickness(18, 0);
        var category = Text(name, 15, true);
        toggle.Content = Pair(Row(category, Hint(rows.Length.ToString())), circle);
        Avalonia.Automation.AutomationProperties.SetName(toggle, name + "，" + rows.Length + " 个版本");
        ToolTip.SetTip(toggle, $"{name}  ·  {rows.Length} 个版本");
        var group = Stack(toggle, list);
        group.Spacing = 0;
        if (expanded) Expand(true, true);
        return new GlassPanel { Child = group, Padding = default };
    }

    private Control Latest(Release item, Action<Release> choose)
    {
        var info = Hint((item.Channel == Channel.Stable ? "最新正式版，发布于 " : "最新预览版，发布于 ") + item.Date);
        info.FontSize = 12.5;
        var install = Text(item.Installable ? "安装 →" : "查看 →", 13, true);
        install.Margin = new Thickness(0, 7, 0, 0);
        var version = SingleLine(item.Name, 24);
        version.FontWeight = FontWeight.SemiBold;
        var labels = Stack(version, info, install);
        labels.Spacing = 3;
        var button = Btn(item.Name, () => choose(item));
        button.Classes.Clear();
        button.Classes.Add("row");
        button.MinHeight = 112;
        button.Padding = new Thickness(20, 14);
        button.Content = Leading(Block(item.Channel, 44), labels, 16);
        ToolTip.SetTip(button, info.Text);
        Avalonia.Automation.AutomationProperties.SetName(button, (item.Installable ? "安装 " : "查看 ") + item.Name);
        return new GlassPanel { Child = button, Padding = default, CornerRadius = new(8) };
    }

    private Control Browse(Release[] versions, Action<string> install)
    {
        var wrapper = Stack();
        InstallTransition(wrapper, -50);
        wrapper.Margin = new Thickness(24, 0, 24, 0);
        wrapper.Spacing = 0;
        var groups = Stack();
        groups.Spacing = 16;
        var query = Edit("搜索 Minecraft 版本");
        bool onlyInstallable = false;
        bool Matches(Release item, string term) => (!onlyInstallable || item.Installable) &&
            (item.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || item.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
        var filter = new CheckBox { Content = LauncherText.Get("仅可安装"), IsChecked = false };
        Control bar = null!;
        bar = SearchBar(query, () =>
        {
            var term = query.Text?.Trim() ?? "";
            var exact = versions.FirstOrDefault(item => Matches(item, term) &&
                (item.Id.Equals(term, StringComparison.OrdinalIgnoreCase) || item.Name.Equals(term, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) Choose(exact);
            else Render();
            return Task.CompletedTask;
        }, filter, live: true);
        filter.IsCheckedChanged += (_, _) => { onlyInstallable = filter.IsChecked == true; Render(); };
        bar.Margin = new Thickness(0, 0, 0, 12);
        bar.IsVisible = false;
        findVersion = () =>
        {
            bar.IsVisible = true;
            viewer.Offset = default;
            query.Focus();
            query.SelectAll();
        };
        escapeAction = () =>
        {
            if (!bar.IsVisible || cancelSelection != null) return false;
            query.Text = "";
            filter.IsChecked = false;
            bar.IsVisible = false;
            return true;
        };
        wrapper.Children.Add(bar);
        wrapper.Children.Add(groups);
        void Choose(Release item)
        {
            if (cancelSelection != null) return;
            if (item.Installable) { install(item.Id); return; }
            var offset = viewer.Offset;
            void Back()
            {
                cancelSelection = null;
                wrapper.Children.Clear();
                wrapper.Children.Add(bar);
                wrapper.Children.Add(groups);
                viewer.Offset = offset;
            }
            cancelSelection = Back;
            wrapper.Children.Clear();
            viewer.Offset = default;
            var back = Symbol("M14,5 L7,12 14,19", "返回版本列表", Back);
            var title = Row(back, Block(item.Channel, 36), Text(item.Name, 22, true));
            var actions = new WrapPanel();
            foreach (var action in new[] { AsyncBtn("另存为", () => SaveJar(item, false)),
                AsyncBtn("下载服务端", () => SaveJar(item, true)),
                Btn("更新日志", () => Visit("https://zh.minecraft.wiki/w/Java版" + Uri.EscapeDataString(item.Name))) })
            {
                action.Margin = new Thickness(0, 0, 8, 4);
                actions.Children.Add(action);
            }
            var card = Card(title, Hint(item.Date), Text("当前支持安装 Minecraft 1.19 至 1.21 系列正式版。此版本可以单独保存客户端或服务端文件。"), actions);
            InstallTransition(card, 50);
            wrapper.Children.Add(card);
        }
        void Render()
        {
            groups.Children.Clear();
            string term = query.Text?.Trim() ?? "";
            if (term.Length == 0)
            {
                var latest = Release.Pinned(versions.Where(item => Matches(item, term))).ToArray();
                var tiles = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
                foreach (var entry in latest) tiles.Children.Add(Latest(entry, Choose));
                bool? compact = null;
                tiles.SizeChanged += (_, e) =>
                {
                    if (latest.Length < 2 || compact == (e.NewSize.Width < 492)) return;
                    compact = e.NewSize.Width < 492;
                    tiles.ColumnDefinitions = new(compact.Value ? "*" : "*,*");
                    tiles.RowDefinitions = new(compact.Value ? "Auto,Auto" : "Auto");
                    Grid.SetRow(tiles.Children[1], compact.Value ? 1 : 0);
                    Grid.SetColumn(tiles.Children[1], compact.Value ? 0 : 1);
                };
                var search = Symbol("M15,9 A6,6 0 1 1 3,9 A6,6 0 1 1 15,9 M13,13 L21,21", "搜索版本 (Ctrl+F)", () => FindVersion());
                var directory = Symbol(Icon(Route.Instances), "更改游戏目录", () => Go(Route.Instances));
                var tools = Row(search, directory);
                foreach (var b in tools.Children) b.Height = b.Width = 27;
                var head = Pair(Badge(onlyInstallable ? "最新可安装版本" : "最新版本"), tools);
                var top = Stack(head, tiles);
                top.Spacing = 7;
                top.Margin = new Thickness(0, 0, 0, 6);
                if (latest.Length > 0) groups.Children.Add(top);
            }
            foreach (var channel in Enum.GetValues<Channel>())
            {
                var rows = versions.Where(item => item.Channel == channel && Matches(item, term)).ToArray();
                if (rows.Length == 0) continue;
                string label = channel switch
                {
                    Channel.Stable => "正式版", Channel.Preview => "预览版", Channel.Historic => "远古版", _ => "愚人节版"
                };
                groups.Children.Add(VersionGroup(label, rows, Choose, term != ""));
            }
            if (groups.Children.Count == 0) groups.Children.Add(Card(Hint("没有匹配的版本。")));
        }
        query.TextChanged += (_, _) => Render();
        Render();
        return wrapper;
    }
}
