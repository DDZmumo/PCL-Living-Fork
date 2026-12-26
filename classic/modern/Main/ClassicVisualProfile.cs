// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PCLCS;
using PCLLF.Presentation.Controls;
using PCLLF.Wpf.Motion;

namespace PCL;

public partial class FormMain
{
    private GlassAudioVisualizer? _classicSpectrum;
    private Effect? _classicShadow;

    private void BindClassicVisualProfile()
    {
        _classicShadow = RectLeftBackground.Effect;
        ImgBack.SizeChanged += (_, _) => RefreshClassicVideoMaterial();
        var enabled = Settings.Entries["UiMusicVisualizerEnabled"];
        var style = Settings.Entries["UiMusicVisualizerStyle"];
        void Changed(object _) {
            if (_activityClosed || Dispatcher.HasShutdownStarted) return;
            Dispatcher.InvokeAsync(RefreshClassicSpectrum);
        }
        Loaded += (_, _) => {
            enabled.OnChanged -= Changed;
            style.OnChanged -= Changed;
            enabled.OnChanged += Changed;
            style.OnChanged += Changed;
            RefreshClassicSpectrum();
        };
        Closed += (_, _) => {
            enabled.OnChanged -= Changed;
            style.OnChanged -= Changed;
            _classicSpectrum?.Update(false, false, GlassAudioVisualizer.SpectrumStyle.Bars);
            ClassicFrost.SetVideo(ImgBack, null, null);
            MotionPreferences.SetProfile(VisualProfiles.Default);
        };
        ApplyClassicVisualProfile();
    }

    private void ApplyClassicVisualProfile()
    {
        var profile = VisualProfiles.Normalize(Settings.Get<int>(VisualProfiles.Key));
        MotionPreferences.SetProfile(profile);
        GlassVideoWallpaper.SetProfile(profile);
        bool light = profile == VisualProfile.Performance;
        RectLeftBackground.Effect = light ? null : _classicShadow;
        ModTheme.RefreshDecorations();
        if (!IsLoaded) return;
        UpdateBackgroundAndTitleBar();
        ModMain.FrmSetupUI?.RefreshProfileControls();
        RefreshClassicSpectrum();
    }

    internal void RefreshClassicVideoMaterial()
    {
        if (ImgBack == null) return;
        if (ImgBack.Background is ImageBrush brush && ReferenceEquals(brush, GlassVideoWallpaper.Brush)
            && MotionPreferences.Profile != VisualProfile.Performance) {
            GlassVideoWallpaper.SetFrostViewport(ImgBack.ActualWidth, ImgBack.ActualHeight, brush.Stretch == Stretch.Fill,
                (ImgBack.Effect as BlurEffect)?.Radius ?? 0);
            ClassicFrost.SetVideo(ImgBack, brush.ImageSource, GlassVideoWallpaper.PairedFrost);
        } else ClassicFrost.SetVideo(ImgBack, null, null);
    }

    internal void RefreshClassicSpectrum()
    {
        if (PanForm == null || _activityClosed || !IsLoaded) return;
        bool enabled = MotionPreferences.AllowsAnimation && !IsBackgroundSleeping && IsVisible &&
            PageCurrent.Page == PageType.Launch && Settings.Get<bool>("UiMusicVisualizerEnabled");
        bool playing = enabled && ModMusic.MusicState == ModMusic.MusicStates.Play;
        if (_classicSpectrum == null) {
            if (!playing) return;
            _classicSpectrum = new GlassAudioVisualizer { Opacity = .48 };
            _classicSpectrum.SetResourceReference(GlassAudioVisualizer.ForegroundProperty, "ColorBrush3");
            Grid.SetRow(_classicSpectrum, 1);
            PanForm.Children.Insert(PanForm.Children.IndexOf(ImgBack) + 1, _classicSpectrum);
        }
        _classicSpectrum.Update(enabled, playing, Settings.Get<int>("UiMusicVisualizerStyle") == 1
            ? GlassAudioVisualizer.SpectrumStyle.Line : GlassAudioVisualizer.SpectrumStyle.Bars);
    }
}
