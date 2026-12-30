// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using PCLLF.Wpf.Motion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private readonly SpringMotion _expansionMotion;
    private readonly SpringMotion _homeMotion;
    private readonly SpringMotion _optionsMotion;
    private bool _expanded;
    private double _homeProgress = 1;
    private ImageSource _fallbackInstanceIcon;

    private TranslateTransform _aprilPosition;
    private ScaleTransform _aprilScale;
    internal Button AprilLaunchButton => LaunchButton;
    internal TranslateTransform AprilPosition { get { EnsureAprilTransform(); return _aprilPosition; } }
    internal ScaleTransform AprilScale { get { EnsureAprilTransform(); return _aprilScale; } }

    private void EnsureAprilTransform()
    {
        if (_aprilPosition is not null) return;
        _aprilPosition = new TranslateTransform();
        _aprilScale = new ScaleTransform(1, 1);
        LaunchButton.RenderTransformOrigin = new Point(.5, .5);
        LaunchButton.RenderTransform = new TransformGroup { Children = { _aprilScale, _aprilPosition } };
    }

    private void ApplyLaunchState(GlassLauncherViewState state, bool optionsAvailabilityChanged)
    {
        InstanceImage.Source = state.InstanceIcon ?? GetFallbackInstanceIcon();
        InstanceImage.Visibility = Visibility.Visible;
        InstanceNameText.Text = string.IsNullOrWhiteSpace(state.InstanceName) ? LauncherText.Get("选择实例") : state.InstanceName;
        InstanceNameText.ToolTip = InstanceNameText.Text;
        InstanceDescriptionText.Text = state.InstanceDescription ?? string.Empty;
        InstanceDescriptionText.Visibility = state.IsLaunching || string.IsNullOrWhiteSpace(state.InstanceDescription) ? Visibility.Collapsed : Visibility.Visible;
        InstanceSettingsButton.IsEnabled = state.HasInstance && !state.IsLaunching;
        SelectInstanceButton.IsEnabled = !state.IsLaunching;
        LaunchButton.IsEnabled = state.IsLaunching || state.CanLaunch;
        LaunchButtonText.Text = state.IsLaunching ? LauncherText.Get("取消启动") : string.IsNullOrWhiteSpace(state.LaunchText) ? LauncherText.Get("启动游戏") : state.LaunchText;
        LaunchGlyph.Data = state.IsLaunching ? StopGlyph : (Geometry)Resources["IconPlay"];
        AutomationProperties.SetName(LaunchButton, LaunchButtonText.Text);
        ApplyLaunchProgress();
        ExpandButton.IsEnabled = state.LaunchOptionsAvailable;
        // Recomputed on every state change: it used to update only when option availability animated, so leaving and
        // re-entering the home page could keep the plus non-interactive although it was shown as available.
        ExpandButtonContainer.IsHitTestVisible = state.IsHome && state.LaunchOptionsAvailable;
        if (optionsAvailabilityChanged)
        {
            _expansionMotion.Retarget(_expanded && state.LaunchOptionsAvailable ? 1 : 0, ShouldSnapMotion);
            _optionsMotion.Retarget(state.LaunchOptionsAvailable ? 1 : 0, ShouldSnapMotion);
        }

        ToggleFeedback.SetReduceMotion(DependencyCheckBox, state.ReduceMotion);
        ToggleFeedback.SetReduceMotion(AutoFillCheckBox, state.ReduceMotion);
        ToggleFeedback.SetReduceMotion(LaunchLogCheckBox, state.ReduceMotion);
        DependencyCheckBox.IsChecked = state.DependencyCheckEnabled;
        AutoFillCheckBox.IsChecked = state.AutoFillEnabled;
        LaunchLogCheckBox.IsChecked = state.ShowLaunchLog;
    }

    private void ApplyRecentWorldState(GlassLauncherViewState state)
    {
        RecentWorldButton.Visibility = state.RecentWorldAvailable ? Visibility.Visible : Visibility.Collapsed;
        RecentWorldButton.IsEnabled = state.RecentWorldAvailable && state.CanLaunch && !state.IsLaunching;
        // Without a recent world the row simply disappears instead of showing an empty placeholder under the launch button.
        NoRecentWorldText.Visibility = Visibility.Collapsed;
        RecentWorldCard.Visibility = state.RecentWorldAvailable ? Visibility.Visible : Visibility.Collapsed;
        RecentWorldButton.ToolTip = string.IsNullOrWhiteSpace(state.RecentWorldDetail) ? LauncherText.Get("继续游玩") : state.RecentWorldDetail;
        RecentWorldNameText.Text = state.RecentWorldName ?? string.Empty;
        RecentWorldDetailText.Text = string.IsNullOrWhiteSpace(state.RecentWorldDetail) ? LauncherText.Get("继续游玩") : LauncherText.Get("继续游玩 · ") + state.RecentWorldDetail;
        RecentWorldImage.Source = state.RecentWorldIcon;
        WorldFallbackGlyph.Visibility = state.RecentWorldIcon is null ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(RecentWorldButton, LauncherText.Get("继续游玩：") + (state.RecentWorldName ?? string.Empty));
    }

    internal bool ShowsLaunchProgress => _state.IsHome && _state.IsLaunching;

    internal void UpdateLaunchProgress(double? progress, string stage)
    {
        if (!ShowsLaunchProgress || _state.LaunchProgress == progress && _state.LaunchStatus == stage) return;
        bool layoutChanged = string.IsNullOrWhiteSpace(stage) != string.IsNullOrWhiteSpace(_state.LaunchStatus);
        _state = _state with { LaunchProgress = progress, LaunchStatus = stage };
        ApplyLaunchProgress();
        if (layoutChanged) ScheduleLayout();
    }

    private LinearGradientBrush _launchFill;
    private void ApplyLaunchProgress()
    {
        string stage = _state.LaunchStatus ?? string.Empty;
        LaunchStatusText.Text = stage;
        LaunchStatusText.Visibility = _state.IsLaunching && !string.IsNullOrWhiteSpace(stage) ? Visibility.Visible : Visibility.Collapsed;
        if (ShowsLaunchProgress) EnsureLaunchTide();
        _launchTide?.Update(ShowsLaunchProgress, _state.LaunchProgress, string.IsNullOrWhiteSpace(stage) ? LauncherText.Get("正在启动游戏") : stage);
        LaunchProgressBar.Visibility = Visibility.Collapsed;
        double progress = Math.Clamp(_state.LaunchProgress ?? 0, 0, 1);
        LaunchProgressBar.Value = progress;
        if (!_state.IsLaunching || !_state.LaunchProgress.HasValue || TryFindResource("GlassAccentBrush") is not SolidColorBrush accent)
        {
            LaunchButton.ClearValue(BackgroundProperty);
            return;
        }
        if (_launchFill is null || _launchFill.IsFrozen || _launchFill.GradientStops[0].Color != accent.Color)
        {
            Color dim = Color.FromArgb((byte)(accent.Color.A * .55), accent.Color.R, accent.Color.G, accent.Color.B);
            _launchFill = new LinearGradientBrush(new GradientStopCollection {
                new(accent.Color, 0), new(accent.Color, progress), new(dim, progress), new(dim, 1)
            }, new Point(0, .5), new Point(1, .5));
        }
        _launchFill.GradientStops[1].Offset = _launchFill.GradientStops[2].Offset = progress;
        if (!ReferenceEquals(LaunchButton.Background, _launchFill)) LaunchButton.Background = _launchFill;
    }

    private global::PCL.GlassTideProgress _launchTide;

    private global::PCL.GlassTideProgress EnsureLaunchTide()
    {
        if (_launchTide is not null) return _launchTide;
        _launchTide = new global::PCL.GlassTideProgress(11, LauncherText.Get("终止启动")) { Margin = new Thickness(-12, 0, -12, 0), Covers = InstanceCenter };
        _launchTide.StopRequested += (_, _) => { if (_state.IsLaunching) CancelRequested?.Invoke(this, EventArgs.Empty); };
        if (SecondarySurface.Child is Grid card)
        {
            Grid.SetRowSpan(_launchTide, Math.Max(1, card.RowDefinitions.Count));
            Panel.SetZIndex(_launchTide, 3);
            card.Children.Add(_launchTide);
        }
        return _launchTide;
    }

    private ImageSource GetFallbackInstanceIcon()
    {
        if (_fallbackInstanceIcon != null) return _fallbackInstanceIcon;
        try
        {
            var image = new BitmapImage(new Uri("pack://application:,,,/PCLLF.Modern;component/Images/Blocks/Grass.png", UriKind.Absolute));
            if (image.CanFreeze) image.Freeze();
            _fallbackInstanceIcon = image;
        }
        catch (Exception exception) when (exception is System.IO.IOException or InvalidOperationException or NotSupportedException)
        {
            // An isolated preview can omit the main app resources. The adapter supplies real icons at runtime.
        }
        return _fallbackInstanceIcon;
    }

    private void ApplyExpansion(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        PrimaryTranslation.X = 0;
        ExpandTranslation.X = 0;
        // Drops down from the panel header.
        AuxiliaryTranslation.X = 0;
        AuxiliaryTranslation.Y = -MotionTokens.AuxiliaryTravel * (1 - p);
        // The outgoing sidebar owns the card until it finishes fading and swaps to the destination.
        bool home = _shownSidebar.Home;
        bool available = _expanded && _state.LaunchOptionsAvailable;
        AuxiliaryCards.Opacity = home ? p : 0;
        ExpandRotation.Angle = p * 45;
        AuxiliaryCards.IsHitTestVisible = home && _state.IsHome && available && p > MotionTokens.VisibilityThreshold;
        AuxiliaryCards.Visibility = home && (available || p >= MotionTokens.VisibilityThreshold) ? Visibility.Visible : Visibility.Hidden;
        MakeRoomForOptions(home ? p : 0);
    }

    /// <summary>
    /// The startup options drop down over the top of the centred instance block. As they open, the block moves down
    /// just enough to clear them; if the panel has too little height below, the rest is taken by scaling the block down
    /// (anchored at its bottom), so the two never overlap.
    /// </summary>
    private void MakeRoomForOptions(double p)
    {
        PrimaryScale.ScaleX = PrimaryScale.ScaleY = 1;
        PrimaryTranslation.Y = 0;
        double height = PrimaryCard.ActualHeight, options = AuxiliaryCards.ActualHeight;
        if (p <= 0 || height <= 0 || options <= 0) return;
        Rect slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(PrimaryCard);
        if (slot.Height <= 0) return;
        const double gap = 14;
        double top = slot.Top + (slot.Height - height) / 2;
        double needed = slot.Top + AuxiliaryCards.Margin.Top + options + gap - top;
        if (needed <= 0) return;
        double below = Math.Max(0, slot.Bottom - (top + height));
        double shift = Math.Min(needed, below);
        double scale = Math.Clamp((height - (needed - shift)) / height, .55, 1);
        PrimaryCard.RenderTransformOrigin = new Point(.5, 1);
        PrimaryScale.ScaleX = PrimaryScale.ScaleY = 1 - (1 - scale) * p;
        PrimaryTranslation.Y = shift * p;
    }

    private void ApplyHomeTransition(double value)
    {
        _homeProgress = Math.Clamp(value, 0, 1);
        // The right-hand home content fades independently of the sidebar's section transition.
        double homeOpacity = _state.IsHome ? Math.Clamp(_homeProgress / .6, 0, 1) : Math.Clamp((_homeProgress - .5) / .5, 0, 1);
        HomePanel.Opacity = homeOpacity;
        HomeTranslation.X = 0;
        HomePanel.Visibility = _state.IsHome || _homeProgress > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Hidden;
        HomePanel.IsHitTestVisible = _state.IsHome;
        ApplyExpansion(_expansionMotion?.Value ?? 0);
    }

    private void ApplyOptionsAvailability(double value)
    {
        double p = Math.Clamp(value, 0, 1);
        ExpandButtonContainer.Opacity = p;
        ExpandAvailabilityScale.ScaleX = ExpandAvailabilityScale.ScaleY = 1;
        ExpandButton.Visibility = _state.LaunchOptionsAvailable || p > MotionTokens.VisibilityThreshold ? Visibility.Visible : Visibility.Hidden;
        ExpandButtonContainer.IsHitTestVisible = _state.IsHome && _state.LaunchOptionsAvailable;
    }

    private void ArrangeHomeDeck()
    {
        if (HomeDeck.ActualWidth <= 0) return;
        bool compact = IsCompactViewport;
        PrimaryCard.Width = double.NaN;
        PrimaryCard.Height = double.NaN;
        InstanceImage.Width = InstanceImage.Height = 64;
        InstanceNameText.FontSize = 18;
        InstanceCenter.Margin = new Thickness(0);
        LaunchButton.Width = compact ? 180 : 190;
        LaunchButton.Height = 48;
        LaunchButton.Margin = new Thickness(0, 22, 0, 0);
        AuxiliaryCards.Width = compact ? 244 : 272;
        bool shortWindow = ActualHeight < 540;
        LaunchOptionsHeading.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        DependencyCard.Padding = new Thickness(14, shortWindow ? 7 : 10, 14, shortWindow ? 7 : 10);
        DependencyCheckBox.MinHeight = AutoFillCheckBox.MinHeight = LaunchLogCheckBox.MinHeight = shortWindow ? 28 : 36;
        ApplyExpansion(_expansionMotion.Value);
    }

    private void OnLaunchCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_expansionMotion.Value > 0 && _shownSidebar.Home) MakeRoomForOptions(_expansionMotion.Value);
    }

    // Hover drifts the world image closer, lifts the shade a little and grows the play button.
    private void SetRecentWorldHover(bool hover)
    {
        bool animate = MotionPreferences.AllowsAnimation && RecentWorldButton.IsEnabled;
        void To(Animatable target, DependencyProperty property, double value, double seconds)
        {
            if (!animate) { target.BeginAnimation(property, null); target.SetValue(property, value); return; }
            target.BeginAnimation(property, new System.Windows.Media.Animation.DoubleAnimation(value, TimeSpan.FromSeconds(seconds)) {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }
        void Fade(UIElement target, double value, double seconds)
        {
            if (!animate) { target.BeginAnimation(UIElement.OpacityProperty, null); target.Opacity = value; return; }
            target.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(value, TimeSpan.FromSeconds(seconds)) {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }
        bool active = hover && RecentWorldButton.IsEnabled;
        To(RecentWorldImageScale, ScaleTransform.ScaleXProperty, active ? 1.06 : 1, .6);
        To(RecentWorldImageScale, ScaleTransform.ScaleYProperty, active ? 1.06 : 1, .6);
        Fade(RecentWorldScrim, active ? .82 : 1, .25);
        To(RecentWorldPlayScale, ScaleTransform.ScaleXProperty, active ? 1.05 : 1, .2);
        To(RecentWorldPlayScale, ScaleTransform.ScaleYProperty, active ? 1.05 : 1, .2);
        RecentWorldPlay.Background = new SolidColorBrush(active ? Colors.White : Color.FromArgb(0xF2, 255, 255, 255));
    }
}
