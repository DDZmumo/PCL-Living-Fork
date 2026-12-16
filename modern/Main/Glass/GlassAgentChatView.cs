// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Settings;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using WpfPath = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// 主页「Living」视图（LivingAgent）：Codex + Antigravity 风格磨砂玻璃聊天界面。
/// - 双方消息均为独立 GlassSurface 磨砂气泡，在亮色/深色壁纸上始终保持高对比清晰可读；
/// - 新建对话说话后，居中胶囊输入框以弹簧动效平滑下降到底部停靠，新建对话时再弹回正中；
/// - 独立的模型、推理强度、批准模式与上下文菜单；
/// - 右上角悬浮磨砂聊天记录卡片，默认收起按需展开。
/// </summary>
internal sealed partial class GlassAgentChatView : ContentControl, IDisposable
{
    private const string PlusGlyph = "M12,5 V19 M5,12 H19";
    private const string BoltGlyph = "M13,2 L4,13 H11 L10,22 L20,10 H13 Z";
    private const string RefreshGlyph = "M18,9 A6.5,6.5 0 1 0 18.5,14 M18,4.5 V9 H13.5";

    private const string CheckGlyph = "M3,8.5 L6.8,12.2 L14,4";
    private const string SettingsGlyph = "M12,8.5 A3.5,3.5 0 1 1 12,15.5 A3.5,3.5 0 1 1 12,8.5 M19.4,15 A1.6,1.6 0 0 0 19.7,16.8 L19.8,16.9 A2,2 0 1 1 17,19.7 L16.9,19.6 A1.6,1.6 0 0 0 15.1,19.3 A1.6,1.6 0 0 0 14,20.8 V21 A2,2 0 1 1 10,21 V20.9 A1.6,1.6 0 0 0 8.9,19.4 A1.6,1.6 0 0 0 7.1,19.7 L7,19.8 A2,2 0 1 1 4.2,17 L4.3,16.9 A1.6,1.6 0 0 0 4.6,15.1 A1.6,1.6 0 0 0 3.1,14 H3 A2,2 0 1 1 3,10 H3.1 A1.6,1.6 0 0 0 4.6,8.9 A1.6,1.6 0 0 0 4.3,7.1 L4.2,7 A2,2 0 1 1 7,4.2 L7.1,4.3 A1.6,1.6 0 0 0 8.9,4.6 H9 A1.6,1.6 0 0 0 10,3.1 V3 A2,2 0 1 1 14,3 V3.1 A1.6,1.6 0 0 0 15.1,4.6 A1.6,1.6 0 0 0 16.9,4.3 L17,4.2 A2,2 0 1 1 19.8,7 L19.7,7.1 A1.6,1.6 0 0 0 19.4,8.9 V9 A1.6,1.6 0 0 0 20.9,10 H21 A2,2 0 1 1 21,14 H20.9 A1.6,1.6 0 0 0 19.4,15 Z";
    private const string SendArrowGlyph = "M12,18 V6 M6.5,11.5 L12,6 L17.5,11.5";
    private const string StopSquareGlyph = "M8.5,8.5 H15.5 V15.5 H8.5 Z";
    private const string SparkGlyph = GlassSidebarIcons.Agent;
    private const string DiagnosisGlyph = "M3,4 H21 V20 H3 Z M6,12 H9 L11,8 L14,16 L16,12 H18";
    private const string BlocksGlyph = "M12,2 L21,7 V17 L12,22 L3,17 V7 Z M3,7 L12,12 L21,7 M12,12 V22 M7.5,4.5 L16.5,9.5";
    private const string FolderGlyph = "M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,10 H22";
    private const string DiagnosePrompt = "帮我分析当前实例最近的报错日志，给出原因和修复步骤。";
    private const string ModsPrompt = "检查当前实例的模组和配置，看看有没有冲突或异常。";
    private const string FoldersPrompt = "列出当前可以访问的启动器目录和游戏目录。";

    private readonly GlassPageResources _resources;
    private readonly Action? _onHeaderStateChanged;

    // Unified main stage enabling smooth spring descent from center to bottom
    private readonly Grid _mainStage;
    private readonly Grid _conversationLayer;
    private readonly Border _composerSpacer;
    private readonly GlassSurface _emptyHeadlinePlate;
    private enum PeekMood { Default, Pout, Angry }

    private readonly Grid _livingPeekHero;
    private readonly Grid _livingSpeechHost;
    private readonly GlassSurface _livingSpeechBubble;
    private readonly TextBlock _livingSpeechText;
    private readonly Ellipse _livingSpeechDot1;
    private readonly Ellipse _livingSpeechDot2;
    private readonly Grid _livingPeekClipHost;
    private readonly Image _livingPeekImage;
    private readonly ScaleTransform _livingHeroScale = new(1, 1);
    private readonly TranslateTransform _livingHeroTranslate = new();
    private readonly TranslateTransform _livingPeekRiseTransform = new();
    private readonly ScaleTransform _livingPeekPokeScale = new(1, 1);
    private readonly TranslateTransform _livingPeekPokeTranslate = new();
    private readonly ScaleTransform _speechBubbleScale = new(1, 1);
    private readonly ScaleTransform _speechBubblePokeScale = new(1, 1);
    private readonly TranslateTransform _speechBubbleTranslate = new();
    private readonly SpringMotion _peekEntranceSpring;
    private readonly SpringMotion _peekPokeSpring;
    private readonly DispatcherTimer _peekCalmTimer;
    private double _peekEntranceProgress = 1.0;
    private PeekMood _peekMood = PeekMood.Default;
    private int _peekPokeCount;
    private double _speechBaseX;
    private double _speechBaseY;
    private bool _lastPersonaVisualsEnabled;
    private readonly Grid _livingThinkingHost;
    private readonly Grid _livingThinkingClipHost;
    private readonly Image _livingThinkingImage;
    private readonly TranslateTransform _livingThinkingTranslate = new();
    private readonly TranslateTransform _livingThinkingRiseTransform = new();
    private readonly SpringMotion _thinkingBuddySpring;
    private double _thinkingBuddyProgress;
    private bool _thinkingBuddyShown;
    private readonly StackPanel _suggestions;
    private readonly TranslateTransform _suggestionShift = new();
    private readonly ScaleTransform _headlineScale = new(1, 1);
    private readonly TranslateTransform _headlineTranslate = new();
    private readonly GlassSurface _composerShell;
    private readonly TranslateTransform _composerSlideTransform = new();
    private readonly SpringMotion _composerStateSpring;
    private double _composerStateProgress;
    private bool _hasConversationMessages;

    // Composer controls
    private readonly Button _plusButton;
    private readonly TextBox _inputBox;
    private readonly TextBlock _inputPlaceholder;
    private readonly Button _modelSelectorButton;
    private readonly Button _effortButton;
    private readonly Button _approvalButton;
    private readonly Button _usageButton;
    private readonly Button _actionCircleButton;
    private readonly WpfPath _actionCircleGlyph;

    // Conversation content + inline approval + steering queue
    private readonly StackPanel _messagesPanel;
    private readonly ScrollViewer _messagesScroll;
    private readonly GlassSurface _approvalCard;
    private readonly Grid _approvalDiagnoseClipHost;
    private readonly Image _approvalDiagnoseImage;
    private readonly TranslateTransform _approvalDiagnoseRiseTransform = new();
    private readonly SpringMotion _diagnoseBuddySpring;
    private double _diagnoseBuddyProgress;
    private bool _diagnoseBuddyShown;
    private readonly TextBlock _approvalSummaryText;
    private readonly TextBox _approvalDetailBox;
    private readonly Button _approveOnceBtn;
    private readonly Button _approveSessionBtn;
    private readonly Button _denyApprovalBtn;
    private readonly ScrollViewer _steeringBar;

    // Top-right floating frosted history popover
    private readonly Grid _drawerOverlay;
    private readonly SpringMotion _drawerMotion;
    private readonly TranslateTransform _drawerShift = new();
    private readonly ScaleTransform _drawerScale = new(1, 1);
    private readonly StackPanel _historyListPanel;
    private readonly TextBlock _historyCountText;

    // Only one composer menu may be open at a time.
    private readonly Canvas _pickerLayer = new();
    private Button? _pickerTarget;
    private Window? _pickerWindow;
    private CancellationTokenSource? _popupFetchCts;
    private CancellationTokenSource? _titleCts;
    private readonly HashSet<string> _autoNamingThreads = new(StringComparer.OrdinalIgnoreCase);
    private bool _runtimeOwnedByHost;

    private List<AgentChatThreadRecord> _threads = new();
    private AgentChatThreadRecord _activeThread = null!;
    private PclAgentRuntime? _runtime;
    private PclAgentSession? _session;
    private LauncherAgentConfig? _runtimeConfig;
    private CancellationTokenSource? _activeTurnCts;
    private TaskCompletionSource<AgentApprovalDecision>? _pendingApprovalTcs;
    private bool _historyDrawerOpen;
    private int _focusTicket;
    private bool _followOutput = true;
    private bool _scrollQueued;
    private bool? _showingStop;
    private bool _isBusy;
    private bool _imeComposing;
    private bool _disposed;
    private string? _pendingDiagnosticPrompt;
    private readonly Border _diagnosticReviewBar;
    private readonly TextBlock _diagnosticReviewTitle;
    private readonly TextBlock _diagnosticReviewSummary;
    private readonly Button _diagnosticConfirmBtn;
    private readonly Button _diagnosticCancelBtn;
    private bool _diagnosticReviewPending;
    private string? _savedComposerDraftBeforeDiagnostic;

    internal ScrollViewer Scroll => _messagesScroll;
    internal bool IsHistoryDrawerOpen => _historyDrawerOpen;
    internal bool IsHistoryReady => _activeThread is not null;
    internal bool IsBusy => _isBusy;
    internal int UndoableSettingsCount => _runtime?.GetSettingsUndoHistory().Count ?? 0;

    private readonly LauncherAgentChatHistoryStore _history;
    private bool _clearingHistory;
    private int _historyVersion;
    internal GlassAgentChatView(LauncherAgentChatHistoryStore history, Action? onHeaderStateChanged = null)
    {
        _history = history;
        _onHeaderStateChanged = onHeaderStateChanged;

        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        SetResourceReference(FontFamilyProperty, "GlassPresentationFont");

        var root = new Grid { ClipToBounds = true };

        _mainStage = new Grid
        {
            MaxWidth = 740,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(10, 0, 10, 6)
        };
        _mainStage.SizeChanged += (_, _) => ApplyComposerPosition(_composerStateProgress);

        // -------- Layer 0: Conversation Stream + Inline Approval + Steering --------
        _conversationLayer = new Grid { Opacity = 0, Visibility = Visibility.Collapsed };
        _conversationLayer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _conversationLayer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _conversationLayer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _conversationLayer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _messagesPanel = new StackPanel { Margin = new Thickness(2, 8, 6, 14) };
        _messagesScroll = new ScrollViewer
        {
            Content = _messagesPanel,
            Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        SmoothScroll.SetIsEnabled(_messagesScroll, true);
        var messageFadeHost = new ScrollEdgeFade(_messagesScroll);
        Grid.SetRow(messageFadeHost, 0);
        _conversationLayer.Children.Add(messageFadeHost);

        // Inline L1/L2 approval frosted card
        var approvalStack = new StackPanel();
        _approvalSummaryText = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        _approvalSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationWarnText");
        approvalStack.Children.Add(_approvalSummaryText);

        _approvalDetailBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 8),
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(0.7)
        };
        _approvalDetailBox.SetResourceReference(Control.BackgroundProperty, "GlassPresentationField");
        _approvalDetailBox.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
        _approvalDetailBox.SetResourceReference(Control.BorderBrushProperty, "GlassPresentationEdge");
        approvalStack.Children.Add(_approvalDetailBox);

        var approvalBtns = new WrapPanel { Orientation = Orientation.Horizontal };
        _approveOnceBtn = new Button
        {
            Content = "允许一次",
            Style = _resources.Style("GlassPresentationAccentButton"),
            MinHeight = 30,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _approveOnceBtn.Click += (_, _) => ResolvePendingApproval(AgentApprovalOutcome.ApprovedOnce);

        _approveSessionBtn = GlassDialogControls.Button("本会话允许");
        _approveSessionBtn.MinHeight = 30;
        _approveSessionBtn.Margin = new Thickness(0, 0, 8, 0);
        _approveSessionBtn.Click += (_, _) => ResolvePendingApproval(AgentApprovalOutcome.ApprovedForSession);

        _denyApprovalBtn = GlassDialogControls.Button("拒绝");
        _denyApprovalBtn.MinHeight = 30;
        _denyApprovalBtn.Click += (_, _) => ResolvePendingApproval(AgentApprovalOutcome.Denied);

        approvalBtns.Children.Add(_approveOnceBtn);
        approvalBtns.Children.Add(_approveSessionBtn);
        approvalBtns.Children.Add(_denyApprovalBtn);
        approvalStack.Children.Add(approvalBtns);

        var approvalScroll = new ScrollViewer {
            Content = approvalStack, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        // Living (予生) Diagnose buddy sitting flush on the top-right edge of _approvalCard
        // Added BEFORE _approvalCard in Row 1 so _approvalCard's frosted top border cleanly masks its bottom edge.
        _approvalDiagnoseImage = new Image
        {
            Source = GlassLivingPersonaAssets.Diagnose,
            Height = 94,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = _approvalDiagnoseRiseTransform,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(_approvalDiagnoseImage, BitmapScalingMode.HighQuality);

        _approvalDiagnoseClipHost = new Grid
        {
            Height = 94,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -94 + 4.9, 18, 0),
            IsHitTestVisible = false,
            Opacity = 0,
            Visibility = Visibility.Collapsed
        };
        _approvalDiagnoseClipHost.Children.Add(_approvalDiagnoseImage);
        Grid.SetRow(_approvalDiagnoseClipHost, 1);
        _conversationLayer.Children.Add(_approvalDiagnoseClipHost);

        _diagnoseBuddySpring = new SpringMotion(
            _approvalDiagnoseClipHost,
            0.0,
            ApplyDiagnoseBuddyPose,
            new SpringParameters(.38, .86));

        _approvalCard = new GlassSurface
        {
            Child = approvalScroll,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0.9),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 4, 0, 8),
            BlurRadius = 26,
            TintOpacity = 1,
            HighlightOpacity = 0,
            Visibility = Visibility.Collapsed
        };
        _approvalCard.SetResourceReference(Border.BackgroundProperty, "GlassPresentationWarnFill");
        _approvalCard.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationWarnEdge");
        Grid.SetRow(_approvalCard, 1);
        _conversationLayer.Children.Add(_approvalCard);

        _steeringBar = new ScrollViewer {
            Content = _queuePanel, CanContentScroll = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
            Style = _resources.Style("GlassPresentationScrollViewer"), MaxHeight = 3 * QueueRowHeight,
            Margin = new Thickness(0, 0, 6, 5), Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_steeringBar, 2);
        _conversationLayer.Children.Add(_steeringBar);

        _composerSpacer = new Border { Height = 96, IsHitTestVisible = false };
        Grid.SetRow(_composerSpacer, 3);
        _conversationLayer.Children.Add(_composerSpacer);

        _mainStage.Children.Add(_conversationLayer);

        // -------- Layer 1: Empty State Frosted Heading (moves & dissolves smoothly with composer) --------
        var emptyHeadline = new TextBlock
        {
            Text = "想让我帮你做什么？",
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        emptyHeadline.SetResourceReference(TextBlock.FontFamilyProperty, "GlassPresentationDisplayFont");
        emptyHeadline.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");

        var headlineTransformGroup = new TransformGroup();
        headlineTransformGroup.Children.Add(_headlineScale);
        headlineTransformGroup.Children.Add(_headlineTranslate);

        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(Icon(SparkGlyph, 24, "GlassPresentationText", 12));
        heading.Children.Add(emptyHeadline);
        _emptyHeadlinePlate = new GlassSurface
        {
            Child = heading,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 8, 12, 10),
            BorderThickness = new Thickness(0.75),
            BlurRadius = 24,
            TintOpacity = 1,
            HighlightOpacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = headlineTransformGroup,
            IsHitTestVisible = false
        };
        _emptyHeadlinePlate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        _emptyHeadlinePlate.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        _mainStage.Children.Add(_emptyHeadlinePlate);

        // -------- Layer 2: Persistent Spring-Animated Frosted Two-Row Composer --------
        _inputBox = CreateBareComposerTextBox();
        _inputBox.PreviewKeyDown += OnInputPreviewKeyDown;
        _inputBox.TextChanged += (_, _) =>
        {
            SyncComposerVisualState();
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(_inputBox, (_, _) =>
        {
            _imeComposing = true;
            SyncComposerVisualState();
        });
        TextCompositionManager.AddPreviewTextInputHandler(_inputBox, (_, args) =>
        {
            _imeComposing = false;
            SyncComposerVisualState();
            int offset = _inputBox.CaretIndex;
            if (args.Text == "@" && _inputBox.SelectionLength == 0 &&
                (offset == 0 || char.IsWhiteSpace(_inputBox.Text[offset - 1]))) {
                args.Handled = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => {
                    if (!_disposed && IsVisible && IsHistoryReady) PickFiles();
                }));
            }
        });
        _inputBox.GotKeyboardFocus += (_, _) => SyncComposerVisualState();
        _inputBox.LostKeyboardFocus += (_, _) =>
        {
            _imeComposing = false;
            SyncComposerVisualState();
        };

        _inputPlaceholder = new TextBlock
        {
            Text = "询问启动器、模组或游戏问题…",
            FontSize = 14,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _inputPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");

        var inputHost = new Grid { MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
        inputHost.Children.Add(_inputBox);
        inputHost.Children.Add(_inputPlaceholder);

        _plusButton = CreateSubtleCircleButton(PlusGlyph, "添加文件等内容 (@)");
        _plusButton.Width = 30;
        _plusButton.Height = 30;
        _plusButton.Click += (_, _) => OpenQuickActionsMenu();

        _approvalButton = Pill("批准模式", _approvalLabel, _approvalIcon);
        _approvalButton.Click += (_, _) => OpenPicker(_approvalButton, ApprovalMenu);
        _modelSelectorButton = Pill("选择模型", _modelLabel, _modelIconHost);
        _modelSelectorButton.Click += (_, _) => OpenModels();
        _effortButton = Pill("推理强度", _effortLabel);
        _effortButton.Click += (_, _) => OpenPicker(_effortButton, EffortMenu);
        _usageButton = MakeUsageButton();

        (_actionCircleButton, _actionCircleGlyph) = CreatePrimaryActionCircleButton();
        _actionCircleButton.VerticalAlignment = VerticalAlignment.Center;
        _actionCircleButton.Click += async (_, _) => await OnActionCircleClickedAsync();

        var bottomToolbar = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        UIElement[] controls = [_plusButton, _approvalButton, _usageButton, _modelSelectorButton, _effortButton, _actionCircleButton];
        for (int i = 0; i < controls.Length; i++)
        {
            bottomToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(controls[i], i);
            bottomToolbar.Children.Add(controls[i]);
        }
        _modelSelectorButton.HorizontalAlignment = HorizontalAlignment.Right;
        _usageButton.Margin = new Thickness(2, 0, 2, 0);
        _effortButton.Margin = new Thickness(0, 0, 6, 0);
        bottomToolbar.SizeChanged += (_, _) => FitToolbar(bottomToolbar.ActualWidth);

        _diagnosticReviewTitle = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _diagnosticReviewTitle.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationWarnText");

        _diagnosticReviewSummary = new TextBlock
        {
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _diagnosticReviewSummary.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");

        _diagnosticConfirmBtn = new Button
        {
            Content = "确认发送",
            Style = _resources.Style("GlassPresentationAccentButton"),
            MinHeight = 26,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 12,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(_diagnosticConfirmBtn, "确认发送崩溃诊断");
        _diagnosticConfirmBtn.Click += async (_, _) => await SubmitInputAsync();

        _diagnosticCancelBtn = GlassDialogControls.Button("取消");
        _diagnosticCancelBtn.MinHeight = 26;
        _diagnosticCancelBtn.Padding = new Thickness(10, 0, 10, 0);
        _diagnosticCancelBtn.FontSize = 12;
        _diagnosticCancelBtn.Margin = new Thickness(6, 0, 0, 0);
        _diagnosticCancelBtn.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_diagnosticCancelBtn, "取消发送崩溃诊断");
        _diagnosticCancelBtn.Click += (_, _) => CancelDiagnosticPreview();

        var diagActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _diagnosticConfirmBtn, _diagnosticCancelBtn }
        };
        DockPanel.SetDock(diagActions, Dock.Right);
        var diagBody = new StackPanel { Children = { _diagnosticReviewTitle, _diagnosticReviewSummary } };
        var diagDock = new DockPanel { LastChildFill = true, Children = { diagActions, diagBody } };
        _diagnosticReviewBar = new Border
        {
            Child = diagDock,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(0.8),
            Visibility = Visibility.Collapsed
        };
        _diagnosticReviewBar.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        _diagnosticReviewBar.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationWarnText");

        var composerStack = new StackPanel();
        composerStack.Children.Add(_diagnosticReviewBar);
        composerStack.Children.Add(_attachmentStrip);
        composerStack.Children.Add(inputHost);
        composerStack.Children.Add(bottomToolbar);

        _composerShell = new GlassSurface
        {
            Child = composerStack,
            CornerRadius = new CornerRadius(20),
            MaxWidth = 700,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(14, 12, 12, 10),
            BorderThickness = new Thickness(0.9),
            BlurRadius = 28,
            TintOpacity = 1,
            HighlightOpacity = 0,
            RenderTransform = _composerSlideTransform
        };
        _composerShell.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        _composerShell.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        _composerShell.SizeChanged += (_, _) =>
        {
            _composerSpacer.Height = Math.Max(76, _composerShell.ActualHeight + 12);
            ApplyComposerPosition(_composerStateProgress);
        };
        // -------- Layer 2.2: Living (予生) Empty-State Peek + Upper-Right Anime Speech Bubble --------
        // Added BEFORE _composerShell so _composerShell's opaque frosted surface & 0.9px border
        // cleanly mask the exact bottom seam with zero overhang or DPI gap.
        _livingSpeechText = new TextBlock
        {
            Text = GlassLivingPersonaAssets.DefaultGreeting,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _livingSpeechText.SetResourceReference(TextBlock.FontFamilyProperty, "GlassPresentationDisplayFont");
        _livingSpeechText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");

        _livingSpeechBubble = new GlassSurface
        {
            Child = _livingSpeechText,
            CornerRadius = new CornerRadius(18, 18, 18, 5),
            Padding = new Thickness(15, 7, 15, 7),
            Margin = new Thickness(14, 0, 0, 12),
            BorderThickness = new Thickness(0.9),
            BlurRadius = 24,
            TintOpacity = 1,
            HighlightOpacity = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false
        };
        _livingSpeechBubble.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        _livingSpeechBubble.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPrimaryEdge");

        _livingSpeechDot1 = GlassLivingPersonaAssets.CreateSpeechDot(8.5, new Thickness(5.5, 0, 0, 4.5));
        _livingSpeechDot2 = GlassLivingPersonaAssets.CreateSpeechDot(4.5, new Thickness(0, 0, 0, 0));

        var speechTransformGroup = new TransformGroup();
        speechTransformGroup.Children.Add(_speechBubbleScale);
        speechTransformGroup.Children.Add(_speechBubblePokeScale);
        speechTransformGroup.Children.Add(_speechBubbleTranslate);
        _livingSpeechHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.04, 0.96),
            RenderTransform = speechTransformGroup,
            IsHitTestVisible = false
        };
        _livingSpeechHost.Children.Add(_livingSpeechDot2);
        _livingSpeechHost.Children.Add(_livingSpeechDot1);
        _livingSpeechHost.Children.Add(_livingSpeechBubble);
        _livingSpeechHost.SizeChanged += (_, _) => ApplyComposerPosition(_composerStateProgress);

        var peekImgTransform = new TransformGroup();
        peekImgTransform.Children.Add(_livingPeekPokeScale);
        peekImgTransform.Children.Add(_livingPeekPokeTranslate);
        peekImgTransform.Children.Add(_livingPeekRiseTransform);
        _livingPeekImage = new Image
        {
            Source = GlassLivingPersonaAssets.Peek,
            Height = 118,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(8, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = peekImgTransform,
            SnapsToDevicePixels = true,
            Cursor = Cursors.Hand,
            IsHitTestVisible = true
        };
        RenderOptions.SetBitmapScalingMode(_livingPeekImage, BitmapScalingMode.HighQuality);
        _livingPeekImage.MouseLeftButtonDown += OnLivingPeekMouseLeftButtonDown;

        _livingPeekClipHost = new Grid
        {
            Height = 118,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = true
        };
        _livingPeekClipHost.Children.Add(_livingPeekImage);

        var livingHeroTransform = new TransformGroup();
        livingHeroTransform.Children.Add(_livingHeroScale);
        livingHeroTransform.Children.Add(_livingHeroTranslate);
        _livingPeekHero = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Point(0.5, 1.0),
            RenderTransform = livingHeroTransform,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        _livingPeekHero.Children.Add(_livingPeekClipHost);
        _livingPeekHero.Children.Add(_livingSpeechHost);
        _mainStage.Children.Add(_livingPeekHero);

        _peekEntranceSpring = new SpringMotion(
            _livingPeekHero,
            1.0,
            ApplyPeekEntrancePose,
            new SpringParameters(.46, .72));
        _peekPokeSpring = new SpringMotion(
            _livingPeekHero,
            1.0,
            ApplyPeekPokePose,
            new SpringParameters(.30, .64));
        _peekCalmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _peekCalmTimer.Tick += (_, _) =>
        {
            _peekCalmTimer.Stop();
            ResetLivingPeekMood(animatePop: true);
        };
        _lastPersonaVisualsEnabled = GlassLivingPersonaAssets.IsEnabled;

        // -------- Layer 2.4: Living (予生) Active Thinking Buddy on Composer Top-Right Edge --------
        _livingThinkingImage = new Image
        {
            Source = GlassLivingPersonaAssets.Thinking,
            Height = 98,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = _livingThinkingRiseTransform,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(_livingThinkingImage, BitmapScalingMode.HighQuality);

        _livingThinkingClipHost = new Grid
        {
            Height = 98,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 0),
            IsHitTestVisible = false
        };
        _livingThinkingClipHost.Children.Add(_livingThinkingImage);

        _livingThinkingHost = new Grid
        {
            MaxWidth = 700,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = _livingThinkingTranslate,
            IsHitTestVisible = false,
            Opacity = 0,
            Visibility = Visibility.Collapsed
        };
        _livingThinkingHost.Children.Add(_livingThinkingClipHost);
        _mainStage.Children.Add(_livingThinkingHost);

        _thinkingBuddySpring = new SpringMotion(
            _livingThinkingHost,
            0.0,
            ApplyThinkingBuddyPose,
            new SpringParameters(.38, .86));

        _mainStage.Children.Add(_composerShell);

        _suggestions = new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, RenderTransform = _suggestionShift
        };
        _suggestions.Children.Add(Suggestion("分析报错", DiagnosisGlyph, DiagnosePrompt));
        _suggestions.Children.Add(Suggestion("检查模组", BlocksGlyph, ModsPrompt));
        _suggestions.Children.Add(Suggestion("查看目录", FolderGlyph, FoldersPrompt));
        _mainStage.Children.Add(_suggestions);
        _messagesScroll.ScrollChanged += OnMessagesScrolled;
        _inputBox.ToolTip = "Enter 发送，Shift + Enter 换行。回复期间可追加问题。";

        _composerStateSpring = new SpringMotion(
            _composerShell,
            0,
            ApplyComposerPosition,
            new SpringParameters(.33, 1));

        root.Children.Add(_mainStage);

        // -------- Floating Top-Right History Popover --------
        _drawerOverlay = new Grid { Visibility = Visibility.Collapsed };
        var backdrop = new Border { Background = Brushes.Transparent };
        backdrop.MouseLeftButtonDown += (_, _) => CloseHistoryDrawer();
        _drawerOverlay.Children.Add(backdrop);

        var drawerContent = new Grid();
        drawerContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var newConvIcon = new WpfPath
        {
            Data = Geometry.Parse(PlusGlyph),
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.75,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        newConvIcon.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var newConvLabel = new TextBlock
        {
            Text = "新建对话",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        newConvLabel.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var newConvRow = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { newConvIcon, newConvLabel } },
            Style = _resources.Style("GlassPresentationRowButton"),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 10, 7)
        };
        newConvRow.Click += (_, _) =>
        {
            StartNewThread();
            CloseHistoryDrawer();
        };
        Grid.SetRow(newConvRow, 0);
        drawerContent.Children.Add(newConvRow);

        var sep = new Border { Height = 1, Margin = new Thickness(6, 5, 6, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        Grid.SetRow(sep, 1);
        drawerContent.Children.Add(sep);

        var headerMeta = new Grid { Margin = new Thickness(10, 0, 10, 6) };
        headerMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerMeta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var historyCaption = new TextBlock { Text = "聊天记录", FontSize = 11.5, FontWeight = FontWeights.Medium };
        historyCaption.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        _historyCountText = new TextBlock { FontSize = 11.5 };
        _historyCountText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        Grid.SetColumn(historyCaption, 0);
        Grid.SetColumn(_historyCountText, 1);
        headerMeta.Children.Add(historyCaption);
        headerMeta.Children.Add(_historyCountText);
        Grid.SetRow(headerMeta, 2);
        drawerContent.Children.Add(headerMeta);

        _historyListPanel = new StackPanel();
        var historyScroll = new ScrollViewer
        {
            Content = _historyListPanel,
            Style = _resources.Style("GlassPresentationScrollViewer"),
            MaxHeight = 340,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        SmoothScroll.SetIsEnabled(historyScroll, true);
        Grid.SetRow(historyScroll, 3);
        drawerContent.Children.Add(historyScroll);

        var drawerCard = new Border
        {
            Child = drawerContent,
            Width = 292,
            MaxHeight = 440,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 10, 12),
            RenderTransformOrigin = new Point(0.95, 0),
            RenderTransform = new TransformGroup { Children = { _drawerScale, _drawerShift } },
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(0.9),
            Effect = !MotionPreferences.AllowsAnimation ? null : new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = 0.28,
                Color = Colors.Black,
                RenderingBias = RenderingBias.Performance
            }
        };
        drawerCard.SetResourceReference(Border.BackgroundProperty, "GlassPresentationPopup");
        drawerCard.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationDialogEdge");
        _drawerOverlay.Children.Add(drawerCard);
        _drawerMotion = new SpringMotion(this, 0, ApplyDrawer, MotionTokens.Reveal);
        PreviewKeyDown += (_, e) => {
            if (e.Key == Key.Escape && _pickerTarget is { } target) {
                CloseModelPickerPopup();
                target.Focus();
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Escape || !_historyDrawerOpen) return;
            CloseHistoryDrawer();
            FocusComposer();
            e.Handled = true;
        };
        Unloaded += (_, _) => { if (!_disposed) DismissOverlays(); };

        root.Children.Add(_drawerOverlay);
        root.Children.Add(_pickerLayer);
        Content = root;

        LauncherAgentConfigStore.Changed += OnConfigStoreChanged;
        Loaded += (_, _) =>
        {
            _resources.ApplyPalette();
            RefreshConfigChrome();
            ApplyComposerPosition(_composerStateProgress);
        };

        _mainStage.IsEnabled = false;
        Loaded += LoadThreadsAndSelectFirst;
        RefreshConfigChrome();
    }

    internal void RefreshAppearance()
    {
        _resources.ApplyPalette();
        RefreshConfigChrome();
    }

    internal void FocusComposer()
    {
        int ticket = ++_focusTicket;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => {
            if (!_disposed && ticket == _focusTicket && IsVisible && !_historyDrawerOpen &&
                _pickerTarget is null && Window.GetWindow(this)?.IsActive == true)
                _inputBox.Focus();
        }));
    }

    internal void DismissOverlays()
    {
        _focusTicket++;
        CloseHistoryDrawer(immediate: true);
        CloseModelPickerPopup();
    }

    private void ApplyDrawer(double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        _drawerScale.ScaleX = _drawerScale.ScaleY = MotionTokens.RevealScale + t * (1 - MotionTokens.RevealScale);
        _drawerShift.Y = -MotionTokens.PopoverTravel * (1 - t);
        _drawerOverlay.Opacity = t;
        if (t == 0 && !_historyDrawerOpen) _drawerOverlay.Visibility = Visibility.Collapsed;
    }

    internal void ToggleHistoryDrawer()
    {
        if (!IsHistoryReady || _disposed) return;
        CloseModelPickerPopup();
        if (_historyDrawerOpen) { CloseHistoryDrawer(); return; }
        _focusTicket++;
        _historyDrawerOpen = true;
        RenderHistoryList();
        _drawerOverlay.Visibility = Visibility.Visible;
        _drawerOverlay.IsHitTestVisible = true;
        _drawerMotion.Retarget(1);
        _onHeaderStateChanged?.Invoke();
    }

    internal void CloseHistoryDrawer(bool immediate = false)
    {
        if (!_historyDrawerOpen && !immediate) return;
        _historyDrawerOpen = false;
        _drawerOverlay.IsHitTestVisible = false;
        _drawerMotion.Retarget(0, immediate);
        _onHeaderStateChanged?.Invoke();
    }

    internal void CloseModelPickerPopup()
    {
        if (_pickerTarget == null) return;
        _pickerTarget = null;
        LayoutUpdated -= PositionPicker;
        if (_pickerWindow is { } owner) {
            owner.PreviewMouseDown -= DismissPickerOutside;
            owner.Deactivated -= OnPickerDeactivated;
            _pickerWindow = null;
        }
        _pickerLayer.Children.Clear();
        _popupFetchCts?.Cancel();
    }

    internal void StartNewThread() => StartNewThreadCore(clearDraft: true);

    private void StartNewThreadCore(bool clearDraft)
    {
        if (!IsHistoryReady || _disposed) return;
        if (_isBusy)
        {
            AgentUi.Hint("请先等待当前回复完成或点击停止。", ModMain.HintType.Blue);
            return;
        }

        CloseHistoryDrawer();
        CloseModelPickerPopup();
        if (clearDraft)
        {
            ClearDraft();
        }

        InvalidateRuntime();
        if (_activeThread.Messages.Count > 0)
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Insert(0, _activeThread);
        }

        RenderHistoryList();
        RenderActiveThreadMessages(animateComposerTransition: true);
        FocusComposer();
    }

    internal void StartCrashDiagnosis(string crashReportText)
    {
        if (_disposed || !LauncherAgentConfigStore.Current.Enabled) return;
        string prompt = BuildCrashDiagnosisPrompt(crashReportText);
        if (!IsHistoryReady)
        {
            _pendingDiagnosticPrompt = prompt;
            return;
        }

        LaunchDiagnosticPrompt(prompt);
    }

    private void LaunchDiagnosticPrompt(string prompt)
    {
        if (_disposed || !IsHistoryReady) return;
        if (!_diagnosticReviewPending)
        {
            _savedComposerDraftBeforeDiagnostic = _inputBox.Text;
        }

        if (!_isBusy)
        {
            StartNewThreadCore(clearDraft: false);
        }

        _inputBox.Text = prompt;
        _inputBox.CaretIndex = prompt.Length;
        _diagnosticReviewPending = true;
        UpdateDiagnosticReviewBanner();
        SyncComposerVisualState();
        FocusComposer();
    }

    private void CancelDiagnosticPreview()
    {
        if (!_diagnosticReviewPending)
        {
            _diagnosticReviewBar.Visibility = Visibility.Collapsed;
            return;
        }

        string restoredDraft = _savedComposerDraftBeforeDiagnostic ?? string.Empty;
        _diagnosticReviewPending = false;
        _savedComposerDraftBeforeDiagnostic = null;
        _diagnosticReviewBar.Visibility = Visibility.Collapsed;
        _inputBox.Text = restoredDraft;
        _inputBox.CaretIndex = restoredDraft.Length;
        SyncComposerVisualState();
        FocusComposer();
    }

    private void UpdateDiagnosticReviewBanner()
    {
        if (!_diagnosticReviewPending)
        {
            _diagnosticReviewBar.Visibility = Visibility.Collapsed;
            return;
        }

        LauncherAgentConfig cfg = LauncherAgentConfigStore.Current;
        string destination = Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out Uri? uri)
            ? uri.Authority
            : !string.IsNullOrWhiteSpace(cfg.BaseUrl)
                ? cfg.BaseUrl.Trim()
                : cfg.ProviderKind == AgentModelProviderKind.Anthropic ? "Anthropic 默认接口" : "OpenAI 兼容接口";
        _diagnosticReviewTitle.Text = !cfg.HasModelCredentials
            ? "崩溃诊断待确认 · 尚未配置模型服务（请先在「更多 → LivingAgent」配置）"
            : cfg.IsLocalNoKeyEndpoint
                ? $"崩溃诊断待确认 · 将发送至本机服务 {cfg.ModelId}（{destination}）"
                : $"崩溃诊断待确认 · 将发送至云端服务 {cfg.ModelId}（{destination}）";

        int charCount = _inputBox.Text.Trim().Length;
        string attachmentsSummary = _attachments.Count == 0
            ? "无附件"
            : $"附件 {_attachments.Count} 项（{string.Join("、", _attachments.Take(3).Select(a => a.Name))}{(_attachments.Count > 3 ? "…" : "")}）";
        string busySuffix = _isBusy ? " · 当前回复进行中，确认后将加入发送队列" : string.Empty;
        _diagnosticReviewSummary.Text = $"正文 {charCount} 字（可在下方直接删改隐私信息后发送，或点取消） · {attachmentsSummary}{busySuffix}";
        _diagnosticConfirmBtn.Content = _isBusy ? "加入队列" : "确认发送";
        _diagnosticConfirmBtn.IsEnabled = (_isBusy || cfg.HasModelCredentials) && (charCount > 0 || _attachments.Count > 0);
        _diagnosticReviewBar.Visibility = Visibility.Visible;
    }

    private static string BuildCrashDiagnosisPrompt(string crashReportText)
    {
        string instanceName = AgentUi.InstanceName ?? "当前实例";
        string cleaned = (crashReportText ?? string.Empty).Trim();
        if (cleaned.Length > 3_500)
        {
            cleaned = cleaned[..3_500] + "\n…（摘要已截断，请调用 crash_analyze 与 mod_inspect 查看完整日志）";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"刚触发了 Minecraft 崩溃弹窗（目标实例：{instanceName}），请先并行调用 `crash_analyze` 与 `mod_inspect` 结合下面的崩溃报告摘要与近期环境变更进行深度排查，指出确切根因和最小可行修复方案：");
        if (!string.IsNullOrEmpty(cleaned))
        {
            sb.AppendLine();
            sb.AppendLine("```text");
            sb.AppendLine(cleaned);
            sb.AppendLine("```");
        }

        return sb.ToString();
    }

    internal async Task UndoLastSettingsAsync()
    {
        if (_runtime is null || _isBusy) return;
        IReadOnlyList<SettingsChangeBatch> history = _runtime.GetSettingsUndoHistory();
        if (history.Count == 0) return;

        SettingsChangeBatch last = history[^1];
        try
        {
            if (await _runtime.UndoSettingsAsync(last.BatchId) is null) return;
            AgentUi.Hint($"已撤销设置修改（{last.Changes.Count} 项）。", ModMain.HintType.Green);
            _onHeaderStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            AgentUi.Hint($"撤销设置失败：{ex.Message}", ModMain.HintType.Red);
        }
    }

    private void ApplyComposerPosition(double progress)
    {
        _composerStateProgress = progress;
        double stageH = _mainStage.ActualHeight;
        double compH = _composerShell.ActualHeight > 0 ? _composerShell.ActualHeight : 88;
        // Center vertically with slight optical lift above exact midpoint
        double t = Math.Clamp(progress, 0.0, 1.0);
        double space = Math.Max(0, stageH - compH - _composerShell.Margin.Bottom);
        // The StackPanel scrolls by whole items. Keep its viewport an integral number of
        // rows so scrolling to the newest item never clips the topmost bubble.
        double rows = Math.Clamp(Math.Round(space * .34 / QueueRowHeight), 1, 3);
        _steeringBar.MaxHeight = rows * QueueRowHeight;
        _approvalCard.MaxHeight = Math.Max(70, space - 58 - Math.Min(rows, _queuePanel.Children.Count) * QueueRowHeight);
        bool showHeading = space >= 88 && _mainStage.ActualWidth >= 300;
        bool showSuggestions = space >= 158 && _mainStage.ActualWidth >= 352;
        double centerLiftY = -space * .5 + (showSuggestions ? 8 : showHeading ? 32 : 0);
        _composerSlideTransform.Y = centerLiftY * (1 - t);
        if (_pickerTarget != null) PositionPicker(null, EventArgs.Empty);
        double headlineOpacity = Math.Clamp(1 - t * 2.6, 0, 1);
        double headlineScale = 1 - .04 * t;
        bool usePersonaHero = GlassLivingPersonaAssets.IsEnabled && GlassLivingPersonaAssets.Peek is not null;
        _headlineScale.ScaleX = headlineScale;
        _headlineScale.ScaleY = headlineScale;
        _headlineTranslate.Y = centerLiftY - compH - 22 - 16 * t;
        _emptyHeadlinePlate.Opacity = headlineOpacity;
        _emptyHeadlinePlate.Visibility = !usePersonaHero && showHeading && headlineOpacity > .01 ? Visibility.Visible : Visibility.Collapsed;

        double spaceAboveComposer = Math.Max(0, stageH - compH - _composerShell.Margin.Bottom + centerLiftY);
        double peekH = Math.Clamp(spaceAboveComposer - 32, 62, 126);
        double aspect = GlassLivingPersonaAssets.Peek is { PixelHeight: > 0 } peekBmp
            ? (double)peekBmp.PixelWidth / peekBmp.PixelHeight
            : 1.27;
        double peekW = peekH * aspect;
        _livingPeekClipHost.Height = peekH;
        _livingPeekImage.Height = peekH;
        double bubbleW = _livingSpeechHost.ActualWidth > 0 ? _livingSpeechHost.ActualWidth : 220;
        double stageW = _mainStage.ActualWidth > 0 ? _mainStage.ActualWidth : 700;
        double halfStage = Math.Max(0, stageW * 0.5 - 12);
        double desiredSpeechX = peekW * 0.24 + bubbleW * 0.5;
        double overflowRight = Math.Max(0, desiredSpeechX + bubbleW * 0.5 - halfStage);
        double maxLeftShift = Math.Max(0, halfStage - peekW * 0.5);
        double heroShiftX = Math.Min(overflowRight, maxLeftShift);
        double remainingOverflow = Math.Max(0, overflowRight - heroShiftX);
        _speechBaseX = desiredSpeechX - remainingOverflow;
        double maxUpY = Math.Max(peekH * 0.44, spaceAboveComposer - 54);
        double tightLiftY = Math.Min(remainingOverflow * 0.4, 24);
        _speechBaseY = -Math.Min(peekH * 0.64 + tightLiftY, maxUpY);
        _livingHeroScale.ScaleX = headlineScale;
        _livingHeroScale.ScaleY = headlineScale;
        _livingHeroTranslate.X = -heroShiftX;
        double composerTopY = centerLiftY * (1 - t) - compH - _composerShell.Margin.Bottom + 0.9;
        _livingHeroTranslate.Y = composerTopY - 10 * t;
        _livingPeekHero.Opacity = headlineOpacity;
        bool peekVisible = usePersonaHero && showHeading && headlineOpacity > .01;
        _livingPeekHero.Visibility = peekVisible ? Visibility.Visible : Visibility.Collapsed;
        _livingPeekHero.IsHitTestVisible = peekVisible && headlineOpacity > 0.5 && !_hasConversationMessages;
        ApplyPeekEntrancePose(_peekEntranceProgress);

        double thinkH = Math.Clamp(space * 0.24, 76, 108);
        _livingThinkingClipHost.Height = thinkH;
        _livingThinkingImage.Height = thinkH;
        _livingThinkingTranslate.Y = composerTopY;
        SyncThinkingBuddyState(animate: true);
        ApplyThinkingBuddyPose(_thinkingBuddyProgress);

        double diagH = Math.Clamp(space * 0.22, 74, 102);
        _approvalDiagnoseClipHost.Height = diagH;
        _approvalDiagnoseImage.Height = diagH;
        _approvalDiagnoseClipHost.Margin = new Thickness(0, -diagH + 4.9, 18, 0);
        SyncDiagnoseBuddyState(animate: true);
        ApplyDiagnoseBuddyPose(_diagnoseBuddyProgress);

        _suggestionShift.Y = centerLiftY + 48 + 8 * t;
        _suggestions.Opacity = headlineOpacity;
        _suggestions.Visibility = showSuggestions && headlineOpacity > .01 ? Visibility.Visible : Visibility.Collapsed;
        _suggestions.IsHitTestVisible = !_hasConversationMessages;

        double convOpacity = Math.Clamp((t - .34) / .66, 0, 1);
        _conversationLayer.Opacity = convOpacity;
        _conversationLayer.Visibility = convOpacity > 0.01 || _hasConversationMessages ? Visibility.Visible : Visibility.Collapsed;
        _conversationLayer.IsHitTestVisible = _hasConversationMessages;
    }

    private void ApplyPeekEntrancePose(double progress)
    {
        _peekEntranceProgress = progress;
        double h = _livingPeekClipHost.Height > 0 ? _livingPeekClipHost.Height : 118;
        _livingPeekRiseTransform.Y = Math.Max(0, (1 - progress) * h);
        double d2 = Math.Clamp((progress - 0.14) / 0.34, 0.0, 1.0);
        double d1 = Math.Clamp((progress - 0.22) / 0.36, 0.0, 1.0);
        double bp = Math.Clamp((progress - 0.26) / 0.74, 0.0, 1.0);
        double bubbleScale = 0.78 + 0.22 * bp;
        _livingSpeechDot2.Opacity = d2;
        _livingSpeechDot1.Opacity = d1;
        _livingSpeechBubble.Opacity = bp;
        _speechBubbleScale.ScaleX = bubbleScale;
        _speechBubbleScale.ScaleY = bubbleScale;
        _speechBubbleTranslate.X = _speechBaseX - (1 - bp) * 8;
        _speechBubbleTranslate.Y = _speechBaseY + (1 - bp) * 10;
    }

    private void OnLivingPeekMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_disposed || _hasConversationMessages || !GlassLivingPersonaAssets.IsEnabled) return;
        e.Handled = true;
        _peekPokeCount++;

        bool triggerAngry = false;
        if (_peekPokeCount >= 3 && GlassLivingPersonaAssets.PeekAngry is not null)
        {
            double chance = _peekPokeCount switch
            {
                3 => 0.35,
                4 => 0.50,
                5 => 0.65,
                _ => 0.75
            };
            triggerAngry = Random.Shared.NextDouble() < chance;
        }

        if (triggerAngry)
        {
            _peekMood = PeekMood.Angry;
            _livingPeekImage.Source = GlassLivingPersonaAssets.PeekAngry ?? GlassLivingPersonaAssets.Peek;
            _livingSpeechText.Text = GlassLivingPersonaAssets.NextAngryLine();
        }
        else
        {
            _peekMood = PeekMood.Pout;
            _livingPeekImage.Source = GlassLivingPersonaAssets.PeekPout ?? GlassLivingPersonaAssets.Peek;
            _livingSpeechText.Text = GlassLivingPersonaAssets.NextPoutLine();
        }

        _peekCalmTimer.Stop();
        _peekCalmTimer.Start();
        TriggerPeekPokeReaction();
    }

    private void ResetLivingPeekMood(bool animatePop)
    {
        _peekCalmTimer.Stop();
        bool changed = _peekMood != PeekMood.Default
            || _peekPokeCount != 0
            || !string.Equals(_livingSpeechText.Text, GlassLivingPersonaAssets.DefaultGreeting, StringComparison.Ordinal);
        _peekMood = PeekMood.Default;
        _peekPokeCount = 0;
        _livingPeekImage.Source = GlassLivingPersonaAssets.Peek;
        _livingSpeechText.Text = GlassLivingPersonaAssets.DefaultGreeting;
        if (changed && animatePop && !_hasConversationMessages && IsLoaded && MotionPreferences.AllowsAnimation)
            TriggerPeekPokeReaction();
        else
            _peekPokeSpring.Snap(1.0);
    }

    private void TriggerPeekPokeReaction()
    {
        if (!MotionPreferences.AllowsAnimation || !IsLoaded)
        {
            _peekPokeSpring.Snap(1.0);
            return;
        }
        _peekPokeSpring.Snap(0.0);
        _peekPokeSpring.Retarget(1.0, immediate: false);
    }

    private void ApplyPeekPokePose(double progress)
    {
        double p = Math.Clamp(progress, 0.0, 1.0);
        double wave = Math.Sin(p * Math.PI);
        double squish = _peekMood == PeekMood.Angry ? 0.055 : 0.04;
        _livingPeekPokeScale.ScaleX = 1.0 + squish * wave;
        _livingPeekPokeScale.ScaleY = 1.0 - squish * wave;
        _livingPeekPokeTranslate.X = _peekMood == PeekMood.Angry
            ? Math.Sin(p * Math.PI * 4.0) * (1.0 - p) * 3.2
            : 0.0;
        double bubblePop = 0.88 + 0.12 * progress;
        _speechBubblePokeScale.ScaleX = bubblePop;
        _speechBubblePokeScale.ScaleY = bubblePop;
    }

    private bool ShouldShowThinkingBuddy() =>
        GlassLivingPersonaAssets.IsEnabled
        && GlassLivingPersonaAssets.Thinking is not null
        && _hasConversationMessages
        && _isBusy
        && _approvalCard.Visibility != Visibility.Visible
        && _queuePanel.Children.Count == 0
        && _mainStage.ActualWidth >= 340
        && _mainStage.ActualHeight >= 220;

    private void SyncThinkingBuddyState(bool animate)
    {
        bool shouldShow = ShouldShowThinkingBuddy();
        if (_thinkingBuddyShown == shouldShow) return;
        _thinkingBuddyShown = shouldShow;
        bool immediate = !animate || !MotionPreferences.AllowsAnimation || !IsLoaded;
        _thinkingBuddySpring.Retarget(shouldShow ? 1.0 : 0.0, immediate);
    }

    private void ApplyThinkingBuddyPose(double progress)
    {
        _thinkingBuddyProgress = progress;
        double p = Math.Clamp(progress, 0.0, 1.0);
        double h = _livingThinkingClipHost.Height > 0 ? _livingThinkingClipHost.Height : 98;
        _livingThinkingRiseTransform.Y = Math.Max(0, (1 - progress) * h);
        _livingThinkingHost.Opacity = Math.Clamp(p * 1.4, 0.0, 1.0);
        _livingThinkingHost.Visibility = p > 0.01 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool ShouldShowDiagnoseBuddy() =>
        GlassLivingPersonaAssets.IsEnabled
        && GlassLivingPersonaAssets.Diagnose is not null
        && _approvalCard.Visibility == Visibility.Visible
        && _mainStage.ActualWidth >= 340
        && _mainStage.ActualHeight >= 220;

    private void SyncDiagnoseBuddyState(bool animate)
    {
        bool shouldShow = ShouldShowDiagnoseBuddy();
        if (_diagnoseBuddyShown == shouldShow) return;
        _diagnoseBuddyShown = shouldShow;
        bool immediate = !animate || !MotionPreferences.AllowsAnimation || !IsLoaded;
        _diagnoseBuddySpring.Retarget(shouldShow ? 1.0 : 0.0, immediate);
    }

    private void ApplyDiagnoseBuddyPose(double progress)
    {
        _diagnoseBuddyProgress = progress;
        double p = Math.Clamp(progress, 0.0, 1.0);
        double h = _approvalDiagnoseClipHost.Height > 0 ? _approvalDiagnoseClipHost.Height : 94;
        _approvalDiagnoseRiseTransform.Y = Math.Max(0, (1 - progress) * h);
        _approvalDiagnoseClipHost.Opacity = Math.Clamp(p * 1.4, 0.0, 1.0);
        _approvalDiagnoseClipHost.Visibility = p > 0.01 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void NotifyPresented()
    {
        if (_disposed || _hasConversationMessages) return;
        ResetLivingPeekMood(animatePop: false);
        TriggerPeekEntrance(animate: true);
    }

    private void TriggerPeekEntrance(bool animate)
    {
        if (!GlassLivingPersonaAssets.IsEnabled || GlassLivingPersonaAssets.Peek is null) return;
        bool immediate = !animate || !MotionPreferences.AllowsAnimation || !IsLoaded;
        if (immediate)
        {
            _peekEntranceSpring.Snap(1.0);
        }
        else
        {
            _peekEntranceSpring.Snap(0.0);
            _peekEntranceSpring.Retarget(1.0, immediate: false);
        }
    }

    private void SetConversationStageVisible(bool hasMessages, bool animate)
    {
        bool becomingEmpty = _hasConversationMessages && !hasMessages;
        _hasConversationMessages = hasMessages;
        bool immediate = !animate || !MotionPreferences.AllowsAnimation || !IsLoaded;
        _composerStateSpring.Retarget(hasMessages ? 1.0 : 0.0, immediate);
        if (!hasMessages && (becomingEmpty || !immediate))
        {
            ResetLivingPeekMood(animatePop: false);
            TriggerPeekEntrance(animate);
        }
        else if (hasMessages)
        {
            ResetLivingPeekMood(animatePop: false);
        }
        SyncThinkingBuddyState(animate);
    }

    private void OnConfigStoreChanged()
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            if (_runtimeConfig is { } active && !active.SameRuntime(LauncherAgentConfigStore.Current))
            {
                CancelActiveTurn();
                if (!_isBusy) InvalidateRuntime();
            }
            RefreshConfigChrome();
        }));
    }

    private void RefreshConfigChrome()
    {
        var cfg = LauncherAgentConfigStore.Current;
        _modelLabel.Text = cfg.HasModelCredentials ? cfg.ModelId : "配置模型";
        _modelIconHost.Content = cfg.HasModelCredentials
            ? GlassAgentBrandIcons.CreateForModel(cfg.ModelId, cfg.BaseUrl, cfg.ProviderKind, 14)
            : null;
        _modelIconHost.Visibility = _modelIconHost.Content is not null ? Visibility.Visible : Visibility.Collapsed;
        _modelSelectorButton.ToolTip = cfg.HasModelCredentials ? "选择模型 · " + cfg.ModelId : "打开 LivingAgent 设置";
        _effortLabel.Text = EffortName(cfg.ReasoningEffort);
        _effortButton.ToolTip = "推理强度 · " + _effortLabel.Text;
        _approvalMode = cfg.ApprovalMode;
        if (_gate is not null) _gate.Mode = _approvalMode;
        ApplyApprovalMode();
        UpdateUsage();
        SyncComposerVisualState();
        bool personaVisuals = cfg.ShowAssistantPersonaVisuals;
        SyncDiagnoseBuddyState(animate: true);
        if (_lastPersonaVisualsEnabled != personaVisuals)
        {
            _lastPersonaVisualsEnabled = personaVisuals;
            ApplyComposerPosition(_composerStateProgress);
            if (!_hasConversationMessages && personaVisuals) TriggerPeekEntrance(animate: true);
            if (IsHistoryReady && !_isBusy && _activeThread.Messages.Count > 0)
                RenderActiveThreadMessages(animateComposerTransition: false);
        }
        _onHeaderStateChanged?.Invoke();
    }

    private void SyncComposerVisualState()
    {
        bool hasText = !string.IsNullOrEmpty(_inputBox.Text);
        _inputPlaceholder.Text = _isBusy ? "回车加入队列，点消息左侧箭头直接发送…" : "询问启动器、模组或游戏问题…";
        _inputPlaceholder.Visibility = !hasText && !_imeComposing
            ? Visibility.Visible
            : Visibility.Hidden;

        _composerShell.SetResourceReference(
            Border.BorderBrushProperty,
            _inputBox.IsKeyboardFocusWithin ? "GlassPresentationFocusEdge" : "GlassPresentationEdge");

        bool draft = !string.IsNullOrWhiteSpace(_inputBox.Text) || _attachments.Count > 0;
        if (_diagnosticReviewPending) UpdateDiagnosticReviewBanner();
        bool showStop = _isBusy && !draft;
        _actionCircleButton.IsEnabled = _isBusy || draft;
        UpdateUsage();
        _actionCircleButton.Opacity = _actionCircleButton.IsEnabled ? 1 : .48;
        _actionCircleButton.ToolTip = showStop ? "停止生成" : _isBusy ? "加入队列 (Enter)" : "发送 (Enter)";
        AutomationProperties.SetName(_actionCircleButton, (string)_actionCircleButton.ToolTip);
        if (_showingStop == showStop) return;
        _showingStop = showStop;
        if (showStop)
        {
            _actionCircleGlyph.Data = Geometry.Parse(StopSquareGlyph);
            _actionCircleGlyph.StrokeThickness = 0;
            _actionCircleGlyph.SetResourceReference(Shape.FillProperty, "GlassPresentationOnAccent");
            _actionCircleGlyph.Stroke = null;
        }
        else
        {
            _actionCircleGlyph.Data = Geometry.Parse(SendArrowGlyph);
            _actionCircleGlyph.StrokeThickness = 2.0;
            _actionCircleGlyph.Fill = Brushes.Transparent;
            _actionCircleGlyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
        }
    }

    private static WpfPath Icon(string glyph, double size, string brush, double gap)
    {
        var icon = new WpfPath {
            Data = Geometry.Parse(glyph), Width = size, Height = size, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center, StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, gap, 0)
        };
        icon.SetResourceReference(Shape.StrokeProperty, brush);
        return icon;
    }

    private Button Suggestion(string title, string glyph, string prompt)
    {
        var text = new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var button = new Button {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = {
                Icon(glyph, 15, "GlassPresentationSecondary", 7), text } },
            Style = _resources.Style("GlassPresentationButton"), ToolTip = prompt,
            Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(11, 5, 11, 5)
        };
        button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationDialogFill");
        button.SetResourceReference(Control.BorderBrushProperty, "GlassPresentationEdge");
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => InsertPrompt(prompt);
        return button;
    }

    // -------- Native Frosted Action Menu (+ button) --------

    private void OpenQuickActionsMenu() => OpenPicker(_plusButton, () => {
        var menu = MenuPanel("快捷操作", 240);
        menu.Children.Add(Option("添加文件等内容    @", null, false, PickFiles, FolderGlyph));
        menu.Children.Add(Option("分析当前实例最近报错", null, false, () => InsertPrompt(DiagnosePrompt), DiagnosisGlyph));
        menu.Children.Add(Option("检查当前实例的模组与配置", null, false, () => InsertPrompt(ModsPrompt), BlocksGlyph));
        menu.Children.Add(Option("查看已登记的工作区目录", null, false, () => InsertPrompt(FoldersPrompt), FolderGlyph));
        menu.Children.Add(Option("新建对话", null, false, StartNewThread, "M2,8 H14 M8,2 V14"));
        menu.Children.Add(Option("打开 LivingAgent 设置…", null, false, OpenAgentSettings, SettingsGlyph));
        return menu;
    });

    private void InsertPrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(_inputBox.Text)) _inputBox.Text = prompt;
        else _inputBox.AppendText(Environment.NewLine + prompt);
        _inputBox.CaretIndex = _inputBox.Text.Length;
        FocusComposer();
    }



    // -------- Threads & History --------

    internal async Task ClearAllHistoryAsync()
    {
        if (_clearingHistory) return;
        _clearingHistory = true;
        try {
            var idle = _turnIdle?.Task;
            if (idle != null) {
                CancelActiveTurn();
                await idle;
            }
            _history.ClearAll();
            CancelAutoNaming();
            if (_disposed) return;
            _historyVersion++;
            _pendingDiagnosticPrompt = null;
            DismissOverlays();
            _threadQueues.Clear();
            _injections.Clear();
            _historyListPanel.Children.Clear();
            _threads.Clear();
            _activeThread = new AgentChatThreadRecord();
            _threads.Add(_activeThread);
            _mainStage.IsEnabled = true;
            ClearDraft();
            InvalidateRuntime();
            RenderActiveThreadMessages(false);
            RenderHistoryList();
        } finally { _clearingHistory = false; }
    }

    private async void LoadThreadsAndSelectFirst(object sender, RoutedEventArgs args)
    {
        Loaded -= LoadThreadsAndSelectFirst;
        if (_disposed) return;
        var ticket = _focusTicket;
        int version = _historyVersion;
        var history = await Task.Run(_history.LoadAll);
        if (_disposed || version != _historyVersion) return;
        _threads = history;
        if (_threads.Count == 0)
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Insert(0, _activeThread);
        }
        else
        {
            _activeThread = _threads[0];
        }

        _mainStage.IsEnabled = true;
        RenderActiveThreadMessages(animateComposerTransition: false);
        _onHeaderStateChanged?.Invoke();
        if (_pendingDiagnosticPrompt is { Length: > 0 } pendingPrompt)
        {
            _pendingDiagnosticPrompt = null;
            LaunchDiagnosticPrompt(pendingPrompt);
        }
        if (ticket == _focusTicket && IsVisible) FocusComposer();
    }

    private void SelectThread(AgentChatThreadRecord thread)
    {
        if (_isBusy)
        {
            AgentUi.Hint("当前回复进行中，请先停止或等待结束后再切换会话。", ModMain.HintType.Blue);
            return;
        }

        if (!ReferenceEquals(_activeThread, thread))
        {
            ClearDraft();
            InvalidateRuntime();
            _activeThread = thread;
            RenderActiveThreadMessages(animateComposerTransition: true);
        }

        CloseHistoryDrawer();
    }

    private void DeleteThread(AgentChatThreadRecord thread)
    {
        if (_isBusy && ReferenceEquals(_activeThread, thread))
        {
            AgentUi.Hint("请先停止生成，再删除当前对话。", ModMain.HintType.Blue);
            return;
        }

        if (thread.Messages.Count > 0 && AgentUi.MyMsgBox($"删除「{thread.Title}」后无法恢复。", "删除对话", "删除", "取消", IsWarn: true) != 1) return;
        bool active = ReferenceEquals(_activeThread, thread);
        if (active) ClearDraft();
        _history.DeleteThread(thread.Id);
        _threads.Remove(thread);
        if (_threads.Count == 0)
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Add(_activeThread);
            InvalidateRuntime();
        }
        else if (ReferenceEquals(_activeThread, thread))
        {
            _activeThread = _threads[0];
            InvalidateRuntime();
        }

        RenderHistoryList();
        if (active) RenderActiveThreadMessages(animateComposerTransition: true);
    }

    private void RenderHistoryList()
    {
        if (!_historyDrawerOpen) return;
        _historyListPanel.Children.Clear();
        _historyCountText.Text = $"{_threads.Count} 条";

        foreach (AgentChatThreadRecord thread in _threads)
        {
            bool selected = ReferenceEquals(thread, _activeThread);
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var innerGrid = new Grid();
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(thread.Title) ? "新对话" : thread.Title,
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.Medium : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");

            var age = new TextBlock
            {
                Text = FormatRelativeAge(thread.UpdatedAt),
                FontSize = 11,
                Margin = new Thickness(8, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            age.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");

            Grid.SetColumn(title, 0);
            Grid.SetColumn(age, 1);
            innerGrid.Children.Add(title);
            innerGrid.Children.Add(age);

            var selectBtn = new Button
            {
                Content = innerGrid,
                Style = _resources.Style("GlassPresentationRowButton"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 7, 6, 7),
                Margin = new Thickness(0, 0, 0, 2)
            };
            if (selected)
            {
                selectBtn.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            }

            AgentChatThreadRecord captured = thread;
            selectBtn.Click += (_, _) => SelectThread(captured);
            Grid.SetColumn(selectBtn, 0);
            rowGrid.Children.Add(selectBtn);

            var delBtn = new Button
            {
                Content = Icon("M4,4 L16,16 M16,4 L4,16", 11, "GlassPresentationSecondary", 0),
                Style = _resources.Style("GlassPresentationIconButton"),
                Width = 24,
                Height = 24,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 2),
                ToolTip = "删除该对话"
            };
            AutomationProperties.SetName(delBtn, "删除对话 " + thread.Title);
            delBtn.Click += (_, _) => DeleteThread(captured);
            Grid.SetColumn(delBtn, 1);
            rowGrid.Children.Add(delBtn);

            _historyListPanel.Children.Add(rowGrid);
        }
    }

    private static string FormatRelativeAge(DateTimeOffset updatedAt)
    {
        TimeSpan diff = DateTimeOffset.UtcNow - updatedAt.ToUniversalTime();
        if (diff.TotalMinutes < 1) return "刚刚";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)} 分钟前";
        if (diff.TotalDays < 1) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 30) return $"{(int)diff.TotalDays} 天前";
        return updatedAt.ToLocalTime().ToString("MM-dd");
    }

    private void RenderActiveThreadMessages(bool animateComposerTransition)
    {
        RenderQueue();
        _messagesPanel.Children.Clear();
        bool isEmpty = _activeThread.Messages.Count == 0;
        SetConversationStageVisible(!isEmpty, animate: animateComposerTransition);

        if (isEmpty)
        {
            return;
        }

        foreach (AgentChatMessageRecord msg in _activeThread.Messages)
        {
            if (string.IsNullOrEmpty(msg.Text) && msg.Actions.Count == 0 && msg.Attachments.Count == 0) continue;
            _messagesPanel.Children.Add(BuildMessageBubble(msg));
        }

        FollowLatest();
    }

    private void FollowLatest()
    {
        _followOutput = true;
        QueueFollow();
    }

    private void OnMessagesScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, _messagesScroll)) return;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.VerticalChange != 0)
            _followOutput = _messagesScroll.ScrollableHeight - e.VerticalOffset < 6;
        else if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
            QueueFollow();
    }

    private void QueueFollow()
    {
        if (!_followOutput || _scrollQueued || _disposed) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            _scrollQueued = false;
            if (!_disposed && _followOutput && _messagesScroll.IsVisible)
                _messagesScroll.ScrollToEnd();
        }));
    }

    // -------- Frosted Glass Chat Bubbles (User & AI) --------

    internal sealed record LiveAssistantHandles(StackPanel Pending, TextBlock Status, GlassAgentActivity Activity)
    {
        /// <summary>The answer as it streams in; added under the bubble once the first visible text arrives.</summary>
        internal GlassAgentLiveText? Text { get; private set; }

        internal void Refresh(AgentActionLog actions, long elapsed)
        {
            Activity.Refresh(true, elapsed);
            Sync(actions);
        }

        // The pending row shows while nothing is being said and no tool is running.
        internal void Sync(AgentActionLog actions)
        {
            Pending.Visibility = Text?.HasText == true || actions.Steps.Any(step => step.Pending) ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = actions.Answer.Length > 0 ? "正在生成回复…" : actions.Steps.Count == 0 ? "思考中…" : "正在整理结果…";
        }

        internal void Show(string text, Action rendered)
        {
            if (Text is null)
            {
                if (text.Length == 0 || Pending.Parent is not Panel panel) return;
                Text = new GlassAgentLiveText();
                Text.Rendered += rendered;
                panel.Children.Add(Text);
            }
            Text.SetTarget(text);
        }
    }

    internal FrameworkElement BuildMessageBubble(AgentChatMessageRecord msg, out LiveAssistantHandles? liveHandles, bool streaming)
    {
        bool isUser = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase);
        liveHandles = null;

        if (isUser)
        {
            UIElement userContent;
            if (msg.Attachments.Count > 0)
            {
                var userStack = new StackPanel();
                userStack.Children.Add(BuildUserAttachmentsPanel(msg.Attachments));
                if (!string.IsNullOrWhiteSpace(msg.Text))
                {
                    var tb = new TextBox
                    {
                        Text = msg.Text,
                        IsReadOnly = true,
                        BorderThickness = new Thickness(0),
                        Background = Brushes.Transparent,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 14,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    tb.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
                    userStack.Children.Add(tb);
                }
                userContent = userStack;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = msg.Text,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Padding = new Thickness(0)
                };
                tb.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
                userContent = tb;
            }

            var userBubble = new GlassSurface
            {
                Child = userContent,
                CornerRadius = new CornerRadius(18, 18, 6, 18),
                Padding = new Thickness(14, 9, 14, 9),
                Margin = new Thickness(92, 4, 4, 12),
                HorizontalAlignment = HorizontalAlignment.Right,
                BorderThickness = new Thickness(0.85),
                BlurRadius = 26,
                TintOpacity = 1,
                HighlightOpacity = 0
            };
            userBubble.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
            userBubble.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPrimaryEdge");
            return userBubble;
        }

        // Assistant frosted glass bubble — legible over ANY bright or dark wallpaper
        var contentStack = new StackPanel();

        var activity = new GlassAgentActivity(msg, _resources, RenderMarkdownElement);

        bool showPersona = GlassLivingPersonaAssets.IsEnabled;
        Border? avatarBadge = showPersona ? GlassLivingPersonaAssets.CreateAvatarBadge(24, 0.9, new Thickness(0, 0, 8, 0)) : null;
        var agentName = new TextBlock { Text = avatarBadge is not null ? "予生 · LivingAgent" : "LivingAgent", FontWeight = FontWeights.SemiBold,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        agentName.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var author = new DockPanel { MinHeight = 24, Margin = new Thickness(0, 0, 0, 6) };
        if (avatarBadge is not null) author.Children.Add(avatarBadge);
        else author.Children.Add(Icon(SparkGlyph, 16, "GlassPresentationText", 7));
        author.Children.Add(agentName);
        contentStack.Children.Add(author);
        contentStack.Children.Add(activity);

        if (!streaming)
        {
            if (!string.IsNullOrEmpty(msg.Text)) contentStack.Children.Add(RenderMarkdownElement(msg.Text));
        }
        else
        {
            var liveBody = new TextBlock
            {
                Text = "思考中…",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            };
            liveBody.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            var spinner = new BlockCurveLoader { Width = 17, Height = 17, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            spinner.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationSecondary");
            var pending = new StackPanel { Orientation = Orientation.Horizontal };
            pending.Children.Add(spinner);
            pending.Children.Add(liveBody);
            contentStack.Children.Add(pending);
            liveHandles = new LiveAssistantHandles(pending, liveBody, activity);
        }

        var aiBubble = new GlassSurface
        {
            Child = contentStack,
            CornerRadius = new CornerRadius(18, 18, 18, 6),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(4, 2, 42, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0.8),
            BlurRadius = 26,
            TintOpacity = 1,
            HighlightOpacity = 0
        };
        aiBubble.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        aiBubble.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return aiBubble;
    }

    private FrameworkElement BuildMessageBubble(AgentChatMessageRecord msg) => BuildMessageBubble(msg, out _, false);

    private FrameworkElement RenderMarkdownElement(string markdown) => GlassAgentMarkdown.Render(markdown);

    // -------- Turn Execution & Streaming --------

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_imeComposing && e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SubmitInputAsync();
        }
    }

    private async Task OnActionCircleClickedAsync()
    {
        if (_isBusy && _attachments.Count == 0 && string.IsNullOrWhiteSpace(_inputBox.Text))
        {
            CancelActiveTurn();
            return;
        }

        await SubmitInputAsync();
    }

    private async Task SubmitInputAsync()
    {
        if (_disposed || _clearingHistory || !IsHistoryReady || _addingFiles || !LauncherAgentConfigStore.Current.Enabled) return;
        string text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text) && _attachments.Count == 0) return;
        var prompt = PromptWithAttachments(text);
        IReadOnlyList<AgentChatAttachmentRecord> attachmentRecords = _attachments.Count > 0
            ? _attachments.Select(a => a.ToRecord()).ToList()
            : Array.Empty<AgentChatAttachmentRecord>();

        var request = new QueuedInput(text, prompt, attachmentRecords);
        if (_isBusy) {
            PendingInputs.Add(request);
            ClearDraft();
            CloseModelPickerPopup();
            RenderQueue(scrollToEnd: true);
            return;
        }
        if (!CheckSendConfig()) return;
        ClearDraft();
        CloseModelPickerPopup();
        await RunTurnsAsync(request);
    }

    private async Task<bool> RunOneTurnAsync(QueuedInput request)
    {
        var cfg = LauncherAgentConfigStore.Current;
        string text = request.Caption;
        var prompt = request.Prompt;
        bool completed = false;

        AgentChatThreadRecord turnThread = _activeThread;
        if (_activeThread.Messages.Count == 0)
        {
            _activeThread.Title = LauncherAgentChatHistoryStore.DeriveTitle(text, request.Attachments);
            SetConversationStageVisible(true, animate: true);
        }
        _threads.Remove(_activeThread);
        _threads.Insert(0, _activeThread);
        if (_threads.Count > 100) _threads.RemoveRange(100, _threads.Count - 100);

        (AgentChatMessageRecord, FrameworkElement, LiveAssistantHandles) BeginReply(
            IEnumerable<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            foreach (var (caption, atts) in entries) {
                var sent = new AgentChatMessageRecord
                {
                    Role = "user",
                    Text = caption,
                    Attachments = atts.Count > 0 ? atts.ToList() : new()
                };
                _activeThread.Messages.Add(sent);
                _messagesPanel.Children.Add(BuildMessageBubble(sent));
            }
            var record = new AgentChatMessageRecord { Role = "assistant" };
            _activeThread.Messages.Add(record);
            var bubble = BuildMessageBubble(record, out var handles, true);
            _messagesPanel.Children.Add(bubble);
            FollowLatest();
            _history.SaveThread(_activeThread);
            return (record, bubble, handles!);
        }
        var (assistantRecord, assistantEl, live) = BeginReply([(text, request.Attachments)]);
        _activeTurnCts = new CancellationTokenSource();
        CancellationToken ct = _activeTurnCts.Token;
        var sw = Stopwatch.StartNew();
        var actions = _activeActions = new AgentActionLog(assistantRecord);
        var acc = actions.Answer;
        _liveActivity = live!.Activity;
        _activityClock = sw;
        bool metaDirty = false, textDirty = false;
        void UpdateLiveMeta() => live.Refresh(actions, sw.ElapsedMilliseconds);

        // Split at the SDK's delivery boundary, before appending the new model response.
        // The previous stream can keep producing text after the arrow is clicked.
        void ContinueBelow(List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            string earlier = actions.TakeVisibleText();
            if (string.IsNullOrWhiteSpace(earlier) && actions.Steps.Count == 0) {
                _activeThread.Messages.Remove(assistantRecord);
                _messagesPanel.Children.Remove(assistantEl);
            } else {
                assistantRecord.Text = earlier;
                FinishActivity(live, assistantRecord, sw.ElapsedMilliseconds);
            }
            (assistantRecord, assistantEl, live) = BeginReply(entries);
            actions = _activeActions = new AgentActionLog(assistantRecord);
            acc = actions.Answer;
            _liveActivity = live.Activity;
            sw.Restart();
            _activityClock = sw;
            metaDirty = textDirty = false;
        }

        // Batch stream updates per frame: the visible answer goes to the live text, which types it out and renders
        // its Markdown as it arrives; activity changes refresh the timeline.
        var flush = new DispatcherTimer(DispatcherPriority.Background) {
            Interval = TimeSpan.FromMilliseconds(MotionPreferences.Suppressed ? 80 : 33)
        };
        void FlushOutput()
        {
            flush.Stop();
            if (_disposed || live is null) return;
            if (textDirty)
            {
                textDirty = false;
                live.Show(actions.PeekVisibleText(), QueueFollow);
                live.Sync(actions);
            }
            if (metaDirty) { UpdateLiveMeta(); metaDirty = false; }
            QueueFollow();
        }
        flush.Tick += (_, _) => FlushOutput();
        var tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tickTimer.Tick += (_, _) => UpdateLiveMeta();
        tickTimer.Start();

        try
        {
            await EnsureSessionAsync(cfg, ct);
            ct.ThrowIfCancellationRequested();
            foreach (var queued in PendingInputs.Where(item => item.Priority).ToArray())
                Inject(queued, _session!);

            _receivedUsage = false;
            await foreach (AgentResponseUpdate update in _session!.RunStreamingAsync(prompt, ct))
            {
                if (_injections.Count != 0 && await ReconcileInjectionsAsync(finishing: false) is { } delivered)
                    ContinueBelow(delivered);
                foreach (AIContent content in update.Contents)
                {
                    if (content is TextContent { Text: { Length: > 0 } chunk })
                    {
                        if (acc.Length == 0) metaDirty = true;
                        acc.Append(chunk);
                        textDirty = true;
                    }
                    else if (content is FunctionCallContent call && !string.IsNullOrWhiteSpace(call.Name))
                    {
                        object? target = null;
                        if (call.Arguments is { } args)
                        {
                            string key = call.Name switch
                            {
                                "web_fetch" => "url",
                                "fs_glob" => "directory",
                                "load_skill" => "skill_name",
                                _ => "path"
                            };
                            if (!args.TryGetValue(key, out target) && call.Name == "load_skill")
                                args.TryGetValue("name", out target);
                        }
                        // The text so far becomes this step's commentary in the timeline; the live text starts over.
                        actions.Begin(call.CallId, call.Name, target, sw.ElapsedMilliseconds);
                        metaDirty = textDirty = true;
                    }
                    else if (content is FunctionResultContent result)
                    {
                        actions.End(result.CallId, result.Result, result.Exception is not null, sw.ElapsedMilliseconds);
                        metaDirty = true;
                    }
                    else if (content is UsageContent usage)
                    {
                        RecordUsage(usage.Details);
                    }
                }

                if ((metaDirty || textDirty) && !flush.IsEnabled) flush.Start();
            }

            string answer = actions.TakeVisibleText();
            assistantRecord.Text = !string.IsNullOrWhiteSpace(answer) ? answer :
                actions.Steps.Count > 0 ? "模型未返回总结，可展开操作记录查看执行结果。" : "（已完成，无文本输出）";
            completed = true;
        }
        catch (OperationCanceledException)
        {
            assistantRecord.Text = "（已停止生成）";
        }
        catch (Exception ex)
        {
            // Only record method names. Provider exceptions may contain the request body or credentials.
            var cause = ex.GetBaseException();
            var frames = new StackTrace(cause, false).GetFrames().Take(10).Select(frame => {
                var method = frame.GetMethod();
                return $"{method?.DeclaringType?.FullName}.{method?.Name}";
            });
            MeloongCore.Logger.Warn($"AI 请求中断（{cause.GetType().Name}，工具调用 {assistantRecord.Actions.Count} 次） " +
                string.Join(" ← ", frames));
            var error = cause is NullReferenceException && assistantRecord.Actions.Count > 0
                ? "工具调用后请求中断。可以发送「继续」重试，涉及文件或设置的操作请先核对结果。"
                : $"请求失败：{new PCLCS.LogExportBackend.LineSanitizer().Clean(ex.Message)}";
            assistantRecord.Text = error;
        }
        finally
        {
            flush.Stop();
            tickTimer.Stop();
            _finishingTurn = true;
            if (await ReconcileInjectionsAsync(finishing: true) is { } delivered) {
                string status = assistantRecord.Text;
                ContinueBelow(delivered);
                assistantRecord.Text = completed ? "（本次插话没有返回新内容）" : status;
            }
            if (_session?.CompactedLastTurn == true) _receivedUsage = false;
            if (!_receivedUsage) EstimateUsage();
            FinishActivity(live, assistantRecord, sw.ElapsedMilliseconds);
            _history.SaveThread(turnThread);
            RenderHistoryList();
            if (completed && !ct.IsCancellationRequested && _runtimeOwnedByHost &&
                !turnThread.TitleAutoNamed && cfg.HasModelCredentials)
            {
                _ = TryAutoNameThreadAsync(turnThread, text, request.Attachments, assistantRecord.Text, cfg);
            }
            HideApprovalCard();
            _activeTurnCts?.Dispose();
            _activeTurnCts = null;
            if (_runtimeConfig is { } active && !active.SameRuntime(LauncherAgentConfigStore.Current))
                InvalidateRuntime();
            QueueFollow();
        }
        return completed && !ct.IsCancellationRequested && cfg.SameRuntime(LauncherAgentConfigStore.Current);
    }

    private void FinishActivity(LiveAssistantHandles live, AgentChatMessageRecord message, long elapsed)
    {
        _activeActions?.Finish(elapsed);
        _activeActions = null;
        _liveActivity = null;
        _activityClock = null;
        live.Activity.Refresh(false, elapsed);
        if (live.Pending.Parent is Panel panel)
        {
            panel.Children.Remove(live.Pending);
            if (string.IsNullOrWhiteSpace(message.Text)) {
                if (live.Text != null) panel.Children.Remove(live.Text);
                return;
            }
            // A reply that was already typing finishes typing, then settles into its final layout.
            if (live.Text is { } text)
            {
                text.Complete(message.Text);
                return;
            }
            var body = RenderMarkdownElement(message.Text);
            panel.Children.Add(body);
            GlassAgentMarkdown.Reveal(body);
        }
    }

    private async Task EnsureSessionAsync(LauncherAgentConfig cfg, CancellationToken ct)
    {
        if (_runtime is null || _runtimeConfig?.SameRuntime(cfg) != true)
        {
            if (_runtime is not null) InvalidateRuntime();
            var gate = new SessionScopedApprovalGate(RequestApprovalOnUiAsync) { Mode = _approvalMode };
            AgentMcpSession? mcpSession = null;
            IReadOnlyList<AITool>? extraTools = null;
            IReadOnlyList<string>? connectedMcpServers = null;
            IReadOnlyList<IDisposable>? ownedDisposables = null;

            if (cfg.EnableMcpServers)
            {
                mcpSession = await AgentMcpManager.ConnectEnabledServersAsync(
                    LauncherAgentConfigStore.McpConfigFilePath,
                    gate,
                    ct);

                extraTools = mcpSession.Tools;
                connectedMcpServers = mcpSession.Statuses
                    .Where(s => s.Connected)
                    .Select(s => s.Name)
                    .ToList();
                ownedDisposables = [mcpSession];

                var failedMcp = mcpSession.Statuses.Where(s => s.Enabled && !s.Connected).ToList();
                if (failedMcp.Count > 0)
                {
                    string summary = string.Join("、", failedMcp.Select(s => s.Name));
                    MeloongCore.Logger.Warn($"LivingAgent MCP 部分服务器连接失败：{summary}");
                    AgentUi.Hint($"外部 MCP 服务器连接失败：{summary}（本次对话仍可继续）", ModMain.HintType.Blue);
                }
            }

            try
            {
                PclAgentOptions options = cfg.ToAgentOptions(extraTools, connectedMcpServers, ownedDisposables);
                _runtime = LauncherAgentRuntimeHost.CreateRuntime(cfg.ToProviderConfig(), gate, options);
                _runtimeOwnedByHost = true;
                _gate = gate;
                _runtimeConfig = cfg;
                _session = null;
            }
            catch
            {
                mcpSession?.Dispose();
                throw;
            }
        }

        if (_session is null)
        {
            _session = await _runtime.CreateSessionAsync(ct);
        }
    }

    private Task<AgentApprovalDecision> RequestApprovalOnUiAsync(AgentApprovalRequest request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<AgentApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = FunctionInvokingChatClient.CurrentContext?.CallContent?.CallId;
        ct.Register(() => tcs.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Cancelled")));

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || ct.IsCancellationRequested || !LauncherAgentConfigStore.Current.Enabled || _pendingApprovalTcs is not null)
            {
                tcs.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "审批已失效或已有待确认操作。"));
                return;
            }
            _pendingApprovalTcs = tcs;
            _approvalStep = _activeActions?.AwaitApproval(id, request.ToolName);
            _liveActivity?.Refresh(true, _activityClock?.ElapsedMilliseconds ?? 0);
            string tierTag = request.Tier switch {
                AgentApprovalTier.L2HighRisk => "高风险操作 · 需要确认",
                AgentApprovalTier.Network => "联网请求 · 需要确认",
                _ => "即将修改 · 需要确认"
            };
            _approvalSummaryText.Text = $"{tierTag}\n{request.Summary}";
            _approvalDetailBox.Text = string.IsNullOrWhiteSpace(request.Detail) ? request.ToolName : request.Detail;
            _approvalDetailBox.Visibility = string.IsNullOrWhiteSpace(_approvalDetailBox.Text) ? Visibility.Collapsed : Visibility.Visible;
            _approveSessionBtn.Visibility = request.Tier == AgentApprovalTier.L1ScopedWrite ? Visibility.Visible : Visibility.Collapsed;
            _approvalCard.Visibility = Visibility.Visible;
            SyncThinkingBuddyState(animate: true);
            SyncDiagnoseBuddyState(animate: true);
            QueueFollow();
        }));

        return tcs.Task;
    }

    private void ResolvePendingApproval(AgentApprovalOutcome outcome)
    {
        TaskCompletionSource<AgentApprovalDecision>? tcs = _pendingApprovalTcs;
        if (_approvalStep is { } step)
        {
            step.State = outcome == AgentApprovalOutcome.Denied ? AgentActionState.Denied : AgentActionState.Running;
            _liveActivity?.Refresh(true, _activityClock?.ElapsedMilliseconds ?? 0);
        }
        HideApprovalCard();
        tcs?.TrySetResult(new AgentApprovalDecision(
            outcome,
            outcome == AgentApprovalOutcome.Denied ? "用户拒绝了该操作。" : null));
    }

    private void HideApprovalCard()
    {
        _pendingApprovalTcs = null;
        _approvalStep = null;
        _approvalCard.Visibility = Visibility.Collapsed;
        SyncThinkingBuddyState(animate: true);
        SyncDiagnoseBuddyState(animate: true);
    }



    private void CancelActiveTurn()
    {
        ResolvePendingApproval(AgentApprovalOutcome.Denied);
        _activeTurnCts?.Cancel();
    }

    private void SetBusyUi(bool busy)
    {
        _isBusy = busy;
        _approvalButton.IsEnabled = _effortButton.IsEnabled = !busy;
        _modelSelectorButton.IsEnabled = !busy;
        _modelSelectorButton.Opacity = busy ? .72 : 1;
        _onHeaderStateChanged?.Invoke();
        SyncComposerVisualState();
        SyncThinkingBuddyState(animate: true);
    }

    private void InvalidateRuntime()
    {
        _session = null;
        _runtime?.Dispose();
        _runtime = null;
        _runtimeOwnedByHost = false;
        _runtimeConfig = null;
        _gate = null;
        _approvalMode = LauncherAgentConfigStore.Current.ApprovalMode;
        _contextTokens = 0;
        _receivedUsage = false;
        ApplyApprovalMode();
        UpdateUsage();
        _onHeaderStateChanged?.Invoke();
    }

    // -------- Composer Primitives --------

    private TextBox CreateBareComposerTextBox()
    {
        var scrollHost = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        scrollHost.SetValue(FrameworkElement.StyleProperty, _resources.Style("GlassPresentationInputHost"));
        var template = new ControlTemplate(typeof(TextBox)) { VisualTree = scrollHost };

        var tb = new TextBox
        {
            Template = template,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 30,
            MaxHeight = 140,
            FontSize = 14,
            Padding = new Thickness(2, 4, 6, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FocusVisualStyle = null
        };
        tb.SetResourceReference(Control.FontFamilyProperty, "GlassPresentationFont");
        tb.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
        tb.SetResourceReference(TextBoxBase.CaretBrushProperty, "GlassPresentationText");
        tb.SetResourceReference(TextBoxBase.SelectionBrushProperty, "GlassPresentationAccent");
        AutomationProperties.SetName(tb, "询问 LivingAgent");
        return tb;
    }



    private static Button CreateSubtleCircleButton(string glyphData, string tooltip)
    {
        var icon = new WpfPath
        {
            Data = Geometry.Parse(glyphData),
            Width = 14.5,
            Height = 14.5,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.75,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });

        var hoverLayer = new FrameworkElementFactory(typeof(Border), "HoverLayer");
        hoverLayer.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
        hoverLayer.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("GlassPresentationText"));
        hoverLayer.SetValue(UIElement.OpacityProperty, 0d);
        hoverLayer.SetValue(UIElement.IsHitTestVisibleProperty, false);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        root.AppendChild(hoverLayer);
        root.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.09d, "HoverLayer"));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("GlassPresentationText")));
        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.15d, "HoverLayer"));
        template.Triggers.Add(hover);
        template.Triggers.Add(pressed);

        var btn = new Button
        {
            Content = icon,
            Template = template,
            Width = 30,
            Height = 30,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            FocusVisualStyle = null
        };
        btn.SetResourceReference(Control.ForegroundProperty, "GlassPresentationSecondary");
        btn.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        PressFeedback.SetIsEnabled(btn, true);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }

    private static (Button Button, WpfPath Glyph) CreatePrimaryActionCircleButton()
    {
        var glyph = new WpfPath
        {
            Data = Geometry.Parse(SendArrowGlyph),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            StrokeThickness = 2.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyph.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");

        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        surface.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent
        });

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var root = new FrameworkElementFactory(typeof(Grid));
        root.AppendChild(surface);
        root.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88d, "Surface"));
        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.76d, "Surface"));
        template.Triggers.Add(hover);
        template.Triggers.Add(pressed);

        var btn = new Button
        {
            Content = glyph,
            Template = template,
            Width = 32,
            Height = 32,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "发送 (Enter)",
            FocusVisualStyle = null
        };
        btn.SetResourceReference(Control.BackgroundProperty, "GlassPresentationAccent");
        btn.SetResourceReference(Control.ForegroundProperty, "GlassPresentationOnAccent");
        btn.SetResourceReference(FocusVisualStyleProperty, "GlassPresentationFocus");
        PressFeedback.SetIsEnabled(btn, true);
        AutomationProperties.SetName(btn, "发送消息");
        return (btn, glyph);
    }

    private void CancelAutoNaming()
    {
        try { _titleCts?.Cancel(); } catch { }
        _titleCts?.Dispose();
        _titleCts = null;
        _autoNamingThreads.Clear();
    }

    private async Task TryAutoNameThreadAsync(
        AgentChatThreadRecord thread,
        string userText,
        IReadOnlyList<AgentChatAttachmentRecord> attachments,
        string assistantReply,
        LauncherAgentConfig cfg)
    {
        if (_disposed || _clearingHistory || thread.TitleAutoNamed || !_autoNamingThreads.Add(thread.Id)) return;
        _titleCts ??= new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_titleCts.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            IReadOnlyList<string> names = attachments.Count > 0
                ? attachments.Select(a => a.Name).ToList()
                : Array.Empty<string>();
            string? title = await Task.Run(
                () => PclAgentRuntime.GenerateConversationTitleAsync(
                    cfg.ToProviderConfig(),
                    userText,
                    names,
                    assistantReply,
                    linked.Token),
                linked.Token);
            if (_disposed || _clearingHistory || string.IsNullOrWhiteSpace(title) || !_threads.Contains(thread))
                return;
            thread.Title = title;
            thread.TitleAutoNamed = true;
            _history.SaveThread(thread);
            RenderHistoryList();
        }
        catch
        {
            // Keep the clean instant fallback title if the provider rejects or times out on title generation.
        }
        finally
        {
            _autoNamingThreads.Remove(thread.Id);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _focusTicket++;
        _drawerMotion.Dispose();
        _peekCalmTimer.Stop();
        _peekEntranceSpring.Dispose();
        _peekPokeSpring.Dispose();
        _thinkingBuddySpring.Dispose();
        _diagnoseBuddySpring.Dispose();
        _composerStateSpring.Dispose();
        LauncherAgentConfigStore.Changed -= OnConfigStoreChanged;
        _popupFetchCts?.Cancel();
        _popupFetchCts?.Dispose();
        _popupFetchCts = null;
        CancelAutoNaming();
        CloseModelPickerPopup();
        CancelActiveTurn();
        _threadQueues.Clear();
        _queuePanel.Children.Clear();
        InvalidateRuntime();
    }
}
