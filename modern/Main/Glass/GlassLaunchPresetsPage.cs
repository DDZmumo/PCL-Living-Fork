// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PCL;

/// <summary>Per-instance preset home. All Config snapshots live inside this instance's directory and carry PCLLF.txt markers.</summary>
internal sealed class GlassLaunchPresetsPage : GlassWorkspacePage
{
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 20) };
    private readonly ModMinecraft.McInstance? _fixedInstance;
    private string? _selectedId;

    internal GlassLaunchPresetsPage(ModMinecraft.McInstance? instance = null)
    {
        _fixedInstance = instance; var scroll = GlassDialogControls.Scroll(); scroll.Content = _sections; Child = scroll; AttachScroll(scroll);
        Loaded += (_, _) => Refresh();
    }

    internal void Open() { Refresh(); Scroll?.ScrollToTop(); }
    private ModMinecraft.McInstance? Current => _fixedInstance ?? LauncherInstanceContext.Instance ?? ModMinecraft.McInstanceSelected;

    private void Refresh()
    {
        _sections.Children.Clear(); ModMinecraft.McInstance? instance = Current;
        if (instance is null) { _sections.Children.Add(GlassDialogControls.Notice("请先选择一个游戏实例。每个版本的预设、Config 与 PCLLF.txt 标记完全独立。", DialogTone.Warning)); return; }
        IReadOnlyList<LaunchPreset> presets;
        try { presets = LaunchPresetService.List(instance); } catch (Exception error) { _sections.Children.Add(GlassDialogControls.Notice("读取预设失败：" + error.Message, DialogTone.Error)); return; }
        if (_selectedId is null || presets.All(item => item.Id != _selectedId)) _selectedId = presets.FirstOrDefault()?.Id;
        string? activeId = LaunchPresetService.ActiveId(instance), defaultId = LaunchPresetService.DefaultId(instance); LaunchPreset? active = presets.FirstOrDefault(item => item.Id == activeId) ?? presets.FirstOrDefault(item => item.Id == defaultId);

        var top = new UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 6) };
        Button create = GlassControls.Command("为当前实例创建预设", () => CreatePreset(instance), GlassControls.Tone.Primary); create.Height = 66; create.FontSize = 17; create.Margin = new Thickness(0, 0, 8, 0); top.Children.Add(create);
        var currentHost = new Grid { Margin = new Thickness(8, 0, 0, 0) }; currentHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); currentHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Button current = GlassControls.Command(active is null ? "当前使用：尚未创建预设" : $"当前使用：{active.Name}", null, GlassControls.Tone.Normal); current.Height = 66; current.FontSize = 16; currentHost.Children.Add(current);
        Button pick = GlassControls.Command("选择", () => SelectActive(instance, presets, activeId), GlassControls.Tone.Normal); pick.Width = 88; pick.Height = 66; pick.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(pick, 1); currentHost.Children.Add(pick); top.Children.Add(currentHost);
        _sections.Children.Add(top);
        _sections.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 20, 0, 16), Background = (Brush)Resources["GlassPresentationSeparator"] });

        if (presets.Count == 0)
        {
            var intro = GlassSettingRows.Group(_sections, "还没有预设");
            GlassSettingRows.Row(intro, "每个版本独立", "点击“为当前实例创建预设”会把当前 JVM、内存、游戏参数、模组启停状态和 config 保存为这个实例专属的第一份预设。", null);
            return;
        }
        var list = GlassSettingRows.Group(_sections, $"当前版本的预设（{presets.Count}）");
        foreach (LaunchPreset preset in presets)
        {
            string markers = (preset.Id == active?.Id ? "当前使用 · " : "") + (preset.Id == defaultId ? "默认 · " : "");
            string configFolder = preset.Id == active?.Id ? "config (PCLLF.txt=" + preset.Name + ")" : "config-" + ConfigPresetStorage.SafeName(preset.Name) + " (PCLLF.txt=" + preset.Name + ")";
            string mods = $"模组 启用 {preset.ModStates.Values.Count(value => value)} / 禁用 {preset.ModStates.Values.Count(value => !value)}";
            string summary = $"{markers}内存 {(preset.MemoryMb is { } mb ? mb + " MB" : "跟随当前")} · {mods} · {configFolder} · JVM {(preset.JvmArguments.Length == 0 ? "跟随/空" : preset.JvmArguments)}";
            var row = GlassSettingRows.Row(list, preset.Name, summary, GlassControls.Command(preset.Id == _selectedId ? "已展开" : "打开", () => { _selectedId = preset.Id; Refresh(); }, preset.Id == _selectedId ? GlassControls.Tone.Primary : GlassControls.Tone.Normal));
            if (preset.Id == _selectedId) {
                var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                void Add(string text, Action run, GlassControls.Tone tone = GlassControls.Tone.Normal) { Button button = GlassControls.Command(text, run, tone, GlassControls.Size.Compact); button.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(button); }
                Add("启用此预设", () => Act(() => { LaunchPresetService.SwitchTo(instance, preset.Id); ModMain.Hint($"已启用预设“{preset.Name}”，config 与 PCLLF.txt 已切换。", ModMain.HintType.Green); }, "启用预设失败"), GlassControls.Tone.Primary);
                Add("编辑", () => Edit(instance, preset)); Add("用当前状态覆盖", () => Act(() => { if (ModMain.MyMsgBox($"用当前实例的 JVM、参数、模组和 config 覆盖预设“{preset.Name}”？", "覆盖预设", "覆盖", "取消", IsWarn: true) != 1) return; LaunchPresetService.UpdateFromCurrent(instance, preset.Id); }, "更新预设失败"));
                Add("设为默认", () => Act(() => LaunchPresetService.SetDefault(instance, preset.Id), "设置默认失败"));
                Add("复制", () => Act(() => { LaunchPreset copy = LaunchPresetService.Duplicate(instance, preset.Id); _selectedId = copy.Id; }, "复制预设失败"));
                Add("删除", () => Act(() => { if (ModMain.MyMsgBox($"删除预设“{preset.Name}”？config-预设名 备份会保留为 .deleted 目录，不会丢失配置。", "删除预设", "删除", "取消", IsWarn: true) != 1) return; LaunchPresetService.Delete(instance, preset.Id); }, "删除预设失败"), GlassControls.Tone.Danger);
                row.AddBelow(actions);
            }
        }
    }

    private void CreatePreset(ModMinecraft.McInstance instance)
    {
        string? name = ModMain.MyMsgBoxInput("为当前实例创建预设", "填写预设名称。将保存当前 JVM/启动参数、模组启停清单以及 config，并写入 PCLLF.txt 标记。", "预设 " + (LaunchPresetService.List(instance).Count + 1)); if (string.IsNullOrWhiteSpace(name)) return;
        Act(() => { LaunchPreset created = LaunchPresetService.CreateFromCurrent(instance, name); _selectedId = created.Id; ModMain.Hint($"已创建独立预设“{created.Name}”。", ModMain.HintType.Green); }, "创建预设失败");
    }

    private void SelectActive(ModMinecraft.McInstance instance, IReadOnlyList<LaunchPreset> presets, string? activeId)
    {
        if (presets.Count == 0) return; int? selected = ModMain.SelectChoice(presets.Select(item => new DialogChoice(item.Name, item.Id == activeId ? "当前使用" : "")), "选择当前预设", "启用", "取消");
        if (selected is int index && index >= 0 && index < presets.Count) Act(() => { LaunchPresetService.SwitchTo(instance, presets[index].Id); _selectedId = presets[index].Id; }, "切换预设失败");
    }

    private void Edit(ModMinecraft.McInstance instance, LaunchPreset preset)
    {
        int? field = ModMain.SelectChoice(new[] { new DialogChoice("预设名称", "重命名预设及对应 config 文件夹与 PCLLF.txt"), new DialogChoice("JVM 参数", "编辑当前预设的 JVM 参数") }, "编辑预设 · " + preset.Name, "编辑", "取消"); if (field is null) return;
        if (field == 0) { string? name = ModMain.MyMsgBoxInput("重命名预设", "预设名也会更新到它的 config-预设名 文件夹和 PCLLF.txt。", preset.Name); if (string.IsNullOrWhiteSpace(name)) return; Act(() => LaunchPresetService.Rename(instance, preset.Id, name), "重命名预设失败"); }
        else { string? jvm = ModMain.MyMsgBoxInput("编辑 JVM 参数", "只修改当前预设；启用后写入实例 JVM 参数。", preset.JvmArguments); if (jvm is null) return; var edited = preset.Clone(preset.Name); edited.Id = preset.Id; edited.JvmArguments = jvm; Act(() => LaunchPresetService.Edit(instance, edited), "保存 JVM 失败"); }
    }

    private void Act(Action action, string caption) { try { action(); Refresh(); } catch (Exception error) { Logger.Warn(error, caption); ModMain.Hint(caption + "：" + error.Message, ModMain.HintType.Red); Refresh(); } }
}
