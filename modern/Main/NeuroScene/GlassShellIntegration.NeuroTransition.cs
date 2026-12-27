// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassShellIntegration
{
    // The wallpaper selection, not a fit/blur adjustment or a fresh video
    // frame, starts the transition. A reversed choice reuses the same veil.
    string? _renderKey, _requestedKey;
    bool _customTarget;
    NeuroGearVeil? _changingWallpaper;
    readonly Stopwatch _changeClock = new();
    double _phaseStart, _outFrom;
    bool _coverageReady;

    bool DeferNeuroChange(string path)
    {
        if (!NeuroSceneOptions.Enabled) return false;
        bool custom = !string.IsNullOrWhiteSpace(path);
        string key = custom ? path : Settings.Get<int>(Settings.NeuroPresetKey) == 1 ? "machine" : "composition";
        if (_renderKey == null || View.IsSplashing || _closingVisuals ||
            !MotionPreferences.AllowsAnimation || SystemParameters.HighContrast || _owner.IsBackgroundSleeping) {
            StopWallpaperChange();
            _requestedKey = _renderKey = key;
            return false;
        }
        if (string.Equals(_requestedKey, key, StringComparison.OrdinalIgnoreCase))
            return _changingWallpaper != null && !_coverageReady;

        _requestedKey = key;
        _customTarget = custom;
        if (_changingWallpaper == null) {
            var host = (Grid)View.FindName("WallpaperViewport");
            // Never overlay WorkspaceContentLayer or the input tree. The
            // retained wallpaper itself dissolves onto this backing.
            _changingWallpaper = new NeuroGearVeil((Image)View.FindName("WallpaperImage"),
                (FrameworkElement)View.FindName("PageTitleText"));
            host.Children.Insert(0, _changingWallpaper);
            _changeClock.Restart();
            CompositionTarget.Rendering += AdvanceWallpaperChange;
        }
        _coverageReady = false;
        _outFrom = _changingWallpaper.Opacity;
        _phaseStart = _changeClock.Elapsed.TotalSeconds;
        NeuroSceneOptions.WallpaperPhase = "Out";
        return true;
    }

    void AdvanceWallpaperChange(object? sender, EventArgs e)
    {
        var cover = _changingWallpaper;
        if (cover == null) return;
        if (_disposed || _closingVisuals || _owner.IsBackgroundSleeping) {
            StopWallpaperChange();
            _requestedKey = _renderKey;
            return;
        }
        double now = _changeClock.Elapsed.TotalSeconds;
        double elapsed = now - _phaseStart;
        cover.Turn(now, _owner.PageCurrent.Page == FormMain.PageType.Launch);
        switch (NeuroSceneOptions.WallpaperPhase) {
            case "Out":
                double fade = Math.Clamp(elapsed / .21, 0, 1);
                cover.Opacity = _outFrom + (1 - _outFrom) * fade * fade * (3 - 2 * fade);
                BlendWallpaper(cover);
                if (fade < 1) break;
                _phaseStart = now;
                NeuroSceneOptions.WallpaperPhase = "Loading";
                _coverageReady = true;
                _renderKey = _requestedKey;
                // Commit the key before re-entering RefreshWallpaper. The old
                // controller isn't retired until it is completely covered.
                RefreshWallpaper(force: true);
                break;
            case "Loading":
                // A tiny local still and a cold WebView both get a legible
                // loading frame. Never leave a failed decoder over the UI.
                if (elapsed < .44) break;
                bool ready = _customTarget
                    ? GlassVideoWallpaper.IsVideo(_renderKey)
                        ? ReferenceEquals(_wallpaperSource, GlassVideoWallpaper.Source) && GlassVideoWallpaper.HasVideoFrame
                        : _wallpaperImage is { } cache && cache.Decode.IsCompletedSuccessfully &&
                          ReferenceEquals(_wallpaperSource, cache.Decode.Result)
                    : _scenePlayer is { HasPicture: true } scene && ReferenceEquals(_wallpaperSource, scene.Output.Source);
                if (!ready && !_sceneUnavailable && elapsed < 21) break;
                _phaseStart = now;
                NeuroSceneOptions.WallpaperPhase = "In";
                _scenePlayer?.UpdateScreens();
                break;
            case "In":
                double t = Math.Clamp(elapsed / .34, 0, 1);
                cover.Opacity = 1 - t * t * (3 - 2 * t);
                BlendWallpaper(cover);
                if (t >= 1) StopWallpaperChange();
                break;
        }
    }

    void BlendWallpaper(NeuroGearVeil cover)
    {
        ApplyWallpaperOpacity(cover.Picture);
        double visible = 1 - cover.Opacity;
        View.SetNeuroWallpaperVisibility(visible);
        _sceneHost?.SetArtworkReveal(visible, null);
    }

    void StopWallpaperChange()
    {
        if (_changingWallpaper == null) return;
        CompositionTarget.Rendering -= AdvanceWallpaperChange;
        _changeClock.Stop();
        var cover = _changingWallpaper;
        if (cover.Parent is Panel parent) parent.Children.Remove(cover);
        _changingWallpaper = null;
        if (!_disposed) BlendWallpaper(cover);
        NeuroSceneOptions.WallpaperPhase = "Idle";
    }
}

// Rounded six-tooth profiles with the respective heart cutouts from the
// Neuro-sama and Evil Neuro wordmarks on vedal.ai. The two rotors are one
// half pitch apart, so a tooth always meets the opposing gap.
internal sealed class NeuroGearVeil : Grid
{
    internal Image Picture { get; }
    readonly FrameworkElement title;
    readonly MatrixTransform placement = new();
    readonly RotateTransform neuro = new(), evil = new();
    readonly Grid group = new() { Width = 154, Height = 112, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

    internal NeuroGearVeil(Image picture, FrameworkElement pageTitle)
    {
        Picture = picture;
        title = pageTitle;
        IsHitTestVisible = false;
        Focusable = false;
        Opacity = 0;
        group.RenderTransform = placement;
        group.RenderTransformOrigin = new Point(.5, .5);
        AutomationProperties.SetAutomationId(this, "Neuro.WallpaperLoading");
        SetResourceReference(BackgroundProperty, "NeuroLoadingBackground");
        Children.Add(group);
        AddGear("NeuroGear", 13, 12, neuro, "NeuroLoadingPink",
            "M34,26 C23,16 12,28 23,40 Q27,45 34,49 Q43,44 47,38 C55,25 43,17 34,26 Z");
        AddGear("EvilGear", 69, 31, evil, "NeuroLoadingCoral",
            "M32,25 C22,16 12,30 24,42 L34,49 33,39 29,34 32,31 Z M35,25 C45,16 57,28 45,41 L36,48 36,38 33,34 36,31 Z");
        Turn(0, true);
    }

    void AddGear(string name, double x, double y, RotateTransform rotor, string brush, string heart)
    {
        var outline = new StreamGeometry();
        using (var context = outline.Open()) {
            const int samples = 144;
            for (int i = 0; i < samples; i++) {
                double a = Math.Tau * i / samples;
                double radius = 28.5 + 4.15 * Math.Tanh(1.6 * Math.Cos(6 * a));
                var p = new Point(34 + Math.Cos(a) * radius, 34 + Math.Sin(a) * radius);
                if (i == 0) context.BeginFigure(p, true, true);
                else context.LineTo(p, true, true);
            }
        }
        var shape = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { outline, Geometry.Parse(heart) } };
        shape.Freeze();
        var gear = new System.Windows.Shapes.Path {
            Name = name, Data = shape, Width = 68, Height = 68, Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(x, y, 0, 0), RenderTransformOrigin = new Point(.5, .5), RenderTransform = rotor
        };
        gear.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
        group.Children.Add(gear);
    }

    internal void Turn(double seconds, bool home)
    {
        // A settings card normally covers the centre. Keep the gears in
        // the exposed wallpaper beside the page title on inner pages.
        if (!home && ActualWidth > 0 && ActualHeight > 0 && title.IsVisible) {
            var end = title.TranslatePoint(new Point(Math.Min(title.DesiredSize.Width, title.ActualWidth),
                title.ActualHeight * .5), this);
            double right = ActualWidth - 138;
            double available = right - end.X;
            double scale = available >= 110 ? .56 : .34;
            double x = available >= 110 ? Math.Max(ActualWidth * .5, end.X + available * .5) : ActualWidth - 72;
            double y = available >= 110 ? Math.Max(32, end.Y) : 63;
            placement.Matrix = new Matrix(scale, 0, 0, scale, x - ActualWidth / 2, y - ActualHeight / 2);
        } else placement.Matrix = Matrix.Identity;

        double angle = seconds * 100;
        neuro.Angle = 14 + angle;
        evil.Angle = 53.5 - angle;
    }
}
