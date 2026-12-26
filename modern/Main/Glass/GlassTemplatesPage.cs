// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Newtonsoft.Json;
using PCLCS;

namespace PCL;

/// <summary>Local instance template library and installer hand-off. Beta.</summary>
internal sealed class GlassTemplatesPage : GlassWorkspacePage
{
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 18) };
    private readonly OnboardingBackend _backend = new();
    private string? _editingId;
    private bool _busy;
    private string _status = "";
    private TextBlock? _statusText;

    internal GlassTemplatesPage()
    {
        var scroll = GlassDialogControls.Scroll(); scroll.Content = _sections; Child = scroll; AttachScroll(scroll);
        Loaded += (_, _) => Refresh();
    }

    internal void Open() { Refresh(); Scroll?.ScrollToTop(); }

    private void Refresh()
    {
        _sections.Children.Clear(); _statusText = null;
        _sections.Children.Add(GlassDialogControls.Notice(
            "Beta：模板实例保存的是创建配方，不是正在运行的实例。创建出的实例完全独立，之后修改它不会回写模板；模板也不会跟随实例变化。", DialogTone.Information));
        IReadOnlyList<InstanceTemplate> templates;
        try { templates = TemplateInstanceService.List(); }
        catch (Exception error) { Fail(error, "读取模板失败"); return; }
        InstanceTemplate? editing = templates.FirstOrDefault(item => item.Id == _editingId);
        if (_editingId is not null && editing is null) _editingId = null;

        if (_busy || _status.Length > 0)
        {
            var status = GlassSettingRows.Group(_sections, LauncherText.Get("创建实例进度 · Beta"));
            _statusText = Theme.Text(_status.Length == 0 ? "正在准备…" : _status);
            _statusText.TextWrapping = TextWrapping.Wrap;
            GlassSettingRows.Row(status, LauncherText.Get("当前状态"), _statusText.Text, null, wide: true).AddBelow(_statusText);
            if (_busy) GlassSettingRows.Row(status, LauncherText.Get("安装任务"), LauncherText.Get("游戏安装沿用现有下载任务系统；请等待完成，不要同时启动同一实例。"), null);
        }

        var library = GlassSettingRows.Group(_sections, LauncherText.Get("模板库 · Beta"));
        if (templates.Count == 0)
            GlassSettingRows.Row(library, LauncherText.Get("还没有模板"), LauncherText.Get("可以在下方从零创建，也可以先选择游戏实例，再把当前配置保存为模板。"), null);
        foreach (InstanceTemplate template in templates)
        {
            string mods = template.Mods.Count == 0 ? "无预装模组" : $"预装模组 {template.Mods.Count} 项";
            string memory = template.DefaultMemoryMb is { } mb ? mb + " MB" : "跟随默认内存";
            string loader = template.Loader + (template.LoaderVersion.Length > 0 ? " " + template.LoaderVersion : "");
            string summary = $"Minecraft {template.GameVersion} · {loader} · {memory} · {mods}" + (template.Description.Length > 0 ? " · " + template.Description : "");
            var row = GlassSettingRows.Row(library, template.Name, summary, GlassControls.Command("编辑", () => { _editingId = template.Id; Refresh(); }, GlassControls.Tone.Normal, GlassControls.Size.Compact));
            var actions = new WrapPanel();
            void Action(string label, Action run, GlassControls.Tone tone = GlassControls.Tone.Normal)
            { var button = GlassControls.Command(label, run, tone, GlassControls.Size.Compact); button.Margin = new Thickness(0, 0, 7, 6); actions.Children.Add(button); }
            Action("按此模板创建", () => { _editingId = template.Id; Refresh(); });
            Action("复制", () => Act(() => { InstanceTemplate copy = TemplateInstanceService.Duplicate(template.Id); _editingId = copy.Id; ModMain.Hint("已复制模板。", ModMain.HintType.Green); }, "复制模板失败"));
            Action("删除", () => Act(() =>
            {
                if (ModMain.MyMsgBox($"删除模板“{template.Name}”？已创建的普通实例不受影响。", "删除模板", "删除", "取消", IsWarn: true) != 1) return;
                TemplateInstanceService.Delete(template.Id); ModMain.Hint("已删除模板。", ModMain.HintType.Green);
            }, "删除模板失败"), GlassControls.Tone.Danger);
            row.AddBelow(actions);
        }

        BuildEditor(editing, templates.Count == 0);
    }

    private void BuildEditor(InstanceTemplate? editing, bool first)
    {
        InstanceTemplate draft = editing ?? new InstanceTemplate { GameVersion = first ? "1.20.1" : "", Loader = first ? "Fabric" : "Vanilla" };
        var group = GlassSettingRows.Group(_sections, editing is null ? "新建自定义模板 · Beta" : "编辑模板 · Beta");
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var captureName = GlassDialogControls.TextBox(editing?.Name ?? ""); captureName.Width = 260; captureName.Margin = new Thickness(0, 0, 8, 0); captureName.MaxLength = 50;
        AutomationProperties.SetName(captureName, "从当前实例保存的模板名称");
        actions.Children.Add(GlassDialogControls.WithPlaceholder(captureName, LauncherText.Get("从当前实例保存为模板…")));
        Button capture = GlassControls.Command("保存当前配置为模板", null, GlassControls.Tone.Primary); capture.IsEnabled = !_busy;
        capture.Click += (_, _) => Act(() =>
        {
            ModMinecraft.McInstance? instance = LauncherInstanceContext.Instance ?? ModMinecraft.McInstanceSelected;
            if (instance is null) throw new InvalidOperationException("请先选择一个游戏实例。");
            if (string.IsNullOrWhiteSpace(captureName.Text)) throw new ArgumentException("请填写模板名称。");
            InstanceTemplate made = TemplateInstanceService.Create(TemplateInstanceService.Capture(instance, captureName.Text));
            _editingId = made.Id; ModMain.Hint($"已把当前配置保存为模板“{made.Name}”。", ModMain.HintType.Green);
        }, "保存模板失败");
        actions.Children.Add(capture);
        GlassSettingRows.Row(group, LauncherText.Get("从现有实例提取"), LauncherText.Get("记录游戏版本、加载器、内存、JVM 参数和当前启用的模组文件名。仅有文件名且未填写 Modrinth 项目标识的模组不会自动联网下载，可稍后编辑模板补充。"), null, wide: true).AddBelow(actions);

        var name = GlassDialogControls.TextBox(draft.Name); name.MaxLength = 50;
        GlassSettingRows.Row(group, LauncherText.Get("模板名称"), LauncherText.Get("例如：1.20.1 Fabric 测试模板。"), name);
        var game = GlassDialogControls.TextBox(draft.GameVersion); game.MaxLength = 80;
        GlassSettingRows.Row(group, LauncherText.Get("游戏版本"), LauncherText.Get("Minecraft 的版本标识，例如 1.20.1。"), game);
        var loader = new ComboBox { Style = Theme.Style("GlassPresentationComboBox") };
        foreach (string value in new[] { "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt" }) loader.Items.Add(new ComboBoxItem { Content = value, Style = Theme.Style("GlassPresentationComboItem") });
        loader.SelectedItem = loader.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Content, draft.Loader)) ?? loader.Items[0];
        GlassSettingRows.Row(group, LauncherText.Get("加载器"), LauncherText.Get("Quilt 当前不能由安装后端自动安装，会在创建前明确拒绝；Fabric、Forge、NeoForge 使用现有安装器。"), loader);
        var loaderVersion = GlassDialogControls.TextBox(draft.LoaderVersion); loaderVersion.MaxLength = 80;
        GlassSettingRows.Row(group, LauncherText.Get("加载器版本"), LauncherText.Get("留空时使用现有下载后端为该游戏版本推荐的稳定版本。"), GlassDialogControls.WithPlaceholder(loaderVersion, "推荐版本"));
        var memory = GlassDialogControls.TextBox(draft.DefaultMemoryMb?.ToString(CultureInfo.InvariantCulture) ?? ""); memory.MaxLength = 6;
        GlassSettingRows.Row(group, LauncherText.Get("默认内存（MB）"), LauncherText.Get("可留空；128–131072。创建实例时写入其独立内存设置，不修改模板或原实例。"), GlassDialogControls.WithPlaceholder(memory, "跟随默认内存策略"));
        var jvm = GlassDialogControls.TextBox(draft.DefaultJvmArguments); jvm.MaxLength = 4000;
        var jvmRow = GlassSettingRows.Row(group, LauncherText.Get("默认 JVM 参数"), LauncherText.Get("只写入基于此模板创建的新实例。"), null, wide: true);
        var jvmHost = GlassDialogControls.WithPlaceholder(jvm, LauncherText.Get("例如 -XX:+UseG1GC")); jvmHost.Margin = new Thickness(0, 6, 0, 2); jvmRow.AddBelow(jvmHost);
        var description = GlassDialogControls.TextBox(draft.Description); description.MaxLength = 1000; description.AcceptsReturn = true; description.TextWrapping = TextWrapping.Wrap; description.MinHeight = 76;
        var descRow = GlassSettingRows.Row(group, LauncherText.Get("模板描述"), LauncherText.Get("说明这个环境适用于什么测试；最多 1000 字符。"), null, wide: true);
        var descHost = GlassDialogControls.WithPlaceholder(description, LauncherText.Get("可选描述")); descHost.Margin = new Thickness(0, 6, 0, 2); descRow.AddBelow(descHost);
        string modsText = string.Join(Environment.NewLine, draft.Mods.Select(mod => $"{mod.Name}|{mod.ProjectId}|{mod.Version}"));
        var mods = GlassDialogControls.TextBox(modsText); mods.AcceptsReturn = true; mods.TextWrapping = TextWrapping.NoWrap; mods.MinHeight = 100; mods.MaxLength = 20000;
        var modsRow = GlassSettingRows.Row(group, LauncherText.Get("预装模组"), LauncherText.Get("每行一项：显示名称|Modrinth 项目标识|可选版本。例：Sodium|sodium|、Iris|iris|。项目标识留空时只保存名称，不会联网下载；创建时会先检查全部兼容性，再交给现有模组下载器。"), null, wide: true);
        modsRow.AddBelow(mods);

        var footer = new WrapPanel();
        Button save = GlassControls.Command(editing is null ? "保存为新模板" : "保存模板修改", null, GlassControls.Tone.Primary); save.Margin = new Thickness(0, 0, 8, 8); save.IsEnabled = !_busy;
        save.Click += (_, _) => Act(() =>
        {
            InstanceTemplate value = ReadEditor(name, game, loader, loaderVersion, memory, jvm, description, mods); value.Id = editing?.Id ?? "";
            if (editing is null) _editingId = TemplateInstanceService.Create(value).Id; else TemplateInstanceService.Update(value);
            ModMain.Hint("模板已保存在本机。", ModMain.HintType.Green);
        }, "保存模板失败");
        footer.Children.Add(save);
        if (editing is not null)
        {
            var instanceName = GlassDialogControls.TextBox(editing.Name + " 实例"); instanceName.Width = 230; instanceName.Margin = new Thickness(0, 0, 8, 8); instanceName.MaxLength = 120;
            AutomationProperties.SetName(instanceName, "新实例名称");
            var wrapName = GlassDialogControls.WithPlaceholder(instanceName, LauncherText.Get("新实例名称")); wrapName.Margin = new Thickness(0, 0, 8, 8); footer.Children.Add(wrapName);
            Button create = GlassControls.Command("创建实例并准备模组", null, GlassControls.Tone.Primary); create.Margin = new Thickness(0, 0, 8, 8); create.IsEnabled = !_busy;
            create.Click += (_, _) => _ = CreateFromTemplateAsync(editing, instanceName.Text); footer.Children.Add(create);
        }
        GlassSettingRows.Row(group, LauncherText.Get("模板操作"), editing is null ? "保存后即可在模板库看到它。" : "创建会先下载并安装游戏/加载器，再设置独立内存与 JVM，最后预检并调用现有模组下载器。", null, wide: true).AddBelow(footer);
    }

    private InstanceTemplate ReadEditor(TextBox name, TextBox game, ComboBox loader, TextBox loaderVersion, TextBox memory, TextBox jvm, TextBox description, TextBox mods)
    {
        int? memoryMb = null;
        if (!string.IsNullOrWhiteSpace(memory.Text))
        {
            if (!int.TryParse(memory.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)) throw new FormatException("默认内存必须是整数 MB，或留空。 ");
            memoryMb = parsed;
        }
        var requirements = new List<TemplateModRequirement>();
        foreach (string raw in mods.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim(); if (line.Length == 0 || line.StartsWith('#')) continue;
            string[] parts = line.Split('|');
            if (parts.Length > 3) throw new FormatException("预装模组每行最多三个字段：名称|Modrinth 项目标识|可选版本。 ");
            requirements.Add(new TemplateModRequirement { Name = parts[0].Trim(), ProjectId = parts.Length > 1 ? parts[1].Trim() : "", Version = parts.Length > 2 ? parts[2].Trim() : "", Source = "modrinth" });
        }
        return new InstanceTemplate { Name = name.Text, GameVersion = game.Text, Loader = (loader.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Vanilla", LoaderVersion = loaderVersion.Text, DefaultMemoryMb = memoryMb, DefaultJvmArguments = jvm.Text, Description = description.Text, Mods = requirements };
    }

    private async Task CreateFromTemplateAsync(InstanceTemplate template, string instanceName)
    {
        if (_busy) return;
        instanceName = (instanceName ?? "").Trim();
        string error = new ValidateFolderName().Validate(instanceName);
        if (error.Length > 0) { _status = "实例名称无效：" + error; Refresh(); return; }
        if (template.Loader == "Quilt") { _status = "当前下载后端不支持自动安装 Quilt，请改用 Fabric、Forge、NeoForge 或 Vanilla。"; Refresh(); return; }
        _busy = true; _status = "正在查询游戏与加载器元数据…"; Refresh();
        try
        {
            OnboardingLoaderVersion? loaderVersion = null;
            if (template.Loader != "Vanilla")
            {
                OnboardingLoader loader = Enum.Parse<OnboardingLoader>(template.Loader, ignoreCase: false);
                IReadOnlyList<OnboardingLoaderVersion> builds = await _backend.ListLoaderVersionsAsync(loader, template.GameVersion, default);
                loaderVersion = template.LoaderVersion.Length == 0 ? builds.FirstOrDefault(item => item.Recommended) ?? builds.FirstOrDefault()
                    : builds.FirstOrDefault(item => string.Equals(item.Version, template.LoaderVersion, StringComparison.OrdinalIgnoreCase));
                if (loaderVersion is null) throw new InvalidOperationException($"没有找到兼容 Minecraft {template.GameVersion} 的 {template.Loader} {template.LoaderVersion} 版本。");
            }
            IOnboardingInstall install = _backend.InstallGame(new OnboardingGameVersion(template.GameVersion, template.GameVersion, "模板创建", true), loaderVersion, instanceName);
            while (!install.IsFinished)
            {
                _status = install.Status + (double.IsFinite(install.Progress) ? $"  {install.Progress * 100:0}%" : ""); if (_statusText is not null) _statusText.Text = _status;
                await Task.Delay(300);
            }
            if (!install.Succeeded) throw new InvalidOperationException(install.Error ?? "游戏安装失败。 ");
            _status = "游戏与加载器已安装，正在准备新实例的独立配置和模组列表…"; if (_statusText is not null) _statusText.Text = _status;
            string root = ModMinecraft.McFolderSelected;
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("当前没有选择游戏文件夹。");
            string folder = Path.Combine(root, "versions", instanceName);
            var instance = new ModMinecraft.McInstance(folder);
            instance.Load();
            if (template.DefaultMemoryMb is { } mb)
            {
                Settings.SetInstanceUserPreference("VersionRamType", 1, instance);
                Settings.SetInstanceUserPreference("VersionRamCustom", Math.Max(1, (int)Math.Ceiling(mb / 1024d)), instance);
            }
            Settings.SetInstanceUserPreference("VersionAdvanceJvm", template.DefaultJvmArguments ?? "", instance);
            ModPlan plan = await Task.Run(() => ResolveMods(instance, template));
            if (plan.Problems.Count > 0) WritePending(instance, template, plan.Problems);
            foreach ((ResourceProject project, ResourceVersion version) in plan.Ready)
                ModDownloadInstaller.Start(project, version, version.FileName, PCLCS.ResourceDownloadReason.Standalone, instance);
            ModMinecraft.McInstanceListForceRefresh = true;
            _status = $"实例“{instanceName}”已创建。" + (plan.Ready.Count > 0 ? $" {plan.Ready.Count} 个模组已交给现有下载任务。" : "") + (plan.Problems.Count > 0 ? " 未自动处理的模组：" + string.Join("；", plan.Problems) : "") + " 新实例可独立修改。";
        }
        catch (Exception errorCaught)
        {
            Logger.Warn(errorCaught, "按模板创建实例失败"); _status = "创建失败：" + errorCaught.Message;
        }
        finally { _busy = false; Refresh(); }
    }

    private sealed record ModPlan(List<(ResourceProject Project, ResourceVersion Version)> Ready, List<string> Problems);

    private static ModPlan ResolveMods(ModMinecraft.McInstance instance, InstanceTemplate template)
    {
        var ready = new List<(ResourceProject, ResourceVersion)>(); var problems = new List<string>();
        foreach (TemplateModRequirement item in template.Mods)
        {
            if (string.IsNullOrWhiteSpace(item.ProjectId)) { problems.Add($"{item.Name} 未填写 Modrinth 项目标识，仅记录在待处理清单"); continue; }
            try
            {
                ResourceProject project = ResourceProject.FromProjectId(item.ProjectId, ResourcePlatforms.Modrinth);
                IEnumerable<ResourceVersion> files = ResourceVersion.FromProjectId(project.Id, ResourcePlatforms.Modrinth, LoadDependencies: false)
                    .Where(file => file.DownloadUrls is { Count: > 0 } && ModDownloadInstaller.MatchesEnvironment(file, instance.Version.VanillaName, instance.Version.ModLoaders, project.ModLoaders));
                if (item.Version.Length > 0) files = files.Where(file => string.Equals(file.Id, item.Version, StringComparison.OrdinalIgnoreCase) || string.Equals(file.Display, item.Version, StringComparison.OrdinalIgnoreCase));
                ResourceVersion? chosen = files.OrderByDescending(file => file.ReleaseDate).FirstOrDefault();
                if (chosen is null) problems.Add($"{item.Name} 不兼容 Minecraft {instance.Version.VanillaName} / {template.Loader}"); else ready.Add((project, chosen));
            }
            catch (Exception error)
            {
                Logger.Warn(error, "预检模板模组失败：" + item.Name); problems.Add($"{item.Name} 查询失败（可能是网络或项目标识错误）");
            }
        }
        return new(ready, problems);
    }

    private static void WritePending(ModMinecraft.McInstance instance, InstanceTemplate template, IReadOnlyList<string> problems)
    {
        try
        {
            string file = Path.Combine(instance.PathVersion, "template-mods.pending.json");
            File.WriteAllText(file, JsonConvert.SerializeObject(new { templateId = template.Id, templateName = template.Name, createdAtUtc = DateTime.UtcNow, pending = template.Mods, problems }, Formatting.Indented));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Logger.Warn(error, "无法写入模板模组待处理清单。 "); }
    }

    private void Act(Action action, string caption)
    {
        try { action(); Refresh(); }
        catch (Exception error) { Fail(error, caption); }
    }

    private void Fail(Exception error, string caption)
    {
        Logger.Warn(error, caption); ModMain.Hint(caption + "：" + error.Message, ModMain.HintType.Red);
    }
}
