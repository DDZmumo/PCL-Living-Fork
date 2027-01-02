// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class ResourcePages : WorkspacePage
{
    // The Mod and asset providers have different identity and selection rules. Their
    // search, command strip, filters, sorting, list geometry and paging are shared.
    internal void ResourceList(Control search, WrapPanel commands, Control[] messages,
        Control banner, WrapPanel filters, Action<int> sortChanged, Control rows, TextBlock empty, ResourcePager? pager = null)
    {
        body.Margin = new Thickness(0, 10, 0, 10);
        body.Spacing = 12;
        search.Classes.Add("resourceSearch");
        commands.Classes.Add("resourceCommands");
        commands.ItemSpacing = commands.LineSpacing = 8;
        commands.SizeChanged += (_, _) => SizeResourceCommands(commands);
        var tools = Stack([search, commands, .. messages]);
        tools.Spacing = 10;
        filters.ItemSpacing = 6;
        filters.LineSpacing = 2;
        var title = ResourceSort(filters, sortChanged);
        var list = Stack(title, rows, EmptyResource(empty));
        list.Spacing = 3;
        if (pager != null) list.Children.Add(pager.Panel);
        static GlassPanel Plate(Control child) => new()
        {
            Padding = new Thickness(12.5), CornerRadius = new CornerRadius(14), Child = child
        };
        body.Children.AddRange([Plate(tools), banner, Plate(list)]);
    }

    private static StackPanel ResourceLabel(string icon, TextBlock text, int size = 14, int gap = 6)
    {
        var glyph = Glyph(icon);
        glyph.Margin = default;
        glyph.Width = glyph.Height = size;
        var row = Row(glyph, text);
        row.Spacing = gap;
        return row;
    }

    // Keep the glyph and the message in the same layout slot. A hidden glyph
    // must not add an extra StackPanel gap to a populated or paged list.
    internal Control EmptyResource(TextBlock message)
    {
        var glyph = new ResourceEmptyGlyph();
        message.MaxWidth = 420;
        message.TextAlignment = TextAlignment.Center;
        message.TextWrapping = TextWrapping.Wrap;
        message.FontSize = 14;
        message.Margin = new Thickness(0, 12, 0, 0);
        message.HorizontalAlignment = HorizontalAlignment.Stretch;
        var content = Stack(glyph, message);
        content.Margin = new Thickness(4, 2, 4, 0);
        content.Spacing = 0;
        content.IsVisible = message.IsVisible;
        message.PropertyChanged += (_, e) =>
        {
            if (e.Property != Control.IsVisibleProperty) return;
            content.IsVisible = message.IsVisible;
            glyph.Show(content.IsVisible);
        };
        return content;
    }

    internal static Button ResourceCommand(WrapPanel panel, Button button, string icon, bool leading = false)
    {
        string name = (string)button.Content!;
        var label = SingleLine(name, 13.5, leading);
        var line = ResourceLabel(icon, label, 15, 7);
        button.Content = line;
        button.Classes.Set("emphasis", leading);
        button.Classes.Remove("primary");
        button.Height = 34;
        button.MinWidth = 0;
        button.Padding = new Thickness(14, 0);
        line.Children[0].IsVisible = leading;
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        panel.Children.Add(button);
        return button;
    }

    internal Button ResourceCheckUpdates(WrapPanel panel, Func<ResourcePlatforms, Task> check)
    {
        // Configuring a catalog key does not authorize sending local fingerprints.
        // Pick one source for this request, with no implicit cross-provider fallback.
        bool choose = Catalog.CurseForgeAvailable;
        void Run(ResourcePlatforms provider) => _ = Guard(() => check(provider));
        var button = Symbol(Filled(LegacyBaseIcons.IconButtonRefresh), "检查更新", () =>
        {
            if (!choose) Run(ResourcePlatforms.Modrinth);
        });
        button.Classes.Add("resourceRefresh");
        button.Width = button.Height = 34;
        if (choose)
        {
            var menu = new MenuFlyout();
            void Add(ResourcePlatforms source, string label)
            {
                var option = new MenuItem { Header = label };
                option.Click += (_, _) => Run(source);
                menu.Items.Add(option);
            }
            Add(ResourcePlatforms.Modrinth, "Modrinth · 发送文件哈希和游戏版本");
            Add(ResourcePlatforms.CurseForge, "CurseForge · 发送文件指纹和游戏版本");
            button.Flyout = menu;
        }
        ToolTip.SetTip(button, choose ? "检查更新 · 选择本次查询的平台，跳过已锁定资源" :
            "检查更新 · 仅向 Modrinth 提交未锁定资源的文件哈希和游戏版本");
        panel.Children.Add(button);
        return button;
    }

    internal static void SizeResourceCommands(WrapPanel panel)
    {
        if (panel.Bounds.Width <= 0) return;
        var buttons = panel.Children.OfType<Button>().Where(b => b.IsVisible && !b.Classes.Contains("resourceRefresh")).ToArray();
        if (buttons.Length == 0) return;
        // WPF measures labels with 8 DIP padding, shares up to 12 extra DIP
        // per command and changes the entire row to icons at one breakpoint.
        const int gap = 8;
        bool refresh = panel.Children.Any(b => b.IsVisible && b.Classes.Contains("resourceRefresh"));
        int count = buttons.Length + (refresh ? 1 : 0);
        double room = panel.Bounds.Width - gap * (count - 1) - (refresh ? 34 : 0);
        double width = 0;
        foreach (var button in buttons)
        {
            var line = (StackPanel)button.Content!;
            line.Children[1].IsVisible = true;
            line.Children[1].Measure(Size.Infinity);
            width += Math.Ceiling(line.Children[1].DesiredSize.Width) + 18 + (button.Classes.Contains("emphasis") ? 22 : 0);
        }
        double padding = 8 + Math.Clamp(Math.Floor((room - width) / (2 * buttons.Length)), 0, 6);
        bool compact = width > room;
        double iconRoom = panel.Bounds.Width - (refresh ? 34 : 0);
        panel.ItemSpacing = compact ? Math.Clamp(Math.Floor((iconRoom - 24 * buttons.Length) /
            Math.Max(1, count - 1)), 0, gap) : gap;
        double iconSize = Math.Clamp(Math.Floor((iconRoom - (count - 1) * panel.ItemSpacing) / buttons.Length), 20, 36);
        foreach (var button in buttons)
        {
            var line = (StackPanel)button.Content!;
            line.Children[0].IsVisible = compact || button.Classes.Contains("emphasis");
            line.Children[1].IsVisible = !compact;
            button.Width = compact ? iconSize : double.NaN;
            button.Padding = compact ? default : new Thickness(padding, 0);
        }
    }

    internal Button ResourceFilter(WrapPanel tabs, string icon, Action activate)
    {
        var button = Btn("", activate);
        button.Classes.Clear();
        button.Classes.Add("segment");
        button.Classes.Add("resourceFilter");
        button.Height = 30;
        button.CornerRadius = new CornerRadius(10);
        button.Padding = new Thickness(10, 0);
        button.Content = ResourceLabel(icon, SingleLine("", 13));
        tabs.Children.Add(button);
        return button;
    }

    internal static void SetResourceFilter(Button button, string label, bool current, bool show)
    {
        var line = (StackPanel)button.Content!;
        ((TextBlock)line.Children[1]).Text = label;
        AutomationProperties.SetName(button, label);
        button.Classes.Set("activeSegment", current);
        button.IsVisible = show || current;
    }

    internal Grid ResourceSort(WrapPanel filters, Action<int> changed, bool worlds = false)
    {
        const string down = "F0 M3 15L0 12L1.4 10.6L2 11.2V1H4V11.2L4.6 10.6L6 12Z M8 2H16V4H8Z M8 7H14V9H8Z M8 12H12V14H8Z";
        const string up = "F0 M3 1L0 4L1.4 5.4L2 4.8V15H4V4.8L4.6 5.4L6 4Z M8 2H12V4H8Z M8 7H14V9H8Z M8 12H16V14H8Z";
        string[] titles = [worlds ? "最后游玩 · 倒序" : "添加时间 · 倒序",
            worlds ? "最后游玩 · 正序" : "添加时间 · 正序", "文件名 · A→Z", "文件名 · Z→A"];
        string Arrow(int mode) => mode is 0 or 3 ? down : up;
        int sort = 0;
        var menu = new ContextMenu { Classes = { "folderMenu", "choiceMenu" }, Placement = PlacementMode.Bottom };
        Button button = null!;
        button = Btn("排序", () => menu.Open(button));
        button.Classes.Add("resourceSort");
        button.ContextMenu = menu;
        button.VerticalAlignment = VerticalAlignment.Top;
        var header = Pair(filters, button);
        header.ColumnSpacing = 8;
        header.MinHeight = 34;
        MenuItem[] options = [];
        void Update()
        {
            for (int i = 0; i < options.Length; i++) options[i].IsChecked = i == sort;
            string text = LauncherText.Get(titles[sort]);
            double width = header.Bounds.Width;
            bool compact = width is > 0 and < 570;
            button.MinWidth = width >= 420 ? 88 : 0;
            var label = SingleLine(text);
            label.IsVisible = !compact;
            button.Content = ResourceLabel(Arrow(sort), label, 16, 8);
            button.Padding = new Thickness(compact ? 8 : 16, 0);
            ToolTip.SetTip(button, text);
            AutomationProperties.SetName(button, text);
        }
        options = titles.Select((text, index) => Menu(text, Arrow(index), () =>
        {
            sort = index;
            Update();
            changed(index);
            return Task.CompletedTask;
        })).ToArray();
        menu.ItemsSource = options;
        header.SizeChanged += (_, e) =>
        {
            static int Layout(double width) => width switch { < 420 => 0, < 570 => 1, _ => 2 };
            if (Layout(e.NewSize.Width) != Layout(e.PreviousSize.Width) || e.PreviousSize.Width == 0) Update();
        };
        Update();
        return header;
    }

    internal static CheckBox ResourceCheck(string name)
    {
        var check = new CheckBox { Classes = { "resourceRowCheck" }, Width = 28, Height = 44,
            Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(check, "选择 " + name);
        return check;
    }

    internal static Border ResourceDivider(bool screenshot = false)
    {
        var line = Divider();
        line.Height = .7;
        line.Margin = new Thickness(screenshot ? 144 : 76, 0, 8, 0);
        line.VerticalAlignment = VerticalAlignment.Bottom;
        line.IsHitTestVisible = false;
        return line;
    }

    internal void ResourceUpdateBanner(GlassPanel banner, TextBlock count, Button update, Action view, Action dismiss)
    {
        var close = Symbol(Filled(LegacyBaseIcons.IconButtonCross), "关闭", dismiss);
        close.Width = close.Height = 24;
        var details = Btn("查看", view);
        update.Classes.Add("emphasis");
        foreach (var b in new[] { details, update })
        {
            b.Padding = new Thickness(9, 0);
            b.MinHeight = b.Height = 30;
        }
        var icon = Glyph(Filled(LegacyBaseIcons.IconButtonArrowUp));
        icon.Margin = default;
        icon.Width = icon.Height = 22;
        banner.Padding = new Thickness(12, 7);
        banner.Child = Pair(Leading(icon, count, 9), Row(details, update, close));
    }

    // Reuse one dock for the lifetime of the list. Recreating controls on every
    // checkbox change would lose keyboard focus and restart the entrance motion.
    internal sealed class ResourceDock
    {
        private readonly WorkspacePage host;
        private readonly GlassPanel plate = new()
        {
            Classes = { "resourceSelection" }, Padding = new Thickness(6, 5), IsVisible = false,
            CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(6, 0, 6, 18),
            RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative)
        };
        private readonly StackPanel buttons;
        private readonly Border badge, dot;
        private readonly TextBlock count = SingleLine("", 12.5, true);
        private readonly List<(Button Command, TextBlock Caption)> commands = [];
        private readonly Motion motion;
        private readonly Grid pane;
        private readonly StackPanel body;
        private readonly Thickness restingMargin;
        private readonly string unit;
        private int total;
        private (int Total, int Commands, double Room) lastFit;

        internal ResourceDock(WorkspacePage host, string unit = "文件")
        {
            this.host = host;
            pane = host.documentHost;
            body = host.body;
            restingMargin = body.Margin;
            this.unit = unit;
            dot = Surface(new Border(), "Action", 4, false);
            dot.Width = dot.Height = 6;
            dot.VerticalAlignment = VerticalAlignment.Center;
            badge = Surface(Row(dot, count), "Picked", 9, false);
            badge.Height = 32;
            badge.Padding = new Thickness(10, 0);
            buttons = Row(badge);
            buttons.Spacing = 0;
            Rule();
            plate.Child = buttons;
            pane.Children.Add(plate);
            var pose = new Pose(plate);
            motion = new Motion(plate, 0, .24, .86, value =>
            {
                pose.Apply(value, 12 * (1 - value), .96 + .04 * value);
                if (value <= 0 && total == 0)
                {
                    plate.IsVisible = false;
                    Clearance();
                }
            });
            plate.SizeChanged += (_, _) => Clearance();
            pane.SizeChanged += (_, _) => { if (total != 0) Fit(); };
            motion.To(0, true);
        }

        private void Clearance() => body.Margin = plate.IsVisible
            ? new Thickness(restingMargin.Left, restingMargin.Top, restingMargin.Right,
                Math.Max(restingMargin.Bottom, plate.Bounds.Height + 24))
            : restingMargin;

        private void Rule()
        {
            var line = Divider();
            line.Width = 1;
            line.Height = 16;
            line.VerticalAlignment = VerticalAlignment.Center;
            line.Margin = new Thickness(3, 0);
            buttons.Children.Add(line);
        }

        internal Button Command(string name, string icon, Func<Task> invoke)
        {
            var command = host.AsyncBtn(name, invoke);
            command.Classes.Clear();
            command.Height = 32;
            command.Background = Avalonia.Media.Brushes.Transparent;
            var text = SingleLine(name, 13);
            command.Content = ResourceLabel(icon, text, 15);
            AutomationProperties.SetName(command, LauncherText.Get(name));
            ToolTip.SetTip(command, LauncherText.Get(name));
            commands.Add((command, text));
            buttons.Children.Add(command);
            return command;
        }

        internal void Finish(Func<Task> delete, Action clear)
        {
            var remove = Command("删除", Filled(LegacyBaseIcons.IconButtonDelete), delete);
            remove.Bind(Button.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
            Cancel(clear);
        }

        internal void Cancel(Action clear)
        {
            Rule();
            Command("取消选择", Filled(LegacyBaseIcons.IconButtonCross), () => { clear(); return Task.CompletedTask; });
        }

        private void Fit()
        {
            // Measure all three densities against the actual pane, including
            // the translated count, separators and both lock actions.
            string summary = $"已选择 {total} 个{unit}";
            ToolTip.SetTip(badge, summary);
            var room = Math.Max(0, pane.Bounds.Width - plate.Margin.Left - plate.Margin.Right -
                plate.Padding.Left - plate.Padding.Right);
            int visibility = 0;
            for (int i = 0; i < commands.Count; i++)
                if (commands[i].Command.IsVisible) visibility |= 1 << i;
            if (lastFit == (total, visibility, room)) return;
            lastFit = (total, visibility, room);
            int active = 0;
            count.Text = summary;
            dot.IsVisible = true;
            badge.Padding = new Thickness(10, 0, 11, 0);
            foreach (var (command, caption) in commands)
            {
                if (!command.IsVisible) continue;
                active++;
                caption.IsVisible = true;
                command.Width = double.NaN;
                command.Margin = new Thickness(2, 0);
                command.Padding = new Thickness(9, 0, 10, 0);
            }
            buttons.Measure(Size.Infinity);
            if (buttons.DesiredSize.Width <= room) return;
            foreach (var (command, _) in commands)
            {
                command.Padding = new Thickness(5, 0);
                command.Margin = new Thickness(1, 0);
            }
            buttons.Measure(Size.Infinity);
            if (buttons.DesiredSize.Width <= room) return;
            dot.IsVisible = false;
            count.Text = total.ToString();
            badge.Padding = new Thickness(4, 0);
            foreach (var (command, caption) in commands)
            {
                command.Width = 30;
                command.Margin = command.Padding = default;
                caption.IsVisible = false;
            }
            buttons.Measure(Size.Infinity);
            if (buttons.DesiredSize.Width <= room || active == 0) return;
            double squeezed = Math.Max(20, 30 + Math.Floor((room - buttons.DesiredSize.Width) / active));
            foreach (var (button, _) in commands) button.Width = squeezed;
        }

        internal void Show(int selected, bool snap = false)
        {
            bool wasOpen = total > 0;
            total = selected;
            bool open = total > 0;
            if (open) Fit();
            if (open == wasOpen) return;
            if (open) plate.IsVisible = true;
            plate.IsHitTestVisible = plate.IsEnabled = open;
            motion.To(open ? 1 : 0, snap || !host.ResourceMotion);
            Clearance();
        }
    }

    internal sealed class ResourcePager
    {
        private static readonly int[] Sizes = [15, 30, 40, 60, 80, 0];
        private readonly Button first, prev, next;
        private readonly TextBlock label = SingleLine("");
        private int page, size;
        internal int Offset => page * size;
        internal WrapPanel Panel { get; }

        internal ResourcePager(WorkspacePage host, Action refresh, bool independent = false)
        {
            size = independent ? 15 : Sizes.Contains(host.Data.LocalResourcePageSize) ? host.Data.LocalResourcePageSize : 30;
            var picker = new ComboBox { Width = 106, FontSize = 13, Padding = new Thickness(10, 0, 29, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                ItemsSource = Sizes.Select(n => n == 0 ? LauncherText.Get("全部") : $"{n} 条/页").ToArray(),
                SelectedIndex = Array.IndexOf(Sizes, size), Classes = { "resourcePageSize" } };
            AutomationProperties.SetName(picker, LauncherText.Get("每页条数"));
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex < 0 || Sizes[picker.SelectedIndex] == size) return;
                int first = Offset;
                size = Sizes[picker.SelectedIndex];
                page = size == 0 ? 0 : first / size;
                if (!independent)
                {
                    host.Data.LocalResourcePageSize = size;
                    host.vm.Save();
                }
                refresh();
            };
            Button Step(string icon, string name, Action navigate)
            {
                var button = host.Symbol(icon, LauncherText.Get(name), navigate);
                button.Width = 38;
                button.Height = 34;
                button.Padding = default;
                if (button.Content is Control mark) mark.Width = mark.Height = 14;
                return button;
            }
            first = Step("M8,2 L3,8 8,14 M14,2 L9,8 14,14", "第一页", () => { page = 0; refresh(); });
            prev = Step("M10,2 L4,8 10,14", "上一页", () => { page--; refresh(); });
            next = Step("M5,2 L11,8 5,14", "下一页", () => { page++; refresh(); });
            label.MinWidth = 34;
            label.TextAlignment = TextAlignment.Center;
            picker.Margin = new Thickness(0, 0, 10, 0);
            Panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 10, 4, 8) };
            Panel.Children.AddRange([picker, first, prev, label, next]);
        }

        internal T[] Slice<T>(T[] all, bool reset)
        {
            int pages = size > 0 ? Math.Max(1, (all.Length + size - 1) / size) : 1;
            page = reset ? 0 : Math.Clamp(page, 0, pages - 1);
            Panel.IsVisible = all.Length > 0;
            first.IsVisible = prev.IsVisible = next.IsVisible = label.IsVisible = pages > 1;
            first.IsEnabled = page > 1;
            prev.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pages;
            label.Text = (page + 1).ToString();
            ToolTip.SetTip(label, $"{page + 1} / {pages}");
            return pages == 1 ? all : all[Offset..Math.Min(Offset + size, all.Length)];
        }
    }
}
