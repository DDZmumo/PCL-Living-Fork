// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    private ComboBox PersonalPolicy(GameSettings local, Action? refresh = null)
    {
        var choices = new[] { "跟随全局设置", "不同步，保留此版本的个人设置" };
        var combo = Combo(choices, choices[local.PersonalIndependent ? 1 : 0]);
        combo.IsEnabled = !vm.Running && !vm.Working;
        var page = Token;
        combo.SelectionChanged += (_, _) =>
        {
            var previous = local.PersonalIndependent;
            if (combo.SelectedIndex < 0 || previous == (combo.SelectedIndex == 1) || page.IsCancellationRequested) return;
            if (!vm.Running && !vm.Working)
            {
                local.PersonalIndependent = !previous;
                if (vm.TrySave()) { refresh?.Invoke(); return; }
                local.PersonalIndependent = previous;
            }
            combo.SelectedIndex = previous ? 1 : 0;
        };
        return combo;
    }

    private void PersonalOptionsPage(Instance? destination)
    {
        bool instance = destination != null;
        var token = Token;
        var game = destination ?? (vm.Selected is { HasDataDirectory: true } selectedGame ? selectedGame : null);
        var local = game == null ? null : Data.For(game);
        var store = new DesktopPersonalSettings(Data, game);
        var profile = store.Profile();
        var preview = game == null ? new PersonalOptionsPreview() : store.Preview();
        var saved = profile["values"] as JObject ?? new JObject();
        var edited = instance ? preview.Current : saved;
        var drafts = new Dictionary<string, PersonalOptionEdit>();
        var excluded = new HashSet<string>(Data.PersonalExcluded ?? [], StringComparer.Ordinal);
        bool enabled = Data.PersonalSync;
        bool Independent() => local?.PersonalIndependent == true;
        bool Dirty() => drafts.Count > 0 || enabled != Data.PersonalSync || !excluded.SetEquals(Data.PersonalExcluded ?? []);
        bool Selected(PersonalOptionDefinition option) => !excluded.Contains(option.Key);
        bool Idle() => !vm.Running && !vm.Working;
        void Check()
        {
            token.ThrowIfCancellationRequested();
            Pages.Layout.RequireIdle();
            if (game != null && !ReferenceEquals(game, vm.Selected)) throw new IOException("实例已切换，请重新操作。");
        }
        var status = Hint("");
        var summary = Text("", 12.5);
        var description = Hint("");
        var save = Btn(instance ? "保存此版本个人设置" : "保存全局设置", () =>
        {
            Check();
            if (instance && !Independent()) throw new IOException("请选择不同步后再保存。");
            store.Edit(drafts.Values, !instance);
            if (!instance)
            {
                Data.PersonalSync = enabled;
                Data.PersonalExcluded = excluded;
                if (!vm.TrySave()) return;
            }
            vm.Redraw();
            vm.Notify(instance ? "此版本个人设置已保存。" : "全局设置已保存。");
        });
        var import = AsyncBtn("从当前版本导入全局设置", async () =>
        {
            Check();
            if (game == null || !await vm.Confirm("导入全局基础设置",
                $"从 {game.Id} 导入基础设置到全局方案，并开启个人同步？其他版本将在下次启动时应用。继续会替换尚未保存的修改。")) return;
            Check();
            store.Import();
            Data.PersonalSync = true;
            if (!vm.TrySave()) return;
            vm.Redraw();
            vm.Notify("个人方案已导入，同步已开启。");
        }, true);
        import.IsVisible = !instance;
        import.IsEnabled = Idle() && preview.HasFile && preview.Current.Properties().Any(v => PersonalOptionsCatalog.Contains(v.Name));
        var discard = Btn("刷新", vm.Redraw);
        Button Transfer(bool writeBack) => AsyncBtn(writeBack ? "回写到全局" : "从全局同步", async () =>
        {
            Check();
            if (!Independent() || Dirty()) throw new IOException("请先保存或放弃未保存的修改，再同步。");
            if (!await vm.Confirm(writeBack ? "回写到全局" : "从全局同步",
                $"将更新 {preview.Changed.Count} 项设置，此版本将恢复跟随全局设置。")) return;
            Check();
            store.Transfer(preview, writeBack);
            local!.PersonalIndependent = false;
            if (!vm.TrySave()) { local.PersonalIndependent = true; return; }
            vm.Redraw();
            vm.Notify("本实例已恢复跟随全局设置。");
        });
        var writeBack = Transfer(true);
        var sync = Transfer(false);
        var buttons = new WrapPanel();
        foreach (var button in new[] { import, save, writeBack, sync, discard })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            buttons.Children.Add(button);
        }
        void RefreshStatus()
        {
            bool dirty = Dirty();
            var selected = PersonalOptionsCatalog.Items.Where(Selected).ToArray();
            int stored = selected.Count(v => saved[v.Key] != null);
            int applicable = selected.Count(v => saved[v.Key] != null && preview.Current[v.Key] != null);
            summary.Text = instance ? $"已选 {selected.Length} 项 · 方案有值 {stored} 项 · 本版本可用 {applicable} 项" :
                $"全局方案 {saved.Properties().Count(v => PersonalOptionsCatalog.Contains(v.Name))} 项基础设置";
            if (DateTime.TryParse((string?)profile["updatedUtc"], out var when)) summary.Text += $"   更新于 {when.ToLocalTime():yyyy-MM-dd HH:mm}";
            description.Text = !instance ? "右侧编辑共用方案，保存后供参与同步的版本在启动时使用。" :
                Independent() ? "本实例保留独立设置。回写或同步后将重新跟随全局。" :
                "游戏中修改已同步项目后，本实例会自动切换为独立设置。";
            status.Text = dirty ? !instance ? "全局设置有未保存修改，请点击“保存全局设置”。" :
                Independent() ? "此版本有未保存修改，请点击“保存此版本个人设置”。" : "有未保存修改。请选择不同步后保存，或放弃修改。" :
                !instance ? saved.Count == 0 ? "尚未建立全局设置，请从已运行过的版本导入。" :
                    enabled ? "个人同步已开启，各版本将在启动前应用共用设置。" : "全局设置已保存，个人同步当前已关闭。" :
                !enabled ? "全局同步已关闭。导入并开启后，其他版本将在下次启动时应用。" :
                Independent() ? "此版本已单独关闭同步，其他版本不受影响。" :
                !preview.HasProfile ? "尚未建立个人方案，请先从一个已运行过的版本导入。" :
                !preview.HasFile ? "此版本尚未生成游戏设置。" :
                applicable == 0 ? "此版本未提供所选的基础项目，暂不应用。" :
                preview.Changed.Count == 0 ? "此版本的所选设置已与个人方案一致。" :
                    $"下次启动将应用 {preview.Changed.Count} 项全局设置。";
            writeBack.IsVisible = sync.IsVisible = instance && Independent();
            writeBack.IsEnabled = sync.IsEnabled = Idle() && !dirty && applicable > 0;
            discard.Content = dirty ? "放弃修改" : "刷新";
            save.IsEnabled = Idle() && dirty && (!instance || Independent() && preview.HasFile);
        }
        var toggle = new ToggleButton { Classes = { "switch" }, IsChecked = enabled, IsVisible = !instance, IsEnabled = Idle() };
        AutomationProperties.SetName(toggle, "个人游戏设置同步");
        toggle.IsCheckedChanged += (_, _) => { enabled = toggle.IsChecked == true; RefreshStatus(); };
        var title = Stack(Text("个人游戏设置同步", 20, true), status, summary);
        title.Spacing = 0;
        status.Margin = new Thickness(0, 6, 0, 0);
        status.FontSize = 13;
        summary.Margin = new Thickness(0, 8, 0, 0);
        description.FontSize = 12.5;
        description.Margin = new Thickness(0, 0, 0, 10);
        var footer = Stack(description, buttons);
        footer.Spacing = 0;
        Add(SettingsHero(Route.Sync, title, toggle, footer));
        var sourceName = (string?)profile["sourceKind"] == "custom" ? "自定义" :
            (string?)(profile["importSource"] as JObject)?["name"] ?? "来源未记录，请重新导入";
        var query = Edit("搜索基础按键、鼠标、视场角或音量设置");
        var groups = Stack();
        groups.Spacing = 18;
        var expanded = new Dictionary<string, bool>();
        void Stage(PersonalOptionDefinition option, string next)
        {
            if (token.IsCancellationRequested) return;
            if (!Idle()) { vm.Notify("请先退出游戏并等待任务结束。"); return; }
            string? prior = (string?)edited[option.Key];
            next = PersonalOptionsCatalog.ValidateValue(option.Key, next);
            if (prior == next) drafts.Remove(option.Key);
            else drafts[option.Key] = new(option.Key, next, prior);
            RefreshStatus();
        }
        void Build()
        {
            groups.Children.Clear();
            var text = query.Text?.Trim() ?? "";
            foreach (var group in PersonalOptionsCatalog.Items.GroupBy(item => item.Category))
            {
                var visible = group.Where(item => $"{item.Title} {item.Key} {item.Category}".Contains(text, StringComparison.OrdinalIgnoreCase)
                    || text == "视野" && item.Key == "fov").ToArray();
                if (visible.Length == 0) continue;
                var rows = Stack();
                rows.Spacing = 6;
                rows.Margin = new Thickness(18, 6, 18, 10);
                Control Selection(string label, IEnumerable<PersonalOptionDefinition> options)
                {
                    var box = new CheckBox { Content = label, IsChecked = options.All(Selected), IsEnabled = Idle() };
                    box.IsCheckedChanged += (_, _) =>
                    {
                        foreach (var option in options)
                            if (box.IsChecked == true) excluded.Remove(option.Key); else excluded.Add(option.Key);
                        RefreshStatus();
                        Build();
                    };
                    return box;
                }
                Grid RowFor(Control label, Control current, Control global, bool heading = false)
                {
                    var row = new Grid { ColumnDefinitions = new("1.2*,*,*"), ColumnSpacing = 12, MinHeight = heading ? 0 : 44 };
                    Grid.SetColumn(current, 1);
                    Grid.SetColumn(global, 2);
                    row.Children.AddRange([label, current, global]);
                    return row;
                }
                Control selection = instance ? Hint(group.All(Selected) ? "全局已启用" : "按全局选择同步") : Selection("同步此分类", group);
                rows.Children.Add(RowFor(new Border(),
                    Hint(instance ? "此版本" : "当前版本：" + (game?.Id ?? "未选择")), Hint(instance ? "全局设置（只读）" : "全局方案：" + sourceName),
                    heading: true));
                foreach (var item in visible)
                {
                    var before = (string?)preview.Current[item.Key];
                    var after = (string?)saved[item.Key];
                    if (drafts.TryGetValue(item.Key, out var change))
                    {
                        if (instance) before = change.Value;
                        else after = change.Value;
                    }
                    var current = PersonalEditor(item, before, instance && Independent() && before != null && Idle(),
                        "此版本未提供", value => Stage(item, value));
                    var global = PersonalEditor(item, after, !instance && Selected(item) && Idle(),
                        "未保存", value => Stage(item, value));
                    rows.Children.Add(RowFor(instance ? Text(item.Title, 13) : Selection(item.Title, [item]), current, global));
                }
                bool open = text.Length > 0 || expanded.GetValueOrDefault(group.Key, !instance && !group.Key.Contains("按键绑定"));
                groups.Children.Add(Pages.Launch.SettingsFold(group.Key, rows, open, selection, value => expanded[group.Key] = value));
            }
            if (groups.Children.Count == 0) groups.Children.Add(Hint("没有符合筛选条件的设置。"));
        }
        static Grid VersionRow(string caption, string note, string value, bool bold = false)
        {
            var text = SingleLine(value, 14, bold);
            text.MaxWidth = 320;
            ToolTip.SetTip(text, value);
            var row = Setting(caption, note, text);
            row.SizeChanged += (_, e) => text.MaxWidth = Math.Clamp(e.NewSize.Width - 166, 116, 320);
            return row;
        }
        Add(SectionBox("版本",
            VersionRow(instance ? "当前游戏版本" : "当前选择的版本", "同步作用的游戏版本。", game?.Id ?? "尚未选择游戏版本", true),
            instance ? Setting("此版本策略", "关闭同步后，这个版本保留自己的按键、鼠标、视野等设置。",
                PersonalPolicy(local!, () => { RefreshStatus(); Build(); })) :
                VersionRow("目前导入来源版本", "全局方案最近一次是从哪个版本导入的。", sourceName)));
        // GlassPageLayout promotes the search title to a heading above the field.
        var search = SearchBar(query, () => { Build(); return Task.CompletedTask; }, live: true);
        search.Margin = new Thickness(0, 12);
        Add(SectionBox(instance ? "本版本设置与全局设置对照" : "当前版本与全局设置对照", search), groups);
        InputChanges.Coalesce(query, token, Build);
        RefreshStatus();
        Build();
    }

    private Control PersonalEditor(PersonalOptionDefinition option, string? value, bool editable, string missing, Action<string> stage)
    {
        string key = option.Key;
        if (value == null && !editable) return Hint(missing);
        if (key.StartsWith("key_", StringComparison.Ordinal))
        {
            string Label(string? binding) => binding == null ? "设置按键" :
                InstanceKeybindingView.DisplayKey(PersonalOptionsRules.NormalizeBinding(binding));
            Button button = null!;
            button = Btn(Label(value), () => Pages.Layout.CaptureBinding(button, option.Title, binding =>
            {
                stage(binding);
                button.Content = Label(binding);
                return Task.CompletedTask;
            }));
            button.IsEnabled = editable;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.MaxWidth = 132;
            AutomationProperties.SetName(button, option.Title);
            return button;
        }
        if (PersonalOptionsCatalog.IsToggle(key))
        {
            var toggle = new CheckBox { Content = "启用", IsChecked = value == "true", IsEnabled = editable };
            toggle.IsCheckedChanged += (_, _) => { if (editable) stage(toggle.IsChecked == true ? "true" : "false"); };
            return toggle;
        }
        int initial;
        try { initial = PersonalOptionsCatalog.SliderValue(key, value ?? (key == "fov" ? "70" : key == "mouseSensitivity" ? "0.5" : "1")); }
        catch (IOException) { return Hint("无效值"); }
        var slider = new Slider { Minimum = 0, Maximum = PersonalOptionsCatalog.SliderMaximum(key), Value = initial,
            SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true, IsEnabled = editable };
        AutomationProperties.SetName(slider, option.Title);
        var label = Hint(value == null ? missing : PersonalOptionsCatalog.SliderText(key, initial));
        label.MinWidth = 48;
        label.TextAlignment = Avalonia.Media.TextAlignment.Right;
        if (editable) Pages.Launch.SettingDragHint(slider, () => PersonalOptionsCatalog.SliderText(key, (int)slider.Value));
        slider.ValueChanged += (_, _) =>
        {
            if (!editable) return;
            label.Text = PersonalOptionsCatalog.SliderText(key, (int)slider.Value);
            stage(PersonalOptionsCatalog.FromSlider(key, (int)slider.Value));
        };
        var field = Pair(slider, label);
        field.VerticalAlignment = VerticalAlignment.Center;
        field.RowDefinitions = new("Auto,Auto");
        field.ColumnSpacing = 8;
        field.SizeChanged += (_, e) =>
        {
            // Keep both comparison columns aligned. At the minimum window width
            // a side-by-side value would leave barely more than the 20 DIP thumb.
            bool stacked = e.NewSize.Width < 128;
            if (stacked == (Grid.GetRow(label) == 1)) return;
            Grid.SetColumn(label, stacked ? 0 : 1);
            Grid.SetRow(label, stacked ? 1 : 0);
            field.ColumnSpacing = stacked ? 0 : 8;
        };
        return field;
    }
}
