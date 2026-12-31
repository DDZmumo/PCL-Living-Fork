// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PCL;

/// <summary>Instance templates are local .mrpack archives. Creating an instance delegates to ModpackInstall.</summary>
internal sealed class GlassTemplatesPage : GlassWorkspacePage
{
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 20) };
    private string? _selectedId;
    private bool _remoteIndex = true, _includeSaves, _busy;
    private string _status = "";

    internal GlassTemplatesPage()
    {
        var scroll = GlassDialogControls.Scroll(); scroll.Content = _sections; Child = scroll; AttachScroll(scroll);
        Loaded += (_, _) => Refresh();
    }

    internal void Open() { Refresh(); Scroll?.ScrollToTop(); }

    private void Refresh()
    {
        _sections.Children.Clear();
        _sections.Children.Add(GlassDialogControls.Notice("实例模板使用标准 Modrinth .mrpack（ZIP）保存：根目录必须包含 formatVersion=1 的 modrinth.index.json，可从 CDN 下载的资源记录精确版本、SHA-1/SHA-512、下载地址与文件大小，其余本地文件和配置放在 overrides/。创建实例直接调用现有整合包导入器。", DialogTone.Information));
        var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 4) };
        Button create = GlassControls.Command("创建模板", () => _ = CreateTemplateAsync(), GlassControls.Tone.Primary); create.Height = 68; create.FontSize = 17; create.Margin = new Thickness(0, 0, 8, 0); actions.Children.Add(create);
        Button choose = GlassControls.Command("选取模板创建实例", () => { _status = "请在分隔线下方选择一个已有模板。"; Refresh(); }, GlassControls.Tone.Normal); choose.Height = 68; choose.FontSize = 17; choose.Margin = new Thickness(8, 0, 0, 0); actions.Children.Add(choose);
        _sections.Children.Add(actions);
        _sections.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 18, 0, 16), Background = (System.Windows.Media.Brush)Resources["GlassPresentationSeparator"] });
        IReadOnlyList<MrpackTemplateInfo> templates;
        try { templates = MrpackTemplateService.List(); } catch (Exception error) { Logger.Warn(error, "读取实例模板失败"); templates = Array.Empty<MrpackTemplateInfo>(); _status = error.Message; }
        if (templates.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 36, 0, 30) };
            empty.Children.Add(new TextBlock { Text = "还没有实例模板", FontSize = 19, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (System.Windows.Media.Brush)Resources["GlassPresentationText"] });
            empty.Children.Add(new TextBlock { Text = _busy ? "正在收集当前实例并生成 .mrpack…" : (_status.Length > 0 ? _status : "点击上方“创建模板”，从当前实例的游戏版本、加载器与资源生成符合规范的压缩包。"), Margin = new Thickness(0, 8, 0, 0), Opacity = .72, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = (System.Windows.Media.Brush)Resources["GlassPresentationSecondary"] });
            _sections.Children.Add(empty); return;
        }
        if (_selectedId is null || templates.All(item => item.Id != _selectedId)) _selectedId = templates[0].Id;
        var list = GlassSettingRows.Group(_sections, $"已有模板（{templates.Count}）");
        if (_busy || _status.Length > 0) GlassSettingRows.Row(list, _busy ? "正在生成 .mrpack…" : "状态", _status, null, wide: true);
        foreach (MrpackTemplateInfo item in templates)
        {
            string deps = $"Minecraft {item.GameVersion} · {item.Loader}" + (item.LoaderVersion.Length > 0 ? " " + item.LoaderVersion : "");
            string counts = $"索引下载 {item.IndexedFiles.Count} 项 · overrides {item.OverrideFiles.Count} 项 · {item.ArchiveBytes / 1024d:0.0} KiB";
            var row = GlassSettingRows.Row(list, item.Name, deps + Environment.NewLine + (item.Summary.Length > 0 ? item.Summary + " · " : "") + counts,
                GlassControls.Command(item.Id == _selectedId ? "已选择" : "选择模板", () => { _selectedId = item.Id; Refresh(); }, item.Id == _selectedId ? GlassControls.Tone.Primary : GlassControls.Tone.Normal));
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            Button launch = GlassControls.Command("从此模板创建实例", () => CreateInstance(item), GlassControls.Tone.Primary, GlassControls.Size.Compact); launch.Margin = new Thickness(0, 0, 8, 6); buttons.Children.Add(launch);
            Button copy = GlassControls.Command("复制", () => Act(() => { MrpackTemplateInfo made = MrpackTemplateService.Duplicate(item.Id); _selectedId = made.Id; _status = $"已复制为“{made.Name}”。"; }, "复制模板失败"), GlassControls.Tone.Normal, GlassControls.Size.Compact); copy.Margin = new Thickness(0, 0, 8, 6); buttons.Children.Add(copy);
            Button delete = GlassControls.Command("删除", () => Act(() => { if (ModMain.MyMsgBox($"删除实例模板“{item.Name}”？已创建的实例不受影响。", "删除模板", "删除", "取消", IsWarn: true) != 1) return; MrpackTemplateService.Delete(item.Id); _selectedId = null; _status = "已删除模板。"; }, "删除模板失败"), GlassControls.Tone.Danger, GlassControls.Size.Compact); delete.Margin = new Thickness(0, 0, 8, 6); buttons.Children.Add(delete);
            row.AddBelow(buttons);
        }
    }

    private async Task CreateTemplateAsync()
    {
        if (_busy) return; ModMinecraft.McInstance? instance = LauncherInstanceContext.Instance ?? ModMinecraft.McInstanceSelected;
        if (instance is null) { _status = "请先选择要作为模板来源的游戏实例。"; Refresh(); return; }
        string defaultName = instance.Name + " 模板";
        string? name = ModMain.MyMsgBoxInput("创建实例模板", "填写模板名称。将从当前实例读取游戏版本、加载器精确版本及 mods、resourcepacks、shaderpacks、config 文件。", defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;
        string? summary = ModMain.MyMsgBoxInput("模板简介", "可填写模板用途或说明。", "由 " + instance.Name + " 创建");
        bool remote = ModMain.MyMsgBox("是否优先查询 Modrinth 并把可下载资源保存为索引条目？\r\n选择“仅索引”体积更小但安装需联网；选择“本地覆盖”直接把全部内容放入 overrides，体积大但导入快。", "模板资源保存方式", "仅索引（可下载项）", "全部写入 overrides", IsWarn: false) == 1;
        _busy = true; _status = ""; Refresh();
        try { MrpackTemplateInfo made = await Task.Run(() => MrpackTemplateService.CreateFromInstance(instance, name, summary ?? "", remote, false)); _selectedId = made.Id; _status = $"已生成 {System.IO.Path.GetFileName(made.ArchivePath)}：索引 {made.IndexedFiles.Count}，overrides {made.OverrideFiles.Count}。"; ModMain.Hint("实例模板 .mrpack 已生成。", ModMain.HintType.Green); }
        catch (Exception error) { Logger.Warn(error, "创建实例模板失败"); _status = "创建失败：" + error.Message; ModMain.Hint(_status, ModMain.HintType.Red); }
        finally { _busy = false; Refresh(); }
    }

    private void CreateInstance(MrpackTemplateInfo template)
    {
        try
        {
            string? name = ModMain.MyMsgBoxInput($"从“{template.Name}”创建实例", "输入新实例名称。创建将直接调用 PCL 现有整合包导入器；导入后的实例完全独立。", template.Name + " 实例", new Collection<Validate> { new ValidateFolderName() });
            if (string.IsNullOrWhiteSpace(name)) return;
            var installer = MrpackTemplateService.Import(template, name); ModLoader.LoaderTaskbarAdd(installer); ModMain.FrmMain?.RefreshTaskButton(pulse: true);
            _status = $"已把模板“{template.Name}”交给现有整合包导入器，目标实例：{name}。"; ModMain.Hint(_status, ModMain.HintType.Green); Refresh();
        }
        catch (Exception error) { Logger.Warn(error, "从实例模板导入失败"); _status = "导入失败：" + error.Message; ModMain.Hint(_status, ModMain.HintType.Red); Refresh(); }
    }

    private void Act(Action action, string caption) { try { action(); Refresh(); } catch (Exception error) { Logger.Warn(error, caption); _status = caption + "：" + error.Message; ModMain.Hint(_status, ModMain.HintType.Red); Refresh(); } }
}
