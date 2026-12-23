// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PCLCS;

// The shells own their controls. Keep the draft, navigation and unlock behaviour shared.
public abstract class PackPolicyPanel {
    protected enum CommandTone { Normal, Primary, Caution }
    protected abstract FrameworkElement ActionButton(string caption, Action click, CommandTone tone = CommandTone.Normal);
    protected abstract FrameworkElement Warning(string message);
    protected abstract FrameworkElement Heading(string title);
    protected abstract Panel AddCard(Panel parent);
    protected abstract void AddRow(Panel rows, string title, FrameworkElement value);

    protected virtual bool CompactEditor => false;
    protected sealed record RuleSelection(FrameworkElement Control, Func<int> Read, Action<int> Select);
    protected virtual RuleSelection CreateRuleSelector(string[] labels, int initial, Action changed) {
        var box = Styled(new ComboBox { ItemsSource = labels, SelectedIndex = initial }, "ComboBox");
        box.SelectionChanged += (_, _) => changed();
        return new(box, () => box.SelectedIndex, index => box.SelectedIndex = index);
    }

    protected virtual Action<bool> AddCategory(Panel nav, string name, Action select) {
        var tab = Styled(new Button { Content = CategoryLabel(name), HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = 38, Padding = new Thickness(17, 0, 0, 0) }, "RowButton");
        System.Windows.Automation.AutomationProperties.SetName(tab, name);
        tab.Click += (_, _) => select();
        var marker = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 0, 0, 0), IsHitTestVisible = false };
        marker.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        var item = new Grid { Margin = new Thickness(0, 1, 0, 1), Children = { tab, marker } };
        nav.Children.Add(item);
        return selected => {
            tab.SetResourceReference(Control.BackgroundProperty, selected ? "GlassPresentationSelected" : "GlassPresentationPopup");
            tab.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            marker.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
        };
    }

    private static readonly DependencyProperty WasEnabled = DependencyProperty.RegisterAttached(
        "WasEnabled", typeof(bool?), typeof(PackPolicyPanel), new PropertyMetadata(null));
    public static void ApplySetting(FrameworkElement control, string? key) {
        if (PackGuard.ProtectsSetting(key)) {
            if (control.GetValue(WasEnabled) is null) control.SetValue(WasEnabled, control.IsEnabled);
            control.SetCurrentValue(UIElement.IsEnabledProperty, false);
        } else if (control.GetValue(WasEnabled) is bool enabled) {
            control.ClearValue(WasEnabled);
            control.SetCurrentValue(UIElement.IsEnabledProperty, enabled);
        }
    }

    private static string Label(PackAccess value) => value switch {
        PackAccess.Allow => "允许", PackAccess.Warn => "修改前提醒", PackAccess.Hidden => "隐藏",
        PackAccess.ReadOnly => "只读", PackAccess.Disabled => "禁用", PackAccess.Preview => "仅预览",
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    private static T Styled<T>(T control, string name) where T : FrameworkElement {
        control.SetResourceReference(FrameworkElement.StyleProperty, "GlassPresentation" + name);
        return control;
    }

    protected static TextBlock Text(string label, double size = 14, string brush = "Text", bool bold = false) {
        var text = new TextBlock {
            Text = label, TextWrapping = TextWrapping.Wrap, FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentation" + brush);
        return text;
    }

    private DockPanel Create(string title, string description, out StackPanel root) {
        root = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var header = new DockPanel();
        header.Children.Add(Heading(title));
        root.Children.Add(header);
        var sub = Text(description, 13, "Secondary");
        sub.Margin = new Thickness(0, 6, 0, 15);
        root.Children.Add(sub);
        return header;
    }

    private static void AddAction(DockPanel header, FrameworkElement button) {
        button.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        header.Children.Insert(0, button);
    }

    private static readonly Dictionary<string, string> Descriptions = new() {
        ["界面导航"] = "隐藏入口不会禁止相关操作。需要保护内容时，请单独设置修改权限。",
        ["游戏版本"] = "控制实例的添加与切换。选择只读可保留整合包使用的 Minecraft 版本。",
        ["组件管理"] = "限制手动更换 Forge、Fabric 等加载器和组件，避免与已有模组不兼容。",
        ["模组管理"] = "选择“修改前提醒”时，玩家确认风险后仍可继续操作。",
        ["游戏资源"] = "只读限制启动器内的操作，游戏本身仍可正常读写存档。",
        ["启动设置"] = "建议允许玩家根据自己的电脑选择 Java 和分配内存。",
        ["实例管理"] = "分别控制实例副本、文件导出、删除以及从还原点恢复。",
        ["整包更新"] = "仅预览可查看文件和组件的变化，不会将更新应用到实例。",
        ["启动器设置"] = "保留整合包的外观。个性化入口是否可见在“界面导航”中设置。"
    };

    private static StackPanel CategoryLabel(string group) {
        // Segoe MDL2 Assets is available on both Windows 10 and 11.
        string glyph = group switch {
            "界面导航" => "\uE700", "游戏版本" => "\uE7FC", "组件管理" => "\uE74C",
            "模组管理" => "\uECAA", "游戏资源" => "\uE838", "启动设置" => "\uE768",
            "实例管理" => "\uE8A9", "整包更新" => "\uE895", _ => "\uE713"
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Text(glyph, 15);
        icon.FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
        icon.Margin = new Thickness(0, 0, 11, 0);
        panel.Children.Add(icon);
        panel.Children.Add(Text(group));
        return panel;
    }

    // Keep the preset in sync with the expanded editor. Cancel restores the initial snapshot.
    public FrameworkElement Editor(ModpackPolicy source, Action<ModpackPolicy> changed, Action close) {
        var header = Create(CompactEditor ? "玩家权限" : "整合包限制",
            CompactEditor ? "选择要调整的分类。取消会撤销本次修改。" : "修改会立即用于本次导出。要复用这些规则，请在“高级选项”中保存配置。", out var root);
        var picker = Styled(new ComboBox { Visibility = Visibility.Collapsed,
            ItemsSource = ModpackPolicy.Rules.Select(x => x.Group).Distinct().ToList(), SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 10) }, "ComboBox");
        System.Windows.Automation.AutomationProperties.SetName(picker, "规则分类");
        root.Children.Add(picker);
        var main = new DockPanel();
        root.Children.Add(main);
        Panel nav = CompactEditor
            ? new UniformGrid { Columns = 5, Margin = new Thickness(0, 0, 0, 4) }
            : new StackPanel { Width = 148, Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(nav, CompactEditor ? Dock.Top : Dock.Left);
        main.Children.Add(nav);
        root.SizeChanged += (_, _) => {
            bool narrow = root.ActualWidth < 570;
            nav.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            picker.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        };
        var pages = new Grid();
        main.Children.Add(pages);

        bool refreshing = true;
        var choices = new Dictionary<PackRule, RuleSelection>();
        var tabs = new List<(Action<bool> SetActive, StackPanel Page)>();
        var protect = Styled(new CheckBox { Content = "允许整包更新修改受保护内容" }, "CheckBox");
        void SelectGroup(int index) {
            for (int i = 0; i < tabs.Count; ++i) {
                var (setActive, page) = tabs[i];
                bool selected = i == index;
                setActive(selected);
                page.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        foreach (var group in ModpackPolicy.Rules.GroupBy(rule => rule.Group)) {
            int index = tabs.Count;
            var setActive = AddCategory(nav, group.Key, () => picker.SelectedIndex = index);
            var body = new StackPanel { Margin = new Thickness(0, 2, 5, 0) };
            tabs.Add((setActive, body));
            pages.Children.Add(body);
            if (!CompactEditor) {
                var heading = Heading(group.Key);
                heading.SetBinding(UIElement.VisibilityProperty,
                    new System.Windows.Data.Binding(nameof(nav.Visibility)) { Source = nav });
                body.Children.Add(heading);
            }
            var help = Text(Descriptions[group.Key], 13, "Secondary");
            help.Margin = new Thickness(0, 6, 0, 14);
            body.Children.Add(help);
            var rows = AddCard(body);
            foreach (var rule in group) {
                bool navigation = CompactEditor && rule.Choices.Contains(PackAccess.Hidden);
                var labels = rule.Choices.Select(value => navigation && value == PackAccess.Allow ? "显示" : Label(value)).ToArray();
                var choice = CreateRuleSelector(labels, rule.Choices.ToList().IndexOf(source[rule.Feature]), Commit);
                System.Windows.Automation.AutomationProperties.SetName(choice.Control, rule.Title);
                choices.Add(rule, choice);
                AddRow(rows, rule.Title, choice.Control);
                if (rule.Feature == PackFeature.LocalUpdate) {
                    protect.Margin = new Thickness(0, 15, 0, 6);
                    body.Children.Add(protect);
                    body.Children.Add(Text("至少允许一种更新方式后可选。此授权适用于所有允许的更新来源，包括玩家选择的本地文件或自行填写的项目地址。", 13, "Secondary"));
                }
            }
        }
        picker.SelectionChanged += (_, _) => SelectGroup(picker.SelectedIndex);
        SelectGroup(0);
        void Refresh() {
            protect.IsEnabled = choices.Any(x => (x.Key.Feature is PackFeature.OnlineUpdate or PackFeature.LocalUpdate)
                && x.Value.Read() >= 0 && x.Key.Choices[x.Value.Read()] == PackAccess.Allow);
            if (!protect.IsEnabled) protect.IsChecked = false;
        }
        void Commit() {
            if (refreshing || choices.Values.Any(box => box.Read() < 0)) return;
            refreshing = true;
            try {
                Refresh();
                var result = new ModpackPolicy { UpdateProtected = protect.IsChecked == true };
                foreach (var pair in choices) result[pair.Key.Feature] = pair.Key.Choices[pair.Value.Read()];
                changed(result);
            } finally { refreshing = false; }
        }
        protect.IsChecked = source.UpdateProtected;
        Refresh();
        refreshing = false;
        protect.Checked += (_, _) => Commit();
        protect.Unchecked += (_, _) => Commit();
        AddAction(header, ActionButton("恢复推荐", () => {
            refreshing = true;
            try {
                foreach (var pair in choices) pair.Value.Select(pair.Key.Choices.ToList().IndexOf(pair.Key.Default));
                protect.IsChecked = false;
            } finally { refreshing = false; }
            Commit();
        }));
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        AddAction(footer, ActionButton("取消", () => { changed(source); close(); }));
        AddAction(footer, ActionButton("完成", close, CommandTone.Primary));
        root.Children.Add(footer);
        return root;
    }

    public FrameworkElement Restrictions(ModpackPolicy? policy, Action close, Action<bool>? confirm, Action? openPersonalization = null) {
        bool detailsOnly = confirm is null;
        var header = Create(detailsOnly ? "当前限制" : "解除整合包模式", "这些规则适用于此启动器中的所有实例。", out var body);
        AddAction(header, ActionButton(detailsOnly ? "收起" : "取消", close));
        var remember = Styled(new CheckBox { Content = "记住我的选择，下次启动时保持解锁" }, "CheckBox");
        if (!detailsOnly) {
            body.Children.Add(Warning("建议先备份存档。修改版本、加载器或模组可能导致启动失败或存档异常，影响整合包的游玩体验。"));
            remember.Margin = new Thickness(0, 14, 0, 5);
            body.Children.Add(remember);
            body.Children.Add(Text("默认只解锁本次运行。重新开启限制不会撤销已经完成的修改。", 13, "Secondary"));
        }
        if (policy is null) {
            var legacy = Text("此整合包使用旧版规则，精简导航并限制版本修改。");
            legacy.Margin = new Thickness(0, 16, 0, 0);
            body.Children.Add(legacy);
        } else {
            if (!detailsOnly) {
                var heading = Heading("将解除的限制");
                heading.Margin = new Thickness(0, 18, 0, 9);
                body.Children.Add(heading);
            }
            var rows = AddCard(body);
            foreach (var group in ModpackPolicy.Rules.Where(r => policy[r.Feature] != PackAccess.Allow)
                         .GroupBy(r => (r.Group, Access: policy[r.Feature]))) {
                string names = group.Key.Group == "模组管理" ? "模组管理" : string.Join("、", group.Select(r => r.Title));
                AddRow(rows, names, Text(Label(group.Key.Access), 13, "Secondary", true));
            }
            if (policy.CanApply) AddRow(rows, "整包更新修改受保护内容",
                Text(policy.UpdateProtected ? "允许" : "禁止", 13, "Secondary", true));
            if (rows.Children.Count == 0) rows.Children.Add(Text("未额外限制功能。"));
        }
        if (detailsOnly && openPersonalization is not null && policy is not null &&
            policy[PackFeature.Personalization] == PackAccess.Hidden &&
            new[] { PackFeature.Theme, PackFeature.Home, PackFeature.Background, PackFeature.Custom }.Any(f => !policy.Locked(f))) {
            var settings = ActionButton("打开可用的个性化设置", openPersonalization);
            settings.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(settings);
        }
        if (confirm is not null) {
            var accept = ActionButton("我已了解风险，解除限制", () => {
                close();
                confirm(remember.IsChecked == true);
            }, CommandTone.Caution);
            accept.HorizontalAlignment = HorizontalAlignment.Right;
            accept.Margin = new Thickness(0, 14, 0, 0);
            body.Children.Add(accept);
        }
        return body;
    }
}
