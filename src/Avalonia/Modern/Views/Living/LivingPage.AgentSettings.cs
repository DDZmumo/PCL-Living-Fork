// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class LivingPage : WorkspacePage
{
    private sealed record Service(string Label, string Note, string Icon, string Url, string Id, bool Anthropic = false);
    // Presets match the WPF GlassAgentSettingsPage. Selecting one never contacts it.
    private static readonly Service[] Services =
    [
        new("DeepSeek", "deepseek-chat", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
        new("OpenAI", "gpt-5.4", "OpenAI", "https://api.openai.com/v1", "gpt-5.4"),
        new("Claude", "claude-sonnet-4-6", "Claude", "https://api.anthropic.com", "claude-sonnet-4-6", true),
        new("Gemini", "gemini-2.5-pro", "Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-pro"),
        new("Qwen", "通义千问 · qwen-plus", "Qwen", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        new("GLM", "智谱 · glm-4.5", "Glm", "https://open.bigmodel.cn/api/paas/v4", "glm-4.5"),
        new("Kimi", "月之暗面 · kimi-k2", "Kimi", "https://api.moonshot.cn/v1", "kimi-k2-0905-preview"),
        new("MiniMax", "MiniMax-M1", "MiniMax", "https://api.minimaxi.com/v1", "MiniMax-M1"),
        new("豆包", "火山方舟 · doubao", "Doubao", "https://ark.cn-beijing.volces.com/api/v3", "doubao-seed-1-6"),
        new("Grok", "xAI · grok-3", "Grok", "https://api.x.ai/v1", "grok-3"),
        new("硅基流动", "SiliconFlow · DeepSeek-V3", "SiliconFlow", "https://api.siliconflow.cn/v1", "deepseek-ai/DeepSeek-V3"),
        new("OpenRouter", "多厂商聚合官方路由", "OpenRouter", "https://openrouter.ai/api/v1", "openai/gpt-5.4"),
    ];
    private const string LocalUrl = "http://127.0.0.1:11434/v1";
    private int agentTab;
    // Only loopback OpenAI-compatible profiles are usable without an in-memory key.
    internal void RestoreLocalAgent()
    {
        if (model == null && !Data.Anthropic && !string.IsNullOrWhiteSpace(Data.Model) &&
            Uri.TryCreate(Data.Endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback &&
            uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
            model = new AgentProviderConfig { ModelId = Data.Model, ApiKey = "", BaseUrl = Data.Endpoint,
                MaxContextWindowTokens = Math.Clamp(Data.AgentContext, 8192, 2_000_000) };
    }

    internal static Control ModelIcon(string endpoint, double size)
    {
        if (Services.FirstOrDefault(s => s.Url == endpoint) is { } service)
            return LivingBrands.Icon(service.Icon, size);
        return AgentModelCatalogService.IsLoopbackEndpoint(endpoint) ? LivingBrands.Icon("Local", size) :
            AgentIcon(Icon(Route.Sync), size);
    }

    internal void AgentSettings()
    {
        var ct = Token;
        var provider = Combo(["OpenAI 兼容", "Anthropic"], Data.Anthropic ? "Anthropic" : "OpenAI 兼容");
        var address = Edit("https://…", Data.Endpoint);
        var name = Edit("模型 ID", Data.Model);
        var credential = Edit(model?.ApiKey.Length > 0 ? "本次会话已设置" : "仅本次会话使用");
        credential.PasswordChar = '●';
        credential.IsUndoEnabled = false;
        var discovered = new ComboBox { PlaceholderText = "选择模型", IsVisible = knownModels.Length > 0, ItemsSource = knownModels };
        var catalog = knownModels;
        var context = Edit("8192 – 2000000", Data.AgentContext.ToString());
        var instructions = Edit("留空则只使用默认指令", Data.AgentInstructions);
        instructions.AcceptsReturn = true; instructions.Height = 108; instructions.MaxLength = 8000;
        instructions.TextWrapping = TextWrapping.Wrap;
        var effort = Combo(Efforts, Efforts[Math.Clamp(Data.AgentEffort, 0, 5)]);
        ToggleButton Switch(bool initial) => new() { IsChecked = initial, Classes = { "switch" } };
        var persona = Switch(Data.AgentPersona);
        var allowFiles = Switch(Data.AgentFiles);
        var allowImages = Switch(Data.AgentImages);
        var allowInspection = Switch(Data.AgentInspectionEnabled);
        var allowTools = Switch(Data.AgentLocalToolsEnabled);
        var allowSkills = Switch(Data.AgentSkills);
        var enabled = Switch(Data.AgentEnabled);
        var badge = SingleLine("", 12.5);
        badge.Classes.Add("muted");
        var statusDot = new Border { Width = 8, Height = 8, CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center };
        var avatar = Persona("Avatar", 46);
        avatar.Width = 46;
        avatar.Clip = new EllipseGeometry(new Rect(0, 0, 46, 46));
        var glyph = Surface(AgentIcon(Icon(Route.Agent), 22), "Picked", 23);
        glyph.Width = glyph.Height = 46;
        var identity = new Grid { Width = 46, Height = 46, Children = { glyph, avatar } };
        var status = Hint("所有更改都已保存");
        status.FontSize = 12.5;
        Button save = null!;
        var connections = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 7 };
        var tiles = new List<Button>();
        var official = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 6, RowSpacing = 6, IsVisible = false };
        int selected = Services.Any(x => x.Url == Data.Endpoint) ? 0 : AgentModelCatalogService.IsLoopbackEndpoint(Data.Endpoint) ? 1 : 2;
        var tabs = new Grid { ColumnDefinitions = new("*,*,*,*,*"), Width = 380, Height = 28 };
        var tabButtons = new List<Button>();
        var markers = new List<Border>();
        var pane = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Top };
        var pages = new List<StackPanel>();
        bool manual = false, forgetKey = false, changed = false;
        bool saving = false;
        save = new Button { Content = PCLCS.LauncherText.Get("保存"), Classes = { "slim", "primary" } };
        save.Click += async (_, _) =>
        {
            if (saving || !changed) return;
            saving = true;
            save.IsEnabled = false;
            try { await Guard(Save); }
            finally { saving = false; save.IsEnabled = changed; }
        };

        void SyncHeader()
        {
            string state = !Data.AgentEnabled ? "未开启 · 开启后，主页顶部会出现「Living」入口" :
                model == null ? "已开启 · 模型服务还没有配置完整" : $"已开启 · {model.ModelId}";
            if (Data.AgentEnabled && model != null && Uri.TryCreate(model.BaseUrl, UriKind.Absolute, out var uri))
                state += $" · {uri.Authority}";
            if (badge.Text != state)
            {
                badge.Text = state;
                ToolTip.SetTip(badge, state);
                statusDot.Bind(Border.BackgroundProperty,
                    new DynamicResourceExtension(!Data.AgentEnabled ? "Muted" : model == null ? "WarningInk" : "Action"));
            }
            avatar.IsVisible = Data.AgentPersona;
            glyph.IsVisible = !Data.AgentPersona;
            bool[] sections = [
                (provider.SelectedIndex == 1) != Data.Anthropic || (address.Text ?? "").Trim().TrimEnd('/') != Data.Endpoint ||
                    (name.Text ?? "").Trim() != Data.Model || !string.IsNullOrWhiteSpace(credential.Text) ||
                    forgetKey && model?.ApiKey.Length > 0,
                effort.SelectedIndex != Data.AgentEffort || context.Text != Data.AgentContext.ToString() ||
                    persona.IsChecked != Data.AgentPersona || (instructions.Text ?? "").Trim() != Data.AgentInstructions,
                allowFiles.IsChecked != Data.AgentFiles || allowImages.IsChecked != Data.AgentImages ||
                    allowInspection.IsChecked != Data.AgentInspectionEnabled || allowTools.IsChecked != Data.AgentLocalToolsEnabled,
                allowSkills.IsChecked != Data.AgentSkills, false
            ];
            changed = sections.Any(dirty => dirty);
            for (int i = 0; i < markers.Count; i++) markers[i].IsVisible = sections[i];
            save.IsEnabled = changed && !saving;
            status.Text = changed ? "有未保存的更改" : "所有更改都已保存";
            status.Classes.Set("muted", !changed);
        }

        void Dirty()
        {
            if (ct.IsCancellationRequested) return;
            SyncHeader();
        }

        int drawnSelection = -1;
        var officialLogo = new Border { Width = 25, Height = 25 };
        var officialLabel = SingleLine("", 11);
        officialLabel.Classes.Add("muted");
        var arrowTurn = new RotateTransform();
        var arrowMotion = new Motion(official, 0, .26, .94, v => arrowTurn.Angle = v * 180);
        bool presetsOpen = false;
        Service? shown = null;
        void DrawTiles()
        {
            var current = selected == 0 ? Services.FirstOrDefault(s => s.Url == address.Text &&
                s.Anthropic == (provider.SelectedIndex == 1)) : null;
            if (drawnSelection == selected && shown == current) return;
            drawnSelection = selected;
            shown = current;
            officialLogo.Child = current == null
                ? AgentIcon("M4,4H10V10H4Z M14,4H20V10H14Z M4,14H10V20H4Z M14,14H20V20H14Z", 19)
                : LivingBrands.Icon(current.Icon, 25);
            officialLabel.Text = current?.Label ?? "12 家官方预设";
            foreach (var tile in official.Children.OfType<Button>())
                tile.Classes.Set("activeSegment", ReferenceEquals(tile.Tag, current) && current != null);
            for (int i = 0; i < tiles.Count; i++)
            {
                var b = tiles[i];
                b.Bind(Button.BackgroundProperty, new DynamicResourceExtension(i == selected ? "Picked" : "Field"));
                b.Bind(Button.BorderBrushProperty, new DynamicResourceExtension(i == selected ? "Ink" : "LineBrush"));
            }
        }

        string Url()
        {
            var url = address.Text?.Trim().TrimEnd('/') ?? "";
            if (url != "" && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 ||
                uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
                !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback)))
                throw new IOException("请使用 HTTPS 或本机回环地址，地址中不能包含密钥。");
            return url;
        }
        string Key(string url)
        {
            var key = credential.Text?.Trim() ?? "";
            if (!forgetKey && key == "" && model != null && (model.BaseUrl ?? "") == url &&
                (model.Kind == AgentModelProviderKind.Anthropic) == (provider.SelectedIndex == 1))
                return model.ApiKey;
            return key;
        }
        void EndpointChanged()
        {
            credential.Clear();
            credential.PlaceholderText = "仅本次会话使用";
            catalog = [];
            discovered.ItemsSource = catalog;
            discovered.IsVisible = false;
            if (!manual)
            {
                selected = Services.Any(x => x.Url == address.Text) ? 0 : AgentModelCatalogService.IsLoopbackEndpoint(address.Text) ? 1 : 2;
                DrawTiles();
            }
            Dirty();
        }
        void ApplyService(int index, Service? service = null)
        {
            if (index == 0 && service == null)
            {
                presetsOpen = !presetsOpen;
                Reveal(official, presetsOpen);
                arrowMotion.To(presetsOpen ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
                return;
            }
            presetsOpen = false;
            Reveal(official, false);
            arrowMotion.To(0, !Data.Motion || Data.VisualMode == 2);
            if (index == 2 && selected == 2) { address.Focus(); return; }
            selected = index;
            manual = true;
            credential.Clear();
            provider.SelectedIndex = service?.Anthropic == true ? 1 : 0;
            address.Text = service?.Url ?? (index == 1 ? LocalUrl : "");
            name.Text = service?.Id ?? (index == 1 ? "qwen2.5-coder" : "");
            manual = false;
            DrawTiles(); Dirty();
        }
        void Tile(int index, Control mark, string title, string detail)
        {
            var b = Btn(title, () => ApplyService(index));
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Height = 57; b.Padding = new(10, 5);
            var line = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 9, VerticalAlignment = VerticalAlignment.Center };
            var caption = Stack(SingleLine(title, 12.5, true), index == 0 ? officialLabel : SingleLine(detail, 11));
            caption.Spacing = 2;
            Grid.SetColumn(caption, 1);
            line.Children.Add(mark); line.Children.Add(caption);
            if (index == 0)
            {
                var arrow = AgentIcon("M1 2L6 7L11 2", 11);
                arrow.RenderTransform = arrowTurn;
                Grid.SetColumn(arrow, 2); line.Children.Add(arrow);
            }
            b.Content = line;
            Grid.SetColumn(b, index);
            connections.Children.Add(b);
            tiles.Add(b);
        }
        Tile(0, officialLogo, "选择官方服务", "");
        Tile(1, LivingBrands.Icon("Local", 25), "本地部署", "Ollama / LM Studio");
        Tile(2, AgentIcon(Icon(Route.Sync), 22), "自定义", "其他兼容接口或中转");
        for (int i = 0; i < Services.Length; i++)
        {
            var service = Services[i];
            var b = Btn(service.Label, () => ApplyService(0, service));
            b.Tag = service;
            b.Classes.Add("segment");
            b.Content = Row(LivingBrands.Icon(service.Icon, 18), SingleLine(service.Label, 12));
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.CornerRadius = new(8);
            b.Height = 34;
            b.Padding = new(4);
            ToolTip.SetTip(b, service.Note + "  ·  " + service.Url);
            if (i % 3 == 0) official.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetColumn(b, i % 3); Grid.SetRow(b, i / 3);
            official.Children.Add(b);
        }
        DrawTiles();
        var fetch = AsyncBtn("获取模型", async () =>
        {
            string url = Url();
            bool anthropic = provider.SelectedIndex == 1;
            string key = Key(url);
            var kind = anthropic ? AgentModelProviderKind.Anthropic : AgentModelProviderKind.OpenAICompatible;
            if (key == "" && (anthropic || !AgentModelCatalogService.IsLoopbackEndpoint(url)))
                throw new IOException("请先填写 API Key。");
            var result = await AgentModelCatalogService.FetchModelsAsync(kind, url, key, cancellationToken: ct);
            if (ct.IsCancellationRequested || (provider.SelectedIndex == 1) != anthropic || Url() != url || key != Key(url)) return;
            catalog = result.Models.Select(m => m.Id).Distinct().ToArray();
            discovered.ItemsSource = catalog;
            discovered.IsVisible = catalog.Length > 0;
            if (catalog.Length > 0) discovered.IsDropDownOpen = true;
            else vm.Notify("没有找到可用模型。");
        });
        discovered.SelectionChanged += (_, _) => { if (discovered.SelectedItem is string id) name.Text = id; };
        var forget = Btn("清除密钥", () => { forgetKey = true; credential.Clear(); credential.PlaceholderText = "保存后清除"; Dirty(); });
        var keyActions = new WrapPanel { ItemSpacing = 5, LineSpacing = 5 };
        keyActions.Children.Add(forget);
        if (vm.Services.Credentials is { } store)
        {
            // Include the full path and protocol, not just the hostname. A profile
            // switch must never load or forward a different provider's key.
            (string Url, string Slot) Target()
            {
                var url = Url();
                if (url.Length == 0) throw new IOException("请先填写完整的接口地址。");
                return (url, (provider.SelectedIndex == 1 ? "anthropic:" : "openai:") + url);
            }
            keyActions.Children.Add(AsyncBtn("存入系统", async () =>
            {
                var target = Target();
                var secret = Key(target.Url);
                if (secret == "") throw new IOException("请先填写 API Key。");
                if (!await vm.Confirm("存入系统凭据", $"在 {store.Name} 保存或替换以下接口的密钥？\n{target.Url}") ||
                    ct.IsCancellationRequested || Target() != target || Key(target.Url) != secret) return;
                await store.SaveAsync(CredentialKind.Agent, target.Slot, secret, ct);
                if (!ct.IsCancellationRequested) vm.Notify("已保存到系统凭据。");
            }));
            keyActions.Children.Add(AsyncBtn("从系统读取", async () =>
            {
                var target = Target();
                var previous = credential.Text;
                var secret = await store.ReadAsync(CredentialKind.Agent, target.Slot, ct);
                if (ct.IsCancellationRequested || Target() != target || previous != credential.Text) return;
                if (secret == null) throw new IOException("此接口没有保存的密钥。");
                credential.Text = secret;
                forgetKey = false;
                Dirty();
            }));
            keyActions.Children.Add(AsyncBtn("移除已存密钥", async () =>
            {
                var target = Target();
                if (!await vm.Confirm("移除已存密钥", $"从 {store.Name} 移除以下接口的密钥？本次会话不变。\n{target.Url}") ||
                    ct.IsCancellationRequested || Target() != target) return;
                await store.RemoveAsync(CredentialKind.Agent, target.Slot, ct);
                if (!ct.IsCancellationRequested) vm.Notify("已移除系统中的密钥。");
            }));
        }
        var serviceGroup = Stack(connections, official, Hint("发送时会附带当前对话的上下文。切换服务或密钥后，旧对话仅供本次启动期间查看。"));
        serviceGroup.Margin = new(0, 12);
        var modelPage = Stack(SectionBox("选择服务", serviceGroup), SectionBox("连接",
            Setting("接口协议", "OpenAI 兼容的 Chat Completions，或 Anthropic Messages API。", provider),
            Setting("接口地址", "留空使用服务商默认地址。本机服务可填写回环地址。", address),
            Setting("API Key", "默认仅本次会话有效。系统凭据按接口地址和协议隔离，需要手动读取。", Stack(credential, keyActions)),
            Setting("模型", "填写模型 ID，也可以向当前接口查询。", Stack(name, discovered, fetch))));
        pages.Add(modelPage);
        pages.Add(Stack(SectionBox("回答",
            Setting("推理强度", "回答前思考的深度。越高越慢、用量越多。不确定时选「自动」。", effort),
            Setting("上下文窗口（tokens）", "按模型容量填写，范围 8192 至 2000000。超过估算值时会提示。", context),
            Setting("显示予生形象", "在欢迎页、回复和确认卡片中展示予生。", persona)),
            SectionBox("附加指令", Stack(Text("每次对话都会带上的约定"), instructions))));
        pages.Add(Stack(SectionBox("工具权限",
            Setting("文件附件", "通过加号或 @ 添加文本、配置或日志（含 .log.gz）。长日志会节选，请在发送前预览。", allowFiles),
            Setting("图片附件", "允许添加 PNG、JPEG 和 WebP 图片。模型需支持图像输入。", allowImages),
            Setting("本地检查", "从对话加号选择报错、模组或目录。先在本地预览，手动加入草稿才会成为附件。", allowInspection),
            Setting("允许模型请求本地检查", "需要文件附件和本地检查权限。仅检查当前实例、系统概况和已开启的内置技能。每次先确认读取，再预览并确认发送。模型需支持工具调用。", allowTools))));
        void SyncPermissions()
        {
            allowTools.IsEnabled = allowFiles.IsChecked == true && allowInspection.IsChecked == true;
            if (!allowTools.IsEnabled) allowTools.IsChecked = false;
        }
        allowFiles.IsCheckedChanged += (_, _) => SyncPermissions();
        allowInspection.IsCheckedChanged += (_, _) => SyncPermissions();
        SyncPermissions();
        var count = Hint("正在读取…");
        var skillRows = Stack();
        skillRows.Spacing = 0;
        int skillRevision = 0;
        async Task RefreshSkills()
        {
            int revision = ++skillRevision;
            skillRows.Children.Clear();
            skillRows.IsVisible = false;
            if (allowSkills.IsChecked != true) { count.Text = "技能已关闭"; return; }
            count.Text = "正在读取…";
            try
            {
                var list = await FindSkills(ct);
                if (ct.IsCancellationRequested || revision != skillRevision) return;
                count.Text = $"内置 {list.Count(s => s.IsBuiltIn)} 个，自定义 {list.Count(s => !s.IsBuiltIn)} 个";
                foreach (var skill in list.OrderBy(s => !s.IsBuiltIn).ThenBy(s => s.Name, StringComparer.CurrentCulture))
                {
                    var row = Pair(Caption(skill.Name, skill.Description), Chip(skill.IsBuiltIn ? "内置" : "自定义", 12, !skill.IsBuiltIn));
                    row.Margin = new(0, 10);
                    if (skillRows.Children.Count > 0) skillRows.Children.Add(Divider());
                    skillRows.Children.Add(row);
                }
                skillRows.IsVisible = list.Count > 0;
            }
            catch (Exception e)
            {
                if (!ct.IsCancellationRequested && revision == skillRevision) count.Text = "读取技能失败 · " + e.Message;
            }
        }
        var browseSkills = Btn("打开文件夹", () => {
            PclAgentSkillsCatalog.EnsureUserSkillsDirectory(SkillDirectory);
            Open(SkillDirectory);
        });
        var skills = SectionBox("技能（Skills）",
            Setting("启用技能", "在对话加号中选择内置指南或自定义 SKILL.md，只读取说明，不运行脚本。", allowSkills),
            Lines(0, Pair(Stack(Text("已发现的技能"), count), Row(AsyncBtn("刷新", RefreshSkills), browseSkills)), skillRows),
            Hint("把含 SKILL.md 的文件夹放进技能目录，文件夹名需与技能名称相同。"));
        skills.Loaded += (_, _) => { if (skillRevision == 0) _ = RefreshSkills(); };
        allowSkills.IsCheckedChanged += (_, _) => { if (agentTab == 3) _ = RefreshSkills(); else skillRevision = 0; };
        pages.Add(Stack(skills, McpSettings()));
        var paths = new List<Control>();
        foreach (var (title, path) in new[] { ("游戏目录", vm.Root), ("当前实例", vm.Selected?.Folder),
            ("启动器配置", DesktopPaths.Config), ("启动器数据", DesktopPaths.Data) })
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
            paths.Add(Pair(Caption(title, path), Symbol("M2,6H9L12,9H22V20H2Z M2,10H22", "打开文件夹", () => Open(path))));
        }
        paths.Add(Hint("这些目录仅供你打开查看，不会自动发送给模型。"));
        pages.Add(Stack(SectionBox("文件夹", paths.ToArray())));

        void SelectTab(int index)
        {
            if (pane.Children.Count != 0 && index == agentTab) return;
            bool opening = pane.Children.Count == 0;
            double direction = index > agentTab ? 1 : -1;
            agentTab = index;
            pane.Children.Clear();
            pane.Children.Add(pages[index]);
            for (int i = 0; i < tabButtons.Count; i++)
                tabButtons[i].Classes.Set("activeSegment", i == index);
            viewer.Offset = default;
            var pose = new Pose(pages[index]);
            var motion = new Motion(pages[index], 0, .32, .93, t =>
            {
                pose.Offset.X = direction * 24 * (1 - Motion.Unit(t));
                pose.Apply(t, 0);
            });
            motion.To(0, true);
            motion.To(1, opening || !Data.Motion || Data.VisualMode == 2);
        }
        foreach (string title in new[] { "模型", "对话", "工具", "扩展", "文件夹" })
        {
            int i = tabButtons.Count;
            var b = Btn(title, () => SelectTab(i));
            b.Classes.Clear(); b.Classes.Add("segment");
            var dot = new Border { Width = 5, Height = 5, CornerRadius = new(3), IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new(0, 2, 0, 0) };
            dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Action"));
            markers.Add(dot);
            var tabTitle = SingleLine(title, 13);
            tabTitle.HorizontalAlignment = HorizontalAlignment.Center;
            b.Content = new Grid { MinWidth = 42, Children = { tabTitle, dot } };
            Avalonia.Automation.AutomationProperties.SetName(b, title);
            Grid.SetColumn(b, i);
            tabs.Children.Add(b); tabButtons.Add(b);
        }

        async Task Save()
        {
            if (livingView?.Busy == true) throw new IOException("请先结束附件操作或停止当前回复。");
            if (!int.TryParse(context.Text, out int max) || max is < 8192 or > 2_000_000)
                throw new IOException("上下文窗口应在 8192 至 2000000 之间。");
            string url = Url(), id = name.Text?.Trim() ?? "", key = Key(url);
            bool anthropic = provider.SelectedIndex == 1;
            AgentProviderConfig? next = null;
            if (id != "" && (key.Length > 0 || !anthropic && AgentModelCatalogService.IsLoopbackEndpoint(url)))
            {
                next = new AgentProviderConfig { ModelId = id, ApiKey = key, BaseUrl = url, MaxContextWindowTokens = max,
                    Kind = anthropic ? AgentModelProviderKind.Anthropic : AgentModelProviderKind.OpenAICompatible };
                using var probe = AgentProviderFactory.CreateChatClient(next);
            }
            else if (key.Length > 0) throw new IOException("请填写模型 ID。");
            // Never keep old keys on the conversation. Older threads stay readable,
            // but their message history and queued attachments cannot reach a new destination.
            bool archive = model != null && (next == null || model.Kind != next.Kind ||
                model.BaseUrl != next.BaseUrl || model.ApiKey != next.ApiKey) && livingView?.HasActiveHistory == true;
            if (archive && !await vm.Confirm("切换模型服务或密钥",
                "将新建对话，旧对话、草稿和排队消息会在本次启动期间保留为只读记录。它们不会发送至新服务。继续吗？")) return;
            if (ct.IsCancellationRequested || livingView?.Busy == true) return;
            var previous = (Data.Model, Data.Endpoint, Data.Anthropic, Data.AgentContext, Data.AgentInstructions,
                Data.AgentFiles, Data.AgentImages, Data.AgentSkills, Data.AgentInspectionEnabled, Data.AgentPersona, Data.AgentEffort,
                Data.AgentLocalToolsEnabled);
            Data.Model = id; Data.Endpoint = url; Data.Anthropic = anthropic;
            Data.AgentContext = max;
            Data.AgentInstructions = instructions.Text?.Trim() ?? "";
            Data.AgentFiles = allowFiles.IsChecked == true;
            Data.AgentImages = allowImages.IsChecked == true;
            Data.AgentSkills = allowSkills.IsChecked == true;
            Data.AgentInspectionEnabled = allowInspection.IsChecked == true;
            Data.AgentLocalToolsEnabled = allowTools.IsChecked == true;
            Data.AgentPersona = persona.IsChecked == true;
            Data.AgentEffort = Math.Max(0, effort.SelectedIndex);
            if (!vm.TrySave())
            {
                (Data.Model, Data.Endpoint, Data.Anthropic, Data.AgentContext, Data.AgentInstructions, Data.AgentFiles,
                    Data.AgentImages, Data.AgentSkills, Data.AgentInspectionEnabled, Data.AgentPersona, Data.AgentEffort,
                    Data.AgentLocalToolsEnabled) = previous;
                status.Text = "保存失败，已保留表单内容";
                return;
            }
            if (archive) livingView?.ArchiveForProviderChange();
            bool disconnect = mcp != null && (next == null || model == null || model.Kind != next.Kind ||
                model.BaseUrl != next.BaseUrl || model.ApiKey != next.ApiKey);
            model = next;
            if (disconnect) _ = DisconnectMcpAsync();
            knownModels = catalog;
            credential.Clear(); forgetKey = false;
            credential.PlaceholderText = next?.ApiKey.Length > 0 ? "本次会话已设置" : "仅本次会话使用";
            changed = false;
            SyncHeader();
            livingView?.RefreshConfig(previous.AgentPersona != Data.AgentPersona && !archive);
            vm.Notify(next == null && id != "" ? "设置已保存。发送前请填写 API Key。" : "所有更改都已保存");
        }

        var clear = AsyncBtn("清除全部对话", async () =>
        {
            if (!await vm.Confirm("清除全部对话", "删除本次启动以来的全部聊天记录、只读记录、草稿和排队消息？此操作无法撤销。") ||
                ct.IsCancellationRequested) return;
            livingView?.Clear();
            vm.Notify("已清除全部对话。");
        });
        clear.Bind(Button.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var reset = AsyncBtn("恢复默认", async () =>
        {
            if (!await vm.Confirm("恢复默认", "将 LivingAgent 表单恢复为默认值？点击保存后生效。")) return;
            ApplyService(2);
            provider.SelectedIndex = 0;
            address.Clear(); credential.Clear(); name.Clear(); instructions.Clear();
            forgetKey = true;
            context.Text = PclAgentOptions.DefaultContextWindowTokens.ToString();
            persona.IsChecked = allowFiles.IsChecked = allowImages.IsChecked = allowSkills.IsChecked = allowInspection.IsChecked = true;
            allowTools.IsChecked = false;
            effort.SelectedIndex = 0;
            Dirty();
        });
        reset.Bind(Button.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        var label = Stack(Text("LivingAgent", 20, true), Leading(statusDot, badge, 7));
        label.Spacing = 4;
        var column = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 14 };
        column.Children.Add(identity); Grid.SetColumn(label, 1); column.Children.Add(label);
        var header = new GlassPanel { Child = Pair(column, Row(Text("启用", 13), enabled)), Padding = new(16, 14, 18, 14), CornerRadius = new(14) };
        var segments = new GlassPanel { Child = tabs, CornerRadius = new(18), Padding = new(4),
            HorizontalAlignment = HorizontalAlignment.Left };
        var top = Stack(header, Pair(segments, clear));
        top.Spacing = 14;
        top.Margin = new(0, 10, 0, 8);
        var footer = new GlassPanel { Child = Pair(status, Row(reset, save)), Padding = new(16, 9, 10, 9), Margin = new(0, 4, 0, 12) };
        reset.MinWidth = save.MinWidth = 88;
        var clearLabel = clear.Content;
        var clearIcon = AgentIcon(Filled(PCLCS.LegacyBaseIcons.IconButtonDelete), 14);
        ToolTip.SetTip(clear, "清除全部对话");
        Avalonia.Automation.AutomationProperties.SetName(clear, "清除全部对话");
        documentHost.RowDefinitions = new("Auto,*,Auto");
        Grid.SetRow(viewer, 1); Grid.SetRow(footer, 2);
        documentHost.Children.Add(top); documentHost.Children.Add(footer);
        body.Children.Add(pane);
        documentHost.SizeChanged += (_, e) =>
        {
            // A leaving page may still be arranged after the active host changed.
            double w = e.NewSize.Width;
            tabs.Width = Math.Clamp(w - (w < 460 ? 60 : 136), 210, 380);
            clear.Content = w < 460 ? clearIcon : clearLabel;
            clear.Padding = w < 460 ? new Thickness(8, 0) : new Thickness(12, 4);
            status.IsVisible = w >= 370;
            connections.ColumnDefinitions = new(w < 496 ? "*" : "*,*,*");
            connections.RowDefinitions = new(w < 496 ? "Auto,Auto,Auto" : "Auto");
            connections.RowSpacing = 6;
            for (int i = 0; i < tiles.Count; i++)
            {
                Grid.SetRow(tiles[i], w < 496 ? i : 0);
                Grid.SetColumn(tiles[i], w < 496 ? 0 : i);
            }
        };
        enabled.IsCheckedChanged += (_, _) =>
        {
            Data.AgentEnabled = enabled.IsChecked == true;
            if (!Data.AgentEnabled) { livingView?.Stop(); _ = DisconnectMcpAsync(); }
            if (TopLevel.GetTopLevel(deck) is MainWindow window) window.SetAgentAvailable(Data.AgentEnabled);
            bool saved = vm.TrySave();
            SyncHeader();
            if (!saved) status.Text = "启用状态仅在本次运行生效";
        };
        address.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) EndpointChanged(); };
        provider.SelectionChanged += (_, _) => EndpointChanged();
        foreach (var field in new[] { credential, name, context, instructions })
            field.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Dirty(); };
        effort.SelectionChanged += (_, _) => Dirty();
        foreach (var option in new[] { persona, allowFiles, allowImages, allowInspection, allowTools, allowSkills }) option.IsCheckedChanged += (_, _) => Dirty();
        SelectTab(agentTab);
        SyncHeader();
    }
}
