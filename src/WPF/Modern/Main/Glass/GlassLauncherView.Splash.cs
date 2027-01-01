// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Motion;
using WindowMotion = PCL.WindowMotion;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    // ---------- Startup splash ----------
    //
    // The window already has its final size; everything but the logo is transparent at first.
    // 1. The logo tile fades in at the window's bottom-right corner.
    // 2. It travels up the right edge to the top-right corner.
    // 3. The rail extends down from it along the right edge, then the whole rail glides left to its place; the path it
    //    sweeps becomes the body (solid frosted glass in the theme's tone).
    // 4. The large logo pops in, "PCL Living Fork" rises under it, then the loader; once the shell reports everything
    //    loaded (CompleteSplash), the splash fades into the real interface.
    // Every stage is an iOS-style spring and starts when the previous one is mostly settled; the window's visible
    // region follows the animated shapes frame by frame.

    private static readonly SpringParameters SplashRevealSpring = new(.33, .8);
    private static readonly SpringParameters SplashSlideSpring = new(.36, .84);
    // Finish the sub-pixel settling tail before the progress rail hands off to the exit pose.
    private static readonly SpringParameters SplashLogoSpring = new(.23, .75, positionTolerance: .003, velocityTolerance: .09);
    private static readonly SpringParameters SplashTextSpring = new(.26, .82);
    private static readonly SpringParameters SplashExitSpring = new(.29, 1);
    private const double SplashFillSeconds = .46;
    private const double SplashTile = 62;           // the rail header that holds the logo
    private const double SplashMaxSeconds = 6;      // never hold the interface back longer than this

    private bool _splashRequested, _splashActive, _splashReady, _splashExiting;
    private System.Diagnostics.Stopwatch _splashClock;
    private double _splashTime, _splashLastFrame = double.NaN;
    private SpringMotion _splashFade, _splashRise, _splashReveal, _splashSlide, _splashText, _splashLoader;
    private SpringValue _splashLogo, _splashExit;
    private readonly TranslateTransform _splashRailShift = new();
    // The account card glides left with the rail (it stays at the foot while the tile climbs the right edge).
    private readonly TranslateTransform _splashCardShift = new();
    private double _splashStartX, _splashStartY;
    private SolidColorBrush _splashRailTone;

    private bool _skipSplashIntro;
    /// <summary>True while the startup splash is showing.</summary>
    public bool IsSplashing => _splashActive;
    /// <summary>The splash has finished its entrance and is showing its loader.</summary>
    public bool IsSplashLoading => _splashActive && !_splashExiting && !IsSplashHeld && _splashLoader is { Value: > .85 };
    /// <summary>True from the splash request until it has finished (the native backdrop is held back meanwhile).</summary>
    public bool HoldsBackdrop => _splashRequested && !_splashActive;
    /// <summary>Raised when the splash has gone and the interface is fully shown.</summary>
    public event EventHandler SplashFinished;
    /// <summary>Raised when the splash starts drawing (its shapes now carry the native blur).</summary>
    public event EventHandler SplashStarted;

    /// <summary>Requests the startup splash; it starts when the view is loaded. Ignored with reduced motion.</summary>
    public void BeginSplash(bool skipIntro = false)
    {
        if (_disposed || _splashActive || _splashRequested) return;
        WindowMotion.Mark("start-request");
        _skipSplashIntro = skipIntro || PerformanceMode;
        if (!MotionPreferences.AllowsStartupAnimation ||
            (!_skipSplashIntro && (_state.ReduceMotion || !MotionPreferences.AllowsAnimation))) {
            WindowMotion.Mark("start-skip");
            return;
        }
        _splashReady = false;
        _splashTideShown = 0;
        _splashFigure = default;
        SplashProgress = 0;
        if (_skipSplashIntro) SplashStageText = LauncherText.Get("正在加载");
        SettleRailForWindowMotion();
        _splashRequested = true;
        // The splash uses a rectangular envelope for its moving surfaces. Only the
        // individual splash panels may paint a fallback inside that envelope.
        ShellRoot.Background = Brushes.Transparent;
        Opacity = 0; // revealed by StartSplash with the splash's own first frame
        if (IsLoaded) StartSplash();
    }

    /// <summary>Readiness lets the loading phase finish once the visible progress has filled.</summary>
    public void CompleteSplash()
    {
        if (!_splashReady) WindowMotion.Mark("ready", _splashTideShown);
        _splashReady = true;
        if (_skipSplashIntro) SplashProgress = 1;
    }

    /// <summary>Startup progress for the local instance selection and first workspace; set by the shell.</summary>
    public double SplashProgress { get; set; }

    /// <summary>The loading stage shown under the splash loader (crossfades when it changes).</summary>
    public string SplashStageText
    {
        get => _splashStageTarget;
        set
        {
            if (value == _splashStageTarget) return;
            _splashStageTarget = value ?? string.Empty;
            if (!_splashActive || !MotionPreferences.AllowsAnimation) { SplashStage.Text = _splashStageTarget; return; }
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fadeOut.Completed += (_, _) =>
            {
                SplashStage.Text = _splashStageTarget;
                SplashStage.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
            };
            SplashStage.BeginAnimation(OpacityProperty, fadeOut);
        }
    }

    private string _splashStageTarget = string.Empty;
    private global::PCL.GlassTideProgress _splashTide;
    private double _splashTideStart, _splashTideShown;
    private WindowMotion.Figure _splashFigure;

    private void StartSplash()
    {
        try { StartSplashCore(); }
        catch (Exception) { AbortSplash(); }
    }

    // Whatever goes wrong, the interface comes up as if there had been no splash.
    private void AbortSplash()
    {
        Opacity = 1;
        try { FinishSplash(); }
        catch (Exception error) { Logger.Warn(error, "恢复启动界面失败"); }
    }

    private void StartSplashCore()
    {
        if (!_splashRequested || _splashActive) return;
        UpdateLayout();
        if (NavigationSurface.ActualHeight <= 0 || BodyFrame.ActualWidth <= 0) return;
        _splashRequested = false; // only once it can actually start (layout may not be ready on the first call)
        _splashActive = true;
        _splashMotionInterrupted = false;
        _splashDeadline.Arm(Dispatcher, SplashMaxSeconds + 8, EnsureSplashCompletes, StopSplashMotion);
        SetSplashUnderlay(0);
        EnsureAppLogo();
        // A separate instance: the logo's colour is a DynamicResource, which resolves through the one element a drawing is
        // attached to — sharing the rail's instance left the large logo without a brush (invisible).
        try { SplashLogo.Source = LoadLogoSource(); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or NotSupportedException) { SplashLogo.Source = AppLogoImage.Source; }
        SplashLayer.Visibility = Visibility.Visible;
        SplashLayer.Opacity = 1;
        SplashGlass.Opacity = 1;
        SplashStatusContent.Opacity = 1;
        BeginSplashDecor();
        // The travelling rail carries only the logo. Its navigation items arrive with the interface.
        foreach (UIElement item in RailItems) item.Opacity = 0;
        // Start: the rail stands against the body's right edge, its tile at the bottom.
        Point railAt = NavigationSurface.TranslatePoint(new Point(0, 0), this);
        Point bodyRight = BodyFrame.TranslatePoint(new Point(BodyFrame.ActualWidth, 0), this);
        _splashStartX = bodyRight.X - NavigationSurface.ActualWidth - railAt.X;
        _splashStartY = NavigationSurface.ActualHeight - SplashTile;
        NavigationSurface.RenderTransform = _splashRailShift;
        NavigationSurface.IsHitTestVisible = false;
        // Cache the travelling rail's tint while the native blur follows its moving region underneath.
        NavigationSurface.SetResourceReference(Border.BackgroundProperty, "GlassSplashBrush");
        NavigationSurface.CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = true };
        CancelAccountCardShuffle();
        ApplySplashAccount(0);
        // The account card appears with the tile, as the foot of the column at the bottom right: the tile climbs away
        // from it, the rail unrolls back down to it, and the two glide left together. It wears the rail's splash tone.
        AccountCardSurface.Opacity = 0;
        AccountCardSurface.IsHitTestVisible = false;
        AccountCardSurface.RenderTransform = _splashCardShift;
        AccountCardSurface.SetResourceReference(Border.BackgroundProperty, "GlassSplashBrush");
        RegionsChanged?.Invoke(this, EventArgs.Empty);
        WindowControlsSurface.Opacity = 0;
        // Every spring advances at most one 40 fps step per rendered frame, so a busy startup pauses the splash
        // instead of letting its first stages run out unseen.
        // SplashFrame commits visuals once. Each spring only advances its own state.
        // Skipping window motion leaves the logo's own loading animation intact.
        double entered = _skipSplashIntro ? 1 : 0;
        _splashFade = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashRise = new SpringMotion(this, entered, static _ => { }, SplashSlideSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashReveal = new SpringMotion(this, entered, static _ => { }, SplashRevealSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashSlide = new SpringMotion(this, entered, static _ => { }, SplashSlideSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashLogo = new SpringValue(0, SplashLogoSpring);
        _splashText = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashLoader = new SpringMotion(this, entered, static _ => { }, SplashTextSpring) { MaxFrameSeconds = TransitionFrameCap };
        _splashExit = new SpringValue(0, SplashExitSpring);
        SplashLoader.IsActive = _skipSplashIntro;
        _splashClock = System.Diagnostics.Stopwatch.StartNew();
        _splashTime = 0; _splashLastFrame = double.NaN;
        ApplySplash();
        Opacity = 1;
        WindowMotion.Mark("start-visible");
        SplashStarted?.Invoke(this, EventArgs.Empty);
        if (_disposed || !_splashActive) return;
        if (!_skipSplashIntro) RollStartupGlitch();
        CompositionTarget.Rendering += OnSplashFrame;
    }

    private bool _splashMotionInterrupted;
    private void StopSplashMotion() {
        if (_disposed || !_splashActive) return;
        if (IsSplashHeld) {
            // Leave the first-run guide interactive until the user completes it.
            _splashMotionInterrupted = true;
        } else AbortSplash();
    }

    private bool _preparingPack;
    private SpringMotion _packSplit;
    internal void SetPackPreparation(bool active, FrameworkElement tasks)
    {
        if (_preparingPack == active && ReferenceEquals(SplashPackTasks.Content, tasks)) return;
        _preparingPack = active;
        SplashPackTasks.Content = tasks;
        SplashPackPanel.Visibility = tasks == null ? Visibility.Collapsed : Visibility.Visible;
        if (_packSplit == null) {
            _packSplit = new SpringMotion(this, 0, ApplyPackSplit, MotionTokens.Reveal);
            SplashLayer.SizeChanged += (_, _) => ApplyPackSplit(_packSplit.Value);
        }
        _packSplit.Retarget(tasks == null ? 0 : 1, ShouldSnapMotion || !_splashActive);
    }

    private void ApplyPackSplit(double value)
    {
        double progress = Math.Clamp(value, 0, 1);
        SplashPackShift.X = -SplashLayer.ActualWidth * .29 * progress;
        SplashPackPanel.Opacity = Math.Clamp((progress - .4) / .6, 0, 1);
    }

    private void EnsureSplashCompletes() {
        if (!_splashActive || _disposed || IsSplashHeld || _preparingPack) return;
        WindowMotion.Mark("start-timeout", _splashTideShown);
        AbortSplash();
    }

    private void OnSplashFrame(object sender, EventArgs args)
    {
        if (_disposed || !_splashActive) return;
        long start = WindowMotion.Begin();
        try { SplashFrame(_splashClock.Elapsed.TotalSeconds); }
        catch (Exception error) {
            Logger.Warn(error, "恢复启动加载画面");
            AbortSplash();
        } finally { WindowMotion.Mark("start-frame", _splashTideShown, start); }
    }

    private void SplashFrame(double now)
    {
        // Keep the rail and logo on one frame clock even when window motion is skipped.
        // The safety deadline below still uses real elapsed time.
        double frameStep = WindowMotion.Step(now, ref _splashLastFrame);
        _splashTime += frameStep;
        double t = _splashTime;
        if (t > .04 && _splashFade.Target < 1) _splashFade.Retarget(1);
        if (_splashFade.Value > .55 && _splashRise.Target < 1) _splashRise.Retarget(1);
        if (_splashRise.Value > .67 && _splashReveal.Target < 1) _splashReveal.Retarget(1);
        if (_splashReveal.Value > .67 && _splashSlide.Target < 1) _splashSlide.Retarget(1);
        if (_splashSlide.Value > .65 && _splashLogo.Target < 1) _splashLogo.Retarget(1);
        // Advance with the existing loading frames, including when ordinary UI motion is suppressed.
        if (!_splashLogo.IsAtRest && frameStep > 0) _splashLogo.Advance(frameStep);
        if (_splashExiting && frameStep > 0) _splashExit.Advance(frameStep);
        if (_splashLogo.Value > .55 && _splashText.Target < 1) _splashText.Retarget(1);
        if (_splashText.Value > .6 && _splashLoader.Target < 1) { _splashLoader.Retarget(1); SplashLoader.IsActive = true; }
        // While loading, the resting rail fills with water up to the load progress, its percentage written across it.
        if (_splashLoader.Value > .5 && !_splashExiting)
        {
            if (_splashTide is null)
            {
                NavigationSurface.CacheMode = null; // the rail is at rest now; the water animates inside it
                // The water fills the whole rail (behind the logo); the figure stands on its side in the rail's middle.
                _splashTide = new global::PCL.GlassTideProgress(NavigationSurface.CornerRadius.TopLeft) { IsHitTestVisible = false, PosterFigure = true };
                Grid.SetRow(_splashTide, 0); Grid.SetRowSpan(_splashTide, 3);
                NavigationRailContent.Children.Insert(0, _splashTide);
                _splashTideStart = t;
                _splashTide.Update(true, 0, string.Empty); // the water starts empty
            }
            // Cap only the initial fill. Slow readiness can catch up immediately.
            _splashTideShown = Math.Min(Math.Clamp(SplashProgress, 0, 1), (t - _splashTideStart) / SplashFillSeconds);
            if (_splashFigure.Changed(_splashTideShown, t)) {
                long figure = WindowMotion.Begin();
                _splashTide.Update(true, _splashTideShown, string.Empty);
                WindowMotion.Mark("figure", _splashTideShown, figure);
            }
        }
        bool entered = _splashLoader.Value > .85;
        bool filled = _splashTideShown >= .995; // the rail's water shows the interface is ready
        // The first-run guide may hold the splash here and show its pages on it (see GlassLauncherView.Onboarding).
        if (!_preparingPack && !_splashExiting && (entered && _splashReady && filled || now > SplashMaxSeconds + 4) && !HoldSplash())
        {
            // Only the window entrance is optional. The loading scene always hands off to the workspace.
            _splashExiting = true;
            WindowMotion.Mark("start-handoff", _splashTideShown);
            _splashTide?.Update(true, 1, string.Empty);
            // The rail is at rest from here on: render it live again before the tone starts changing.
            NavigationSurface.CacheMode = null;
            if (SplashGlass.Background is SolidColorBrush tone)
                NavigationSurface.Background = AccountCardSurface.Background = _splashRailTone = new SolidColorBrush(tone.Color);
            _splashExit.Retarget(1);
        }
        // Halfway through loading (the rail's percentage), the startup glitch (when rolled) breaks in over the splash.
        if (!_skipSplashIntro && _splashTideShown >= .5) PlayStartupGlitch();
        if (_splashExiting && _splashExit.Value > .995) { FinishSplash(); return; }
        ApplySplash();
    }

    private void ApplySplash()
    {
        if (!_splashActive || _splashFade is null || _splashRise is null || _splashReveal is null || _splashSlide is null || _splashLogo is null ||
            _splashText is null || _splashLoader is null || _splashExit is null) return;
        double reveal = _splashReveal.Value, slide = _splashSlide.Value;
        // Stages 1-2: the tile fades in at the bottom-right and travels up the right edge.
        NavigationSurface.Opacity = Math.Clamp(_splashFade.Value, 0, 1);
        _splashRailShift.Y = _splashStartY * (1 - _splashRise.Value);
        // Stage 3: the rail extends down from the tile, then glides left.
        double height = NavigationSurface.ActualHeight;
        double visible = SplashTile + (height - SplashTile) * Math.Clamp(reveal, 0, 1.04);
        _splashRailShift.X = _splashStartX * (1 - slide);
        _splashCardShift.X = _splashRailShift.X;
        AccountCardSurface.Opacity = NavigationSurface.Opacity;
        NavigationSurface.Clip = new RectangleGeometry(new Rect(0, 0, NavigationSurface.ActualWidth, Math.Min(height, Math.Max(SplashTile, visible))),
            NavigationSurface.CornerRadius.TopLeft, NavigationSurface.CornerRadius.TopLeft);
        // Stage 2: the body unfolds to the right of the moving rail, growing to its full width as the rail arrives.
        Rect body = SplashBodyRect();
        if (body.Width <= 0) BodyFrame.Clip = Geometry.Empty;
        else
        {
            Geometry revealed = new RectangleGeometry(body, BodyFrame.CornerRadius.TopLeft, BodyFrame.CornerRadius.TopLeft);
            if (_controlsCutout is { } notch && body.IntersectsWith(notch.Rect))
                revealed = new CombinedGeometry(GeometryCombineMode.Exclude, revealed, new RectangleGeometry(notch.Rect, notch.Radius, notch.Radius));
            BodyFrame.Clip = revealed;
        }
        // The existing exit spring drives both the logo's depth pose and the staggered workspace reveal.
        double exit = Math.Clamp(_splashExit.Value, 0, 1);
        double logoDepth = SplashSegment(exit, 0, .72);
        double workspace = SplashSegment(exit, .50, 1);
        if (_splashExiting) ApplySplashAccount(workspace);
        double logo = _splashLogo.Value;
        UiEffects.MotionOpacity(SplashLogo, Math.Clamp(logo * 1.4, 0, 1) * (1 - SplashSegment(exit, .10, .72)));
        SplashLogoScale.ScaleX = SplashLogoScale.ScaleY = (.6 + .4 * logo) * (1 + .68 * logoDepth);
        SplashStatusContent.Opacity = 1 - SplashSegment(exit, 0, .48);
        double text = _splashText.Value;
        SplashTitle.Opacity = Math.Clamp(text, 0, 1);
        SplashTitleShift.Y = 14 * (1 - text);
        SplashLoader.Opacity = Math.Clamp(_splashLoader.Value, 0, 1);
        if (SplashStage.HasAnimatedProperties == false) SplashStage.Opacity = Math.Clamp(_splashLoader.Value, 0, 1);
        // The loader gives way first. As the enlarged logo disappears, reveal the workspace in place.
        SplashGlass.Opacity = 1 - workspace;
        SetSplashUnderlay(workspace);
        // The rail's tone glides from the splash glass to its own chrome while the splash leaves, so restoring the
        // chrome resource at the end changes nothing visible (an abrupt swap read as a flash of the blur).
        if (_splashRailTone is not null && SplashGlass.Background is SolidColorBrush from && TryFindResource("GlassChromeBrush") is SolidColorBrush to)
            _splashRailTone.Color = LerpColor(from.Color, to.Color, workspace);
        WindowControlsSurface.Opacity = _skipSplashIntro ? 1 : Math.Clamp(logo, 0, 1);
        ApplySplashDecor();
        IReadOnlyList<GlassWindowRegion> blur = SplashBackdropRegions();
        if (!blur.SequenceEqual(_lastSplashBackdrop)) { _lastSplashBackdrop = blur; RegionsChanged?.Invoke(this, EventArgs.Empty); }
    }

    private static double SplashSegment(double progress, double start, double end) => Math.Clamp((progress - start) / (end - start), 0, 1);

    private void ApplySplashAccount(double progress)
    {
        AccountAvatarContent.Opacity = progress;
        SplashAccountLoader.Opacity = 1 - progress;
        bool loading = progress < 1;
        if (SplashAccountLoader.IsActive == loading) return;
        SplashAccountLoader.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        SplashAccountLoader.IsActive = loading;
    }

    private void SetSplashUnderlay(double opacity)
    {
        ApplicationBackdrop.Opacity = opacity;
        UiEffects.MotionOpacity(WorkspaceContentLayer, opacity, .45);
        WorkspaceContentLayer.IsHitTestVisible = opacity >= 1;
    }

    // The body's revealed part, in BodyFrame coordinates: the path the rail has swept, from its right edge to the
    // body's right edge.
    private Rect SplashBodyRect()
    {
        if (_splashSlide is null || _splashSlide.Value <= .001) return Rect.Empty;
        double railRight = NavigationSurface.TranslatePoint(new Point(NavigationSurface.ActualWidth, 0), BodyFrame).X;
        double left = Math.Clamp(railRight, 0, BodyFrame.ActualWidth);
        double width = BodyFrame.ActualWidth - left;
        return width <= 1 ? Rect.Empty : new Rect(left, 0, width, BodyFrame.ActualHeight);
    }

    private IReadOnlyList<GlassWindowRegion> SplashBackdropRegions()
    {
        var regions = new List<GlassWindowRegion>(2);
        double fade = _splashFade is null ? 0 : Math.Clamp(_splashFade.Value, 0, 1);
        if (fade > .001 && NavigationSurface.Clip is RectangleGeometry rail && !rail.Rect.IsEmpty)
            regions.Add(new GlassWindowRegion(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect), NavigationSurface.CornerRadius.TopLeft, fade));
        Rect body = SplashBodyRect();
        if (!body.IsEmpty && body.Width > 1 && WallpaperImage.Source is null)
            regions.Add(new GlassWindowRegion(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft));
        // Window buttons: their blur fades in with them, together with the loading screen.
        double buttons = _skipSplashIntro ? 1 : _splashLogo is null ? 0 : Math.Clamp(_splashLogo.Value, 0, 1);
        if (buttons > .001 && WindowControlsSurface.ActualWidth > 0)
            regions.Add(new GlassWindowRegion(WindowControlsSurface.TransformToAncestor(this).TransformBounds(new Rect(WindowControlsSurface.RenderSize)),
                WindowControlsChrome.CornerRadius.TopLeft, buttons));
        // The account card has its own blur from the first frame, moving with it (last, as after the splash).
        if (fade > .001 && AccountCardSurface.ActualWidth > 0 && AccountCardSurface.ActualHeight > 0)
            regions.Add(new GlassWindowRegion(AccountCardSurface.TransformToAncestor(this).TransformBounds(new Rect(AccountCardSurface.RenderSize)),
                AccountCardSurface.CornerRadius.TopLeft, fade));
        return regions;
    }

    private IReadOnlyList<GlassWindowRegion> _lastSplashBackdrop = Array.Empty<GlassWindowRegion>();

    private IReadOnlyList<GlassWindowRegion> SplashRegions()
    {
        var regions = new List<GlassWindowRegion>(2);
        if (NavigationSurface.Clip is RectangleGeometry rail && !rail.Rect.IsEmpty)
            regions.Add(new GlassWindowRegion(NavigationSurface.TransformToAncestor(this).TransformBounds(rail.Rect), NavigationSurface.CornerRadius.TopLeft));
        Rect body = SplashBodyRect();
        if (!body.IsEmpty && body.Width > 1)
            regions.Add(new GlassWindowRegion(BodyFrame.TransformToAncestor(this).TransformBounds(body), BodyFrame.CornerRadius.TopLeft));
        if (_splashExiting)
            regions.Add(new GlassWindowRegion(WindowControlsSurface.TransformToAncestor(this).TransformBounds(new Rect(WindowControlsSurface.RenderSize)), WindowControlsChrome.CornerRadius.TopLeft));
        return regions;
    }

    private void StopSplashFrames()
    {
        _splashDeadline.Stop();
        CompositionTarget.Rendering -= OnSplashFrame;
    }

    private void FinishSplash()
    {
        StopSplashFrames();
        if (!_splashRequested && !_splashActive && SplashLayer.Visibility != Visibility.Visible) return;
        _splashRequested = _splashActive = _splashExiting = false;
        SetPackPreparation(false, null);
        UiEffects.EndMotion(SplashLogo, 0);
        _splashRailTone = null;
        SplashLayer.Visibility = Visibility.Collapsed;
        SetSplashUnderlay(1);
        ApplySplashAccount(1);
        try {
            foreach (SpringMotion motion in new[] { _splashFade, _splashRise, _splashReveal, _splashSlide, _splashText, _splashLoader }) motion?.Dispose();
            NavigationSurface.Opacity = 1;
            SplashLoader.IsActive = false;
            NavigationSurface.ClearValue(UIElement.ClipProperty);
            NavigationSurface.CacheMode = null;
            NavigationSurface.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
            NavigationSurface.RenderTransform = Transform.Identity;
            NavigationSurface.IsHitTestVisible = true;
            AccountCardSurface.Opacity = 1;
            AccountCardSurface.SetResourceReference(Border.BackgroundProperty, "GlassChromeBrush");
            AccountCardSurface.IsHitTestVisible = true;
            AccountCardSurface.RenderTransform = Transform.Identity;
            _splashCardShift.X = 0;
            WindowControlsSurface.Opacity = 1;
            if (_splashTide is global::PCL.GlassTideProgress tide)
            {
                _splashTide = null;
                tide.Update(false, 1, string.Empty);
                if (_skipSplashIntro) NavigationRailContent.Children.Remove(tide);
                else {
                    var removal = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    removal.Tick += (_, _) => { removal.Stop(); NavigationRailContent.Children.Remove(tide); };
                    removal.Start();
                }
            }
            EndSplashDecor();
            RevealRailItems();
            BodyFrame.Clip = null;
            _lastBodyClipKey = null; // let the window-controls cutout rebuild the body clip
            SyncSurfaceRegions();
            ShellRoot.SetResourceReference(Panel.BackgroundProperty, "GlassWindowBrush");
            RegionsChanged?.Invoke(this, EventArgs.Empty);
        } finally {
            _skipSplashIntro = false;
            WindowMotion.Mark("start-finish", 1);
            SplashFinished?.Invoke(this, EventArgs.Empty);
            PlayStartupGlitch();
        }
    }

    // Easter egg: now and then (about one start in four) the window glitches halfway through the loading splash, or during the
    // closing animation. A window that glitched on the way in is much more likely to glitch on the way out. Never with reduced motion.
    // It only draws over the interface: loading and closing go on underneath at their usual pace.
    private const double StartupGlitchChance = .23, CloseGlitchChance = .23, CloseGlitchChanceAfterStartup = .42;
    private static bool s_glitchedAtStartup;
    private PCL.GlassWindowGlitch _glitch;
    private PCL.GlassWindowGlitch Glitch => _glitch ??= new PCL.GlassWindowGlitch(ShellRoot, WorkspaceGrid);
    private bool GlitchAllowed => MotionPreferences.AllowsAnimation && !_state.ReduceMotion && IsLoaded && IsVisible;

    private static bool RollGlitch(double chance, string moment)
    {
#if DEBUG
        // PCL_GLITCH=start|close|both forces the effect in development builds.
        string forced = Environment.GetEnvironmentVariable("PCL_GLITCH");
        if (!string.IsNullOrEmpty(forced)) return forced == "both" || forced == moment;
#endif
        return Random.Shared.NextDouble() < chance;
    }

    private void RollStartupGlitch()
    {
        try
        {
            if (!GlitchAllowed || !RollGlitch(StartupGlitchChance, "start")) return;
            s_glitchedAtStartup = true;
            // Decided now, played when loading reaches 50 % (see SplashFrame).
            _startupGlitchPending = true;
        }
        catch (Exception) { }
    }

    private bool _startupGlitchPending;

    private void PlayStartupGlitch()
    {
        if (!_startupGlitchPending) return;
        _startupGlitchPending = false;
        try { if (GlitchAllowed && !IsClosing) Glitch.Play(TimeSpan.FromMilliseconds(700)); }
        catch (Exception) { }
    }

    // The rail's own items, top to bottom: page icons, the selection box and the collapse toggle.
    // The account card is its own surface with its own entrance (it settles in as the splash rail arrives) and exit.
    private FrameworkElement[] RailItems => new FrameworkElement[] { NavLaunch, NavDownload, NavFavorites, NavLink, NavSettings, NavOther, NavSelectionPresentation, RailPackMode, RailToggleButton };

    // One after another from the top, each settles from slightly in front of the rail (larger, transparent) to its
    // place on an iOS-like spring; elements that already carry their own transform only fade.
    private void RevealRailItems()
    {
        FrameworkElement[] items = RailItems;
        if (_skipSplashIntro || !MotionPreferences.AllowsAnimation) { foreach (UIElement item in items) item.Opacity = 1; return; }
        for (int index = 0; index < items.Length; index++)
        {
            FrameworkElement item = items[index];
            bool scalable = item.RenderTransform is null || item.RenderTransform == Transform.Identity;
            ScaleTransform? depth = null;
            if (scalable)
            {
                depth = new ScaleTransform(1.25, 1.25);
                item.RenderTransformOrigin = new Point(.5, .5);
                item.RenderTransform = depth;
            }
            SpringMotion? motion = null;
            motion = new SpringMotion(item, 0, value =>
            {
                item.Opacity = Math.Clamp(value * 1.2, 0, 1);
                if (depth is not null) depth.ScaleX = depth.ScaleY = 1.25 - .25 * value;
                if (Math.Abs(value - 1) < .002 && motion is { IsRunning: false })
                {
                    if (depth is not null && ReferenceEquals(item.RenderTransform, depth)) item.RenderTransform = Transform.Identity;
                    motion.Dispose();
                }
            }, new SpringParameters(.46, .8));
            var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120 + 55 * index) };
            delay.Tick += (_, _) => { delay.Stop(); motion.Retarget(1); };
            delay.Start();
        }
    }
}
