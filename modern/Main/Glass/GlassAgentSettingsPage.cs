// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLCS;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Web;
using PCLLF.Agent.Core.Workspace;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Tone = PCLCS.ModDependencyTone;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// 更多 → LivingAgent. A fixed header carries the on/off switch and the live status. Tabs split the settings into
/// model service, conversation, tools, extensions and folders; one section shows at a time. The enable switch and the
/// key and file actions apply at once. Every other edit stays in the form until Save in the footer. The footer and
/// a dot on each tab show what is unsaved.
/// </summary>
internal sealed class GlassAgentSettingsPage : ContentControl
{
    private static readonly AgentReasoningEffortLevel[] ReasoningLevels =
    [
        AgentReasoningEffortLevel.Auto,
        AgentReasoningEffortLevel.Low,
        AgentReasoningEffortLevel.Medium,
        AgentReasoningEffortLevel.High,
        AgentReasoningEffortLevel.ExtraHigh,
        AgentReasoningEffortLevel.Max
    ];
    private static readonly string[] ReasoningLabels = ["自动", "低", "中", "高", "极高", "最高"];

    private sealed record Preset(
        string Label,
        string Note,
        AgentBrandKind Brand,
        AgentModelProviderKind Kind,
        string BaseUrl,
        string ModelId,
        bool AllowEditBaseUrl = false);

    private static readonly Preset[] OfficialPresets =
    [
        new("DeepSeek", "deepseek-chat", AgentBrandKind.DeepSeek, AgentModelProviderKind.OpenAICompatible, "https://api.deepseek.com/v1", "deepseek-chat"),
        new("OpenAI", "gpt-5.4", AgentBrandKind.OpenAI, AgentModelProviderKind.OpenAICompatible, "https://api.openai.com/v1", "gpt-5.4"),
        new("Claude", "claude-sonnet-4-6", AgentBrandKind.Claude, AgentModelProviderKind.Anthropic, "https://api.anthropic.com", "claude-sonnet-4-6"),
        new("Gemini", "gemini-2.5-pro", AgentBrandKind.Gemini, AgentModelProviderKind.OpenAICompatible, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-pro"),
        new("Qwen", "通义千问 · qwen-plus", AgentBrandKind.Qwen, AgentModelProviderKind.OpenAICompatible, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        new("GLM", "智谱 · glm-4.5", AgentBrandKind.Glm, AgentModelProviderKind.OpenAICompatible, "https://open.bigmodel.cn/api/paas/v4", "glm-4.5"),
        new("Kimi", "月之暗面 · kimi-k2", AgentBrandKind.Kimi, AgentModelProviderKind.OpenAICompatible, "https://api.moonshot.cn/v1", "kimi-k2-0905-preview"),
        new("MiniMax", "MiniMax-M1", AgentBrandKind.MiniMax, AgentModelProviderKind.OpenAICompatible, "https://api.minimaxi.com/v1", "MiniMax-M1"),
        new("豆包", "火山方舟 · doubao", AgentBrandKind.Doubao, AgentModelProviderKind.OpenAICompatible, "https://ark.cn-beijing.volces.com/api/v3", "doubao-seed-1-6"),
        new("Grok", "xAI · grok-3", AgentBrandKind.Grok, AgentModelProviderKind.OpenAICompatible, "https://api.x.ai/v1", "grok-3"),
        new("硅基流动", "SiliconFlow · DeepSeek-V3", AgentBrandKind.SiliconFlow, AgentModelProviderKind.OpenAICompatible, "https://api.siliconflow.cn/v1", "deepseek-ai/DeepSeek-V3"),
        new("OpenRouter", "多厂商聚合官方路由", AgentBrandKind.OpenRouter, AgentModelProviderKind.OpenAICompatible, "https://openrouter.ai/api/v1", "openai/gpt-5.4")
    ];

    private static readonly Preset LocalPreset = new(
        "本地部署", "Ollama / LM Studio", AgentBrandKind.Local,
        AgentModelProviderKind.OpenAICompatible, "http://127.0.0.1:11434/v1", "qwen2.5-coder", AllowEditBaseUrl: true);

    // In WebSearchBackendKind order. DuckDuckGo needs no address or key; SearXNG needs only its address.
    private static readonly string[] SearchBackends = ["DuckDuckGo（无需密钥）", "Tavily", "博查 Bocha", "Brave Search", "SearXNG（自建）"];

    private enum Tab { Model, Conversation, Tools, Extensions, Folders }
    private static readonly string[] TabLabels = ["模型", "对话", "工具", "扩展", "文件夹"];
    private const double TabTravel = 24;

    private readonly GlassPageResources _resources;
    private readonly Action _onConfigChanged;

    // Header
    private readonly CheckBox _enabledSwitch;
    private Border? _headerAvatarBadge;
    private Border? _headerGlyphBadge;
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText;
    private readonly SegmentBar _tabs;
    private readonly StackPanel[] _pages;
    private readonly ContentControl _pageHost = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TranslateTransform _pageShift = new();
    private readonly SpringMotion _pageMotion;
    private Tab _tab = Tab.Model;
    private int _direction = 1;

    // Model
    private readonly List<(Preset Preset, Button Tile)> _officialTiles = new();
    private readonly Button _chooseOfficialTile;
    private readonly Button _localTile;
    private readonly Button _customTile;
    private readonly Expander _officialExpander;
    private readonly RotateTransform _serviceChevron = new();
    private readonly ContentControl _officialIconHost = new() { Width = 30, Height = 30, Focusable = false, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _selectedOfficialNote;
    private AgentBrandKind? _shownOfficialIconBrand;
    private bool _customEndpointSelected;
    private readonly ComboBox _providerCombo;
    private readonly TextBox _baseUrlBox;
    private readonly GlassSettingRow _baseUrlRow;
    private readonly PasswordBox _apiKeyBox;
    private readonly TextBlock _apiKeyPlaceholder;
    private readonly Button _clearApiKeyBtn;
    private readonly GlassSettingRow _apiKeyRow;
    private readonly ComboBox _modelIdCombo;
    private readonly Button _fetchModelsBtn;
    private readonly GlassSettingRow _modelRow;

    // Conversation
    private readonly SegmentBar _effortBar;
    private readonly TextBox _contextLimit;
    private readonly CheckBox _personaVisualsSwitch;
    private readonly TextBox _customInstructionsBox;

    // Tools
    private readonly CheckBox _shellSwitch;
    private readonly CheckBox _hostedWebSearchSwitch;
    private readonly CheckBox _webSearchSwitch;
    private readonly GlassSettingRow _webSearchRow;
    private readonly ComboBox _searchBackendCombo;
    private readonly TextBox _searchBaseUrlBox;
    private readonly TextBlock _searchUrlPlaceholder;
    private readonly GlassSettingRow _searchUrlRow;
    private readonly PasswordBox _searchApiKeyBox;
    private readonly TextBlock _searchKeyPlaceholder;
    private readonly Button _clearSearchKeyBtn;
    private readonly GlassSettingRow _searchKeyRow;

    // Extensions
    private readonly CheckBox _skillsSwitch;
    private readonly GlassSettingRow _skillsRow;
    private readonly GlassSettingRowStack _skillList = new();
    private readonly CheckBox _mcpSwitch;
    private readonly GlassSettingRow _mcpRow;
    private readonly GlassSettingRowStack _mcpList = new();
    private readonly Button _probeMcpBtn;
    private int _skillsRevision;

    // Folders
    private readonly GlassSettingRowStack _workspaceRows;
    private readonly TextBlock _workspaceNote;

    // Footer
    private readonly TextBlock _footerStatus;
    private readonly Button _saveBtn;

    private List<string> _discoveredModels = new();
    private string _discoveredModelsEndpoint = string.Empty;
    private CancellationTokenSource? _fetchModelsCts;
    private bool _loading;

    internal ScrollViewer Scroll { get; }

    private readonly bool _classic;

    private GlassSettingRowStack Group(Panel sections, string title)
    {
        if (!_classic) return GlassSettingRows.Group(sections, title);
        var rows = new GlassSettingRowStack();
        var card = ClassicPageStyle.Card(rows, new Thickness(20, 36, 20, 8), title);
        card.Margin = new Thickness(3, 3, 3, 12);
        AutomationProperties.SetName(card, title);
        sections.Children.Add(card);
        return rows;
    }

    internal GlassAgentSettingsPage(Action onConfigChanged, Func<Task>? clearHistory = null, bool classicStyle = false)
    {
        _classic = classicStyle;
        _onConfigChanged = onConfigChanged ?? throw new ArgumentNullException(nameof(onConfigChanged));

        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        SetResourceReference(FontFamilyProperty, "GlassPresentationFont");

        _enabledSwitch = GlassSettingRows.Switch(null);
        AutomationProperties.SetName(_enabledSwitch, LauncherText.Get("启用 LivingAgent"));
        _statusText = _resources.Note("", 12.5);
        _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusText.TextWrapping = TextWrapping.NoWrap;
        _tabs = new SegmentBar(TabLabels, 76, "LivingAgent 设置分类", _classic);

        // ---- Model service: Java-style collapsible official picker + local + custom.
        var model = new StackPanel();
        var services = Group(model, LauncherText.Get("选择服务"));
        var serviceChoice = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var officialList = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, -8, -8), IsEnabled = false };
        _officialExpander = new Expander { Style = _resources.Style("GlassJavaVendorExpander"), Content = officialList };

        _selectedOfficialNote = ServiceSubtitle("");
        _officialIconHost.Margin = new Thickness(0, 0, 12, 0);
        Grid chooserBody = ServiceTileBody(_officialIconHost, "选择官方服务", _selectedOfficialNote);
        chooserBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var arrow = new Path
        {
            Data = Geometry.Parse("M1,1 L5,5 9,1"),
            Stretch = Stretch.Uniform,
            Width = 12,
            Height = 7,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = _serviceChevron
        };
        arrow.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        Grid.SetColumn(arrow, 2);
        chooserBody.Children.Add(arrow);

        _chooseOfficialTile = ServiceChoiceTile(chooserBody, "选择官方服务", () => ShowOfficialServices(!_officialExpander.IsExpanded));
        _chooseOfficialTile.Margin = new Thickness(0, 0, 4, 0);
        AutomationProperties.SetHelpText(_chooseOfficialTile, "展开官方模型服务列表");

        _localTile = ServiceChoiceTile(
            ServiceTileBody(GlassAgentBrandIcons.Create(LocalPreset.Brand, 30, new Thickness(0, 0, 12, 0)), LocalPreset.Label, ServiceSubtitle(LocalPreset.Note)),
            LocalPreset.Label,
            () => { SelectPreset(LocalPreset); ShowOfficialServices(false); });
        _localTile.Margin = new Thickness(4, 0, 4, 0);

        _customTile = ServiceChoiceTile(
            ServiceTileBody(GlassAgentBrandIcons.Create(AgentBrandKind.Custom, 30, new Thickness(0, 0, 12, 0)), "自定义", ServiceSubtitle("其他兼容接口或中转")),
            "自定义服务",
            () =>
            {
                _customEndpointSelected = true;
                ShowOfficialServices(false);
                UpdateServiceTiles();
                _baseUrlBox.Focus();
                _baseUrlBox.SelectAll();
            });
        _customTile.Margin = new Thickness(4, 0, 0, 0);

        foreach (Preset preset in OfficialPresets)
        {
            Button choice = ServiceChoiceTile(
                ServiceTileBody(GlassAgentBrandIcons.Create(preset.Brand, 30, new Thickness(0, 0, 12, 0)), preset.Label, ServiceSubtitle(preset.Note)),
                preset.Label,
                () => SelectPreset(preset));
            choice.Margin = new Thickness(0, 0, 8, 8);
            _officialTiles.Add((preset, choice));
            officialList.Children.Add(choice);
        }

        serviceChoice.Children.Add(new UniformGrid { Columns = 3, Children = { _chooseOfficialTile, _localTile, _customTile } });
        serviceChoice.Children.Add(_officialExpander);
        serviceChoice.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape && _officialExpander.IsExpanded)
            {
                args.Handled = true;
                ShowOfficialServices(false);
            }
        };

        var privacy = _resources.Note(LauncherText.Get("对话内容和工具返回的结果会发送给所选的模型服务。"), 12);
        privacy.Margin = new Thickness(2, 12, 0, 14);
        services.Children.Add(new StackPanel { Children = { serviceChoice, privacy } });

        var connection = Group(model, LauncherText.Get("连接"));
        _providerCombo = new ComboBox
        {
            Style = _resources.Style("GlassPresentationComboBox"),
            Width = GlassSettingRows.ControlWidth,
            ItemsSource = new[] { "OpenAI 兼容", "Anthropic（Claude）" }
        };
        GlassSettingRows.Row(connection, LauncherText.Get("接口协议"), LauncherText.Get("OpenAI 兼容的 Chat Completions，或 Anthropic Messages API。"), _providerCombo);

        _baseUrlBox = FullWidthTextBox();
        _baseUrlRow = GlassSettingRows.Row(connection, LauncherText.Get("接口地址"), LauncherText.Get("官方预设接口地址已锁定；本地部署或自定义可自由修改。"),
            GlassDialogControls.WithPlaceholder(_baseUrlBox, "https://api.deepseek.com/v1"), wide: true);

        (_apiKeyBox, _apiKeyPlaceholder, Grid apiKeyField) = PasswordField("API Key");
        _clearApiKeyBtn = FieldAction("清除", GlassControls.Tone.Danger, paired: true);
        _clearApiKeyBtn.ToolTip = LauncherText.Get("清除本机保存的模型 API Key");
        _clearApiKeyBtn.Click += (_, _) => ClearSavedKey(search: false);
        _apiKeyRow = GlassSettingRows.Row(connection, "API Key", null, WithTrailing(apiKeyField, _clearApiKeyBtn), wide: true);

        _modelIdCombo = new ComboBox
        {
            Style = _resources.Style("GlassPresentationComboBox"),
            IsEditable = true,
            IsTextSearchEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Width = double.NaN,
            ItemTemplate = GlassAgentBrandIcons.CreateModelItemTemplate(() => (_baseUrlBox.Text, ModelProvider), 14)
        };
        AutomationProperties.SetName(_modelIdCombo, LauncherText.Get("模型"));
        _fetchModelsBtn = FieldAction("获取模型列表", paired: true);
        _fetchModelsBtn.Click += async (_, _) => await FetchModelsFromEndpointAsync(silent: false);
        _modelRow = GlassSettingRows.Row(connection, LauncherText.Get("模型"), null, WithTrailing(_modelIdCombo, _fetchModelsBtn), wide: true);

        // ---- Conversation: how the model answers.
        var conversation = new StackPanel();
        var answer = Group(conversation, LauncherText.Get("回答"));
        _effortBar = new SegmentBar(ReasoningLabels, 58, "推理强度", _classic);
        GlassSettingRows.Row(answer, LauncherText.Get("推理强度"), LauncherText.Get("回答前思考的深度。越高越慢、用量越多。不确定时选「自动」。"),
            new StackPanel { Children = { _effortBar } }, wide: true);
        _contextLimit = FullWidthTextBox();
        _contextLimit.Width = GlassSettingRows.ControlWidth;
        GlassSettingRows.Row(answer, LauncherText.Get("上下文窗口（tokens）"),
            LauncherText.Get("按模型的实际容量填写，范围 8192 至 2000000。用到 95% 时会自动压缩较早的对话。"), _contextLimit);
        _personaVisualsSwitch = GlassSettingRows.Switch(null);
        GlassSettingRows.Row(answer, LauncherText.Get("显示予生形象"),
            LauncherText.Get("在 AI 欢迎页、予生头像、思考确认状态和崩溃审查按钮中展示予生形象。"), _personaVisualsSwitch);

        var instructions = Group(conversation, LauncherText.Get("附加指令"));
        _customInstructionsBox = FullWidthTextBox();
        _customInstructionsBox.AcceptsReturn = true;
        _customInstructionsBox.TextWrapping = TextWrapping.Wrap;
        _customInstructionsBox.Height = 132;
        _customInstructionsBox.VerticalContentAlignment = VerticalAlignment.Top;
        _customInstructionsBox.Padding = new Thickness(12, 8, 12, 8);
        _customInstructionsBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        GlassSettingRows.Row(instructions, LauncherText.Get("每次对话都会带上的约定"), LauncherText.Get("例如用中文简洁回答、优先保留某个 Mod、先说明再动手。"),
            WithTopAlignedPlaceholder(_customInstructionsBox, "留空则只使用默认指令"), wide: true);

        // ---- Tools: each stays off until allowed here.
        var toolsPage = new StackPanel();
        var tools = Group(toolsPage, LauncherText.Get("工具权限"));
        var toolsNote = _resources.Note(LauncherText.Get("只有在这里开启的工具，LivingAgent 才能使用。会改动文件、账号或设置的操作，默认会先请你确认。"), 12.5);
        toolsNote.TextWrapping = TextWrapping.Wrap;
        toolsNote.Margin = new Thickness(0, 12, 0, 12);
        tools.Children.Add(toolsNote);
        _shellSwitch = GlassSettingRows.Switch(null);
        GlassSettingRows.Row(tools, LauncherText.Get("系统工具"), LauncherText.Get("查看系统信息和进程。运行命令、结束进程或读写剪贴板前会先询问。"), _shellSwitch);
        _hostedWebSearchSwitch = GlassSettingRows.Switch(null);
        GlassSettingRows.Row(tools, LauncherText.Get("模型自带的联网搜索"), LauncherText.Get("使用模型服务商提供的搜索，需要当前接口支持。"), _hostedWebSearchSwitch);
        _webSearchSwitch = GlassSettingRows.Switch(null);
        _webSearchRow = GlassSettingRows.Row(tools, LauncherText.Get("网页搜索与读取"), LauncherText.Get("用下面选择的搜索引擎查找资料，并读取网页内容。"), _webSearchSwitch);

        // The search engine settings open under their switch, and only ask for what the chosen engine needs.
        var search = new GlassSettingRowStack();
        _searchBackendCombo = new ComboBox
        {
            Style = _resources.Style("GlassPresentationComboBox"),
            Width = GlassSettingRows.ControlWidth,
            ItemsSource = SearchBackends
        };
        GlassSettingRows.Row(search, LauncherText.Get("搜索引擎"), null, _searchBackendCombo);
        _searchBaseUrlBox = FullWidthTextBox();
        Grid searchUrlField = GlassDialogControls.WithPlaceholder(_searchBaseUrlBox, LauncherText.Get("留空使用官方地址"));
        _searchUrlPlaceholder = searchUrlField.Children.OfType<TextBlock>().Single();
        _searchUrlRow = GlassSettingRows.Row(search, LauncherText.Get("搜索接口地址"), null, searchUrlField, wide: true);
        (_searchApiKeyBox, _searchKeyPlaceholder, Grid searchKeyField) = PasswordField("搜索 API Key");
        _clearSearchKeyBtn = FieldAction("清除", GlassControls.Tone.Danger, paired: true);
        _clearSearchKeyBtn.ToolTip = LauncherText.Get("清除本机保存的搜索 API Key");
        _clearSearchKeyBtn.Click += (_, _) => ClearSavedKey(search: true);
        _searchKeyRow = GlassSettingRows.Row(search, LauncherText.Get("搜索 API Key"), null, WithTrailing(searchKeyField, _clearSearchKeyBtn), wide: true);
        _webSearchRow.AddBelow(SubCard(search));

        // ---- Extensions: skills and external MCP servers, each listed with its state.
        var extensions = new StackPanel();
        var skills = Group(extensions, LauncherText.Get("技能（Skills）"));
        _skillsSwitch = GlassSettingRows.Switch(null);
        GlassSettingRows.Row(skills, LauncherText.Get("启用 Skills"),
            LauncherText.Get("按需加载排错指南（崩溃诊断、Mod 与光影冲突、性能调优）和你自己写的 SKILL.md。只读取 Markdown，不会运行脚本。"), _skillsSwitch);
        var openSkills = FieldAction("打开文件夹");
        openSkills.Click += (_, _) => OpenSkillsDirectory();
        var refreshSkills = FieldAction("刷新");
        refreshSkills.Margin = new Thickness(8, 0, 0, 0);
        refreshSkills.Click += async (_, _) => await RefreshSkillsAsync();
        _skillsRow = GlassSettingRows.Row(skills, LauncherText.Get("已发现的技能"), LauncherText.Get("正在读取…"),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { openSkills, refreshSkills } });
        _skillsRow.AddBelow(SubCard(_skillList));

        var mcp = Group(extensions, LauncherText.Get("MCP 服务器（高级）"));
        _mcpSwitch = GlassSettingRows.Switch(null);
        GlassSettingRows.Row(mcp, LauncherText.Get("启用外部 MCP 服务器"),
            LauncherText.Get("读取与 Claude、Codex 兼容的 mcp.json（stdio 与 HTTP）。外部工具每次执行前都会请你确认。"), _mcpSwitch);
        var openMcp = FieldAction("打开 mcp.json");
        openMcp.Click += (_, _) => OpenMcpConfigFile();
        _probeMcpBtn = FieldAction("检测连接");
        _probeMcpBtn.Margin = new Thickness(8, 0, 0, 0);
        _probeMcpBtn.Click += async (_, _) => await ProbeMcpServersAsync();
        _mcpRow = GlassSettingRows.Row(mcp, LauncherText.Get("服务器"), null,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { openMcp, _probeMcpBtn } });
        _mcpRow.AddBelow(SubCard(_mcpList));

        // ---- Folders: where file tools may read and write.
        var folders = new StackPanel();
        _workspaceRows = Group(folders, LauncherText.Get("可访问的文件夹"));
        _workspaceNote = _resources.Note(LauncherText.Get("LivingAgent 的文件工具只能访问这些文件夹：启动器目录和已登记的游戏文件夹。"), 12.5);
        _workspaceNote.TextWrapping = TextWrapping.Wrap;
        _workspaceNote.Margin = new Thickness(0, 12, 0, 12);

        _pages = [model, conversation, toolsPage, extensions, folders];
        foreach (StackPanel page in _pages) page.Margin = new Thickness(0, 2, 0, 12);

        Scroll = _classic ? ClassicPageStyle.Scroll() : new ScrollViewer
        {
            Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        Scroll.Content = _pageHost;
        if (!_classic) SmoothScroll.SetIsEnabled(Scroll, true);
        _pageHost.RenderTransform = _pageShift;
        _pageHost.Content = _pages[0];

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(BuildHeader());
        var clear = _classic ? GlassDialogControls.Button(LauncherText.Get("清除全部对话"))
            : GlassControls.Command("清除全部对话", tone: GlassControls.Tone.Danger);
        clear.Margin = new Thickness(0);
        if (_classic) clear.MinHeight = 32;
        var clearPlate = new GlassSurface {
            Child = clear, Margin = new Thickness(10, 0, 0, 0), BlurRadius = 24,
            BorderThickness = new Thickness(.8), CornerRadius = new CornerRadius(_classic ? ClassicPageStyle.ControlRadius : 10), IsBackdropSurface = true
        };
        clearPlate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        clearPlate.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        clear.ToolTip = LauncherText.Get("删除本机全部 LivingAgent 对话记录，保留模型和工具设置");
        clear.Click += async (_, _) => {
            if (AgentUi.MyMsgBox("将停止当前回复，移除排队消息并永久删除本机全部 LivingAgent 对话记录。模型设置、密钥和原始附件会保留。",
                "清除全部对话？", "清除全部对话", "取消", IsWarn: true) != 1) return;
            clear.IsEnabled = false;
            try {
                if (clearHistory != null) await clearHistory();
                else new LauncherAgentChatHistoryStore(LauncherAgentConfigStore.DataDirectory).ClearAll();
                AgentUi.Hint(LauncherText.Get("已清除全部对话。"), ModMain.HintType.Green);
            } catch (Exception ex) {
                AgentUi.Hint(LauncherText.Format("清除对话失败：{0}", ex.Message), ModMain.HintType.Red);
            } finally { clear.IsEnabled = true; }
        };
        DockPanel.SetDock(clearPlate, Dock.Right);
        var tabRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = {
            clearPlate, new Viewbox { Child = _tabs, HorizontalAlignment = HorizontalAlignment.Left, StretchDirection = StretchDirection.DownOnly }
        }};
        Grid.SetRow(tabRow, 1);
        layout.Children.Add(tabRow);
        FrameworkElement body = _classic ? Scroll : new ScrollEdgeFade(Scroll);
        Grid.SetRow(body, 2);
        layout.Children.Add(body);
        var footer = BuildFooter(out _footerStatus, out _saveBtn);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);
        Content = layout;
        _pageMotion = new SpringMotion(_pageHost, 1, ApplyPagePose, MotionTokens.Reveal) { MaxFrameSeconds = 1 / 60d };

        _tabs.Select(0, animate: false);
        _tabs.Selected += index => ShowTab((Tab)index);
        _effortBar.Selected += _ => FormChanged();
        _enabledSwitch.Checked += (_, _) => OnEnabledToggled();
        _enabledSwitch.Unchecked += (_, _) => OnEnabledToggled();
        _providerCombo.SelectionChanged += (_, _) => EndpointChanged(search: false);
        _baseUrlBox.TextChanged += (_, _) => EndpointChanged(search: false);
        _searchBackendCombo.SelectionChanged += (_, _) => EndpointChanged(search: true);
        _searchBaseUrlBox.TextChanged += (_, _) => EndpointChanged(search: true);
        _webSearchSwitch.Checked += (_, _) => { UpdateSearchRows(); FormChanged(); };
        _webSearchSwitch.Unchecked += (_, _) => { UpdateSearchRows(); FormChanged(); };
        _apiKeyBox.PasswordChanged += (_, _) => FormChanged();
        _searchApiKeyBox.PasswordChanged += (_, _) => FormChanged();
        _modelIdCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => FormChanged()));
        _modelIdCombo.SelectionChanged += (_, _) => FormChanged();
        _contextLimit.TextChanged += (_, _) => FormChanged();
        _customInstructionsBox.TextChanged += (_, _) => FormChanged();
        foreach (CheckBox toggle in new[] { _personaVisualsSwitch, _shellSwitch, _hostedWebSearchSwitch, _skillsSwitch, _mcpSwitch })
        {
            toggle.Checked += (_, _) => FormChanged();
            toggle.Unchecked += (_, _) => FormChanged();
        }
        UpdateSearchRows();
        UpdateServiceTiles();
        Loaded += (_, _) => _resources.ApplyPalette();
    }

    private AgentModelProviderKind ModelProvider => _providerCombo.SelectedIndex == 1
        ? AgentModelProviderKind.Anthropic : AgentModelProviderKind.OpenAICompatible;
    private WebSearchBackendKind SearchProvider => (WebSearchBackendKind)Math.Clamp(_searchBackendCombo.SelectedIndex, 0, 4);
    private AgentReasoningEffortLevel ReasoningEffort => ReasoningLevels[Math.Clamp(_effortBar.SelectedIndex, 0, ReasoningLevels.Length - 1)];
    private static bool NeedsSearchKey(WebSearchBackendKind kind) =>
        kind is WebSearchBackendKind.Tavily or WebSearchBackendKind.Bocha or WebSearchBackendKind.Brave;

    internal void Open()
    {
        _resources.ApplyPalette();
        Scroll.ScrollToTop();
        LoadFromStore();

        LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
        if (cfg.Enabled && cfg.CanFetchModels && cfg.GetCachedModelsForCurrentEndpoint().Count == 0)
            _ = FetchModelsFromEndpointAsync(silent: true);
    }

    internal void CancelModelFetch() => _fetchModelsCts?.Cancel();

    internal void RefreshPalette() => _resources.ApplyPalette();

    #region Layout

    // The page header: what this is, whether it is on, and what it is using right now.
    private FrameworkElement BuildHeader()
    {
        var glyph = new Path { Data = Geometry.Parse(GlassSidebarIcons.Agent), Stretch = Stretch.Uniform, Width = 22, Height = 22 };
        glyph.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        _headerGlyphBadge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(.8),
            VerticalAlignment = VerticalAlignment.Center, Child = glyph };
        _headerGlyphBadge.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSelected");
        _headerGlyphBadge.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationAccentStroke");
        _headerAvatarBadge = GlassLivingPersonaAssets.CreateAvatarBadge(46, 1.0);
        var badgeHost = new Grid { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center };
        badgeHost.Children.Add(_headerGlyphBadge);
        if (_headerAvatarBadge is not null) badgeHost.Children.Add(_headerAvatarBadge);
        SyncHeaderBadge();

        var title = new TextBlock { Text = "LivingAgent", FontSize = 20, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var status = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { _statusDot, _statusText } };
        DockPanel.SetDock(_statusDot, Dock.Left);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 16, 0), Children = { title, status } };

        var caption = _resources.Note(LauncherText.Get("启用"), 13);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(0, 0, 10, 0);
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { caption, _enabledSwitch } };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(labels, 1);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(badgeHost);
        row.Children.Add(labels);
        row.Children.Add(toggle);
        if (_classic) {
            var header = ClassicPageStyle.Card(row, new Thickness(16, 12, 18, 12));
            header.Margin = new Thickness(0, 0, 0, 15);
            return header;
        }

        var card = new GlassSurface
        {
            Child = row,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 18, 14),
            BorderThickness = new Thickness(.7),
            BlurRadius = 24,
            TintOpacity = 1,
            HighlightOpacity = 0,
            Margin = new Thickness(0, 10, 0, 14)
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return card;
    }

    private FrameworkElement BuildFooter(out TextBlock status, out Button save)
    {
        status = _resources.Note("", 12.5);
        status.VerticalAlignment = VerticalAlignment.Center;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        var reset = _classic ? GlassDialogControls.Button(LauncherText.Get("恢复默认"))
            : GlassControls.Command("恢复默认", tone: GlassControls.Tone.Caution);
        reset.MinWidth = 88;
        reset.Click += (_, _) => ResetToDefaults();
        save = GlassControls.Command("保存", SaveCurrentForm, GlassControls.Tone.Primary);
        if (_classic) {
            save.Style = _resources.Style("GlassPresentationAccentButton");
            save.MinWidth = 88;
            save.Padding = new Thickness(18, 0, 18, 0);
        }
        save.Margin = new Thickness(8, 0, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { reset, save } };
        DockPanel.SetDock(actions, Dock.Right);
        var content = new DockPanel { Children = { actions, status } };
        if (_classic) {
            var panel = ClassicPageStyle.Card(content, new Thickness(16, 10, 12, 10));
            panel.Margin = new Thickness(0, 10, 0, 0);
            return panel;
        }
        var footer = new GlassSurface
        {
            Child = content,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 9, 10, 9),
            BorderThickness = new Thickness(.7),
            BlurRadius = 24,
            TintOpacity = 1,
            HighlightOpacity = 0,
            Margin = new Thickness(0, 4, 0, 12)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        footer.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return footer;
    }

    private void ShowTab(Tab tab)
    {
        if (tab == _tab) return;
        _direction = tab > _tab ? 1 : -1;
        _tab = tab;
        _pageHost.Content = _pages[(int)tab];
        Scroll.ScrollToTop();
        _pageMotion.Snap(0);
        _pageMotion.Retarget(1, MotionPreferences.Suppressed || _classic && !SystemParameters.ClientAreaAnimation);
    }

    private void ApplyPagePose(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        _pageHost.Opacity = p;
        if (_classic) _pageShift.Y = -16 * (1 - p);
        else _pageShift.X = _direction * TabTravel * (1 - p);
    }

    #endregion

    #region Controls

    private static TextBox FullWidthTextBox()
    {
        TextBox box = GlassDialogControls.TextBox();
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        box.Width = double.NaN;
        return box;
    }

    private Button FieldAction(string text, GlassControls.Tone tone = GlassControls.Tone.Normal, bool paired = false)
    {
        if (!_classic)
        {
            var command = GlassControls.Command(text, tone: tone);
            command.MinWidth = 0;
            return command;
        }
        Button button = GlassDialogControls.Button(text);
        if (paired) button.MinHeight = button.Height = 34;
        return button;
    }

    // A full-width field with a button at its end (model list, clearing a saved key).
    private static Grid WithTrailing(FrameworkElement field, Button trailing)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trailing.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(field);
        grid.Children.Add(trailing);
        return grid;
    }

    // Rows that belong to another row sit in a tinted inset under it.
    private static Border SubCard(UIElement rows)
    {
        var card = new Border
        {
            Child = rows,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 0, 14, 0),
            BorderThickness = new Thickness(.7),
            Margin = new Thickness(0, 2, 0, 2)
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return card;
    }

    // A neutral tag shares its fill with the inset it sits on; an outline keeps it readable as a tag.
    private static Border Tag(string text, Tone tone)
    {
        Border chip = ModDependencyVisuals.Chip(text, tone);
        chip.Margin = new Thickness(0);
        if (tone == Tone.Neutral)
        {
            chip.BorderThickness = new Thickness(.8);
            chip.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationControlStroke");
        }
        return chip;
    }

    private (PasswordBox Box, TextBlock Placeholder, Grid Host) PasswordField(string name)
    {
        var box = GlassDialogControls.PasswordBox(name);
        var host = GlassDialogControls.WithPlaceholder(box, "", out var placeholder);
        placeholder.FontSize = 14;
        return (box, placeholder, host);
    }

    private static Grid WithTopAlignedPlaceholder(TextBox field, string text)
    {
        AutomationProperties.SetName(field, text);
        var placeholder = new TextBlock
        {
            Text = text,
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 8, 12, 8),
            FontSize = 14
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        GlassPageResources.BindTextPlaceholder(field, placeholder);
        return new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, Children = { field, placeholder } };
    }

    // Java-style service choice tiles. Official presets lock protocol/address; "本地部署" and "自定义" remain editable.
    private Button ServiceChoiceTile(UIElement content, string name, Action invoke)
    {
        var tile = new Button
        {
            Content = content,
            Template = (ControlTemplate)FindResource("GlassPresentationPlainButtonTemplate"),
            Padding = new Thickness(14, 12, 14, 12),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1.2),
            Cursor = Cursors.Hand
        };
        tile.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
        SetTileChosen(tile, false);
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) => invoke();
        return tile;
    }

    private static void SetTileChosen(Button tile, bool chosen)
    {
        if (Equals(tile.Tag, chosen)) return;
        tile.Tag = chosen;
        tile.SetResourceReference(Control.BackgroundProperty, chosen ? "GlassPresentationSelected" : "GlassPresentationField");
        tile.SetResourceReference(Control.BorderBrushProperty, chosen ? "GlassPresentationAccent" : "GlassPresentationEdge");
    }

    private TextBlock ServiceSubtitle(string text)
    {
        TextBlock note = _resources.Note(text, 11.5);
        note.Margin = new Thickness(0, 2, 0, 0);
        note.TextTrimming = TextTrimming.CharacterEllipsis;
        note.TextWrapping = TextWrapping.NoWrap;
        return note;
    }

    private static Grid ServiceTileBody(FrameworkElement mark, string name, TextBlock detail)
    {
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        var title = new TextBlock
        {
            Text = name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
        Grid.SetColumn(text, 1);
        body.Children.Add(mark);
        body.Children.Add(text);
        return body;
    }

    private void SelectPreset(Preset preset)
    {
        _customEndpointSelected = false;
        LauncherAgentConfig saved = LauncherAgentConfigStore.Current;
        string targetUrl = preset.AllowEditBaseUrl && AgentModelCatalogService.IsLoopbackEndpoint(_baseUrlBox.Text)
            ? _baseUrlBox.Text.Trim()
            : preset.BaseUrl;
        string targetModel = saved.MatchesModel(preset.Kind, targetUrl) && !string.IsNullOrWhiteSpace(saved.ModelId)
            ? saved.ModelId
            : preset.ModelId;

        // Update protocol, URL, and default model atomically so switching providers never leaks the previous provider's model ID.
        _loading = true;
        try
        {
            _providerCombo.SelectedIndex = preset.Kind == AgentModelProviderKind.Anthropic ? 1 : 0;
            _baseUrlBox.Text = targetUrl;
            _modelIdCombo.Text = targetModel;
        }
        finally
        {
            _loading = false;
        }

        EndpointChanged(search: false);
        if (_enabledSwitch.IsChecked == true && AgentModelCatalogService.IsLoopbackEndpoint(targetUrl))
            _ = FetchModelsFromEndpointAsync(silent: true);
    }

    private void ShowOfficialServices(bool show)
    {
        var list = (Panel)_officialExpander.Content;
        if (!show && list.IsKeyboardFocusWithin) _chooseOfficialTile.Focus();
        list.IsEnabled = show;
        _officialExpander.IsExpanded = show;
        _serviceChevron.Angle = show ? 180 : 0;
        AutomationProperties.SetHelpText(_chooseOfficialTile, show ? "收起官方模型服务列表" : "展开官方模型服务列表");
    }

    private static void SetDescription(GlassSettingRow row, string text)
    {
        row.Description.Text = text;
        row.Description.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    #endregion

    #region State

    private void LoadFromStore()
    {
        _fetchModelsCts?.Cancel();
        _loading = true;
        try
        {
            _customEndpointSelected = false;
            ShowOfficialServices(false);
            LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
            _enabledSwitch.IsChecked = cfg.Enabled;
            _providerCombo.SelectedIndex = cfg.ProviderKind == AgentModelProviderKind.Anthropic ? 1 : 0;
            _baseUrlBox.Text = cfg.BaseUrl;
            _apiKeyBox.Password = string.Empty;

            _discoveredModels = cfg.GetCachedModelsForCurrentEndpoint().ToList();
            _discoveredModelsEndpoint = cfg.CachedModelsEndpoint;
            PopulateModelCombo(_discoveredModels, cfg.ModelId);
            SetDescription(_modelRow, ModelHint());

            int effort = Array.IndexOf(ReasoningLevels, cfg.ReasoningEffort);
            _effortBar.Select(effort >= 0 ? effort : 0, animate: false);
            _contextLimit.Text = cfg.MaxContextWindowTokens.ToString();
            _personaVisualsSwitch.IsChecked = cfg.ShowAssistantPersonaVisuals;
            _customInstructionsBox.Text = cfg.CustomInstructions;

            _shellSwitch.IsChecked = cfg.EnableSystemShellTools;
            _hostedWebSearchSwitch.IsChecked = cfg.EnableHostedWebSearch;
            _webSearchSwitch.IsChecked = cfg.EnableWebSearchTools;
            _searchBackendCombo.SelectedIndex = (int)cfg.WebSearchBackend;
            _searchBaseUrlBox.Text = cfg.WebSearchBaseUrl;
            _searchApiKeyBox.Password = string.Empty;

            _skillsSwitch.IsChecked = cfg.EnableAgentSkills;
            _mcpSwitch.IsChecked = cfg.EnableMcpServers;

            RefreshWorkspace();
            RefreshMcpList(null);
            _ = RefreshSkillsAsync();
        }
        finally
        {
            _loading = false;
        }
        UpdateSearchRows();
        StoreChanged();
    }

    // The edit fields changed: refresh what depends on them.
    private void FormChanged()
    {
        if (_loading) return;
        UpdateServiceTiles();
        UpdateUnsaved();
    }

    // The saved configuration changed: refresh everything that reports it.
    private void StoreChanged()
    {
        SyncHeaderBadge();
        UpdateKeyStates();
        UpdateStatus();
        UpdateServiceTiles();
        UpdateUnsaved();
    }

    private void SyncHeaderBadge()
    {
        bool showAvatar = GlassLivingPersonaAssets.IsEnabled && _headerAvatarBadge is not null;
        if (_headerAvatarBadge is not null) _headerAvatarBadge.Visibility = showAvatar ? Visibility.Visible : Visibility.Collapsed;
        if (_headerGlyphBadge is not null) _headerGlyphBadge.Visibility = showAvatar ? Visibility.Collapsed : Visibility.Visible;
    }

    // A key belongs to one endpoint. Changing the address drops the draft; saving then clears the old key.
    private void EndpointChanged(bool search)
    {
        if (_loading) return;
        if (search)
        {
            _searchApiKeyBox.Clear();
            UpdateSearchRows();
        }
        else
        {
            _fetchModelsCts?.Cancel();
            _apiKeyBox.Clear();
            var saved = LauncherAgentConfigStore.Current;
            bool same = saved.MatchesModel(ModelProvider, _baseUrlBox.Text);
            _discoveredModels = same ? saved.GetCachedModelsForCurrentEndpoint().ToList() : new List<string>();
            _discoveredModelsEndpoint = same ? saved.CachedModelsEndpoint : string.Empty;
            string nextModel = _modelIdCombo.Text.Trim();
            if (same && !string.IsNullOrWhiteSpace(saved.ModelId) && string.IsNullOrWhiteSpace(nextModel))
                nextModel = saved.ModelId;
            // Clear stale dropdown items before repopulating so previous provider's models never linger.
            _modelIdCombo.ItemsSource = null;
            PopulateModelCombo(_discoveredModels, nextModel);
            SetDescription(_modelRow, ModelHint());
        }
        UpdateKeyStates();
        FormChanged();
    }

    private void UpdateStatus()
    {
        LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
        (string text, string brush) = !cfg.Enabled
            ? ("未开启 · 开启后，主页顶部会出现「Living」入口", "GlassPresentationSecondary")
            : !cfg.HasModelCredentials
                ? ("已开启 · 模型服务还没有配置完整", "GlassPresentationCautionText")
                : (LauncherText.Format("已开启 · {0} · {1}", cfg.ModelId, Host(cfg.BaseUrl)), "GlassPresentationAccent");
        _statusText.Text = text;
        _statusText.ToolTip = text;
        _statusDot.SetResourceReference(Shape.FillProperty, brush);

        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out Uri? address) ? address.Authority : url;
    }

    private void UpdateKeyStates()
    {
        LauncherAgentConfig saved = LauncherAgentConfigStore.Current;
        bool modelSaved = saved.MatchesModel(ModelProvider, _baseUrlBox.Text) && saved.ApiKey.Length > 0;
        bool modelMoved = !modelSaved && saved.ApiKey.Length > 0;
        bool modelNeedsReentry = !modelSaved && saved.ModelKeyNeedsReentry && saved.MatchesModel(ModelProvider, _baseUrlBox.Text);
        bool local = ModelProvider == AgentModelProviderKind.OpenAICompatible && AgentModelCatalogService.IsLoopbackEndpoint(_baseUrlBox.Text);
        _apiKeyPlaceholder.Text = modelSaved ? LauncherText.Get("已加密保存，留空则保留")
            : modelNeedsReentry ? LauncherText.Get("原密钥无法读取，请重新输入")
            : local ? LauncherText.Get("本机服务可留空") : LauncherText.Get("输入此服务的 API Key");
        SetDescription(_apiKeyRow, modelSaved ? "已按当前 Windows 用户加密保存（DPAPI）。输入新的密钥可以替换。"
            : modelNeedsReentry ? "原保存的模型 API Key 无法在当前 Windows 用户下读取，其余设置已保留，请重新填写。"
            : modelMoved ? "接口已更换，请填写新服务的密钥。保存后，原来的密钥会被清除。"
            : local ? "本机部署服务（Ollama / LM Studio 等）不需要密钥。"
            : "按当前 Windows 用户加密保存（DPAPI），不会写入日志，也不会发给模型。");
        _clearApiKeyBtn.Visibility = (modelSaved || modelNeedsReentry) ? Visibility.Visible : Visibility.Collapsed;

        WebSearchBackendKind kind = SearchProvider;
        bool searchSaved = saved.MatchesSearch(kind, _searchBaseUrlBox.Text) && saved.WebSearchApiKey.Length > 0;
        bool searchMoved = !searchSaved && saved.WebSearchApiKey.Length > 0;
        bool searchNeedsReentry = !searchSaved && saved.SearchKeyNeedsReentry && saved.MatchesSearch(kind, _searchBaseUrlBox.Text);
        _searchKeyPlaceholder.Text = searchSaved ? LauncherText.Get("已加密保存，留空则保留")
            : searchNeedsReentry ? LauncherText.Get("原搜索密钥无法读取，请重新输入")
            : LauncherText.Get("输入搜索服务的 API Key");
        SetDescription(_searchKeyRow, searchSaved ? "已按当前 Windows 用户加密保存（DPAPI）。"
            : searchNeedsReentry ? "原保存的搜索 API Key 无法在当前 Windows 用户下读取，其余设置已保留，请重新填写。"
            : searchMoved ? "搜索服务已更换，请填写新的密钥。保存后，原来的密钥会被清除。"
            : SearchBackends[(int)kind] + " 需要 API Key，将按当前 Windows 用户加密保存（DPAPI）。");
        _clearSearchKeyBtn.Visibility = (searchSaved || searchNeedsReentry) ? Visibility.Visible : Visibility.Collapsed;
    }

    // Search rows open under the switch and ask only for what the chosen engine uses.
    private void UpdateSearchRows()
    {
        WebSearchBackendKind kind = SearchProvider;
        _webSearchRow.Below.Visibility = _webSearchSwitch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _searchUrlRow.Visibility = kind == WebSearchBackendKind.DuckDuckGoHtmlFallback ? Visibility.Collapsed : Visibility.Visible;
        _searchKeyRow.Visibility = NeedsSearchKey(kind) ? Visibility.Visible : Visibility.Collapsed;
        bool selfHosted = kind == WebSearchBackendKind.SearXng;
        _searchUrlPlaceholder.Text = selfHosted ? "https://search.example.com" : LauncherText.Get("留空使用官方地址");
        SetDescription(_searchUrlRow, selfHosted ? "必填，填写自建 SearXNG 的地址。" : "可选。使用中转或代理时填写。");
    }

    // The tile of the service in use is marked; official presets lock the endpoint URL, while 本地部署 and 自定义 remain editable.
    private Preset? ResolveActivePreset()
    {
        if (_customEndpointSelected) return null;
        string url = _baseUrlBox.Text.Trim().TrimEnd('/');
        Preset? exact = OfficialPresets.FirstOrDefault(preset => preset.Kind == ModelProvider &&
            string.Equals(preset.BaseUrl.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        if (ModelProvider == AgentModelProviderKind.OpenAICompatible && AgentModelCatalogService.IsLoopbackEndpoint(url))
            return LocalPreset;
        return null;
    }

    private void UpdateServiceTiles()
    {
        Preset? current = ResolveActivePreset();
        bool isOfficial = current is { AllowEditBaseUrl: false };
        bool isLocal = ReferenceEquals(current, LocalPreset);

        foreach ((Preset preset, Button tile) in _officialTiles)
            SetTileChosen(tile, ReferenceEquals(preset, current));
        SetTileChosen(_chooseOfficialTile, isOfficial);
        SetTileChosen(_localTile, isLocal);
        SetTileChosen(_customTile, !isOfficial && !isLocal);

        _selectedOfficialNote.Text = isOfficial ? current!.Label : LauncherText.Format("{0} 家官方预设", OfficialPresets.Length);
        AgentBrandKind iconBrand = isOfficial ? current!.Brand : AgentBrandKind.Custom;
        if (_shownOfficialIconBrand != iconBrand)
        {
            _shownOfficialIconBrand = iconBrand;
            _officialIconHost.Content = isOfficial
                ? GlassAgentBrandIcons.Create(current!.Brand, 30)
                : GlassAgentBrandIcons.CreateOfficialCatalogIcon(26);
        }

        _baseUrlBox.IsReadOnly = isOfficial;
        _baseUrlBox.Opacity = isOfficial ? 0.72 : 1.0;
        _providerCombo.IsEnabled = !isOfficial;
        _providerCombo.Opacity = isOfficial ? 0.72 : 1.0;
        SetDescription(_baseUrlRow, isOfficial
            ? LauncherText.Format("{0} 官方预设接口地址已锁定；如需填写中转或自定义地址请切换到「自定义」。", current!.Label)
            : isLocal
                ? "本地部署接口地址，可自由修改端口（如 Ollama 11434、LM Studio 1234、vLLM 8000）。"
                : "填写自定义兼容接口、代理或中转地址。");
    }

    private bool ModelDirty(LauncherAgentConfig cfg) =>
        ModelProvider != cfg.ProviderKind
        || _baseUrlBox.Text.Trim() != cfg.BaseUrl
        || _apiKeyBox.Password.Length > 0
        || _modelIdCombo.Text.Trim() != cfg.ModelId;

    private bool ConversationDirty(LauncherAgentConfig cfg) =>
        ReasoningEffort != cfg.ReasoningEffort
        || _contextLimit.Text.Trim() != cfg.MaxContextWindowTokens.ToString()
        || (_personaVisualsSwitch.IsChecked == true) != cfg.ShowAssistantPersonaVisuals
        || _customInstructionsBox.Text.Trim() != cfg.CustomInstructions;

    private bool ToolsDirty(LauncherAgentConfig cfg) =>
        (_shellSwitch.IsChecked == true) != cfg.EnableSystemShellTools
        || (_hostedWebSearchSwitch.IsChecked == true) != cfg.EnableHostedWebSearch
        || (_webSearchSwitch.IsChecked == true) != cfg.EnableWebSearchTools
        || SearchProvider != cfg.WebSearchBackend
        || _searchBaseUrlBox.Text.Trim() != cfg.WebSearchBaseUrl
        || _searchApiKeyBox.Password.Length > 0;

    private bool ExtensionsDirty(LauncherAgentConfig cfg) =>
        (_skillsSwitch.IsChecked == true) != cfg.EnableAgentSkills
        || (_mcpSwitch.IsChecked == true) != cfg.EnableMcpServers;

    // The footer says whether anything is unsaved; a dot marks each tab that has unsaved edits.
    private void UpdateUnsaved()
    {
        LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
        bool[] dirty = [ModelDirty(cfg), ConversationDirty(cfg), ToolsDirty(cfg), ExtensionsDirty(cfg), false];
        for (int index = 0; index < dirty.Length; index++) _tabs.SetMarker(index, dirty[index]);
        bool any = dirty.Any(value => value);
        _saveBtn.IsEnabled = any;
        _footerStatus.Text = any ? LauncherText.Get("有未保存的更改") : LauncherText.Get("所有更改都已保存");
        _footerStatus.SetResourceReference(TextBlock.ForegroundProperty, any ? "GlassPresentationText" : "GlassPresentationSecondary");
    }

    #endregion

    #region Models

    private string ModelHint() => _discoveredModels.Count > 0
        ? LauncherText.Format("已缓存 {0} 个模型，可以直接选择，也可以输入其他模型 ID。", _discoveredModels.Count)
        : "可以从接口获取模型列表，也可以直接输入模型 ID。";

    private void PopulateModelCombo(IReadOnlyList<string> models, string currentModelId)
    {
        var items = new List<string>();
        if (!string.IsNullOrWhiteSpace(currentModelId) && !models.Contains(currentModelId.Trim(), StringComparer.OrdinalIgnoreCase))
            items.Add(currentModelId.Trim());
        items.AddRange(models);
        _modelIdCombo.ItemsSource = items;
        _modelIdCombo.Text = currentModelId;
    }

    private async Task FetchModelsFromEndpointAsync(bool silent)
    {
        _fetchModelsCts?.Cancel();
        _fetchModelsCts?.Dispose();
        _fetchModelsCts = new CancellationTokenSource();
        CancellationToken ct = _fetchModelsCts.Token;

        AgentModelProviderKind kind = ModelProvider;
        string baseUrl = _baseUrlBox.Text.Trim();
        var saved = LauncherAgentConfigStore.Current;
        string apiKey = !string.IsNullOrWhiteSpace(_apiKeyBox.Password)
            ? _apiKeyBox.Password.Trim()
            : saved.MatchesModel(kind, baseUrl) ? saved.ApiKey : string.Empty;

        if (string.IsNullOrWhiteSpace(apiKey) &&
            !(kind == AgentModelProviderKind.OpenAICompatible && AgentModelCatalogService.IsLoopbackEndpoint(baseUrl)))
        {
            if (!silent)
            {
                SetDescription(_modelRow, "请先填写 API Key 再获取模型列表。本地部署服务不需要密钥。");
                AgentUi.Hint(LauncherText.Get("请先填写 API Key 再获取模型列表。"), ModMain.HintType.Blue);
            }
            return;
        }

        _fetchModelsBtn.IsEnabled = false;
        _fetchModelsBtn.Content = LauncherText.Get("获取中…");
        SetDescription(_modelRow, LauncherText.Get("正在获取模型列表…"));

        try
        {
            AgentModelDiscoveryResult result = await AgentModelCatalogService.FetchModelsAsync(kind, baseUrl, apiKey, cancellationToken: ct);
            if (ct.IsCancellationRequested) return;

            _discoveredModels = result.Models.Select(m => m.Id).ToList();
            _discoveredModelsEndpoint = AgentModelCatalogService.BuildModelsEndpointUrl(kind, baseUrl);

            string currentModel = _modelIdCombo.Text.Trim();
            if (string.IsNullOrWhiteSpace(currentModel) && _discoveredModels.Count > 0) currentModel = _discoveredModels[0];
            PopulateModelCombo(_discoveredModels, currentModel);

            // Keep the list with the saved configuration when it was fetched for the saved endpoint and key.
            LauncherAgentConfig existing = LauncherAgentConfigStore.Current;
            if (ReferenceEquals(existing, saved) && existing.MatchesModel(kind, baseUrl) && existing.ApiKey == apiKey)
            {
                LauncherAgentConfigStore.Save(existing with
                {
                    CachedModels = _discoveredModels,
                    CachedModelsEndpoint = _discoveredModelsEndpoint
                });
            }

            if (_discoveredModels.Count > 0)
            {
                SetDescription(_modelRow, LauncherText.Format("已获取 {0} 个模型，可以直接选择或输入搜索。", _discoveredModels.Count));
                if (!silent)
                {
                    AgentUi.Hint(LauncherText.Format("已获取 {0} 个可用模型。", _discoveredModels.Count), ModMain.HintType.Green);
                    _modelIdCombo.IsDropDownOpen = true;
                }
            }
            else SetDescription(_modelRow, "接口没有返回模型，请直接输入模型 ID。");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request or an endpoint change.
        }
        catch (Exception ex)
        {
            SetDescription(_modelRow, LauncherText.Format("获取失败：{0}", ex.Message));
            if (!silent) AgentUi.Hint(LauncherText.Format("获取模型列表失败：{0}", ex.Message), ModMain.HintType.Red);
        }
        finally
        {
            _fetchModelsBtn.IsEnabled = true;
            _fetchModelsBtn.Content = LauncherText.Get("获取模型列表");
        }
    }

    #endregion

    #region Extensions

    private void OpenSkillsDirectory()
    {
        try
        {
            PclAgentSkillsCatalog.EnsureUserSkillsDirectory(LauncherAgentConfigStore.SkillsDirectory);
            ModBase.OpenExplorer(LauncherAgentConfigStore.SkillsDirectory);
        }
        catch (Exception ex)
        {
            AgentUi.Hint(LauncherText.Format("打开 Skills 文件夹失败：{0}", ex.Message), ModMain.HintType.Red);
        }
    }

    // Lists every skill with its source. A newer refresh discards an older one still running.
    private async Task RefreshSkillsAsync()
    {
        int revision = ++_skillsRevision;
        SetDescription(_skillsRow, LauncherText.Get("正在读取…"));
        try
        {
            IReadOnlyList<AgentSkillSummary> skills = await PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync(
                [LauncherAgentConfigStore.SkillsDirectory], includeBuiltInSkills: true);
            if (revision != _skillsRevision) return;
            _skillList.Children.Clear();
            foreach (AgentSkillSummary skill in skills.OrderBy(s => !s.IsBuiltIn).ThenBy(s => s.Name, StringComparer.CurrentCulture))
                GlassSettingRows.Row(_skillList, skill.Name, skill.Description,
                    Tag(skill.IsBuiltIn ? "内置" : "自定义", skill.IsBuiltIn ? Tone.Neutral : Tone.Accent));
            int builtIn = skills.Count(s => s.IsBuiltIn);
            SetDescription(_skillsRow, $"内置 {builtIn} 个，自定义 {skills.Count - builtIn} 个。把含 SKILL.md 的文件夹放进 Skills 文件夹，新对话即可使用。");
            _skillsRow.Below.Visibility = skills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (revision != _skillsRevision) return;
            SetDescription(_skillsRow, LauncherText.Format("读取技能失败：{0}", ex.Message));
            _skillsRow.Below.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenMcpConfigFile()
    {
        try
        {
            AgentMcpManager.EnsureTemplateFile(LauncherAgentConfigStore.McpConfigFilePath);
            ModBase.StartProcess(LauncherAgentConfigStore.McpConfigFilePath);
            RefreshMcpList(null);
        }
        catch (Exception ex)
        {
            AgentUi.Hint(LauncherText.Format("打开 mcp.json 失败：{0}", ex.Message), ModMain.HintType.Red);
        }
    }

    // Lists the servers in mcp.json, with the result of the last connection check when there is one.
    private void RefreshMcpList(IReadOnlyList<McpServerConnectionStatus>? probe)
    {
        _mcpList.Children.Clear();
        try
        {
            IReadOnlyList<McpServerDefinition> servers = AgentMcpManager.LoadConfigFile(LauncherAgentConfigStore.McpConfigFilePath);
            if (servers.Count == 0)
            {
                SetDescription(_mcpRow, "还没有配置服务器。打开 mcp.json 会生成一份带示例的模板，示例默认不启用。");
                _mcpRow.Below.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (McpServerDefinition server in servers)
            {
                McpServerConnectionStatus? status = probe?.FirstOrDefault(item => item.Name == server.Name);
                (string state, Tone tone) = !server.Enabled ? ("已禁用", Tone.Neutral)
                    : status is null ? ("未检测", Tone.Neutral)
                    : status.Connected ? (LauncherText.Format("已连接 · {0} 个工具", status.ToolCount), Tone.Accent)
                    : (LauncherText.Get("连接失败"), Tone.Danger);
                string detail = Endpoint(server);
                if (status is { Enabled: true, Connected: false } && !string.IsNullOrWhiteSpace(status.Message)) detail += " · " + status.Message;
                GlassSettingRows.Row(_mcpList, server.Name, detail, Tag(state, tone));
            }
            int enabled = servers.Count(server => server.Enabled);
            SetDescription(_mcpRow, LauncherText.Format("共 {0} 个，已启用 {1} 个。修改 mcp.json 后，新对话生效。", servers.Count, enabled));
            _mcpRow.Below.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SetDescription(_mcpRow, "mcp.json 格式有误：" + ex.Message);
            _mcpRow.Below.Visibility = Visibility.Collapsed;
        }

        // Show where it runs without credentials: the command for stdio, only the host for HTTP.
        static string Endpoint(McpServerDefinition server) => server.Transport == McpServerTransportKind.Http
            ? "HTTP · " + (Uri.TryCreate(server.Url, UriKind.Absolute, out Uri? address) ? address.Authority : "未填写地址")
            : "stdio · " + (string.IsNullOrWhiteSpace(server.Command) ? "未填写命令" : server.Command);
    }

    private async Task ProbeMcpServersAsync()
    {
        _probeMcpBtn.IsEnabled = false;
        _probeMcpBtn.Content = LauncherText.Get("检测中…");
        SetDescription(_mcpRow, LauncherText.Get("正在检测已启用的服务器…"));
        try
        {
            IReadOnlyList<McpServerConnectionStatus> statuses = await AgentMcpManager.ProbeServersAsync(LauncherAgentConfigStore.McpConfigFilePath);
            RefreshMcpList(statuses);
        }
        catch (Exception ex)
        {
            SetDescription(_mcpRow, LauncherText.Format("检测连接失败：{0}", ex.Message));
        }
        finally
        {
            _probeMcpBtn.IsEnabled = true;
            _probeMcpBtn.Content = LauncherText.Get("检测连接");
        }
    }

    #endregion

    #region Folders

    private void RefreshWorkspace()
    {
        _workspaceRows.Children.Clear();
        _workspaceRows.Children.Add(_workspaceNote);
        try
        {
            AgentWorkspaceSnapshot snapshot = AgentUi.CreateWorkspace().GetWorkspaceSnapshot();
            foreach (AgentWorkspaceRoot root in snapshot.Roots) AddFolder(FolderTitle(root), root.Path);
            if (!string.IsNullOrWhiteSpace(snapshot.ActiveInstanceDirectory))
                AddFolder("当前实例 · " + snapshot.ActiveInstanceName, snapshot.ActiveInstanceDirectory!);
        }
        catch (Exception ex)
        {
            _workspaceNote.Text = LauncherText.Format("读取可访问的文件夹失败：{0}", ex.Message);
        }
    }

    private static string FolderTitle(AgentWorkspaceRoot root) => root.Kind switch
    {
        AgentWorkspaceRootKind.LauncherBase => "启动器目录",
        AgentWorkspaceRootKind.SelectedGameFolder => "当前游戏文件夹",
        _ => "游戏文件夹 · " + root.Name
    };

    private void AddFolder(string title, string path)
    {
        var open = _classic ? GlassDialogControls.Button(LauncherText.Get("打开")) : GlassControls.Command("打开", size: GlassControls.Size.Inline);
        if (_classic) open.MinHeight = 30;
        open.ToolTip = path;
        open.Click += (_, _) => ModBase.OpenExplorer(path);
        GlassSettingRows.Row(_workspaceRows, title, path, open);
    }

    #endregion

    #region Actions

    private void OnEnabledToggled()
    {
        if (_loading) return;
        bool enabled = _enabledSwitch.IsChecked == true;
        LauncherAgentConfigStore.Save(LauncherAgentConfigStore.Current with { Enabled = enabled });
        _onConfigChanged();
        StoreChanged();
        AgentUi.Hint(enabled ? LauncherText.Get("已开启 LivingAgent，可在主页顶部切换到 Living。") : LauncherText.Get("已关闭 LivingAgent。"), ModMain.HintType.Green);
        LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
        if (enabled && cfg.CanFetchModels && cfg.GetCachedModelsForCurrentEndpoint().Count == 0)
            _ = FetchModelsFromEndpointAsync(silent: true);
    }

    private void SaveCurrentForm()
    {
        if (!int.TryParse(_contextLimit.Text.Trim(), out int limit) || limit < 8192 || limit > 2_000_000)
        {
            AgentUi.Hint(LauncherText.Get("请填写 8192 至 2000000 之间的上下文窗口大小。"), ModMain.HintType.Red);
            _tabs.Select((int)Tab.Conversation, animate: true);
            ShowTab(Tab.Conversation);
            _contextLimit.Focus();
            return;
        }
        _fetchModelsCts?.Cancel();
        LauncherAgentConfig existing = LauncherAgentConfigStore.Current;
        AgentModelProviderKind kind = ModelProvider;
        string baseUrl = _baseUrlBox.Text.Trim();
        bool sameModelEndpoint = existing.MatchesModel(kind, baseUrl);
        bool sameSearchEndpoint = existing.MatchesSearch(SearchProvider, _searchBaseUrlBox.Text);
        string nextApiKey = !string.IsNullOrWhiteSpace(_apiKeyBox.Password)
            ? _apiKeyBox.Password.Trim()
            : sameModelEndpoint ? existing.ApiKey : string.Empty;
        string nextSearchKey = !string.IsNullOrWhiteSpace(_searchApiKeyBox.Password)
            ? _searchApiKeyBox.Password.Trim()
            : sameSearchEndpoint ? existing.WebSearchApiKey : string.Empty;
        bool keepModelUnreadable = string.IsNullOrEmpty(nextApiKey) && sameModelEndpoint && existing.ModelKeyNeedsReentry;
        bool keepSearchUnreadable = string.IsNullOrEmpty(nextSearchKey) && sameSearchEndpoint && existing.SearchKeyNeedsReentry;

        string endpointKey = AgentModelCatalogService.BuildModelsEndpointUrl(kind, baseUrl);
        IReadOnlyList<string> modelsToKeep = string.Equals(_discoveredModelsEndpoint, endpointKey, StringComparison.Ordinal)
            ? _discoveredModels : Array.Empty<string>();

        var updated = existing with
        {
            ProviderKind = kind,
            BaseUrl = baseUrl,
            ModelId = _modelIdCombo.Text.Trim(),
            ApiKey = nextApiKey,
            ModelKeyNeedsReentry = keepModelUnreadable,
            UnreadableApiKeyRaw = keepModelUnreadable ? existing.UnreadableApiKeyRaw : null,
            ReasoningEffort = ReasoningEffort,
            MaxContextWindowTokens = limit,
            CachedModels = modelsToKeep,
            CachedModelsEndpoint = modelsToKeep.Count > 0 ? endpointKey : string.Empty,
            EnableSystemShellTools = _shellSwitch.IsChecked == true,
            EnableWebSearchTools = _webSearchSwitch.IsChecked == true,
            EnableHostedWebSearch = _hostedWebSearchSwitch.IsChecked == true,
            EnableAgentSkills = _skillsSwitch.IsChecked == true,
            EnableMcpServers = _mcpSwitch.IsChecked == true,
            ShowAssistantPersonaVisuals = _personaVisualsSwitch.IsChecked == true,
            WebSearchBackend = SearchProvider,
            WebSearchBaseUrl = _searchBaseUrlBox.Text.Trim(),
            WebSearchApiKey = nextSearchKey,
            SearchKeyNeedsReentry = keepSearchUnreadable,
            UnreadableWebSearchApiKeyRaw = keepSearchUnreadable ? existing.UnreadableWebSearchApiKeyRaw : null,
            CustomInstructions = _customInstructionsBox.Text.Trim()
        };

        LauncherAgentConfigStore.Save(updated);
        _loading = true;
        try
        {
            _apiKeyBox.Password = string.Empty;
            _searchApiKeyBox.Password = string.Empty;
            _contextLimit.Text = limit.ToString();
        }
        finally { _loading = false; }
        _onConfigChanged();
        StoreChanged();
        AgentUi.Hint(LauncherText.Get("LivingAgent 设置已保存。"), ModMain.HintType.Green);
        if (updated.Enabled && updated.CanFetchModels && updated.GetCachedModelsForCurrentEndpoint().Count == 0)
            _ = FetchModelsFromEndpointAsync(silent: true);
    }

    private void ClearSavedKey(bool search)
    {
        LauncherAgentConfig current = LauncherAgentConfigStore.Current;
        LauncherAgentConfigStore.Save(search
            ? current with { WebSearchApiKey = string.Empty, SearchKeyNeedsReentry = false, UnreadableWebSearchApiKeyRaw = null }
            : current with { ApiKey = string.Empty, ModelKeyNeedsReentry = false, UnreadableApiKeyRaw = null });
        (search ? _searchApiKeyBox : _apiKeyBox).Clear();
        _onConfigChanged();
        StoreChanged();
        AgentUi.Hint(search ? LauncherText.Get("已清除保存的搜索 API Key。") : LauncherText.Get("已清除保存的模型 API Key。"), ModMain.HintType.Blue);
    }

    private void ResetToDefaults()
    {
        if (AgentUi.MyMsgBox("LivingAgent 的全部设置会恢复默认，并关闭 LivingAgent、清除已保存的 API Key。",
                "恢复默认设置", "恢复默认", "取消", IsWarn: true) != 1) return;
        LauncherAgentConfigStore.ResetToDefaults();
        LoadFromStore();
        _onConfigChanged();
        AgentUi.Hint(LauncherText.Get("LivingAgent 设置已恢复默认。"), ModMain.HintType.Blue);
    }

    #endregion

    /// <summary>
    /// A pill of equal-width segments with a sliding thumb, like the home page's 主页 / Living switch. Each segment can
    /// carry a small marker dot (unsaved edits on a settings tab).
    /// </summary>
    private sealed class SegmentBar : Decorator
    {
        private static readonly ControlTemplate ClassicTemplate = CreateTemplate(ClassicPageStyle.ControlRadius);
        private readonly TextBlock[] _captions;
        private readonly Ellipse[] _markers;
        private readonly TranslateTransform _shift = new();
        private readonly SpringMotion _motion;
        private readonly double _width;

        internal int SelectedIndex { get; private set; } = -1;
        /// <summary>Raised when the user picks a segment.</summary>
        internal event Action<int>? Selected;

        internal SegmentBar(IReadOnlyList<string> labels, double width, string name, bool classic)
        {
            _width = width;
            HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(this, name);
            var surface = GlassControls.SegmentTrack(width, labels.Count, _shift, out var grid,
                classic ? new CornerRadius(ClassicPageStyle.CardRadius) : null,
                classic ? new CornerRadius(ClassicPageStyle.ControlRadius) : null);
            _captions = new TextBlock[labels.Count];
            _markers = new Ellipse[labels.Count];
            for (int index = 0; index < labels.Count; index++)
            {
                int segment = index;
                _captions[index] = new TextBlock { Text = labels[index], FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                _markers[index] = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed };
                _markers[index].SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
                var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _captions[index], _markers[index] } };
                Button button;
                if (classic)
                {
                    button = new Button { Template = ClassicTemplate, Content = content, Height = 28, Cursor = Cursors.Hand };
                    button.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
                    AutomationProperties.SetName(button, labels[index]);
                }
                else button = GlassControls.Segment(content, labels[index]);
                button.Click += (_, _) =>
                {
                    if (segment == SelectedIndex) return;
                    Select(segment, animate: true);
                    Selected?.Invoke(segment);
                };
                Grid.SetColumn(button, index);
                grid.Children.Add(button);
            }
            Child = surface;
            _motion = new SpringMotion(this, 0, x => _shift.X = x, MotionTokens.Toggle);
        }

        internal void Select(int index, bool animate)
        {
            if (index == SelectedIndex) return;
            SelectedIndex = index;
            for (int segment = 0; segment < _captions.Length; segment++)
            {
                bool active = segment == index;
                _captions[segment].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                _captions[segment].SetResourceReference(TextBlock.ForegroundProperty, active ? "GlassPresentationText" : "GlassPresentationSecondary");
            }
            if (animate) _motion.Retarget(index * _width);
            else _motion.Snap(index * _width);
        }

        internal void SetMarker(int index, bool visible) =>
            _markers[index].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        private static ControlTemplate CreateTemplate(double radius)
        {
            var hover = new FrameworkElementFactory(typeof(Border), "Hover");
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            hover.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            root.AppendChild(hover);
            root.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
            var trigger = new Trigger { Property = IsMouseOverProperty, Value = true };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("GlassPresentationHoverBand"), "Hover"));
            template.Triggers.Add(trigger);
            template.Seal();
            return template;
        }
    }
}
