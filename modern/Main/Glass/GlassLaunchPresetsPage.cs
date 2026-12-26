// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PCL;

/// <summary>Editor for independent launch environments owned by one installed instance. Beta.</summary>
internal sealed class GlassLaunchPresetsPage : GlassWorkspacePage
{
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 18) };
    private readonly ModMinecraft.McInstance? _fixedInstance;
    private string? _selectedId;

    internal GlassLaunchPresetsPage(ModMinecraft.McInstance? instance = null)
    {
        _fixedInstance = instance;
        var scroll = GlassDialogControls.Scroll();
        scroll.Content = _sections;
        Child = scroll;
        AttachScroll(scroll);
        Loaded += (_, _) => Refresh();
    }

    internal void Open()
    {
        Refresh();
        Scroll?.ScrollToTop();
    }

    private ModMinecraft.McInstance? Current => _fixedInstance ?? LauncherInstanceContext.Instance ?? ModMinecraft.McInstanceSelected;

    private void Refresh()
    {
        _sections.Children.Clear();
        _sections.Children.Add(GlassDialogControls.Notice(
            "Beta：每个版本拥有独立预设。切换时会先保存当前 config，再把目标预设的 config-预设名称 恢复为正常 config，并写回 JVM 与模组启停状态；删除预设不会删除 Config 备份。请先退出正在运行的游戏。",
            DialogTone.Information));
        ModMinecraft.McInstance? instance = Current;
        if (instance is null)
        {
            _sections.Children.Add(GlassDialogControls.Notice("请先选择一个游戏实例。预设属于具体实例，不同实例之间不会共享或覆盖。", DialogTone.Warning));
            return;
        }
        IReadOnlyList<LaunchPreset> presets;
        try { presets = LaunchPresetService.List(instance); }
        catch (Exception error) { Failure(error, "读取启动预设失败"); return; }
        if (_selectedId is null || presets.All(item => item.Id != _selectedId)) _selectedId = presets.FirstOrDefault()?.Id;
        string? active = LaunchPresetService.ActiveId(instance), defaultId = LaunchPresetService.DefaultId(instance);

        var list = GlassSettingRows.Group(_sections, LauncherText.Get("多预设启动 · Beta"));
        var create = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 10) };
        var name = GlassDialogControls.TextBox();
        name.Width = 260; name.Height = 36; name.Margin = new Thickness(0, 0, 8, 0);
        AutomationProperties.SetName(name, "新启动预设名称");
        create.Children.Add(GlassDialogControls.WithPlaceholder(name, LauncherText.Get("例如：低内存测试")));
        var createButton = GlassControls.Command("从当前状态快速生成", null, GlassControls.Tone.Primary);
        createButton.Click += (_, _) => Act(() =>
        {
            LaunchPreset created = LaunchPresetService.CreateFromCurrent(instance, name.Text);
            _selectedId = created.Id;
            ModMain.Hint($"已创建独立预设“{created.Name}”。", ModMain.HintType.Green);
        }, "创建启动预设失败");
        create.Children.Add(createButton);
        var manualButton = GlassControls.Command("手动新建（以当前为底稿）", null, GlassControls.Tone.Normal);
        manualButton.Margin = new Thickness(8, 0, 0, 0);
        manualButton.Click += (_, _) => Act(() =>
        {
            LaunchPreset created = LaunchPresetService.CreateFromCurrent(instance, name.Text);
            _selectedId = created.Id; ModMain.Hint("已创建预设，请在下方手动编辑 JVM、模组与 Config 对应环境。", ModMain.HintType.Green);
        }, "创建启动预设失败");
        create.Children.Add(manualButton);
        GlassSettingRows.Row(list, LauncherText.Get("保存当前启动环境"),
            LauncherText.Get("记录内存、JVM 参数、游戏参数及每个模组的启停状态。新预设不会覆盖其他预设。"), null, wide: true).AddBelow(create);

        if (presets.Count == 0)
        {
            GlassSettingRows.Row(list, LauncherText.Get("还没有预设"),
                LauncherText.Get("首次启动时也会自动保存当前环境为“默认”预设。"), null);
        }
        foreach (LaunchPreset preset in presets)
        {
            string tags = (preset.Id == active ? "当前使用 · " : "") + (preset.Id == defaultId ? "默认 · " : "");
            string memory = preset.MemoryMb is { } mb ? $"{mb} MB" : "跟随当前配置";
            int enabled = preset.ModStates.Values.Count(value => value);
            string summary = $"{tags}{preset.GameVersion} · {preset.Loader} · 内存 {memory} · 模组 {enabled}/{preset.ModStates.Count} 启用 · Config config-{ConfigPresetStorage.SafeName(preset.Name)}" +
                (string.IsNullOrWhiteSpace(preset.JvmArguments) ? " · 无额外 JVM 参数" : " · 已保存 JVM 参数");
            var row = GlassSettingRows.Row(list, preset.Name, summary,
                GlassControls.Command(preset.Id == _selectedId ? "正在编辑" : "编辑", () => { _selectedId = preset.Id; Refresh(); }, GlassControls.Tone.Normal, GlassControls.Size.Compact));
            var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            void Add(string text, Action action, GlassControls.Tone tone = GlassControls.Tone.Normal) {
                Button button = GlassControls.Command(text, action, tone, GlassControls.Size.Compact);
                button.Margin = new Thickness(0, 0, 7, 6); actions.Children.Add(button);
            }
            Add(preset.Id == active ? "重新应用" : "使用此预设", () => Act(() =>
            {
                LaunchPresetService.SwitchTo(instance, preset.Id); _selectedId = preset.Id;
                ModMain.Hint($"已切换到预设“{preset.Name}”。", ModMain.HintType.Green);
            }, "切换启动预设失败"), GlassControls.Tone.Primary);
            Add("复制", () => Act(() => { LaunchPreset copy = LaunchPresetService.Duplicate(instance, preset.Id); _selectedId = copy.Id; ModMain.Hint("已复制启动预设。", ModMain.HintType.Green); }, "复制启动预设失败"));
            Add(preset.Id == defaultId ? "已是默认" : "设为默认", () => Act(() => LaunchPresetService.SetDefault(instance, preset.Id), "设置默认预设失败"));
            Add("用当前状态更新", () => Act(() =>
            {
                if (ModMain.MyMsgBox($"用当前实例的启动设置和模组状态覆盖预设“{preset.Name}”？其他预设不会变化。", "更新启动预设", "更新", "取消") != 1) return;
                LaunchPresetService.UpdateFromCurrent(instance, preset.Id); ModMain.Hint("已更新该预设，其他预设保持不变。", ModMain.HintType.Green);
            }, "更新启动预设失败"));
            Add("删除", () => Act(() =>
            {
                if (ModMain.MyMsgBox($"删除启动预设“{preset.Name}”？此操作只删除预设记录，不删除实例或模组文件。", "删除启动预设", "删除", "取消", IsWarn: true) != 1) return;
                LaunchPresetService.Delete(instance, preset.Id); ModMain.Hint("已删除启动预设。", ModMain.HintType.Green);
            }, "删除启动预设失败"), GlassControls.Tone.Danger);
            row.AddBelow(actions);
        }

        LaunchPreset? selected = presets.FirstOrDefault(item => item.Id == _selectedId);
        if (selected is not null) BuildEditor(instance, selected, active == selected.Id);
    }

    private void BuildEditor(ModMinecraft.McInstance instance, LaunchPreset preset, bool active)
    {
        var editor = GlassSettingRows.Group(_sections, $"编辑预设 · {preset.Name}");
        var name = GlassDialogControls.TextBox(preset.Name); name.MaxLength = 40;
        GlassSettingRows.Row(editor, LauncherText.Get("预设名称"), LauncherText.Get("同一实例下的预设名称不可混用，修改只影响当前预设。"), name);
        var memory = GlassDialogControls.TextBox(preset.MemoryMb?.ToString(CultureInfo.InvariantCulture) ?? "");
        AutomationProperties.SetName(memory, "预设内存 MB");
        var memoryHost = GlassDialogControls.WithPlaceholder(memory, LauncherText.Get("留空：保留当前内存策略"));
        GlassSettingRows.Row(editor, LauncherText.Get("默认内存（MB）"), LauncherText.Get("128 到 131072。预设按整数 GB 写入 Minecraft 的现有内存参数，例如 8192 MB 对应 8 GB。"), memoryHost);
        var jvm = GlassDialogControls.TextBox(preset.JvmArguments); jvm.MaxLength = 4000;
        var jvmHost = GlassDialogControls.WithPlaceholder(jvm, LauncherText.Get("例如 -XX:+UseG1GC -XX:MaxGCPauseMillis=50"));
        var jvmRow = GlassSettingRows.Row(editor, LauncherText.Get("JVM 参数"), LauncherText.Get("仅此预设使用；写入现有的实例 JVM 参数设置。"), null, wide: true);
        jvmHost.Margin = new Thickness(0, 6, 0, 2); jvmRow.AddBelow(jvmHost);
        preset.LaunchOptions.TryGetValue("VersionAdvanceGame", out string? gameArguments);
        var extra = GlassDialogControls.TextBox(gameArguments ?? ""); extra.MaxLength = 4000;
        var extraHost = GlassDialogControls.WithPlaceholder(extra, LauncherText.Get("追加到 Minecraft 的游戏参数"));
        var extraRow = GlassSettingRows.Row(editor, LauncherText.Get("其他启动参数"), LauncherText.Get("对应现有的游戏参数；未来是识别的扩展键会原样保留在预设 JSON 中。"), null, wide: true);
        extraHost.Margin = new Thickness(0, 6, 0, 2); extraRow.AddBelow(extraHost);

        Dictionary<string, bool> states = new(preset.ModStates, StringComparer.OrdinalIgnoreCase);
        foreach ((string mod, bool enabled) in LaunchPresetService.ScanMods(instance)) if (!states.ContainsKey(mod)) states[mod] = enabled;
        var modPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var modChecks = new List<(string Name, CheckBox Box)>();
        foreach ((string mod, bool enabled) in states.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var check = new CheckBox { Content = mod, IsChecked = enabled, Style = Theme.Style("GlassPresentationCheckBox"), Margin = new Thickness(0, 2, 16, 7), MaxWidth = 390 };
            AutomationProperties.SetName(check, "启用模组 " + mod);
            modChecks.Add((mod, check)); modPanel.Children.Add(check);
        }
        if (modChecks.Count == 0) modPanel.Children.Add(Theme.Note("当前实例的 mods 文件夹为空。之后安装的模组会默认启用，也可以再用“用当前状态更新”保存新状态。", 12));
        var modRow = GlassSettingRows.Row(editor, LauncherText.Get("启用的模组"), LauncherText.Get("只修改当前预设的模组启停状态；实际切换预设时才会重命名 .disabled 文件。"), null, wide: true);
        modRow.AddBelow(modPanel);

        var actions = new WrapPanel();
        Button save = GlassControls.Command("保存编辑", null, GlassControls.Tone.Primary); save.Margin = new Thickness(0, 0, 8, 8);
        save.Click += (_, _) => Act(() =>
        {
            int? memoryMb = null;
            if (!string.IsNullOrWhiteSpace(memory.Text))
            {
                if (!int.TryParse(memory.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) throw new FormatException("内存必须是整数 MB，或留空。 " );
                memoryMb = parsed;
            }
            var edited = new LaunchPreset { Id = preset.Id, Name = name.Text, MemoryMb = memoryMb, JvmArguments = jvm.Text,
                LaunchOptions = new Dictionary<string, string>(preset.LaunchOptions, StringComparer.Ordinal),
                ModStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) };
            edited.LaunchOptions["VersionAdvanceGame"] = extra.Text;
            foreach ((string mod, CheckBox box) in modChecks) edited.ModStates[mod] = box.IsChecked == true;
            LaunchPresetService.Edit(instance, edited);
            if (active) LaunchPresetService.SwitchTo(instance, edited.Id);
            ModMain.Hint(active ? "预设已保存并应用到当前实例。" : "预设已保存；切换使用后生效。", ModMain.HintType.Green);
        }, "保存预设失败");
        actions.Children.Add(save);
        rowButtons(actions);
        var actionRow = GlassSettingRows.Row(editor, LauncherText.Get("保存与应用"), active ? "当前正在使用此预设；“用当前状态更新”可重新捕获整个实例环境，而手动编辑只修改这里列出的项目。" : "保存只修改预设记录；点击上方“使用此预设”后才会应用到实例。", null, wide: true);
        actionRow.AddBelow(actions);
        void rowButtons(WrapPanel panel)
        {
            Button again = GlassControls.Command("用当前状态整体更新", null, GlassControls.Tone.Normal); again.Margin = new Thickness(0, 0, 8, 8);
            again.Click += (_, _) => Act(() =>
            {
                if (ModMain.MyMsgBox($"用当前实例的完整设置和模组状态更新“{preset.Name}”？", "更新启动预设", "更新", "取消") != 1) return;
                LaunchPresetService.UpdateFromCurrent(instance, preset.Id); Refresh();
            }, "更新启动预设失败");
            panel.Children.Add(again);
        }
    }

    private void Act(Action action, string caption)
    {
        try { action(); Refresh(); }
        catch (Exception error) { Failure(error, caption); }
    }

    private void Failure(Exception error, string caption)
    {
        Logger.Warn(error, caption);
        ModMain.Hint(caption + "：" + error.Message, ModMain.HintType.Red);
    }
}
