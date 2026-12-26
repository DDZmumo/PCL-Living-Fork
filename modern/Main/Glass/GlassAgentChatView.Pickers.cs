// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private const string Shield = "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M12 7 V13 M12 16 V16.4";
    private const string Hand = "M6 13 V6 Q7.5 4 9 6 V11 V3 Q10.5 1 12 3 V11 V4 Q13.5 2 15 4 V12 V7 Q16.5 5 18 7 V15 Q18 22 12 22 Q8 22 5 17 L2 12 Q2 9 6 13 Z";
    private const string Assisted = "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M8 12 L11 15 L16 9";
    private readonly TextBlock _approvalLabel = Caption("");
    private readonly TextBlock _modelLabel = Caption("");
    private readonly ContentPresenter _modelIconHost = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), IsHitTestVisible = false };
    private readonly TextBlock _effortLabel = Caption("");
    private readonly TextBlock _usageLabel = Caption("", true, 11.5);
    private readonly WpfPath _approvalIcon = Icon(Hand, 15, "GlassPresentationText", 6);
    private readonly WpfPath _usageArc = new() { StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private AgentApprovalMode _approvalMode;
    private SessionScopedApprovalGate? _gate;
    private AgentActionLog? _activeActions;
    private AgentActionRecord? _approvalStep;
    private GlassAgentActivity? _liveActivity;
    private Stopwatch? _activityClock;
    private long _contextTokens;
    private bool _receivedUsage;
    private int _lastPercent = -1;

    private static TextBlock Caption(string text, bool secondary = false, double size = 12.5)
    {
        var label = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        label.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "GlassPresentationSecondary" : "GlassPresentationText");
        return label;
    }

    private Button Pill(string label, TextBlock text, UIElement? icon = null)
    {
        var content = new DockPanel();
        var down = Icon("M1 2 L6 7 L11 2", 10, "GlassPresentationSecondary", 0);
        down.Height = 6;
        down.Margin = new Thickness(6, 1, 0, 0);
        DockPanel.SetDock(down, Dock.Right);
        content.Children.Add(down);
        if (icon is not null) content.Children.Add(icon);
        content.Children.Add(text);
        var button = new Button { Style = _resources.Style("GlassPresentationRowButton"), Content = content,
            Padding = new Thickness(7, 4, 7, 4), MinHeight = 30, ToolTip = label };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private void FitToolbar(double width)
    {
        _approvalLabel.Visibility = width < 406 ? Visibility.Collapsed : Visibility.Visible;
        _approvalIcon.Margin = new Thickness(0, 0, width < 406 ? 0 : 6, 0);
        _usageLabel.Visibility = width >= 490 ? Visibility.Visible : Visibility.Collapsed;
        _usageButton.Width = width >= 490 ? 72 : 30;
        _modelIconHost.Visibility = width >= 420 && _modelIconHost.Content is not null ? Visibility.Visible : Visibility.Collapsed;
        _modelLabel.MaxWidth = Math.Clamp(width - (width < 406 ? 244 : width < 490 ? 320 : 362), 44, 190);
    }

    private void OpenPicker(Button target, Func<StackPanel> create)
    {
        if (_disposed || !IsHistoryReady) return;
        CloseHistoryDrawer(true);
        var previous = _pickerTarget;
        CloseModelPickerPopup();
        if (previous == target) return;
        var content = create();
        var scroll = new ScrollViewer {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Style = _resources.Style("GlassPresentationScrollViewer")
        };
        var body = new GlassSurface { CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1),
            BlurRadius = 28, TintOpacity = 1, HighlightOpacity = .04, IsBackdropSurface = true,
            Padding = new Thickness(7), Child = scroll, Width = content.Width + 16 };
        // Without a wallpaper sample, translucent menus would show the chat text underneath.
        GlassMaterial.SetMinimumBackdropOpacity(body, Math.Max(GlassMaterial.GetMinimumBackdropOpacity(this),
            GlassMaterial.GetWallpaperSource(this) == null ? .97 : .65));
        content.Width = double.NaN;
        body.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        body.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
        _pickerTarget = target;
        _pickerLayer.Children.Add(body);
        _pickerWindow = Window.GetWindow(this);
        if (_pickerWindow is { } owner) {
            owner.PreviewMouseDown += DismissPickerOutside;
            owner.Deactivated += OnPickerDeactivated;
        }
        LayoutUpdated += PositionPicker;
        PositionPicker(null, EventArgs.Empty);
        if (MotionPreferences.AllowsAnimation)
            body.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        if (Keyboard.FocusedElement == target)
            body.Loaded += (_, _) => {
                if (_pickerTarget == target) content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            };
    }

    private void OnPickerDeactivated(object? sender, EventArgs args) => CloseModelPickerPopup();

    private void DismissPickerOutside(object sender, MouseButtonEventArgs args)
    {
        if (_pickerLayer.IsMouseOver || _pickerTarget?.IsMouseOver == true) return;
        CloseModelPickerPopup();
    }

    private void PositionPicker(object? sender, EventArgs args)
    {
        if (_pickerTarget is not { } target || _pickerLayer.Children.Count == 0 || !IsVisible) return;
        var body = (Border)_pickerLayer.Children[0];
        // Anchor to the layout position, ignoring the button's press scale but
        // following the composer when it slides or the window is resized.
        if (VisualTreeHelper.GetParent(target) is not UIElement parent) return;
        var origin = parent.TranslatePoint((Point)VisualTreeHelper.GetOffset(target), _pickerLayer);
        const double gap = 6;
        double above = origin.Y - gap * 2;
        double below = _pickerLayer.ActualHeight - origin.Y - target.ActualHeight - gap * 2;
        var maxWidth = Math.Max(0, _pickerLayer.ActualWidth - gap * 2);
        var maxHeight = Math.Max(0, Math.Max(above, below));
        if (body.MaxWidth != maxWidth) body.MaxWidth = maxWidth;
        if (body.MaxHeight != maxHeight) body.MaxHeight = maxHeight;
        // Align the left selector with its leading edge, the two right selectors with their trailing edges.
        var x = target == _approvalButton || target == _plusButton ? origin.X : origin.X + target.ActualWidth - body.ActualWidth;
        var y = above >= body.ActualHeight - .5 || above >= below
            ? origin.Y - gap - body.ActualHeight : origin.Y + target.ActualHeight + gap;
        x = Math.Clamp(x, gap, Math.Max(gap, _pickerLayer.ActualWidth - body.ActualWidth - gap));
        y = Math.Max(gap, y);
        if (Canvas.GetLeft(body) != x) Canvas.SetLeft(body, x);
        if (Canvas.GetTop(body) != y) Canvas.SetTop(body, y);
    }

    private static StackPanel MenuPanel(string title, double width)
    {
        var heading = Caption(title, true, 12);
        heading.Margin = new Thickness(10, 6, 6, 7);
        return new StackPanel { Width = width, Children = { heading } };
    }

    private Button Option(string title, string? detail, bool selected, Action select, string? icon = null, FrameworkElement? leadingVisual = null)
    {
        var label = Caption(title, false, 13.5);
        label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { label } };
        if (detail != null) {
            var description = Caption(detail, true, 11.5);
            description.Margin = new Thickness(0, 2, 0, 0);
            description.TextWrapping = TextWrapping.Wrap;
            column.Children.Add(description);
        }
        var row = new DockPanel();
        if (leadingVisual != null) row.Children.Add(leadingVisual);
        else if (icon != null) row.Children.Add(Icon(icon, 16, "GlassPresentationText", 10));
        if (selected) {
            var check = Icon(CheckGlyph, 13, "GlassPresentationText", 0);
            DockPanel.SetDock(check, Dock.Right);
            check.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(check);
        }
        row.Children.Add(column);
        var button = new Button { Style = _resources.Style("GlassPresentationRowButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = row, Padding = new Thickness(10, 7, 10, 7) };
        if (selected) button.SetResourceReference(BackgroundProperty, "GlassPresentationSelected");
        AutomationProperties.SetName(button, title + (selected ? "，已选择" : ""));
        button.Click += (_, _) => { CloseModelPickerPopup(); select(); };
        return button;
    }

    private static string ApprovalName(AgentApprovalMode mode) => LauncherText.Get(mode switch {
        AgentApprovalMode.Full => "完全访问", AgentApprovalMode.Assisted => "帮我批准", _ => "请求批准"
    });

    private void ApplyApprovalMode()
    {
        _approvalLabel.Text = ApprovalName(_approvalMode);
        _approvalIcon.Data = Geometry.Parse(_approvalMode switch {
            AgentApprovalMode.Full => Shield, AgentApprovalMode.Assisted => Assisted, _ => Hand
        });
        var tone = _approvalMode == AgentApprovalMode.Full && !SystemParameters.HighContrast ? "GlassPresentationCautionText" : "GlassPresentationText";
        _approvalLabel.SetResourceReference(TextBlock.ForegroundProperty, tone);
        _approvalIcon.SetResourceReference(WpfPath.StrokeProperty, tone);
        _approvalButton.ToolTip = LauncherText.Get("批准模式") + " · " + _approvalLabel.Text;
        AutomationProperties.SetName(_approvalButton, (string)_approvalButton.ToolTip);
    }

    private StackPanel ApprovalMenu()
    {
        var panel = MenuPanel(LauncherText.Get("如何批准 LivingAgent 的操作？"), 304);
        var heading = (TextBlock)panel.Children[0];
        panel.Children.Clear();
        var learn = new Button { Style = _resources.Style("GlassPresentationRowButton"), Content = Caption(LauncherText.Get("了解更多"), true, 12),
            Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 4, 0) };
        learn.Click += (_, _) => {
            CloseModelPickerPopup();
            AgentUi.MyMsgBox(LauncherText.Get("本地只读查询通常直接执行。选择「请求批准」时，修改内容或使用网页工具前会询问你。") + "\n\n" +
                LauncherText.Get("「帮我批准」会放行网页查询、常规设置、模组开关和打开文件位置。写入文件和高风险操作仍需确认。") + "\n\n" +
                LauncherText.Get("「完全访问」允许免确认使用当前已启用的工具。所选批准模式会持久保存，新建对话和下次启动后仍保持当前模式。模型服务自带的联网功能在 LivingAgent 设置中单独控制。"),
                LauncherText.Get("操作批准范围"), LauncherText.Get("知道了"));
        };
        DockPanel.SetDock(learn, Dock.Right);
        panel.Children.Add(new DockPanel { Children = { learn, heading } });
        void Add(AgentApprovalMode mode, string glyph, string help) {
            panel.Children.Add(Option(ApprovalName(mode), LauncherText.Get(help), mode == _approvalMode, () => {
                if (_isBusy || _approvalMode == mode) return;
                if (mode == AgentApprovalMode.Full && AgentUi.MyMsgBox(
                    LauncherText.Get("开启后，LivingAgent 可以直接调用已启用的工具，包括写入或删除工作区文件、修改账号和设置；如果已开启系统工具，命令还可能访问工作区之外的数据。该模式会持久保存并在新建对话中沿用，仅在信任模型和任务时开启。"),
                    LauncherText.Get("允许完全访问？"), LauncherText.Get("启用完全访问"), LauncherText.Get("取消"), IsWarn: true) != 1) return;
                _approvalMode = mode;
                if (_gate is not null) _gate.Mode = mode;
                ApplyApprovalMode();
                var latest = LauncherAgentConfigStore.Current;
                if (latest.ApprovalMode != mode)
                    LauncherAgentConfigStore.Save(latest with { ApprovalMode = mode });
            }, glyph));
        }
        Add(AgentApprovalMode.Ask, Hand, "修改内容或使用网页工具前先询问");
        Add(AgentApprovalMode.Assisted, Assisted, "自动批准网页查询、常规设置和模组开关，文件写入和高风险操作仍需确认");
        Add(AgentApprovalMode.Full, Shield, "免确认使用已启用的工具（新建对话保持此模式）");
        var note = Caption(LauncherText.Get("模型服务自身的联网功能由 LivingAgent 设置控制。"), true, 11.5);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(10, 8, 10, 6);
        panel.Children.Add(note);
        return panel;
    }

    private static string EffortName(AgentReasoningEffortLevel level) => LauncherText.Get(level switch {
        AgentReasoningEffortLevel.Low => "低", AgentReasoningEffortLevel.Medium => "中",
        AgentReasoningEffortLevel.High => "高", AgentReasoningEffortLevel.ExtraHigh => "超高",
        AgentReasoningEffortLevel.Max => "最高", _ => "自动"
    });

    private StackPanel EffortMenu()
    {
        var panel = MenuPanel(LauncherText.Get("推理强度"), 220);
        var cfg = LauncherAgentConfigStore.Current;
        foreach (var level in Enum.GetValues<AgentReasoningEffortLevel>()) {
            string name = EffortName(level);
            string label = level == AgentReasoningEffortLevel.Auto ? LauncherText.Get("自动（模型默认）") : name + "  ·  " + level;
            panel.Children.Add(Option(label, null, level == cfg.ReasoningEffort, () => {
                var latest = LauncherAgentConfigStore.Current;
                if (!_isBusy && latest.ReasoningEffort != level) LauncherAgentConfigStore.Save(latest with { ReasoningEffort = level });
            }));
        }
        return panel;
    }

    private void OpenModels()
    {
        if (!LauncherAgentConfigStore.Current.CanFetchModels) { OpenAgentSettings(); return; }
        OpenPicker(_modelSelectorButton, ModelMenu);
    }

    private static void OpenAgentSettings() => AgentUi.OpenSettings();

    private StackPanel ModelMenu()
    {
        var cfg = LauncherAgentConfigStore.Current;
        var panel = MenuPanel("选择模型", 286);
        var prompt = GlassDialogControls.TextBox();
        prompt.Margin = new Thickness(4, 0, 4, 5);
        panel.Children.Add(GlassDialogControls.WithPlaceholder(prompt, LauncherText.Get("搜索模型")));
        var models = new StackPanel();
        var scroll = new ScrollViewer { Content = models, MaxHeight = 218, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Style = _resources.Style("GlassPresentationScrollViewer") };
        // Only one scroll region at a time. Short windows scroll the whole menu.
        panel.Loaded += (_, _) => {
            if (_pickerLayer.Children.Count == 0 || _pickerLayer.Children[0] is not Border host) return;
            void FitList() => scroll.MaxHeight = host.MaxHeight < 280 ? double.PositiveInfinity : Math.Min(218, host.MaxHeight - 175);
            host.SizeChanged += (_, _) => FitList();
            FitList();
        };
        panel.Children.Add(scroll);
        var status = Caption("", true, 11.5);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(10, 4, 4, 4);
        panel.Children.Add(status);
        var manual = GlassDialogControls.Button(LauncherText.Get("刷新列表"));
        var settings = GlassDialogControls.Button(LauncherText.Get("接口设置"));
        manual.MinHeight = settings.MinHeight = 30;
        settings.Margin = new Thickness(6, 0, 0, 0);
        settings.Click += (_, _) => { CloseModelPickerPopup(); OpenAgentSettings(); };
        panel.Children.Add(new StackPanel { Margin = new Thickness(4, 3, 4, 3), Orientation = Orientation.Horizontal,
            Children = { manual, settings } });
        IReadOnlyList<string> ids = cfg.GetCachedModelsForCurrentEndpoint();
        void Render()
        {
            models.Children.Clear();
            var query = prompt.Text.Trim();
            foreach (var id in ids.Prepend(cfg.ModelId).Where(id => !string.IsNullOrWhiteSpace(id) &&
                id.Contains(query, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).Take(50)) {
                var modelIcon = GlassAgentBrandIcons.CreateForModel(id, cfg.BaseUrl, cfg.ProviderKind, 15, new Thickness(0, 0, 9, 0));
                var row = Option(id, null, id == cfg.ModelId, () => {
                    var current = LauncherAgentConfigStore.Current;
                    if (!_isBusy && id != current.ModelId && current.MatchesModel(cfg.ProviderKind, cfg.BaseUrl))
                        LauncherAgentConfigStore.Save(current with { ModelId = id });
                }, leadingVisual: modelIcon);
                row.ToolTip = id;
                models.Children.Add(row);
            }
            status.Text = models.Children.Count == 0 ? LauncherText.Get("没有匹配的模型") :
                models.Children.Count == 50 ? "显示前 50 个匹配项，请输入关键词筛选" : "切换模型或推理强度后会重建上下文";
            scroll.ScrollToTop();
        }

        async Task RefreshAsync()
        {
            _popupFetchCts?.Cancel();
            _popupFetchCts?.Dispose();
            _popupFetchCts = new CancellationTokenSource();
            var token = _popupFetchCts.Token;
            manual.IsEnabled = false;
            status.Text = LauncherText.Get("正在读取模型列表…");
            try {
                var result = await AgentModelCatalogService.FetchModelsAsync(cfg.ProviderKind, cfg.BaseUrl, cfg.ApiKey, cancellationToken: token);
                var latest = LauncherAgentConfigStore.Current;
                if (token.IsCancellationRequested || !latest.SameRuntime(cfg)) return;
                ids = result.Models.Select(model => model.Id).ToArray();
                LauncherAgentConfigStore.Save(latest with {
                    CachedModels = ids, CachedModelsEndpoint = AgentModelCatalogService.BuildModelsEndpointUrl(cfg.ProviderKind, cfg.BaseUrl)
                });
                Render();
                if (ids.Count == 0) status.Text = "接口没有返回模型，可在设置中手动填写。";
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception) { status.Text = "刷新失败，已保留原列表。请检查接口设置。"; }
            finally { manual.IsEnabled = true; }
        }
        prompt.TextChanged += (_, _) => Render();
        manual.Click += async (_, _) => await RefreshAsync();
        Render();
        if (ids.Count == 0) panel.Loaded += async (_, _) => { if (panel.IsVisible) await RefreshAsync(); };
        return panel;
    }

    private Button MakeUsageButton()
    {
        var ring = new Grid { Width = 18, Height = 18 };
        var track = new System.Windows.Shapes.Ellipse { StrokeThickness = 2.4, Opacity = .24 };
        track.SetResourceReference(WpfPath.StrokeProperty, "GlassPresentationText");
        ring.Children.Add(track);
        ring.Children.Add(_usageArc);
        _usageLabel.Margin = new Thickness(5, 0, 0, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { ring, _usageLabel } };
        var button = GlassControls.Icon(content, "上下文窗口", 30);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        ToolTipService.SetInitialShowDelay(button, 100);
        button.Click += (_, _) => OpenPicker(button, ContextMenu);
        return button;
    }

    private sealed record ContextSlice(string Label, string? Meta, long Tokens, Brush Brush, bool IsBaselineOnly = false);

    private static readonly SolidColorBrush SliceSystemBrush = FrozenBrush(0x4D, 0xA3, 0xFF);
    private static readonly SolidColorBrush SliceCustomBrush = FrozenBrush(0x81, 0x8C, 0xF8);
    private static readonly SolidColorBrush SliceToolsBrush = FrozenBrush(0xA7, 0x8B, 0xFA);
    private static readonly SolidColorBrush SliceMcpBrush = FrozenBrush(0xE8, 0x79, 0xF9);
    private static readonly SolidColorBrush SliceSkillsBrush = FrozenBrush(0x2D, 0xD4, 0xBF);
    private static readonly SolidColorBrush SliceMessagesBrush = FrozenBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush SliceToolIoBrush = FrozenBrush(0xF5, 0xA6, 0x23);
    private static readonly SolidColorBrush SliceReasoningBrush = FrozenBrush(0xFB, 0x71, 0x85);
    private static readonly SolidColorBrush SliceDraftBrush = FrozenBrush(0xF4, 0x72, 0xB6);
    private static readonly SolidColorBrush SliceTrackBrush = FrozenBrush(0x2E, 0x96, 0xA4, 0xB8);
    private static readonly Brush SliceReserveBrush = CreateReserveHatchBrush();

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b) => FrozenBrush(0xFF, r, g, b);

    private static SolidColorBrush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateReserveHatchBrush()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(FrozenBrush(0x38, 0xF5, 0x9E, 0x0B), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        var pen = new Pen(FrozenBrush(0x9E, 0xF5, 0x9E, 0x0B), 1.4);
        pen.Freeze();
        group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(-2, 8), new Point(8, -2))));
        group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(2, 10), new Point(10, 2))));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 6, 6),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private StackPanel ContextMenu()
    {
        var cfg = LauncherAgentConfigStore.Current;
        int limit = Math.Max(1, cfg.MaxContextWindowTokens);
        int threshold = PclAgentOptions.CompactionThreshold(limit);
        long reserveTokens = Math.Max(0, limit - threshold);
        long draftTokens = (Encoding.UTF8.GetByteCount(_inputBox.Text) + 2L) / 3 + _attachments.Sum(a => a.Tokens);

        AgentContextBreakdown breakdown = _session?.EstimateContextBreakdown()
            ?? _runtime?.GetStaticContextBreakdown()
            ?? LauncherAgentRuntimeHost.EstimateBaselineBreakdown(cfg);

        // If no live session is active yet (restored thread or test state), estimate messages/actions from the visible thread.
        long convTokens = breakdown.ConversationTokens;
        long toolIoTokens = breakdown.ToolActivityTokens;
        long reasoningTokens = breakdown.ReasoningTokens;
        if (_session is null && _activeThread.Messages.Count > 0)
        {
            (convTokens, toolIoTokens) = EstimateThreadMessageTokens(_activeThread.Messages);
        }

        long sysTokens = breakdown.SystemPromptTokens;
        long customTokens = breakdown.CustomInstructionsTokens;
        long builtInToolsTokens = breakdown.BuiltInToolsTokens;
        long mcpToolsTokens = breakdown.McpToolsTokens;
        long skillsTokens = breakdown.SkillsTokens;

        bool hasActiveContext = _contextTokens > 0 || _receivedUsage || convTokens > 0 || toolIoTokens > 0;
        long reportedUsed = _contextTokens + draftTokens;
        long otherTokens = 0;

        if (_receivedUsage && _contextTokens > 0)
        {
            long estimatedActive = sysTokens + customTokens + builtInToolsTokens + mcpToolsTokens + skillsTokens
                + convTokens + toolIoTokens + reasoningTokens;
            if (estimatedActive > _contextTokens && estimatedActive > 0)
            {
                double scale = (double)_contextTokens / estimatedActive;
                sysTokens = (long)Math.Round(sysTokens * scale);
                customTokens = (long)Math.Round(customTokens * scale);
                builtInToolsTokens = (long)Math.Round(builtInToolsTokens * scale);
                mcpToolsTokens = (long)Math.Round(mcpToolsTokens * scale);
                skillsTokens = (long)Math.Round(skillsTokens * scale);
                convTokens = (long)Math.Round(convTokens * scale);
                toolIoTokens = (long)Math.Round(toolIoTokens * scale);
                reasoningTokens = (long)Math.Round(reasoningTokens * scale);
            }
            else if (_contextTokens > estimatedActive)
            {
                otherTokens = _contextTokens - estimatedActive;
            }
        }
        else if (!hasActiveContext && draftTokens == 0)
        {
            // Empty state: show real static baseline inside the visual bar & legend while reporting 0 active request tokens.
            reportedUsed = 0;
        }
        else if (!_receivedUsage)
        {
            // Fallback local estimate when provider omitted usage: keep total consistent with _contextTokens + draftTokens
            long localStatic = sysTokens + customTokens + builtInToolsTokens + mcpToolsTokens + skillsTokens;
            reportedUsed = Math.Max(_contextTokens, localStatic + convTokens + toolIoTokens + reasoningTokens) + draftTokens;
        }

        long displayedUsed = hasActiveContext || draftTokens > 0 ? reportedUsed : breakdown.StaticTotal;
        int headerPercent = (int)Math.Min(100, Math.Floor((hasActiveContext || draftTokens > 0 ? reportedUsed : 0L) * 100d / limit));
        bool isEstimate = draftTokens != 0 || (!_receivedUsage && reportedUsed > 0);
        long freeTokens = Math.Max(0, limit - reserveTokens - displayedUsed);

        var slices = new List<ContextSlice>();
        if (sysTokens > 0) slices.Add(new ContextSlice("系统提示词", null, sysTokens, SliceSystemBrush, !hasActiveContext));
        if (customTokens > 0) slices.Add(new ContextSlice("自定义指令", null, customTokens, SliceCustomBrush, !hasActiveContext));
        if (builtInToolsTokens > 0)
            slices.Add(new ContextSlice("内置工具", breakdown.BuiltInToolCount > 0 ? $"{breakdown.BuiltInToolCount} 项" : null, builtInToolsTokens, SliceToolsBrush, !hasActiveContext));
        if (mcpToolsTokens > 0)
            slices.Add(new ContextSlice("MCP 工具", breakdown.McpToolCount > 0 ? $"{breakdown.McpToolCount} 项" : null, mcpToolsTokens, SliceMcpBrush, !hasActiveContext));
        if (skillsTokens > 0)
            slices.Add(new ContextSlice("技能目录", breakdown.SkillCount > 0 ? $"{breakdown.SkillCount} 项" : null, skillsTokens, SliceSkillsBrush, !hasActiveContext));
        if (convTokens > 0 || hasActiveContext)
            slices.Add(new ContextSlice("对话消息", null, convTokens, SliceMessagesBrush));
        if (toolIoTokens > 0)
            slices.Add(new ContextSlice("工具调用与结果", null, toolIoTokens, SliceToolIoBrush));
        if (reasoningTokens + otherTokens > 0)
            slices.Add(new ContextSlice(reasoningTokens > 0 ? "推理与其他开销" : "会话与模型开销", null, reasoningTokens + otherTokens, SliceReasoningBrush));
        if (draftTokens > 0)
            slices.Add(new ContextSlice("待发送草稿", _attachments.Count > 0 ? $"含 {_attachments.Count} 个附件" : null, draftTokens, SliceDraftBrush));

        var panel = MenuPanel("上下文窗口", 316);
        var heading = (TextBlock)panel.Children[0];
        panel.Children.Clear();

        var adjustBtn = new Button
        {
            Style = _resources.Style("GlassPresentationRowButton"),
            Content = Caption(LauncherText.Get("调整上限"), true, 11.5),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 4, 0)
        };
        adjustBtn.Click += (_, _) => { CloseModelPickerPopup(); OpenAgentSettings(); };
        DockPanel.SetDock(adjustBtn, Dock.Right);
        panel.Children.Add(new DockPanel { Children = { adjustBtn, heading } });

        // Hero numeric summary row
        var heroRow = new DockPanel { Margin = new Thickness(10, 0, 10, 5) };
        var pctBadge = new TextBlock
        {
            Text = (isEstimate ? "≈" : "") + headerPercent + "%",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        pctBadge.SetResourceReference(TextBlock.ForegroundProperty, headerPercent >= 95
            ? "GlassPresentationDangerText"
            : headerPercent >= 75 ? "GlassPresentationCautionText" : "GlassPresentationText");
        DockPanel.SetDock(pctBadge, Dock.Right);
        heroRow.Children.Add(pctBadge);

        var countStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        var usedNum = new TextBlock
        {
            Text = (hasActiveContext || draftTokens > 0 ? reportedUsed : 0L).ToString("N0"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        usedNum.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var limitNum = Caption($" / {limit:N0} tokens", true, 12);
        limitNum.VerticalAlignment = VerticalAlignment.Bottom;
        limitNum.Margin = new Thickness(2, 0, 0, 1);
        countStack.Children.Add(usedNum);
        countStack.Children.Add(limitNum);
        heroRow.Children.Add(countStack);
        panel.Children.Add(heroRow);

        if (!hasActiveContext && draftTokens == 0 && breakdown.StaticTotal > 0)
        {
            var preNote = Caption($"预置基线约 {FormatTokens(breakdown.StaticTotal)} tokens（首轮发送后计入）", true, 11);
            preNote.Margin = new Thickness(10, -2, 10, 5);
            panel.Children.Add(preNote);
        }

        // Visual segmented stacked progress bar
        panel.Children.Add(BuildContextVisualBar(slices, limit, reserveTokens));

        // Category breakdown table
        var legend = new StackPanel { Margin = new Thickness(10, 7, 10, 2) };
        foreach (ContextSlice slice in slices)
        {
            legend.Children.Add(BuildContextLegendRow(
                slice.Brush,
                slice.Label,
                slice.Meta,
                slice.Tokens,
                limit,
                muted: slice.Tokens == 0));
        }

        var divider = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4), Opacity = 0.22 };
        divider.SetResourceReference(Border.BackgroundProperty, "GlassPresentationEdge");
        legend.Children.Add(divider);

        legend.Children.Add(BuildContextLegendRow(SliceTrackBrush, "可用空间", null, freeTokens, limit, muted: true));
        legend.Children.Add(BuildContextLegendRow(SliceReserveBrush, "自动压缩预留", "95% 触发", reserveTokens, limit, muted: true));
        panel.Children.Add(legend);

        string footerText = draftTokens != 0
            ? "含草稿与附件估算，达 95% 自动压缩。"
            : _receivedUsage
                ? "总用量依据最近一次模型请求，分类为本地估算。"
                : _session?.CompactedLastTurn == true
                    ? "已自动压缩旧轮次，按当前保留上下文估算。"
                    : hasActiveContext
                        ? "接口未返回用量，按当前保留上下文估算。"
                        : $"尚未发送消息，达 95%（{threshold:N0}）自动压缩。";
        var footer = Caption(footerText, true, 11);
        footer.TextWrapping = TextWrapping.Wrap;
        footer.Margin = new Thickness(10, 3, 10, 5);
        panel.Children.Add(footer);

        return panel;
    }

    private FrameworkElement BuildContextVisualBar(IReadOnlyList<ContextSlice> slices, int limit, long reserveTokens)
    {
        double reserveShare = Math.Clamp((double)reserveTokens / limit, 0.02, 0.2);
        var active = slices.Where(s => s.Tokens > 0).ToList();

        // Give each tiny non-zero segment a clean visible sliver so baseline categories stay legible on 856k windows.
        const double minVisibleShare = 0.015;
        var weights = new double[active.Count];
        double sumWeights = 0;
        for (int i = 0; i < active.Count; i++)
        {
            double raw = (double)active[i].Tokens / limit;
            weights[i] = Math.Max(raw, minVisibleShare);
            sumWeights += weights[i];
        }

        double rawUsedTotal = active.Sum(s => (double)s.Tokens / limit);
        double maxBeforeReserve = Math.Max(0.05, 1.0 - reserveShare);
        double cap = rawUsedTotal > maxBeforeReserve ? Math.Min(1.0, rawUsedTotal) : maxBeforeReserve;
        if (sumWeights > cap && sumWeights > 0)
        {
            double shrink = cap / sumWeights;
            for (int i = 0; i < weights.Length; i++) weights[i] *= shrink;
            sumWeights = cap;
        }

        double effectiveReserve = Math.Max(0, 1.0 - Math.Max(sumWeights, maxBeforeReserve));
        double freeShare = Math.Max(0, 1.0 - sumWeights - effectiveReserve);

        var trackGrid = new Grid { Height = 12, SnapsToDevicePixels = true };
        int col = 0;
        for (int i = 0; i < active.Count; i++)
        {
            ContextSlice slice = active[i];
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weights[i], GridUnitType.Star) });
            var seg = new Border
            {
                Background = slice.Brush,
                Opacity = slice.IsBaselineOnly ? 0.85 : 1.0,
                Margin = new Thickness(0, 0, i < active.Count - 1 || freeShare > 0.001 ? 1 : 0, 0),
                ToolTip = $"{slice.Label} · {slice.Tokens:N0} tokens（{FormatPercent(slice.Tokens, limit)}）"
            };
            Grid.SetColumn(seg, col++);
            trackGrid.Children.Add(seg);
        }

        if (freeShare > 0.0005)
        {
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(freeShare, GridUnitType.Star) });
            col++;
        }

        if (effectiveReserve > 0.0005)
        {
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(effectiveReserve, GridUnitType.Star) });
            var reserve = new Border
            {
                Background = SliceReserveBrush,
                BorderBrush = FrozenBrush(0xCC, 0xF5, 0x9E, 0x0B),
                BorderThickness = new Thickness(1, 0, 0, 0),
                ToolTip = $"自动压缩预留 · {reserveTokens:N0} tokens（95% 触发自动压缩）"
            };
            Grid.SetColumn(reserve, col);
            trackGrid.Children.Add(reserve);
        }

        trackGrid.SizeChanged += (_, _) =>
        {
            if (trackGrid.ActualWidth > 0 && trackGrid.ActualHeight > 0)
            {
                var clip = new RectangleGeometry(new Rect(0, 0, trackGrid.ActualWidth, trackGrid.ActualHeight), 5.5, 5.5);
                clip.Freeze();
                trackGrid.Clip = clip;
            }
        };

        var frame = new Border
        {
            Child = trackGrid,
            CornerRadius = new CornerRadius(6),
            Background = SliceTrackBrush,
            BorderThickness = new Thickness(0.8),
            Margin = new Thickness(10, 0, 10, 0),
            SnapsToDevicePixels = true
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return frame;
    }

    private static Grid BuildContextLegendRow(Brush swatchBrush, string label, string? meta, long tokens, int limit, bool muted)
    {
        var row = new Grid
        {
            Margin = new Thickness(0, 1.5, 0, 1.5),
            ToolTip = $"{label}：{tokens:N0} tokens（{FormatPercent(tokens, limit)}）"
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        var swatch = new Border
        {
            Width = 8.5,
            Height = 8.5,
            CornerRadius = new CornerRadius(2.5),
            Background = swatchBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (ReferenceEquals(swatchBrush, SliceTrackBrush))
        {
            swatch.BorderThickness = new Thickness(0.8);
            swatch.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        }
        Grid.SetColumn(swatch, 0);
        row.Children.Add(swatch);

        var nameStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var nameText = Caption(label, muted, 12);
        nameStack.Children.Add(nameText);
        if (!string.IsNullOrWhiteSpace(meta))
        {
            var metaText = Caption(meta, true, 10.5);
            metaText.Margin = new Thickness(5, 0.5, 0, 0);
            nameStack.Children.Add(metaText);
        }
        Grid.SetColumn(nameStack, 1);
        row.Children.Add(nameStack);

        var tokenText = Caption(FormatTokens(tokens), muted, 12);
        tokenText.FontWeight = muted ? FontWeights.Normal : FontWeights.Medium;
        tokenText.HorizontalAlignment = HorizontalAlignment.Right;
        tokenText.Margin = new Thickness(8, 0, 6, 0);
        Grid.SetColumn(tokenText, 2);
        row.Children.Add(tokenText);

        var pctText = Caption(FormatPercent(tokens, limit), true, 11.5);
        pctText.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(pctText, 3);
        row.Children.Add(pctText);

        return row;
    }

    private static (long ConversationTokens, long ToolActivityTokens) EstimateThreadMessageTokens(IReadOnlyList<AgentChatMessageRecord> messages)
    {
        long convBytes = 0;
        long toolBytes = 0;
        foreach (AgentChatMessageRecord msg in messages)
        {
            if (!string.IsNullOrEmpty(msg.Text))
                convBytes += 12 + Encoding.UTF8.GetByteCount(msg.Text);
            foreach (AgentActionRecord action in msg.Actions)
            {
                toolBytes += 32;
                if (!string.IsNullOrEmpty(action.Tool)) toolBytes += Encoding.UTF8.GetByteCount(action.Tool);
                if (!string.IsNullOrEmpty(action.Target)) toolBytes += Encoding.UTF8.GetByteCount(action.Target);
                if (!string.IsNullOrEmpty(action.Summary)) toolBytes += Encoding.UTF8.GetByteCount(action.Summary);
                if (!string.IsNullOrEmpty(action.Progress)) convBytes += Encoding.UTF8.GetByteCount(action.Progress);
            }
        }
        return ((convBytes + 2L) / 3, (toolBytes + 2L) / 3);
    }

    private static string FormatTokens(long tokens)
    {
        if (tokens <= 0) return "0";
        if (tokens < 1_000) return tokens.ToString("N0");
        if (tokens < 100_000) return (tokens / 1000d).ToString("0.0") + "k";
        return (tokens / 1000d).ToString("0.#") + "k";
    }

    private static string FormatPercent(long tokens, int limit)
    {
        if (tokens <= 0 || limit <= 0) return "0%";
        double pct = tokens * 100d / limit;
        if (pct < 0.1) return "<0.1%";
        if (pct < 10) return pct.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        return pct.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    private void RecordUsage(UsageDetails usage)
    {
        long used = usage.TotalTokenCount ?? ((usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0));
        if (used <= 0) return;
        _receivedUsage = true;
        _contextTokens = used;
        UpdateUsage();
    }

    private void EstimateUsage()
    {
        _contextTokens = _session?.EstimateHistoryTokens() ?? 0;
        UpdateUsage();
    }

    private void UpdateUsage()
    {
        if (_usageButton is null) return;
        int limit = Math.Max(1, LauncherAgentConfigStore.Current.MaxContextWindowTokens);
        long draft = (Encoding.UTF8.GetByteCount(_inputBox.Text) + 2L) / 3 + _attachments.Sum(a => a.Tokens);
        long used = _contextTokens + draft;
        int percent = (int)Math.Min(100, Math.Floor(used * 100d / limit));
        bool estimate = draft != 0 || (!_receivedUsage && used > 0);
        string title = $"已使用 {(estimate ? "约 " : "")}{percent}% · {used:N0} / {limit:N0} tokens";
        _usageLabel.Text = (estimate ? "≈" : "") + percent + "%";
        string help = draft != 0 ? "包含草稿与附件的估算值。" : _receivedUsage ? "依据最近一次模型请求的用量。" :
            _session?.CompactedLastTurn == true ? "已压缩，按保留的上下文估算。" :
            used > 0 ? "接口未返回用量，按当前会话文本估算。" : "尚未向模型发送消息。";
        _usageButton.ToolTip = title + "\n" + help + $"\n达到 95%（{PclAgentOptions.CompactionThreshold(limit):N0} tokens）自动压缩。";
        AutomationProperties.SetName(_usageButton, "上下文窗口，" + title);
        if (percent == _lastPercent) return;
        _lastPercent = percent;
        _usageArc.SetResourceReference(WpfPath.StrokeProperty, percent >= 95 ? "GlassPresentationDangerText" :
            percent >= 75 ? "GlassPresentationCautionText" : "GlassPresentationText");
        double angle = Math.Min(99.99, percent) * Math.PI / 50;
        var arc = new StreamGeometry();
        using (var pen = arc.Open()) {
            pen.BeginFigure(new Point(9, 1.2), false, false);
            if (percent > 0) pen.ArcTo(new Point(9 + Math.Sin(angle) * 7.8, 9 - Math.Cos(angle) * 7.8),
                new Size(7.8, 7.8), 0, percent > 50, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        _usageArc.Data = arc;
    }
}
