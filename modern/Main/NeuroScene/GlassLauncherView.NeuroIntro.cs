// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using PCL;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    internal bool CompanionLaunchActive => _state.IsLaunching;
    NeuroIntroVisual? _neuroIntro;
    internal bool RevealingWorkspace => _neuroIntro?.Phase == "Reveal" && !IsSplashHeld;
    bool _neuroGuideChecked;
    NeuroSceneHost? _introHost;

    internal int WallpaperEntranceId { get; private set; }

    void StartNeuroIntro()
    {
        WallpaperEntranceId++;
        _neuroGuideChecked = false;
        _neuroIntro = new NeuroIntroVisual(_skipSplashIntro);
        _introHost = Window.GetWindow(this)?.Content as NeuroSceneHost;
        _introHost?.SetArtworkReveal(0, null);
        _neuroIntro.Margin = new Thickness(LeftExpansionAllowance, 0, 0, 0);
        _neuroIntro.IsHitTestVisible = false;
        System.Windows.Controls.Panel.SetZIndex(_neuroIntro, 4);
        ShellRoot.Children.Add(_neuroIntro);
        WorkspaceGrid.Opacity = 0;
        SplashCentre.Visibility = Visibility.Collapsed;
        SplashLayer.Visibility = Visibility.Collapsed;
        SplashLayer.Opacity = 1;
        SplashGlass.Opacity = 0;
        BodyFrame.Clip = null;
        _lastBodyClipKey = null;
        CancelAccountCardShuffle();
        NavigationSurface.Opacity = AccountCardSurface.Opacity = WindowControlsSurface.Opacity = 0;
        NavigationSurface.IsHitTestVisible = AccountCardSurface.IsHitTestVisible = WindowControlsSurface.IsHitTestVisible = false;
        _splashClock = Stopwatch.StartNew();
        _neuroIntro.Advance(0, SplashProgress, SplashStageText);
        SyncSurfaceRegions();
        Opacity = 1;
        WindowMotion.Mark("start-visible");
        SplashStarted?.Invoke(this, EventArgs.Empty);
        if (!_disposed && _splashActive) CompositionTarget.Rendering += OnSplashFrame;
    }

    void DrawNeuroIntro(NeuroIntroVisual intro)
    {
        double now = _splashClock.Elapsed.TotalSeconds;
        intro.Advance(now, _splashReady ? 1 : SplashProgress, SplashStageText);
        _splashTideShown = intro.Progress;
        if (!_splashExiting && !_preparingPack) {
            bool timeout = now > SplashMaxSeconds + 4;
            if ((_splashReady && intro.ReadyForSweep) || timeout) {
                if (_skipSplashIntro || !_splashReady) {
                    if (HoldSplash()) ShowNeuroGuide(intro, animate: false);
                    else FinishSplash();
                    return;
                }
                intro.Visibility = Visibility.Visible;
                _splashExiting = true;
                WindowMotion.Mark("start-handoff", _splashTideShown);
                intro.Sweep();
            }
        }
        // Take the guide only after the leading edge covers the illustration.
        // HoldSplash stops the frame clock, so the trailing edge runs once on
        // the compositor. ReleaseSplash then resumes this same Reveal phase.
        if (intro.Phase == "Reveal" && !_neuroGuideChecked) {
            _neuroGuideChecked = true;
            if (HoldSplash()) {
                ShowNeuroGuide(intro, animate: true);
                return;
            }
        }
        // Keep pack preparation and its cancel action above the illustration.
        bool showTasks = _preparingPack && SplashPackPanel.Visibility == Visibility.Visible;
        bool fromGuide = _splashReleased && _splashHeld;
        SplashLayer.Visibility = showTasks || fromGuide ? Visibility.Visible : Visibility.Collapsed;
        intro.Visibility = showTasks || fromGuide ? Visibility.Collapsed : Visibility.Visible;
        SplashGlass.Opacity = showTasks ? 1 : 0;
        if (intro.Finished) { FinishSplash(); return; }

        double t = intro.Phase == "Reveal" ? intro.PhaseProgress : 0;
        double Layer(double start, double end) => NeuroIntroVisual.FadeIn(t, start, end);
        if (t > 0) {
            // The trailing edge uncovers the real wallpaper first, then the
            // rail and its avatar, workspace, launcher card and window buttons.
            double wallpaper = Layer(-.045, .32);
            WorkspaceGrid.Opacity = fromGuide ? 1 : wallpaper;
            if (fromGuide) SplashGlass.Opacity = 1 - wallpaper;
            _introHost?.SetArtworkReveal(wallpaper, intro.ArtworkMask());
            NavigationSurface.Opacity = Layer(.07, .48);
            AccountCardSurface.Opacity = Layer(.18, .56);
            SetSplashUnderlay(Layer(.17, .56));
            WorkspaceContentLayer.IsHitTestVisible = false;
            ApplySecondarySurfaceOpacity();
            SecondarySurface.Opacity *= Layer(.31, .84);
        }
        else WorkspaceGrid.Opacity = showTasks ? 1 : 0;
        bool waiting = !_splashExiting && (_preparingPack || now > 4);
        double controls = fromGuide ? 1 : waiting ? (_preparingPack || _skipSplashIntro ? 1 : NeuroIntroVisual.FadeIn(now, 4, 4.2)) : Layer(.41, .91);
        bool controlsChanged = WindowControlsSurface.Opacity != controls;
        WindowControlsSurface.Opacity = controls;
        WindowControlsSurface.IsHitTestVisible = fromGuide || waiting && controls >= .9;
        if (t > 0 || controlsChanged) {
            var regions = NeuroBackdropRegions();
            if (!System.Linq.Enumerable.SequenceEqual(regions, _lastSplashBackdrop)) {
                _lastSplashBackdrop = regions;
                RegionsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    void ShowNeuroGuide(NeuroIntroVisual intro, bool animate)
    {
        WorkspaceGrid.Opacity = 1;
        SplashLayer.Visibility = Visibility.Visible;
        SplashGlass.Opacity = WindowControlsSurface.Opacity = 1;
        WindowControlsSurface.IsHitTestVisible = true;
        if (animate && PCLLF.Wpf.Motion.MotionPreferences.AllowsAnimation) intro.UncoverGuide();
        else intro.Visibility = Visibility.Collapsed;
        SyncSurfaceRegions();
    }

    IReadOnlyList<GlassWindowRegion> NeuroBackdropRegions()
    {
        var regions = new List<GlassWindowRegion>(3);
        void Surface(FrameworkElement element, double radius)
        {
            if (element.Opacity <= .001 || element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
            var bounds = element.TransformToAncestor(this).TransformBounds(new Rect(element.RenderSize));
            regions.Add(new GlassWindowRegion(bounds, radius, element.Opacity));
        }
        Surface(NavigationSurface, NavigationSurface.CornerRadius.TopLeft);
        Surface(AccountCardSurface, AccountCardSurface.CornerRadius.TopLeft);
        Surface(WindowControlsSurface, WindowControlsChrome.CornerRadius.TopLeft);
        return regions;
    }

    void ClearNeuroIntro()
    {
        if (_neuroIntro is null) return;
        _introHost?.SetArtworkReveal(1, null);
        ShellRoot.Children.Remove(_neuroIntro);
        _introHost = null;
        WorkspaceGrid.Opacity = 1;
        _neuroIntro = null;
        ApplySecondarySurfaceOpacity();
        SplashCentre.Visibility = Visibility.Visible;
        SplashGlass.Opacity = 1;
        WindowControlsSurface.IsHitTestVisible = true;
    }
}
