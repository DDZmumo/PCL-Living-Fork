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
    private static double SegmentWidth => NeuroSceneOptions.Enabled ? 90 : 78;
    private bool _disposed;
    private const string NewChatGlyph = "M12,5 V19 M5,12 H19";
    private const string HistorySidebarGlyph = "M4,5 H20 A1.5,1.5 0 0 1 21.5,6.5 V17.5 A1.5,1.5 0 0 1 20,19 H4 A1.5,1.5 0 0 1 2.5,17.5 V6.5 A1.5,1.5 0 0 1 4,5 Z M15,5 V19";
    private const string UndoGlyph = "M9,14 L4,9 L9,4 M4,9 H14.5 A4.5,4.5 0 0 1 14.5,18 H11";

    private readonly TextBox _launchLog;
    private readonly GlassSurface _logCard;
    private readonly GlassPageResources _resources;
    private readonly FrameworkElement _homeSurface;
    private readonly ScaleTransform _homeDepthScale = new(1, 1);
    private readonly ScaleTransform _aiDepthScale = new(1, 1);
    private readonly SpringMotion _depthTransitionSpring;
    private readonly Grid _topBar;
    private readonly GlassSurface _modeSwitcherBar;
    internal GlassSurface ModeSwitcherBar => _modeSwitcherBar;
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
#if NEURO_SCENE
    internal bool ShowingAgent => _showingAi;
    internal event Action? ModeChanged;
#endif
    private bool _refreshOnHome;

    internal ScrollViewer Scroll { get; }
    internal ScrollViewer ActiveScroll => _showingAi && _agentChatView is not null ? _agentChatView.Scroll : Scroll;
    private GlassHomepageViewport? _homepage;
    private LauncherHomepage? _loader;
    internal GlassHomepageViewport Homepage => _homepage ??= new() { Name = "PanCustom" };
    internal LauncherHomepage Loader => _loader ??= new LauncherHomepage(Homepage, Scroll.ScrollToTop);
    internal bool PreferFadeOnly => !_showingAi && Loader.HasLargePage;

    private readonly LauncherAgentChatHistoryStore _history;
    internal GlassHomePage() : this(new LauncherAgentChatHistoryStore(LauncherAgentConfigStore.DataDirectory)) { }

    internal GlassHomePage(LauncherAgentChatHistoryStore history)
    {
        _history = history;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this, paletteChanged: Homepage.ApplyPalette);
        LegacyThemePalette.Watch(this, RefreshAppearance);
        SetResourceReference(FontFamilyProperty, "GlassPresentationFont");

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
        _homeSurface.RenderTransformOrigin = new Point(0.5, 0.5);
        _homeSurface.RenderTransform = _homeDepthScale;

        // Top centered Codex-style frosted pill switcher: 「主页 | AI」
        _activePillTransform = new TranslateTransform();
        _modeSwitcherBar = GlassControls.SegmentTrack(SegmentWidth, 2, _activePillTransform, out var pillGrid);
        if (NeuroSceneOptions.Enabled) {
            _modeSwitcherBar.CornerRadius = new CornerRadius(11);
            _modeSwitcherBar.TintOpacity = 1;
            if (pillGrid.Children[0] is Border selected) {
                selected.CornerRadius = new CornerRadius(8);
                selected.BorderThickness = new Thickness(0);
                selected.SetResourceReference(Border.BackgroundProperty, "NeuroActiveRow");
            }
        }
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
        _undoSettingsButton = GlassControls.Circle(UndoGlyph, "撤销 LivingAgent 上次修改的设置");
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

        _aiHeaderActionsPlate = GlassControls.Pill(actionsRow);
        _aiHeaderActionsPlate.HorizontalAlignment = HorizontalAlignment.Right;
        _aiHeaderActionsPlate.VerticalAlignment = VerticalAlignment.Center;
        _aiHeaderActionsPlate.Visibility = Visibility.Collapsed;

        _topBar = new Grid
        {
            Height = 40,
            Margin = new Thickness(10, 2, 10, 8),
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
    }

    internal void Open()
    {
        RefreshAppearance();
        RefreshAgentAvailability();
        if (_showingAi) { _refreshOnHome = true; return; }
        Scroll.ScrollToTop();
        Loader.Refresh();
    }

    internal void RefreshAppearance()
    {
        _resources.ApplyPalette();
        _logCard.Visibility = ModBase.ModeDebug ? Visibility.Visible : Visibility.Collapsed;
        if (_showingAi) _agentChatView?.RefreshAppearance();
        // The tab brushes are dynamic resources. Only a mode change needs to
        // replace their bindings or retarget the indicator animation.
    }

    // Keep the user's preference across temporary unlocks.
    private static bool AgentAvailable => !PCLCS.PackGuard.ModeEnabled() && LauncherAgentConfigStore.Current.Enabled;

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
        _showingAi = showAi;
#if NEURO_SCENE
        ModeChanged?.Invoke();
#endif
        if (showAi)
        {
            if (_agentChatView is null)
            {
                _agentChatView = new GlassAgentChatView(_history, SyncAiHeaderChrome)
                {
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = _aiDepthScale,
                    Opacity = 0,
                    Visibility = Visibility.Collapsed
                };
                _bodyHost.Children.Add(_agentChatView);
            }

            _agentChatView.RefreshAppearance();
        }
        else
        {
            _agentChatView?.DismissOverlays();
            if (_refreshOnHome) {
                _refreshOnHome = false;
                Loader.Refresh();
            }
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

    internal void OpenCrashDiagnosis(string crashReportText)
    {
        if (_disposed || !AgentAvailable) return;
        RefreshAgentAvailability();
        SetActiveMode(showAi: true);
        _agentChatView?.StartCrashDiagnosis(crashReportText);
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
        bool heavy = Loader.HasLargePage;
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
            ? $"撤销 LivingAgent 上次修改的设置（共 {undoCount} 批）"
            : "撤销 LivingAgent 上次修改的设置";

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
        if (!NeuroSceneOptions.Enabled) return GlassControls.Segment(caption, label);
#if NEURO_SCENE
        if (label == "Living" && !SystemParameters.HighContrast) {
            var gear = new Image { Width = 17, Height = 16, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 5, 0) };
            gear.SetResourceReference(Image.SourceProperty, "NeuroHeartGear");
            RenderOptions.SetBitmapScalingMode(gear, BitmapScalingMode.HighQuality);
            caption.VerticalAlignment = VerticalAlignment.Center;
            return GlassControls.Segment(new StackPanel { Orientation = Orientation.Horizontal, Children = { gear, caption } }, label);
        }
#endif
        var glyph = new System.Windows.Shapes.Path {
            Data = Geometry.Parse(label == "主页"
                ? "M2,9 L10,2 L18,9 V17 H13 V11 H7 V17 H2 Z"
                : "M9,1 Q10,9 17,10 Q10,11 9,19 Q8,11 1,10 Q8,9 9,1 Z M17,1 V6 M14.5,3.5 H19.5"),
            Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.45,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };
        glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = caption });
        caption.VerticalAlignment = VerticalAlignment.Center;
        return GlassControls.Segment(new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, caption } }, label);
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

    internal void ClearLaunchLog() => _launchLog.Clear();
    internal Task ClearAgentHistoryAsync()
    {
        if (_agentChatView != null) return _agentChatView.ClearAllHistoryAsync();
        _history.ClearAll();
        return Task.CompletedTask;
    }
    internal void AppendLaunchLog(string text) => _launchLog.AppendText(text);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LauncherAgentConfigStore.Changed -= OnAgentConfigChanged;
        _activePillSpring.Dispose();
        _depthTransitionSpring.Dispose();
        _agentChatView?.Dispose();
        _loader?.Dispose();
    }
}
