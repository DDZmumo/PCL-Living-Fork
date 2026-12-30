// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassShellIntegration {
    private readonly List<GlassFloatingAction> _extraButtons = new();
    private GlassFloatingAction? _taskButton, _backButton, _shutdownButton, _giveUpButton;
    private GlassToastHost? _toasts;
    private StackPanel? _extraActions;
    private GlassMusicPlayer? _music;
    private GlassFloatingAction? _musicButton;
    private string _musicProgressTrack = "";
    private GlassAudioVisualizer? _visualizer;
    private PCLLF.Wpf.Motion.SpringMotion? _extraLift;
    private readonly TranslateTransform _extraLiftOffset = new();
    private double _extraLiftTarget = ExtraBaseLift;
    private bool _extraLiftQueued;
    private const double ExtraBaseLift = 38, ExtraGap = 12;

    private void InitializeFloatingActions() {
        var actions = _extraActions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, GlassLauncherView.FloatingActionRightInset, ExtraBaseLift),
            RenderTransform = _extraLiftOffset };
        actions.SizeChanged += OnToastObstacleSizeChanged;
        GlassFloatingAction Add(string name, string title, string icon, Func<bool> show, Action click, Action? alternate = null, bool stacked = true) {
            var action = new GlassFloatingAction(name, title, icon, !ModTheme.IsDarkTheme, show, click, alternate);
            action.SetBackdrop(View.BodyFrame);
            _extraButtons.Add(action);
            if (stacked) actions.Children.Add(action.View);
            return action;
        }
        _backButton = Add("BackToTop", "返回顶部", GlassFloatingAction.BackToTopIcon,
            () => ProjectedBackShowCheck() == true, _owner.BackToTop);
        _taskButton = Add("TasksButton", "任务管理", ModBase.Logo.IconButtonList,
            () => !View.IsSplashing && _owner.PageCurrent.Page != FormMain.PageType.TaskManager && ModNet.HasDownloadingTask(),
            () => _owner.PageChange(FormMain.PageType.TaskManager));
        _taskButton.TotalProgress = () => {
            if (ModLoader.LoaderTaskbar.Count == 0) return null;
            double total = 0;
            int count = 0;
            foreach (var task in ModLoader.LoaderTaskbar.ToList()) {
                if (!task.Show) continue;
                total += task.Progress;
                count++;
            }
            return count == 0 ? null : Math.Clamp(total / count, 0, 1);
        };
        Add("DeferredUpdateButton", "查看可用更新", ModBase.Logo.IconButtonRefresh,
            () => !string.IsNullOrEmpty(ModLauncherUpdate.DeferredUpdateTag()), ModLauncherUpdate.ReopenDeferredUpdate);
        _giveUpButton = Add("GiveUpButton", "投降", "M3,2 H5 V23 H3 Z M7,3 L21,5 V16 L7,13 Z",
            _owner.BtnExtraApril_ShowCheck, _owner.AprilGiveup);
        _shutdownButton = Add("ShutdownGameButton", "关闭 Minecraft", "M10.6,0 H13.4 V12 H10.6 Z M6,3 A11,11 0 1 0 18,3 L16.5,5.5 A8,8 0 1 1 7.5,5.5 Z",
            _owner.BtnExtraShutdown_ShowCheck, _owner.BtnExtraShutdown_Click);
        _musicButton = Add("MusicButton", "展开播放器", ModBase.Logo.IconMusic,
            () => _music is { IsMinimised: true, IsReady: true }, () => _music?.SetMinimised(false), ModMusic.MusicControlNext, stacked: false);
        var round = _musicButton.View;
        round.HorizontalAlignment = HorizontalAlignment.Right;
        round.VerticalAlignment = VerticalAlignment.Bottom;
        round.Margin = new Thickness(0, round.Margin.Top, GlassLauncherView.FloatingActionRightInset, ExtraBaseLift + round.Margin.Bottom);
        round.SizeChanged += OnToastObstacleSizeChanged;
        Panel.SetZIndex(round, 12);
        _contentLayer.Children.Add(round);
        // Overlay the page without changing its width as the floating buttons come and go.
        Panel.SetZIndex(actions, 12); _contentLayer.Children.Add(actions);
        // The bar docks in the window's bottom-right corner (the window controls' twin); its track list card opens
        // right above it, matching its width.
        // Spectrum in the body's backdrop: over the wallpaper, under the panes (their frosted glass blurs it).
        if (View.FindName("BodyBackdropLayer") is Panel backdropLayer) { _visualizer = new GlassAudioVisualizer(); backdropLayer.Children.Add(_visualizer); }
        _music = new GlassMusicPlayer(View);
        View.SetMusicDock(_music.Bar);
        View.MusicDock.SizeChanged += OnMusicOverlaySizeChanged;
        _music.Card.SizeChanged += OnMusicOverlaySizeChanged;
        _music.MinimisedChanged += (_, _) => {
            RefreshMusicButtonProgress();
            _musicButton.RefreshVisibility();
            QueueExtraLift();
        };
        _music.CardChanged += (_, _) => QueueExtraLift();
        // A click anywhere outside the player closes its one-shot parts (track list; the dock away from home).
        _owner.PreviewMouseDown += OnMusicOutsideClick;
    }

    private void RefreshFloatingActions(bool darkTheme, bool suspendBackdrop) {
        foreach (var action in _extraButtons) {
            action.SetBackdropSuspended(suspendBackdrop);
            // Appearance also maintains the backdrop when scrolling or an animation ends.
            action.RefreshAppearance(!darkTheme, false);
            action.RefreshVisibility();
            action.RefreshProgress();
        }
    }

    private void RefreshPlayer(bool updateDetails, bool motionBusy) {
        if (_music is null) return;
        // The player arrives once loading is over (never over the splash); so does the music.
        bool ready = !View.IsSplashing && !View.HoldsBackdrop;
        if (ready && !_music.Ready) ModMusic.MusicReleaseStart();
        _music.Ready = ready;
        _music.OnHome = _owner.GlassPageCode == (int)FormMain.PageType.Launch;
        _music.Refresh(updateDetails: updateDetails);
        _musicButton?.SetIcon(ModMusic.MusicState == ModMusic.MusicStates.Pause ? ModBase.Logo.IconPlay : ModBase.Logo.IconMusic);
        RefreshMusicButtonProgress();
        RefreshAudioVisualization();
        if (!motionBusy) UpdateExtraLift();
    }

    private void RefreshAudioVisualization() {
        if (_visualizer is null || _music is null) return;
        // Performance mode switches the spectrum off; it cannot be turned on until the mode ends.
        bool enabled = Settings.Get<bool>("UiMusicVisualizerEnabled") && !_closingVisuals && !_performance;
        if (enabled) RefreshVisualizerColor();
        var style = Settings.Get<int>("UiMusicVisualizerStyle") == (int)GlassAudioVisualizer.SpectrumStyle.Line
            ? GlassAudioVisualizer.SpectrumStyle.Line : GlassAudioVisualizer.SpectrumStyle.Bars;
        bool playing = CanRenderWindow && !GlassModalEffects.IsCrashReport(_lastActiveModal) &&
            _music.IsReady && _music.OnHome && ModMusic.MusicState == ModMusic.MusicStates.Play;
        _visualizer.Update(enabled && CanRenderWindow && !_owner.IsBackgroundSleeping, playing && !_owner.IsBackgroundSleeping, style);
    }

    // The spectrum's colour: the wallpaper's (toned), the theme's text colour, or one the player chose.
    private (string Choice, IReadOnlyList<Color> Colors, bool Dark)? _visualizerColorKey;
    private void RefreshVisualizerColor() {
        if (_visualizer is null) return;
        string choice = Settings.Get<string>(GlassVisualizerPalette.SettingKey) ?? GlassSidebarPalette.FollowWallpaper;
        IReadOnlyList<Color> colors = View.WallpaperColors;
        bool dark = ModTheme.IsDarkTheme;
        if (_visualizerColorKey is { } key && key.Choice == choice && ReferenceEquals(key.Colors, colors) && key.Dark == dark) return;
        _visualizerColorKey = (choice, colors, dark);
        if (GlassVisualizerPalette.Resolve(choice, colors, dark) is Color color) {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _visualizer.Foreground = brush;
        } else _visualizer.SetResourceReference(GlassAudioVisualizer.ForegroundProperty, "GlassTextBrush");
    }

    private void RefreshMusicButtonProgress()
    {
        if (_musicButton is not { } button) return;
        string track = _music is { IsMinimised: true, IsReady: true } ? ModMusic.MusicCurrentPath : "";
        // The dock owns its own progress. Clear the round button once when it disappears.
        if (track.Length == 0 && _musicProgressTrack.Length == 0) return;
        double position = track.Length == 0 ? 0 : ModMusic.MusicProgress;
        double? progress = track.Length > 0 && ModMusic.MusicDuration > TimeSpan.Zero && double.IsFinite(position)
            ? Math.Clamp(position, 0, 1) : null;
        bool playing = progress is not null && ModMusic.MusicState == ModMusic.MusicStates.Play;
        bool reset = !StringComparer.OrdinalIgnoreCase.Equals(track, _musicProgressTrack) || !playing;
        _musicProgressTrack = track;
        // The floating music button still reports progress while the instance
        // pane opens, without a second continuous spring and breathing clock.
        bool enteringInstances = _directPage?.Page == FormMain.PageType.InstanceSelect &&
            (View.IsTransitioning || _instanceSelection?.IsReading == true);
        button.SetProgress(progress, reset || enteringInstances, playing && !enteringInstances);
    }

    internal void RefreshTaskAction(bool pulse) {
        if (_taskButton is not { } action) return;
        action.RefreshVisibility();
        action.RefreshProgress();
        if (pulse && action.IsShown) action.Ripple();
    }
    internal void RefreshBackToTop() => _backButton?.RefreshVisibility();
    internal void RefreshShutdownAction() => _shutdownButton?.RefreshVisibility();
    internal bool CanGiveUp => _giveUpButton?.IsShown == true;
    internal void PulseGiveUp() => _giveUpButton?.Ripple();

    private void OnMusicOverlaySizeChanged(object sender, SizeChangedEventArgs args) => QueueExtraLift();

    private void QueueExtraLift()
    {
        if (_extraLiftQueued || _disposed) return;
        _extraLiftQueued = true;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            _extraLiftQueued = false;
            UpdateExtraLift();
        }));
    }

    /// <summary>
    /// Keeps the action stack above the player or its track list. The round music button has a fixed slot so
    /// its own appearance animation cannot change the stack's layout.
    /// </summary>
    private void UpdateExtraLift()
    {
        if (_disposed || _extraActions is not { Parent: FrameworkElement layer } actions || _music is null) return;
        double target = ExtraBaseLift;
        if (_musicButton is { IsShown: true } musicButton)
            target = musicButton.View.Height + musicButton.View.Margin.Top + musicButton.View.Margin.Bottom;
        else if (_music.IsDocked && layer.ActualHeight > 0 && View.ActualHeight > 0)
        {
            try
            {
                double obstacleTop = View.TransformToVisual(layer).Transform(new Point(0, View.ActualHeight - View.MusicDock.ActualHeight)).Y;
                if (_music.IsCardOpen && _music.Card.ActualHeight > 0) obstacleTop -= GlassLauncherView.MusicPlaylistGap + _music.Card.ActualHeight;
                target = Math.Max(ExtraBaseLift, layer.ActualHeight - obstacleTop + ExtraGap);
            }
            catch (InvalidOperationException) { }
        }
        if (Math.Abs(target - _extraLiftTarget) < .5) return;
        _extraLiftTarget = target;
        _extraLift ??= new PCLLF.Wpf.Motion.SpringMotion(actions, ExtraBaseLift, value =>
        {
            _extraLiftOffset.Y = ExtraBaseLift - value;
            UpdateToastPlacement();
        }, new PCLLF.Wpf.Motion.SpringParameters(.42, .84)) { MaxFrameSeconds = 1 / 30d };
        _extraLift.Retarget(target);
    }

    private void OnMusicOutsideClick(object sender, MouseButtonEventArgs args)
    {
        if (_music is null || args.OriginalSource is not DependencyObject source) return;
        if (Within(source, View.MusicDock) || Within(source, _music.Card) || _musicButton is { } round && Within(source, round.View)) return;
        _music.Dismiss();

        static bool Within(DependencyObject node, DependencyObject container)
        {
            for (DependencyObject? current = node; current is not null;
                 current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                if (ReferenceEquals(current, container)) return true;
            return false;
        }
    }

    private void RefreshToasts() {
        if (_toasts is null || _toasts.Children.Count == 0) return;
        _toasts.SetTheme(ModTheme.IsDarkTheme);
        _toasts.Refresh();
        UpdateToastPlacement();
    }
    internal bool ShowHint(string text, ModMain.HintType type) {
        if (_toasts is null || _disposed) return false;
        _toasts.SetTheme(ModTheme.IsDarkTheme);
        _toasts.Show(text, type switch {
            ModMain.HintType.Green => GlassToastKind.Success,
            ModMain.HintType.Red => GlassToastKind.Error,
            _ => GlassToastKind.Info
        });
        UpdateToastPlacement();
        return true;
    }

    internal bool DismissHints() {
        if (_toasts is null || _disposed) return false;
        _toasts.DismissAll();
        return true;
    }
    private void OnToastObstacleSizeChanged(object sender, SizeChangedEventArgs args) => UpdateToastPlacement();
    private void UpdateToastPlacement() {
        if (_disposed || _toasts is null || _toasts.Children.Count == 0 || !_contentLayer.IsLoaded || !View.IsLoaded ||
            _contentLayer.ActualWidth <= 0 || _contentLayer.ActualHeight <= 0) return;
        Rect obstacles = View.MusicOverlayBounds(_contentLayer);
        Include(_extraActions);
        Include(_musicButton?.View);
        _toasts.AvoidOverlays(_contentLayer.RenderSize, obstacles);

        void Include(FrameworkElement? overlay) {
            if (overlay is { IsVisible: true, ActualWidth: > 1, ActualHeight: > 1 } && _contentLayer.IsAncestorOf(overlay))
                obstacles.Union(overlay.TransformToAncestor(_contentLayer).TransformBounds(new Rect(overlay.RenderSize)));
        }
    }
}
