// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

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
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCLLF.Agent.Core.Bridges;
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
    private bool _historyDrawerOpen;
    private int _focusTicket;
    private bool? _showingStop;
    private bool _isBusy;
    private bool _imeComposing;
    private bool _disposed;
    private bool _sleeping;
    private event Action<bool>? _activityChanged;
    private string? _pendingDiagnosticPrompt;
    private readonly Border _diagnosticReviewBar;
    private readonly TextBlock _diagnosticReviewTitle;
    private readonly TextBlock _diagnosticReviewSummary;
    private readonly Button _diagnosticConfirmBtn;
    private readonly Button _diagnosticCancelBtn;
    private readonly Button _localRepairBtn;
    private bool _diagnosticReviewPending;
    private bool _startNewThreadForDiagnostic;
    private string? _savedComposerDraftBeforeDiagnostic;

    internal ScrollViewer Scroll => _messagesScroll;
    internal bool IsHistoryDrawerOpen => _historyDrawerOpen;
    internal bool IsHistoryReady => _activeThread is not null;
    internal bool IsBusy => _isBusy;
    internal int UndoableSettingsCount => _runtime?.GetSettingsUndoHistory().Count ?? 0;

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
        var stream = new DockPanel();
        DockPanel.SetDock(_repairHost, Dock.Top);
        stream.Children.Add(_repairHost);
        stream.Children.Add(messageFadeHost);
        stream.SizeChanged += (_, _) => SizeRepairCard(stream.ActualHeight);
        _conversationLayer.Children.Add(stream);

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
            FontFamily = GlassControls.MonoFont,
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
        _approveOnceBtn = GlassControls.Command(LauncherText.Get("允许一次"), () => ResolvePendingApproval(AgentApprovalOutcome.ApprovedOnce),
            GlassControls.Tone.Primary, GlassControls.Size.Compact);
        _approveSessionBtn = GlassControls.Command(LauncherText.Get("本会话允许"), () => ResolvePendingApproval(AgentApprovalOutcome.ApprovedForSession),
            size: GlassControls.Size.Compact);
        _denyApprovalBtn = GlassControls.Command(LauncherText.Get("拒绝"), () => ResolvePendingApproval(AgentApprovalOutcome.Denied),
            size: GlassControls.Size.Compact);
        _approveOnceBtn.Margin = _approveSessionBtn.Margin = new Thickness(0, 0, 8, 0);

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
            Text = LauncherText.Get("想让我帮你做什么？"),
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
            Text = LauncherText.Get("询问启动器、模组或游戏问题…"),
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

        _plusButton = GlassControls.Circle(PlusGlyph, LauncherText.Get("添加文件等内容 (@)"), GlassControls.CircleKind.Subtle);
        _plusButton.Click += (_, _) => OpenQuickActionsMenu();

        _approvalButton = Pill(LauncherText.Get("批准模式"), _approvalLabel, _approvalIcon);
        _approvalButton.Click += (_, _) => OpenPicker(_approvalButton, ApprovalMenu);
        _modelSelectorButton = Pill(LauncherText.Get("选择模型"), _modelLabel, _modelIconHost);
        _modelSelectorButton.Click += (_, _) => OpenModels();
        _effortButton = Pill(LauncherText.Get("推理强度"), _effortLabel);
        _effortButton.Click += (_, _) => OpenPicker(_effortButton, EffortMenu);
        _usageButton = MakeUsageButton();

        _actionCircleButton = GlassControls.Circle(SendArrowGlyph, LauncherText.Get("发送 (Enter)"), GlassControls.CircleKind.Primary);
        _actionCircleGlyph = (WpfPath)_actionCircleButton.Content;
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

        _diagnosticConfirmBtn = GlassControls.Command(LauncherText.Get("确认发送"), tone: GlassControls.Tone.Primary, size: GlassControls.Size.Inline);
        _diagnosticConfirmBtn.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(_diagnosticConfirmBtn, LauncherText.Get("确认发送崩溃诊断"));
        _diagnosticConfirmBtn.Click += async (_, _) => await SendReviewedInputAsync();

        _diagnosticCancelBtn = GlassControls.Command(LauncherText.Get("取消"), size: GlassControls.Size.Inline);
        _diagnosticCancelBtn.Margin = new Thickness(6, 0, 0, 0);
        AutomationProperties.SetName(_diagnosticCancelBtn, LauncherText.Get("取消发送崩溃诊断"));
        _diagnosticCancelBtn.Click += (_, _) => CancelDiagnosticPreview();
        _localRepairBtn = GlassControls.Command(LauncherText.Get("仅本地检查"), OpenLocalRepair, size: GlassControls.Size.Inline);
        _localRepairBtn.ToolTip = LauncherText.Get("在启动器中查看修复方案，不向模型发送报告。");
        _localRepairBtn.Margin = new Thickness(0, 5, 0, 0);
        _localRepairBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var diagActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _diagnosticConfirmBtn, _diagnosticCancelBtn }
        };
        DockPanel.SetDock(diagActions, Dock.Right);
        var diagBody = new StackPanel { Children = { _diagnosticReviewTitle, _diagnosticReviewSummary, _localRepairBtn } };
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
        _suggestions.Children.Add(Suggestion(LauncherText.Get("分析报错"), DiagnosisGlyph, DiagnosePrompt));
        _suggestions.Children.Add(Suggestion(LauncherText.Get("检查模组"), BlocksGlyph, ModsPrompt));
        _suggestions.Children.Add(Suggestion(LauncherText.Get("查看目录"), FolderGlyph, FoldersPrompt));
        _mainStage.Children.Add(_suggestions);
        _messagesScroll.ScrollChanged += OnMessagesScrolled;
        _inputBox.ToolTip = LauncherText.Get("Enter 发送，Shift + Enter 换行。回复期间可追加问题。");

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
            Text = LauncherText.Get("新建对话"),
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
        var historyCaption = new TextBlock { Text = LauncherText.Get("聊天记录"), FontSize = 11.5, FontWeight = FontWeights.Medium };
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
        WindowActivity.Watch(this, sleeping => {
            _sleeping = sleeping;
            _activityChanged?.Invoke(sleeping);
        });
        Loaded += LoadThreadsAndSelectFirst;
        RefreshConfigChrome();
    }

    private bool _lastHighContrast;

    internal void RefreshAppearance()
    {
        _resources.ApplyPalette();
        // Loaded and LauncherAgentConfigStore.Changed own config refresh. The
        // periodic shell tick must not recreate the model icon and composer.
        if (_lastHighContrast != SystemParameters.HighContrast)
        {
            _lastHighContrast = SystemParameters.HighContrast;
            ApplyApprovalMode();
        }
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

    internal void StartCrashDiagnosis(string crashReportText, ILauncherRepairSession? repair = null)
    {
        if (_disposed || ActiveHistoryChanging || !LauncherAgentConfigStore.Current.Enabled) {
            (repair as IDisposable)?.Dispose();
            return;
        }
        if (repair is not null) {
            foreach (var thread in _threads) {
                if (!_repairCards.TryGetValue(thread, out var card) || !ReferenceEquals(card.Session, repair)) continue;
                if (thread != _activeThread) SelectThread(thread);
                return;
            }
        }
        ReplaceDiagnosticPreview(repair);
        string prompt = BuildCrashDiagnosisPrompt(crashReportText, repair);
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
        _startNewThreadForDiagnostic = !_isBusy || _diagnosticRepair is not null || CurrentRepair is not null;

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
        ReplaceDiagnosticPreview(null);
        _diagnosticReviewPending = false;
        _startNewThreadForDiagnostic = false;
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
                : LauncherText.Get(cfg.ProviderKind == AgentModelProviderKind.Anthropic ? "Anthropic 默认接口" : "OpenAI 兼容接口");
        _diagnosticReviewTitle.Text = !cfg.HasModelCredentials
            ? LauncherText.Get("崩溃诊断待确认 · 尚未配置模型服务（请先在「更多 → LivingAgent」配置）")
            : LauncherText.Format(cfg.IsLocalNoKeyEndpoint
                ? "崩溃诊断待确认 · 将发送至本机服务 {0}（{1}）"
                : "崩溃诊断待确认 · 将发送至云端服务 {0}（{1}）", cfg.ModelId, destination);

        int charCount = _inputBox.Text.Trim().Length;
        string attachmentsSummary = _attachments.Count == 0
            ? LauncherText.Get("无附件")
            : LauncherText.Format("附件 {0} 项（{1}）", _attachments.Count,
                string.Join(LauncherText.Active == LauncherText.English ? ", " : "、", _attachments.Take(3).Select(a => a.Name)) +
                (_attachments.Count > 3 ? "…" : ""));
        string busySuffix = AwaitingRepairThread ? LauncherText.Get(" · 当前回复结束后可新建诊断对话") :
            _isBusy ? LauncherText.Get(" · 当前回复进行中，确认后将加入发送队列") : string.Empty;
        _diagnosticReviewSummary.Text = LauncherText.Format("正文 {0} 字（可在下方直接删改隐私信息后发送，或点取消） · {1}{2}",
            charCount, attachmentsSummary, busySuffix);
        _localRepairBtn.Visibility = _diagnosticRepair is null ? Visibility.Collapsed : Visibility.Visible;
        _localRepairBtn.IsEnabled = !_isBusy && !_addingFiles;
        _diagnosticConfirmBtn.Content = _isBusy && !AwaitingRepairThread ? LauncherText.Get("加入队列") : LauncherText.Get("确认发送");
        _diagnosticConfirmBtn.IsEnabled = !AwaitingRepairThread && (_isBusy || cfg.HasModelCredentials) && (charCount > 0 || _attachments.Count > 0);
        _diagnosticReviewBar.Visibility = Visibility.Visible;
    }

    private static string BuildCrashDiagnosisPrompt(string crashReportText, ILauncherRepairSession? repair)
    {
        string instanceName = repair?.Snapshot.InstanceName ?? AgentUi.InstanceName ?? LauncherText.Get("当前实例");
        string cleaned = (crashReportText ?? string.Empty).Trim();
        if (cleaned.Length > 3_500)
        {
            cleaned = cleaned[..3_500] + "\n" + LauncherText.Get(repair is null
                ? "…（摘要已截断，请调用 crash_analyze 与 mod_inspect 查看完整日志）" : "…（报告摘要已截断）");
        }

        var sb = new StringBuilder();
        if (repair is not null)
            sb.AppendLine(LauncherText.Format("实例「{0}」启动失败。请用 launcher_repair_status 查看本次诊断，结合下方报告说明依据和最少改动。不要用当前选中的其他实例代替。修复和撤销只能由我在启动器中确认。", instanceName));
        else
            sb.AppendLine(LauncherText.Format("刚触发了 Minecraft 崩溃弹窗（目标实例：{0}），请先并行调用 `crash_analyze` 与 `mod_inspect` 结合下面的崩溃报告摘要与近期环境变更进行深度排查，指出确切根因和最小可行修复方案：", instanceName));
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
        _modelLabel.Text = cfg.HasModelCredentials ? cfg.ModelId : LauncherText.Get("配置模型");
        _modelIconHost.Content = cfg.HasModelCredentials
            ? GlassAgentBrandIcons.CreateForModel(cfg.ModelId, cfg.BaseUrl, cfg.ProviderKind, 14)
            : null;
        _modelIconHost.Visibility = _modelIconHost.Content is not null ? Visibility.Visible : Visibility.Collapsed;
        _modelSelectorButton.ToolTip = cfg.HasModelCredentials ? LauncherText.Get("选择模型") + " · " + cfg.ModelId : LauncherText.Get("打开 LivingAgent 设置");
        _effortLabel.Text = EffortName(cfg.ReasoningEffort);
        _effortButton.ToolTip = LauncherText.Get("推理强度") + " · " + _effortLabel.Text;
        _approvalMode = cfg.ApprovalMode;
        if (_gate is not null) _gate.Mode = _approvalMode;
        _lastHighContrast = SystemParameters.HighContrast;
        ApplyApprovalMode();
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
        _inputPlaceholder.Text = LauncherText.Get(StoppingClearedTurn ? "正在停止上一条回复，请稍后发送。" :
            _isBusy ? "回车加入队列，点消息左侧箭头直接发送…" : "询问启动器、模组或游戏问题…");
        _inputPlaceholder.Visibility = !hasText && !_imeComposing
            ? Visibility.Visible
            : Visibility.Hidden;

        _composerShell.SetResourceReference(
            Border.BorderBrushProperty,
            _inputBox.IsKeyboardFocusWithin ? "GlassPresentationFocusEdge" : "GlassPresentationEdge");

        bool draft = !string.IsNullOrWhiteSpace(_inputBox.Text) || _attachments.Count > 0;
        _repairHost.Visibility = _diagnosticReviewPending ? Visibility.Collapsed : Visibility.Visible;
        if (_diagnosticReviewPending) UpdateDiagnosticReviewBanner();
        bool showStop = _isBusy && !StoppingClearedTurn && (!draft || AwaitingRepairThread);
        _actionCircleButton.IsEnabled = !StoppingClearedTurn && (_isBusy || draft);
        UpdateUsage();
        _actionCircleButton.ToolTip = LauncherText.Get(StoppingClearedTurn ? "正在停止上一条回复，请稍后发送。" :
            showStop ? "停止生成" : _isBusy ? "加入队列 (Enter)" : "发送 (Enter)");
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
            Style = _resources.Style("GlassPresentationButton"), ToolTip = LauncherText.Get(prompt),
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
        var menu = MenuPanel(LauncherText.Get("快捷操作"), 240);
        menu.Children.Add(Option(LauncherText.Get("添加文件等内容    @"), null, false, PickFiles, FolderGlyph));
        menu.Children.Add(Option(LauncherText.Get("分析当前实例最近报错"), null, false, () => InsertPrompt(DiagnosePrompt), DiagnosisGlyph));
        menu.Children.Add(Option(LauncherText.Get("检查当前实例的模组与配置"), null, false, () => InsertPrompt(ModsPrompt), BlocksGlyph));
        menu.Children.Add(Option(LauncherText.Get("查看已登记的工作区目录"), null, false, () => InsertPrompt(FoldersPrompt), FolderGlyph));
        menu.Children.Add(Option(LauncherText.Get("新建对话"), null, false, StartNewThread, "M2,8 H14 M8,2 V14"));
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
        AutomationProperties.SetName(tb, LauncherText.Get("询问 LivingAgent"));
        return tb;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activityChanged?.Invoke(true);
        CancelAutoNaming();
        CancelActiveTurn();
        QueueInterruptedTurnOnClose();
        ClearRepairs();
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
        CloseModelPickerPopup();
        _threadQueues.Clear();
        _queuePanel.Children.Clear();
        InvalidateRuntime();
    }
}
