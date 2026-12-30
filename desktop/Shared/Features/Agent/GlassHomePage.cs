// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PCLLF.Presentation.Foundation;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed class GlassHomePage : ContentControl, IDisposable
{
    private const double SegmentWidth = 78;
    private bool _disposed;
    private const string NewChatGlyph = "M12,5 V19 M5,12 H19";
    private const string HistorySidebarGlyph = "M4,5 H20 A1.5,1.5 0 0 1 21.5,6.5 V17.5 A1.5,1.5 0 0 1 20,19 H4 A1.5,1.5 0 0 1 2.5,17.5 V6.5 A1.5,1.5 0 0 1 4,5 Z M15,5 V19";
    private const string UndoGlyph = "M9,14 L4,9 L9,4 M4,9 H14.5 A4.5,4.5 0 0 1 14.5,18 H11";

#if !PCLLF_CLASSIC
    private readonly TextBox _launchLog;
    private readonly GlassSurface _logCard;
    private bool _refreshOnHome;
#endif
    private readonly GlassPageResources _resources;
    private readonly FrameworkElement _homeSurface;
    private readonly ScaleTransform _homeDepthScale = new(1, 1);
    private readonly ScaleTransform _aiDepthScale = new(1, 1);
    private readonly SpringMotion _depthTransitionSpring;
    private readonly Grid _topBar;
    private readonly GlassSurface _modeSwitcherBar;
    private readonly TranslateTransform _activePillTransform;
    private readonly SpringMotion _activePillSpring;
    private readonly Button _homeTabButton;
    private readonly Button _aiTabButton;
    private readonly GlassSurface _aiHeaderActionsPlate;
    private readonly Button _undoSettingsButton;
    private readonly Button _newChatButton;
    private readonly Button _historyToggleButton;
    private readonly Grid _bodyHost;
    private GlassAgentChatView? _agentChatView;
    private bool _showingAi;

    internal ScrollViewer Scroll { get; }
    internal ScrollViewer ActiveScroll => _showingAi && _agentChatView is not null ? _agentChatView.Scroll : Scroll;
#if !PCLLF_CLASSIC
    private GlassHomepageViewport? _homepage;
    private LauncherHomepage? _loader;
    internal GlassHomepageViewport Homepage => _homepage ??= new() { Name = "PanCustom" };
    internal LauncherHomepage Loader => _loader ??= new LauncherHomepage(Homepage, Scroll.ScrollToTop);
    internal bool PreferFadeOnly => !_showingAi && Loader.HasLargePage;
#endif

    private readonly AgentConversation _conversation;
    private readonly bool _classic;
    private readonly TranslateTransform _classicReveal = new();

#if !PCLLF_CLASSIC
    internal GlassHomePage() : this(LauncherAgentRuntimeHost.Current.Conversation) { }
    internal GlassHomePage(AgentConversation conversation) : this(conversation, null) { }
#endif

    internal GlassHomePage(AgentConversation conversation, ScrollViewer? classicHome)
    {
        _conversation = conversation;
        _classic = classicHome != null;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
#if PCLLF_CLASSIC
        _resources = new GlassPageResources(this);
#else
        _resources = new GlassPageResources(this, paletteChanged: Homepage.ApplyPalette);
#endif
        LegacyThemePalette.Watch(this, RefreshAppearance);
        SetResourceReference(FontFamilyProperty, "GlassPresentationFont");

        // Classic already owns the custom homepage, loader, scroll position and launch log.
#if PCLLF_CLASSIC
        {
            Scroll = classicHome ?? throw new ArgumentNullException(nameof(classicHome));
            _homeSurface = new Grid { Children = { classicHome } };
        }
#else
        {
            var sections = new StackPanel { Margin = new Thickness(25, 25, 25, 10) };
            Grid.SetIsSharedSizeScope(sections, true);
            Scroll = new ScrollViewer
            {
                Content = sections,
                Style = (Style)FindResource("GlassPresentationScrollViewer"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly
            };
            SmoothScroll.SetIsEnabled(Scroll, true);
            _homeSurface = new ScrollEdgeFade(Scroll);

            sections.Children.Add(Homepage);

            var log = new StackPanel { Margin = new Thickness(20, 16, 20, 14) };
            var title = new TextBlock { Text = LauncherText.Get("启动日志"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 9) };
            title.SetResourceReference(TextElement.ForegroundProperty, "GlassPresentationText");
            log.Children.Add(title);
            _launchLog = new TextBox
            {
                IsReadOnly = true,
                IsUndoEnabled = false,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _launchLog.SetResourceReference(ForegroundProperty, "GlassPresentationText");
            log.Children.Add(_launchLog);
            _logCard = GlassPageResources.Plate(log, new Thickness(0, 0, 0, 12));
            _logCard.Visibility = Visibility.Collapsed;
            sections.Children.Add(_logCard);
        }
#endif
        _homeSurface.RenderTransformOrigin = new Point(0.5, 0.5);
        _homeSurface.RenderTransform = _homeDepthScale;

        // Top centered Codex-style frosted pill switcher: 「主页 | AI」
        _activePillTransform = new TranslateTransform();
        _modeSwitcherBar = GlassControls.SegmentTrack(SegmentWidth, 2, _activePillTransform, out var pillGrid,
            trackRadius: _classic ? new CornerRadius(18) : null);
        _modeSwitcherBar.HorizontalAlignment = HorizontalAlignment.Center;
        _modeSwitcherBar.VerticalAlignment = VerticalAlignment.Center;
        _homeTabButton = CreatePillSegmentButton("主页");
        _homeTabButton.Click += (_, _) => SetActiveMode(showAi: false);
        _aiTabButton = CreatePillSegmentButton("Living");
        _aiTabButton.Click += (_, _) => SetActiveMode(showAi: true);

        Grid.SetColumn(_aiTabButton, 1);
        pillGrid.Children.Add(_homeTabButton);
        pillGrid.Children.Add(_aiTabButton);

        _activePillSpring = new SpringMotion(
            _modeSwitcherBar,
            0,
            x => _activePillTransform.X = x,
            MotionTokens.Toggle);

        // Top-right minimal frosted pill for AI actions
        _undoSettingsButton = GlassControls.Circle(UndoGlyph, LauncherText.Get("撤销 LivingAgent 上次修改的设置"));
        _undoSettingsButton.Visibility = Visibility.Collapsed;
        _undoSettingsButton.Margin = new Thickness(0, 0, 2, 0);
        _undoSettingsButton.Click += async (_, _) =>
        {
            if (_agentChatView is not null) await _agentChatView.UndoLastSettingsAsync();
        };

        _newChatButton = GlassControls.Circle(NewChatGlyph, "新建对话");
        _newChatButton.Margin = new Thickness(0, 0, 2, 0);
        _newChatButton.Click += (_, _) => _agentChatView?.StartNewThread();

        _historyToggleButton = GlassControls.Circle(HistorySidebarGlyph, "聊天记录");
        _historyToggleButton.Click += (_, _) => _agentChatView?.ToggleHistoryDrawer();

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actionsRow.Children.Add(_undoSettingsButton);
        actionsRow.Children.Add(_newChatButton);
        actionsRow.Children.Add(_historyToggleButton);

        _aiHeaderActionsPlate = GlassControls.Pill(actionsRow, _classic ? new CornerRadius(18) : null);
        _aiHeaderActionsPlate.HorizontalAlignment = HorizontalAlignment.Right;
        _aiHeaderActionsPlate.VerticalAlignment = VerticalAlignment.Center;
        _aiHeaderActionsPlate.Visibility = Visibility.Collapsed;

        _topBar = new Grid
        {
            Height = 40,
            Margin = new Thickness(10, _classic ? 9 : 2, 10, 8),
            Visibility = Visibility.Collapsed
        };
        _topBar.SizeChanged += (_, _) => AlignModeSwitcher();
        _aiHeaderActionsPlate.SizeChanged += (_, _) => AlignModeSwitcher();
        _topBar.Children.Add(_modeSwitcherBar);
        _topBar.Children.Add(_aiHeaderActionsPlate);

        _bodyHost = new Grid { ClipToBounds = true };
        _bodyHost.Children.Add(_homeSurface);

        // Reversible Z-depth spatial transition between Home (0) and AI (1)
        _depthTransitionSpring = new SpringMotion(
            _bodyHost,
            0,
            ApplyDepthTransition,
            new SpringParameters(.27, 1));

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_topBar, 0);
        Grid.SetRow(_bodyHost, 1);
        rootGrid.Children.Add(_topBar);
        rootGrid.Children.Add(_bodyHost);
        Content = rootGrid;

        LauncherAgentConfigStore.Changed += OnAgentConfigChanged;
        Loaded += (_, _) => { if (!_disposed) RefreshAgentAvailability(); };
        _resources.ApplyPalette();
        RefreshAgentAvailability();
        if (AgentAvailable && _conversation.ShowChat) SetActiveMode(true);
    }

    internal void Open()
    {
        RefreshAppearance();
        RefreshAgentAvailability();
#if !PCLLF_CLASSIC
        if (_showingAi) { _refreshOnHome = true; return; }
        Scroll.ScrollToTop();
        Loader.Refresh();
#endif
    }

    internal void RefreshAppearance()
    {
        _resources.ApplyPalette();
#if !PCLLF_CLASSIC
        _logCard.Visibility = ModBase.ModeDebug ? Visibility.Visible : Visibility.Collapsed;
#endif
        if (_showingAi) _agentChatView?.RefreshAppearance();
        // The tab brushes are dynamic resources. Only a mode change needs to
        // replace their bindings or retarget the indicator animation.
    }

    // The classic and modern home pages share this view. Keep the user's preference across temporary unlocks.
    internal static bool AgentAvailable => !PCLCS.PackGuard.ModeEnabled() && LauncherAgentConfigStore.Current.Enabled;

    internal void RefreshAgentAvailability()
    {
        bool enabled = AgentAvailable;
        _topBar.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled && _showingAi)
        {
            SetActiveMode(showAi: false);
        }
        else
        {
            UpdateModeButtonStyles(animate: false);
        }
    }

    internal void SetActiveMode(bool showAi)
    {
        if (_disposed) return;
        if (showAi && !AgentAvailable)
        {
            showAi = false;
        }

        if (_showingAi == showAi) return;
        _showingAi = _conversation.ShowChat = showAi;
        if (showAi)
        {
            if (_agentChatView is null)
            {
                _agentChatView = new GlassAgentChatView(_conversation, SyncAiHeaderChrome)
                {
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = _classic ? _classicReveal : _aiDepthScale,
                    Opacity = 0,
                    Visibility = Visibility.Collapsed
                };
#if PCLLF_CLASSIC
                {
                    // FormMain overlays 40 DIP actions 15 DIP from the right. Keep their
                    // column free even before a game starts so the composer stays put.
                    const double actionInset = 15 + 40;
                    ClassicPageStyle.Adopt(_agentChatView).Margin = new Thickness(5, 0, actionInset, 9);
                }
#endif
                _bodyHost.Children.Add(_agentChatView);
            }

            _agentChatView.RefreshAppearance();
        }
        else
        {
            _agentChatView?.DismissOverlays();
#if !PCLLF_CLASSIC
            if (_refreshOnHome) {
                _refreshOnHome = false;
                Loader.Refresh();
            }
#endif
        }

        if (showAi) _aiHeaderActionsPlate.Visibility = Visibility.Visible;
        _aiHeaderActionsPlate.IsHitTestVisible = showAi;
        AlignModeSwitcher();
        SyncAiHeaderChrome();
        UpdateModeButtonStyles(animate: true);

        bool immediate = !MotionPreferences.AllowsAnimation || !IsLoaded;
        ApplyDepthTransition(_depthTransitionSpring.Value);
        _depthTransitionSpring.Retarget(_showingAi ? 1.0 : 0.0, immediate);
        if (showAi)
        {
            _agentChatView?.NotifyPresented();
            _agentChatView?.FocusComposer();
        }
    }

    internal void OpenCrashDiagnosis(string crashReportText, PCLLF.Agent.Core.Bridges.ILauncherRepairSession? repair = null)
    {
        if (_disposed || !AgentAvailable) return;
        RefreshAgentAvailability();
        SetActiveMode(showAi: true);
        _agentChatView?.StartCrashDiagnosis(crashReportText, repair);
    }

    private void AlignModeSwitcher()
    {
        _modeSwitcherBar.HorizontalAlignment = _topBar.ActualWidth < 2 * (Math.Max(68, _aiHeaderActionsPlate.ActualWidth) + 8) + SegmentWidth * 2 + 8
            ? HorizontalAlignment.Left : HorizontalAlignment.Center;
    }

    private void ApplyDepthTransition(double progress)
    {
        double t = Math.Clamp(progress, 0.0, 1.0);

        // A long preset can contain hundreds of frosted cards. Scaling their common
        // ancestor re-aligns every wallpaper brush on every frame of the transition.
#if PCLLF_CLASSIC
        const bool heavy = true;
#else
        bool heavy = Loader.HasLargePage;
#endif
        double homeScale = heavy ? 1 : 1.0 - .035 * t;
        double homeOpacity = Math.Clamp(1.0 - t * 1.6, 0.0, 1.0);
        _homeDepthScale.ScaleX = homeScale;
        _homeDepthScale.ScaleY = homeScale;
        _homeSurface.Opacity = homeOpacity;
        _homeSurface.Visibility = homeOpacity > 0.01 || !_showingAi ? Visibility.Visible : Visibility.Collapsed;
        _homeSurface.IsHitTestVisible = !_showingAi && t < 0.5;
        _aiHeaderActionsPlate.Opacity = t;
        if (!_showingAi && t == 0) _aiHeaderActionsPlate.Visibility = Visibility.Collapsed;

        if (_agentChatView is not null)
        {
            if (_classic) _classicReveal.Y = -16 * (1 - t);
            double aiScale = 1.0 + .025 * (1 - t);
            double aiOpacity = Math.Clamp((t - .22) / .78, 0, 1);
            _aiDepthScale.ScaleX = aiScale;
            _aiDepthScale.ScaleY = aiScale;
            _agentChatView.Opacity = aiOpacity;
            _agentChatView.Visibility = aiOpacity > 0.01 || _showingAi ? Visibility.Visible : Visibility.Collapsed;
            _agentChatView.IsHitTestVisible = _showingAi && t >= 0.5;
        }
    }

    private void SyncAiHeaderChrome()
    {
        if (_agentChatView is null)
        {
            _undoSettingsButton.Visibility = Visibility.Collapsed;
            _historyToggleButton.Background = Brushes.Transparent;
            return;
        }

        int undoCount = _agentChatView.UndoableSettingsCount;
        _newChatButton.IsEnabled = _agentChatView.IsHistoryReady && !_agentChatView.IsBusy;
        _historyToggleButton.IsEnabled = _agentChatView.IsHistoryReady;
        _undoSettingsButton.IsEnabled = !_agentChatView.IsBusy;
        _undoSettingsButton.Visibility = undoCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _undoSettingsButton.ToolTip = undoCount > 0
            ? LauncherText.Format("撤销 LivingAgent 上次修改的设置（共 {0} 批）", undoCount)
            : LauncherText.Get("撤销 LivingAgent 上次修改的设置");

        if (_agentChatView.IsHistoryDrawerOpen)
        {
            _historyToggleButton.SetResourceReference(Control.BackgroundProperty, "GlassPresentationPrimaryFill");
        }
        else
        {
            _historyToggleButton.Background = Brushes.Transparent;
        }
    }

    private static Button CreatePillSegmentButton(string label)
    {
        var caption = new TextBlock { Text = label };
        caption.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        return GlassControls.Segment(caption, label);
    }

    private void UpdateModeButtonStyles(bool animate)
    {
        double targetX = _showingAi ? SegmentWidth : 0;
        _activePillSpring.Retarget(targetX, !animate || !MotionPreferences.AllowsAnimation || !IsLoaded);

        _homeTabButton.FontWeight = !_showingAi ? FontWeights.Medium : FontWeights.Normal;
        _homeTabButton.SetResourceReference(Control.ForegroundProperty, !_showingAi ? "GlassPresentationText" : "GlassPresentationSecondary");

        _aiTabButton.FontWeight = _showingAi ? FontWeights.Medium : FontWeights.Normal;
        _aiTabButton.SetResourceReference(Control.ForegroundProperty, _showingAi ? "GlassPresentationText" : "GlassPresentationSecondary");
    }

    private void OnAgentConfigChanged() => Dispatcher.BeginInvoke(new Action(() => {
        if (!_disposed) RefreshAgentAvailability();
    }));

    internal Task ClearAgentHistoryAsync() => _conversation.ClearAllHistoryAsync();
#if !PCLLF_CLASSIC
    internal void ClearLaunchLog() => _launchLog.Clear();
    internal void AppendLaunchLog(string text) => _launchLog.AppendText(text);
#endif

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LauncherAgentConfigStore.Changed -= OnAgentConfigChanged;
        _activePillSpring.Dispose();
        _depthTransitionSpring.Dispose();
        _agentChatView?.Dispose();
#if !PCLLF_CLASSIC
        _loader?.Dispose();
#endif
    }
}
